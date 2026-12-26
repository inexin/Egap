namespace Egap.Documents;

/// <summary>
/// INCLUDETEXT: the text of another document, or of a bookmark in it, as the field's result. The document comes only from
/// <see cref="FieldUpdateOptions.IncludeResolver"/>; without one, or when it gives null, the field keeps its result.
/// </summary>
internal sealed partial class FieldUpdater
{
    /// <summary>
    /// How deep INCLUDETEXT fields nest in included text: as in Word, a field this deep keeps its result, so a document
    /// that includes itself, directly or through others, stops there.
    /// </summary>
    internal const int MaxIncludeDepth = 20;

    /// <summary>
    /// How many documents one update includes at most; the fields after that keep their results. Word has no such limit,
    /// but a document whose includes each include several more would otherwise grow exponentially with the depth.
    /// </summary>
    internal const int MaxIncludes = 1000;

    /// <summary>Word's result for an INCLUDETEXT field whose bookmark the included document does not have.</summary>
    internal const string IncludeBookmarkMissing = "Error! Bookmark not defined.";

    private bool IncludeText(Field field, FieldCode code)
    {
        if (options.IncludeResolver is not { } resolver || code.Arguments.Count == 0 || code.Arguments[0].Length == 0)
        {
            return false;
        }

        FieldInclude include = new(code.Arguments[0], code.Arguments.Count > 1 && code.Arguments[1].Length > 0 ? code.Arguments[1] : null, including);
        includes ??= [0];
        if (include.Depth >= MaxIncludeDepth || includes[0] >= MaxIncludes)
        {
            return false;
        }

        includes[0]++;
        if (resolver(include) is not { } source || source == document)
        {
            // This same document, which the include would copy into itself while it grows, keeps the result too.
            return false;
        }

        List<Block>? blocks = IncludedBlocks(source, include.Bookmark);
        if (blocks is null)
        {
            SetResult(field, IncludeBookmarkMissing);
            return true;
        }

        List<Node> inserted = InsertBlocks(field, blocks, endsWithMark: include.Bookmark is null);
        if (!code.Has("\\!"))
        {
            // The included text's own fields are updated here, in this document, as Word does without \!.
            List<Field> nested = [.. inserted.SelectMany(n => n is FieldStart start ? [start] : n.Descendants<FieldStart>()).Select(s => s.GetField()).OfType<Field>()];
            new FieldUpdater(document, now, options, include, includes, total).Run(nested);
        }

        return true;
    }

    /// <summary>
    /// Copies of the body blocks of <paramref name="source"/> in this document (styles by id, lists and the rest as
    /// <see cref="Document.Import(Node, bool)"/> brings them), or of the part a bookmark covers; null when the bookmark is
    /// missing. Bookmarks whose names this document already uses are left out.
    /// </summary>
    private List<Block>? IncludedBlocks(Document source, string? bookmark)
    {
        List<Block> blocks = [.. source.Sections.SelectMany(s => s.Body.Blocks)];
        int first = 0, last = blocks.Count - 1;
        if (bookmark is not null)
        {
            if (source.GetBookmark(bookmark) is not { End: { } end } found)
            {
                return null;
            }

            // As the bookmark is spelled, for the cut below: the field may name it in another case.
            bookmark = found.Name;

            first = blocks.IndexOf(TopBlock(found.Start)!);
            last = blocks.IndexOf(TopBlock(end)!);
            if (first < 0 || last < first)
            {
                return null;
            }
        }

        CloneContext context = new(document);
        List<Block> copies = [];
        for (int i = first; i <= last; i++)
        {
            copies.Add((Block)blocks[i].CloneInto(context, deep: true, finish: false));
        }

        context.Finish();
        if (bookmark is not null)
        {
            Trim(copies, bookmark);
        }

        HashSet<string> taken = new(document.Descendants<BookmarkStart>().Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
        foreach (Block block in copies)
        {
            foreach (Inline mark in block.Descendants().OfType<Inline>().Where(m => m is BookmarkStart s && taken.Contains(s.Name) || m is BookmarkEnd e && taken.Contains(e.Name)).ToList())
            {
                mark.Remove();
            }
        }

        return copies;
    }

    /// <summary>The body block (paragraph or table) that holds <paramref name="node"/>.</summary>
    private static Block? TopBlock(Node node)
    {
        Node? current = node;
        while (current is not null && current.Parent is not Body)
        {
            current = current.Parent;
        }

        return current as Block;
    }

    /// <summary>Cuts the first and last copied paragraphs to what lies between the bookmark's start and end.</summary>
    private static void Trim(List<Block> copies, string bookmark)
    {
        if (copies[0] is Paragraph first && first.Inlines.OfType<BookmarkStart>().FirstOrDefault(b => b.Name == bookmark) is { } start)
        {
            while (first.Inlines[0] != start)
            {
                first.Inlines.RemoveAt(0);
            }
        }

        if (copies[^1] is Paragraph last && last.Inlines.OfType<BookmarkEnd>().FirstOrDefault(b => b.Name == bookmark) is { } end)
        {
            while (last.Inlines[^1] != end)
            {
                last.Inlines.RemoveAt(last.Inlines.Count - 1);
            }
        }
    }

    /// <summary>
    /// Puts <paramref name="blocks"/> in as the field's result, as Word splices included text: the first paragraph's text
    /// goes on after the field's separator, the blocks between follow as paragraphs and tables of their own, and the last
    /// paragraph's text runs on into the rest of the field's paragraph, which keeps its paragraph formatting there. A whole
    /// document (<paramref name="endsWithMark"/>) brings its last paragraph mark along, as in Word: its last paragraph
    /// keeps its own look and the rest of the field's paragraph starts a new one. Returns the nodes put in.
    /// </summary>
    private List<Node> InsertBlocks(Field field, List<Block> blocks, bool endsWithMark)
    {
        // Clearing an old result joins the field's end to its start: the look of the end's paragraph is the one to keep there.
        Paragraph? ending = field.End.Paragraph;
        FieldSeparator separator = ClearResult(field);
        List<Node> inserted = [];
        if (separator.Parent is not Paragraph host || host.Parent is not (BlockContainer or ContentControl))
        {
            // A field inside a hyperlink or another inline: the text alone.
            SetResult(field, string.Join(' ', blocks.OfType<Paragraph>().Select(p => p.GetText())));
            return inserted;
        }

        List<Inline> tail = [];
        while (separator.NextSibling is Inline next)
        {
            next.Remove();
            tail.Add(next);
        }

        Paragraph look = ending is { Parent: null } ? ending : host;
        ParagraphStyle? hostStyle = look.Style;
        ParagraphFormat hostFormat = new();
        hostFormat.CopyRaw(look.Format);
        Paragraph current = host;
        Block previous = host;
        for (int i = 0; i < blocks.Count; i++)
        {
            Block block = blocks[i];
            if (i == 0 && block is Paragraph opening)
            {
                if (blocks.Count > 1 || endsWithMark)
                {
                    // The field's paragraph ends where the included first paragraph does, so it takes that paragraph's look.
                    host.Style = opening.Style;
                    host.Format.ClearFormatting();
                    host.Format.Apply(opening.Format);
                }

                foreach (Inline inline in opening.Inlines.ToList())
                {
                    inline.Remove();
                    host.Inlines.Add(inline);
                    inserted.Add(inline);
                }

                continue;
            }

            InsertAfter(previous, block);
            inserted.Add(block);
            previous = block;
            if (block is Paragraph paragraph)
            {
                current = paragraph;
            }
        }

        if (previous is not Paragraph || endsWithMark)
        {
            Paragraph closing = new(document);
            InsertAfter(previous, closing);
            current = closing;
        }
        else
        {
            current = (Paragraph)previous;
        }

        if (current != host)
        {
            // The rest of the field's paragraph, from the field's end on, keeps that paragraph's look.
            current.Style = hostStyle;
            current.Format.ClearFormatting();
            current.Format.Apply(hostFormat);
        }

        foreach (Inline inline in tail)
        {
            current.Inlines.Add(inline);
        }

        return inserted;
    }

    private static void InsertAfter(Block anchor, Block next)
    {
        switch (anchor.Parent)
        {
            case BlockContainer container:
                container.Blocks.Insert(anchor.IndexInParent + 1, next);
                break;
            case ContentControl control:
                control.Blocks.Insert(anchor.IndexInParent + 1, next);
                break;
        }
    }
}
