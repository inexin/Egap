using System.Globalization;

namespace Egap.Documents;

/// <summary>
/// Builds a TOC field's result as Word does: one paragraph per heading in the TOC n style, the heading's number when it has
/// one, its text, a right tab with dots and a PAGEREF field to a _Toc bookmark placed on the heading. The page numbers come
/// from layout (Phase 6 design Q8). With \c the entries are the captions a SEQ field of that name numbers. Switches read:
/// \o (outline levels), \u (paragraph outline levels), \t (styles and levels), \c (captions), \b (only the headings in a
/// bookmark), \h (links), \n (no page numbers, on the given levels), \p (text between an entry and its page number). A TOC without \o, \u, \t or \c lists the headings of every level; one that only \a, \f or \l choose
/// entries for is not built and keeps its result.
/// </summary>
internal static class TableOfContents
{
    public static bool Build(Field field, FieldCode code)
    {
        Document document = field.Start.Document;
        (int from, int to) = Levels(code.Switch("\\O") is { Length: > 0 } outlined ? outlined : null);
        Dictionary<string, int> styleLevels = StyleLevels(code.Switch("\\T"));
        bool links = code.Has("\\H");
        (int noPagesFrom, int noPagesTo) = code.Switch("\\N") is { } unnumbered ? Levels(unnumbered.Length == 0 ? null : unnumbered) : (10, 0);
        string? between = code.Switch("\\P") is { Length: > 0 } given ? given : null;
        HashSet<Paragraph>? part = code.Switch("\\B") is { Length: > 0 } bookmarkName ? Covered(document, bookmarkName) : null;
        string? captions = code.Switch("\\C");
        bool chosen = captions is not null || code.Has("\\O") || code.Has("\\U") || code.Has("\\T");
        if (!chosen && (code.Has("\\A") || code.Has("\\F") || code.Has("\\L")))
        {
            return false;
        }

        bool outlines = captions is null && (!chosen || code.Has("\\O") || code.Has("\\U"));

        List<(Paragraph Heading, int Level, string? Number)> headings = [];
        HashSet<Node> inField = [.. field.ResultNodes, .. field.CodeNodes];
        foreach (Paragraph paragraph in document.Descendants<Paragraph>())
        {
            if (paragraph.OwnerStory is not Body || part?.Contains(paragraph) == false || inField.Contains(paragraph) || paragraph.Descendants().Contains(field.Start))
            {
                continue;
            }

            int? level = null;
            if (paragraph.Style is { } style && (styleLevels.TryGetValue(style.Name, out int l) || styleLevels.TryGetValue(style.Id, out l)))
            {
                level = l;
            }
            else if (captions is not null)
            {
                level = IsCaption(paragraph, captions) ? 1 : null;
            }
            else if (outlines)
            {
                int outline = paragraph.GetEffectiveFormat().OutlineLevel;
                if (outline < 9 && outline + 1 >= from && outline + 1 <= to)
                {
                    level = outline + 1;
                }
            }

            if (level is int found && FieldUpdater.VisibleText(paragraph).Length > 0)
            {
                // Read here, before the document changes: a label asked for after a change is worked out all over again.
                ListLabel? label = paragraph.GetEffectiveFormat().List is null ? null : paragraph.ListLabel;
                headings.Add((paragraph, found, label is null || label.Format.NumberStyle == NumberStyle.Bullet || label.Text.Length == 0 ? null : label.Text));
            }
        }

        // A list of figures keeps its own style, which the old entries carry when the document has no style of that name.
        Style? captionStyle = captions is null ? null
            : document.Styles.GetByName("table of figures") ?? field.ResultNodes.OfType<Paragraph>().FirstOrDefault()?.Style ?? field.Start.Paragraph?.Style;
        FieldSeparator separator = FieldUpdater.ClearResult(field);
        Paragraph current = separator.Paragraph!;
        List<Inline> tail = [];
        while (separator.NextSibling is Inline next)
        {
            next.Remove();
            tail.Add(next);
        }

        if (headings.Count == 0)
        {
            FieldUpdater.Insert(separator, new Run(document, captions is null ? "No table of contents entries found." : "No table of figures entries found."));
            foreach (Inline inline in tail)
            {
                current.Inlines.Add(inline);
            }

            return true;
        }

        double tabPosition = TextWidth(document);

        // The _Toc bookmark names taken, gathered once for all the headings, and the last number tried.
        HashSet<string>? names = null;
        int lastNumber = 0;
        bool fieldAlone = separator.Paragraph!.Inlines[0] == field.Start;
        for (int i = 0; i < headings.Count; i++)
        {
            (Paragraph heading, int level, string? number) = headings[i];
            if (i > 0)
            {
                Paragraph next = new(document);
                InsertAfter(current, next);
                current = next;
            }

            if (i > 0 || fieldAlone)
            {
                if (i == 0)
                {
                    // The field's own paragraph becomes the first entry, formatted as the others are.
                    current.Format.ClearFormatting();
                }

                current.Style = captionStyle as ParagraphStyle ?? (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Toc1 + Math.Clamp(level - 1, 0, 8));
                List<TabStop> stops = [];
                if (number is not null)
                {
                    stops.Add(new TabStop(NumberTab(level, number), TabAlignment.Left, TabLeader.None));
                }

                if (between is null)
                {
                    stops.Add(new TabStop(tabPosition, TabAlignment.Right, TabLeader.Dot));
                }

                current.Format.TabStops = [.. stops];
            }

            string bookmark = EnsureBookmark(heading, ref names, ref lastNumber);
            List<Inline> entry = number is null ? [] : [new Run(document, number), new Tab(document)];
            entry.Add(new Run(document, FieldUpdater.VisibleText(heading)));
            if (level < noPagesFrom || level > noPagesTo)
            {
                if (between is null)
                {
                    entry.Add(new Tab(document));
                }
                else
                {
                    entry.AddRange(FieldUpdater.TextInlines(document, between, null, null));
                }

                entry.Add(new FieldStart(document) { IsDirty = true });
                entry.Add(new Run(document, $" PAGEREF {bookmark} \\h "));
                entry.Add(new FieldSeparator(document));
                entry.Add(new FieldEnd(document));
            }

            Inline anchor = i == 0 ? separator : null!;
            if (links)
            {
                Hyperlink link = new(document) { Anchor = bookmark };
                foreach (Inline inline in entry)
                {
                    link.Inlines.Add(inline);
                }

                entry = [link];
            }

            foreach (Inline inline in entry)
            {
                if (i == 0)
                {
                    FieldUpdater.Insert(anchor, inline);
                    anchor = inline;
                }
                else
                {
                    current.Inlines.Add(inline);
                }
            }
        }

        foreach (Inline inline in tail)
        {
            current.Inlines.Add(inline);
        }

        return true;
    }

    /// <summary>The paragraphs a bookmark reaches into; none when the document has no bookmark of that name.</summary>
    private static HashSet<Paragraph> Covered(Document document, string name)
    {
        HashSet<Paragraph> covered = [];
        if (document.GetBookmark(name) is not { End: { } end } bookmark)
        {
            return covered;
        }

        bool inside = false;
        Paragraph? current = null;
        foreach (Node node in document.Descendants())
        {
            if (node is Paragraph paragraph)
            {
                current = paragraph;
                if (inside)
                {
                    covered.Add(paragraph);
                }
            }
            else if (node == bookmark.Start)
            {
                inside = true;
                if (current is not null)
                {
                    covered.Add(current);
                }
            }
            else if (node == end)
            {
                break;
            }
        }

        return covered;
    }

    /// <summary>Whether a SEQ field named <paramref name="identifier"/> numbers the paragraph.</summary>
    private static bool IsCaption(Paragraph paragraph, string identifier)
    {
        return paragraph.Descendants<FieldStart>().Any(s => s.GetField() is { Kind: FieldKind.Seq } field
            && FieldCode.Parse(field.Code).Arguments is [string name, ..] && string.Equals(name, identifier, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Where an entry's text starts after its number: a step for each level, far enough for a long number.</summary>
    private static double NumberTab(int level, string number)
    {
        // TOC n is indented 11 points a level, and a character of a number is about 6 points wide.
        double end = (11 * (level - 1)) + (6 * number.Length) + 6;
        return 22 * Math.Max(level, Math.Ceiling(end / 22));
    }

    private static void InsertAfter(Paragraph paragraph, Paragraph next)
    {
        switch (paragraph.Parent)
        {
            case BlockContainer container:
                container.Blocks.Insert(paragraph.IndexInParent + 1, next);
                break;
            case ContentControl control:
                control.Blocks.Insert(paragraph.IndexInParent + 1, next);
                break;
        }
    }

    /// <summary>The heading's _Toc bookmark, added around its text when it has none.</summary>
    private static string EnsureBookmark(Paragraph heading, ref HashSet<string>? names, ref int number)
    {
        if (heading.Inlines.OfType<BookmarkStart>().FirstOrDefault(b => b.Name.StartsWith("_Toc", StringComparison.Ordinal)) is { } existing)
        {
            return existing.Name;
        }

        Document document = heading.Document;
        names ??= [.. document.Descendants<BookmarkStart>().Select(b => b.Name)];
        string name;
        do
        {
            name = "_Toc" + (++number).ToString("D9", CultureInfo.InvariantCulture);
        }
        while (names.Contains(name));

        heading.Inlines.Insert(0, new BookmarkStart(document, name));
        heading.Inlines.Add(new BookmarkEnd(document, name));
        return name;
    }

    private static (int From, int To) Levels(string? range)
    {
        if (range is null)
        {
            return (1, 9);
        }

        string[] parts = range.Split('-', StringSplitOptions.TrimEntries);
        int from = int.TryParse(parts[0], CultureInfo.InvariantCulture, out int f) ? f : 1;
        int to = parts.Length > 1 && int.TryParse(parts[1], CultureInfo.InvariantCulture, out int t) ? t : from;
        return (Math.Clamp(from, 1, 9), Math.Clamp(to, 1, 9));
    }

    /// <summary>The \t switch: "Style name,level,Other style,level", separators comma or semicolon.</summary>
    private static Dictionary<string, int> StyleLevels(string? spec)
    {
        Dictionary<string, int> levels = new(StringComparer.OrdinalIgnoreCase);
        if (spec is null)
        {
            return levels;
        }

        string[] parts = spec.Split([',', ';'], StringSplitOptions.TrimEntries);
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            if (int.TryParse(parts[i + 1], CultureInfo.InvariantCulture, out int level))
            {
                levels[parts[i]] = Math.Clamp(level, 1, 9);
            }
        }

        return levels;
    }

    /// <summary>The first section's text width: page width less margins, Word's Letter defaults when unset.</summary>
    private static double TextWidth(Document document)
    {
        PageSetup? page = document.Sections.Count > 0 ? document.Sections[0].PageSetup : null;
        double width = page?.PageWidth ?? 612;
        return Math.Max(72, width - (page?.MarginLeft ?? 72) - (page?.MarginRight ?? 72) - (document.Settings.GutterAtTop ? 0 : page?.Gutter ?? 0));
    }
}
