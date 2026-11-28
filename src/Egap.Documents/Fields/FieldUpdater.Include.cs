namespace Egap.Documents;

/// <summary>
/// INCLUDETEXT: the text of another document, or of a bookmark in it, as the field's result. The document comes only from
/// <see cref="FieldUpdateOptions.IncludeResolver"/>; without one, or when it gives null, the field keeps its result.
/// </summary>
internal sealed partial class FieldUpdater
{
    /// <summary>How deep INCLUDETEXT fields nest in included text before the next one shows an error.</summary>
    internal const int MaxIncludeDepth = 8;

    /// <summary>Word's result for an INCLUDETEXT field whose bookmark the included document does not have.</summary>
    internal const string IncludeBookmarkMissing = "Error! Bookmark not defined.";

    /// <summary>The result of an INCLUDETEXT field that includes a document already being included above it, or nests too deeply.</summary>
    internal const string IncludeLoop = "Error! Not a valid filename.";

    private bool IncludeText(Field field, FieldCode code)
    {
        if (options.IncludeResolver is not { } resolver || code.Arguments.Count == 0 || code.Arguments[0].Length == 0)
        {
            return false;
        }

        FieldInclude include = new(code.Arguments[0], code.Arguments.Count > 1 && code.Arguments[1].Length > 0 ? code.Arguments[1] : null, including);
        if (include.Depth >= MaxIncludeDepth || IsIncluding(include))
        {
            SetResult(field, IncludeLoop);
            return true;
        }

        if (resolver(include) is not { } source)
        {
            return false;
        }

        if (source == document)
        {
            SetResult(field, IncludeLoop);
            return true;
        }

        List<Block>? blocks = IncludedBlocks(source, include.Bookmark);
        if (blocks is null)
        {
            SetResult(field, IncludeBookmarkMissing);
            return true;
        }

        List<Node> inserted = InsertBlocks(field, blocks);
        if (!code.Has("\\!"))
        {
            // The included text's own fields are updated here, in this document, as Word does without \!.
            List<Field> nested = [.. inserted.SelectMany(n => n is FieldStart start ? [start] : n.Descendants<FieldStart>()).Select(s => s.GetField()).OfType<Field>()];
            new FieldUpdater(document, now, options, include).Run(nested);
        }

        return true;
    }

    /// <summary>Whether a field above this one already includes the same file and bookmark.</summary>
    private static bool IsIncluding(FieldInclude include)
    {
        for (FieldInclude? above = include.Including; above is not null; above = above.Including)
        {
            if (SameFile(above.Path, include.Path) && string.Equals(above.Bookmark, include.Bookmark, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameFile(string a, string b)
    {
        return string.Equals(a.Trim().Replace('\\', '/'), b.Trim().Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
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

        HashSet<string> taken = [.. document.Descendants<BookmarkStart>().Select(b => b.Name)];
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
    /// paragraph's text runs on into the rest of the field's paragraph, which keeps its paragraph formatting there. Returns
    /// the nodes put in.
    /// </summary>
    private List<Node> InsertBlocks(Field field, List<Block> blocks)
    {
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

        ParagraphStyle? hostStyle = host.Style;
        ParagraphFormat hostFormat = new();
        hostFormat.CopyRaw(host.Format);
        Paragraph current = host;
        Block previous = host;
        for (int i = 0; i < blocks.Count; i++)
        {
            Block block = blocks[i];
            if (i == 0 && block is Paragraph opening)
            {
                if (blocks.Count > 1)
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

        if (previous is not Paragraph)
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
