using System.Globalization;
using System.Text;

using Egap.Documents.Layout;

namespace Egap.Documents;

/// <summary>
/// Builds INDEX fields' results from the document's XE fields, as Word does: one paragraph per entry in the Index 1 to
/// Index 9 styles, sorted as Word sorts, with the pages the entries are on. The pages come from layout, so an update with
/// an INDEX field lays the document out, and again while the new index moves the pages of the entries (at most three
/// layouts); the numbers are written as plain text, as Word writes them.
/// </summary>
/// <remarks>
/// XE switches: <c>\b</c> bold and <c>\i</c> italic page number, <c>\r</c> a bookmark's page range, <c>\t</c> a cross
/// reference in place of the page number, <c>\f</c> the entry type, <c>\y</c> the yomi sort text; <c>:</c> separates
/// sub-entries (<c>\:</c> is a colon). INDEX switches: <c>\b</c>, <c>\c</c>, <c>\d</c>, <c>\e</c>, <c>\f</c>, <c>\g</c>,
/// <c>\h</c>, <c>\k</c>, <c>\l</c>, <c>\p</c>, <c>\r</c>, <c>\s</c>, <c>\y</c> and <c>\z</c>.
/// </remarks>
internal static class DocumentIndex
{
    /// <summary>Word's result for an INDEX field with no entries to list.</summary>
    internal const string NoEntries = "No index entries found.";

    private const int MaxLayouts = 3;

    /// <summary>Builds the INDEX fields that start at <paramref name="starts"/>; returns how many got a new result.</summary>
    public static int Update(Document document, IReadOnlyList<FieldStart> starts)
    {
        int built = 0;
        string? pages = null;
        for (int pass = 0; pass < MaxLayouts; pass++)
        {
            List<Field> entryFields = [.. document.GetFields().Where(f => f.Kind == FieldKind.IndexEntry)];
            Context context = new(document, entryFields.Count == 0 ? null : document.Layout());
            List<Mark> marks = Collect(context, entryFields, starts);
            string found = string.Join('|', marks.Select(m => m.Signature));
            if (found == pages)
            {
                // The index moved no entry to another page: the numbers written are right.
                break;
            }

            built = 0;
            foreach (FieldStart start in starts)
            {
                if (start.Parent is not null && start.GetField() is { } field && Build(field, marks, context))
                {
                    field.Start.IsDirty = false;
                    built++;
                }
            }

            pages = found;
            if (context.Layout is null)
            {
                break;
            }
        }

        return built;
    }

    /// <summary>An XE field: its levels, switches and the pages it is on.</summary>
    private sealed record Mark(FieldStart Start, int Order, int EndOrder, string[] Levels, string? Yomi, string? Type, bool Bold, bool Italic, string? See, PageSpot? From, PageSpot? To)
    {
        public string Signature => $"{From?.Number}/{To?.Number}";
    }

    /// <summary>A page as printed and its place among the pages.</summary>
    private sealed record PageSpot(int Index, string Number);

    /// <summary>What a pass found: the layout and each node's place in document order.</summary>
    private sealed class Context(Document document, DocumentLayout? layout)
    {
        private Dictionary<Node, int>? order;

        public Document Document { get; } = document;

        public DocumentLayout? Layout { get; } = layout;

        public int OrderOf(Node node)
        {
            if (order is null)
            {
                order = [];
                foreach (Node each in Document.Descendants())
                {
                    order[each] = order.Count;
                }
            }

            return order.GetValueOrDefault(node, -1);
        }
    }

    private static List<Mark> Collect(Context context, List<Field> entryFields, IReadOnlyList<FieldStart> indexes)
    {
        // Entries inside an index's own result are the index's, not the document's.
        HashSet<Node> inIndexes = [];
        foreach (FieldStart start in indexes)
        {
            if (start.GetField() is { } index)
            {
                inIndexes.UnionWith(index.ResultNodes);
            }
        }

        List<Mark> marks = [];
        foreach (Field field in entryFields)
        {
            if (field.Start.Paragraph is not { OwnerStory: Body } || field.Start.Ancestors().Any(inIndexes.Contains) || inIndexes.Contains(field.Start))
            {
                continue;
            }

            FieldCode code = FieldCode.Parse(field.Code);
            if (code.Arguments.Count == 0 || code.Arguments[0].Length == 0)
            {
                continue;
            }

            PageSpot? from = null, to = null;
            int endOrder = context.OrderOf(field.Start);
            if (context.Layout is { } layout)
            {
                if (code.Switch("\\R") is { Length: > 0 } range && context.Document.GetBookmark(range) is { End: { } end } bookmark)
                {
                    endOrder = context.OrderOf(end);
                    from = PageAt(layout, bookmark.Start, after: true);
                    to = PageAt(layout, end, after: false);
                }
                else
                {
                    from = PageAt(layout, field.Start, after: false);
                }
            }

            marks.Add(new Mark(field.Start, context.OrderOf(field.Start), endOrder, Levels(code.Arguments[0]), code.Switch("\\Y"), code.Switch("\\F"),
                code.Has("\\B"), code.Has("\\I"), code.Switch("\\T"), from, to));
        }

        return marks;
    }

    /// <summary>The entry's levels: <c>:</c> starts a sub-entry, <c>\:</c> is a colon.</summary>
    private static string[] Levels(string text)
    {
        List<string> levels = [];
        StringBuilder current = new();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] == ':')
            {
                current.Append(':');
                i++;
            }
            else if (text[i] == ':')
            {
                levels.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(text[i]);
            }
        }

        levels.Add(current.ToString());
        return [.. levels.Take(9)];
    }

    /// <summary>
    /// The page of the text next to <paramref name="anchor"/>: of the visible text after it when <paramref name="after"/>,
    /// else of the text before it, then the other side, then the paragraph's first page.
    /// </summary>
    private static PageSpot? PageAt(DocumentLayout layout, Inline anchor, bool after)
    {
        if (anchor.Paragraph is not { } paragraph)
        {
            return null;
        }

        Run? before = null, next = null;
        bool passed = false;

        // For each field open around the text: true while in its code, false in its result.
        Stack<bool> codes = new();
        foreach (Inline inline in paragraph.Descendants().OfType<Inline>())
        {
            if (inline == anchor)
            {
                passed = true;
            }

            switch (inline)
            {
                case FieldStart:
                    codes.Push(true);
                    break;
                case FieldSeparator when codes.Count > 0:
                    codes.Pop();
                    codes.Push(false);
                    break;
                case FieldEnd when codes.Count > 0:
                    codes.Pop();
                    break;
                case Run run when run.Text.Length > 0 && !codes.Contains(true):
                    if (!passed)
                    {
                        before = run;
                    }
                    else
                    {
                        next ??= run;
                    }

                    break;
            }

            if (passed && next is not null)
            {
                break;
            }
        }

        PageLayout? page = after ? First(layout, next) ?? Last(layout, before) : Last(layout, before) ?? First(layout, next);
        page ??= layout.PageOf(paragraph);
        return page is null ? null : new PageSpot(page.Index, page.Number);
    }

    private static PageLayout? First(DocumentLayout layout, Run? run)
    {
        return run is null ? null : layout.GetTextRects(run) is { Count: > 0 } rects ? rects[0].Page : null;
    }

    private static PageLayout? Last(DocumentLayout layout, Run? run)
    {
        return run is null ? null : layout.GetTextRects(run) is { Count: > 0 } rects ? rects[^1].Page : null;
    }

    /// <summary>One entry of the index and its sub-entries.</summary>
    private sealed class Entry(string text)
    {
        public string Text { get; } = text;

        public string? Yomi { get; set; }

        public List<Mark> Marks { get; } = [];

        public List<string> CrossReferences { get; } = [];

        public Dictionary<string, Entry> Children { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>One piece of an entry's line: text, maybe bold or italic.</summary>
    private readonly record struct Piece(string Text, bool Bold = false, bool Italic = false);

    private static bool Build(Field field, List<Mark> marks, Context context)
    {
        Document document = context.Document;
        FieldCode code = FieldCode.Parse(field.Code);
        bool yomi = code.Has("\\Y");
        CompareInfo compare = Culture(document, code.Switch("\\Z")).CompareInfo;

        Dictionary<string, Entry> roots = new(StringComparer.Ordinal);
        foreach (Mark mark in Filter(marks, code, context, compare))
        {
            Dictionary<string, Entry> level = roots;
            Entry? entry = null;
            foreach (string text in mark.Levels)
            {
                if (!level.TryGetValue(text, out entry))
                {
                    entry = new Entry(text);
                    level[text] = entry;
                }

                level = entry.Children;
            }

            if (yomi && mark.Yomi is { Length: > 0 } sort && entry is not null)
            {
                entry.Yomi ??= sort;
            }

            if (mark.See is { } see)
            {
                if (!entry!.CrossReferences.Contains(see))
                {
                    entry.CrossReferences.Add(see);
                }
            }
            else
            {
                entry!.Marks.Add(mark);
            }
        }

        List<(BuiltInStyle Style, List<Piece> Pieces)> lines = [];
        string? heading = code.Switch("\\H");
        string? group = null;
        List<(int Order, int Value)> sequences = Sequences(document, code.Switch("\\S"), context);
        foreach (Entry root in Sorted(roots.Values, compare))
        {
            if (heading is not null)
            {
                string key = GroupOf(root, compare);
                if (key != group)
                {
                    group = key;
                    lines.Add((BuiltInStyle.IndexHeading, [new Piece(HeadingText(heading, key))]));
                }
            }

            Emit(root, 0, code, compare, sequences, lines);
        }

        Paragraph ending = field.End.Paragraph!;
        ParagraphStyle? hostStyle = ending.Style;
        ParagraphFormat hostFormat = new();
        hostFormat.CopyRaw(ending.Format);
        FieldSeparator separator = FieldUpdater.ClearResult(field);
        Paragraph current = separator.Paragraph!;
        List<Inline> tail = [];
        while (separator.NextSibling is Inline next)
        {
            next.Remove();
            tail.Add(next);
        }

        if (lines.Count == 0)
        {
            FieldUpdater.Insert(separator, new Run(document, NoEntries));
            foreach (Inline inline in tail)
            {
                current.Inlines.Add(inline);
            }

            return true;
        }

        // Word ends the result with a paragraph mark: the field's end goes in a paragraph of its own after the index,
        // with the look of the paragraph the field ended in.
        bool fieldAlone = current.Inlines[0] == field.Start;
        for (int i = 0; i < lines.Count; i++)
        {
            (BuiltInStyle style, List<Piece> pieces) = lines[i];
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
                    current.Format.ClearFormatting();
                }

                current.Style = (ParagraphStyle)document.Styles.AddBuiltIn(style);
            }

            Inline anchor = separator;
            foreach (Inline inline in Inlines(document, pieces))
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

        Paragraph closing = new(document) { Style = hostStyle };
        closing.Format.Apply(hostFormat);
        InsertAfter(current, closing);
        foreach (Inline inline in tail)
        {
            closing.Inlines.Add(inline);
        }

        Columns(field.Start.GetField() ?? field, code);
        return true;
    }

    /// <summary>The entries the field's \b, \f and \p switches let through.</summary>
    private static IEnumerable<Mark> Filter(List<Mark> marks, FieldCode code, Context context, CompareInfo compare)
    {
        string? type = code.Switch("\\F");
        (int From, int To)? range = null;
        if (code.Switch("\\B") is { Length: > 0 } name)
        {
            range = context.Document.GetBookmark(name) is { End: { } end } bookmark ? (context.OrderOf(bookmark.Start), context.OrderOf(end)) : (0, -1);
        }

        (string From, string To)? letters = Letters(code.Switch("\\P"));
        foreach (Mark mark in marks)
        {
            bool typed = type is null ? mark.Type is null || mark.Type.Equals("I", StringComparison.OrdinalIgnoreCase)
                : string.Equals(mark.Type, type, StringComparison.OrdinalIgnoreCase);
            if (!typed || (range is { } r && (mark.Order < r.From || mark.Order > r.To)))
            {
                continue;
            }

            if (letters is { } l)
            {
                string first = mark.Levels[0].Length > 0 ? mark.Levels[0][..1] : "";
                if (first.Length == 0 || compare.Compare(first, l.From, CompareOptions.IgnoreCase) < 0 || compare.Compare(first, l.To, CompareOptions.IgnoreCase) > 0)
                {
                    continue;
                }
            }

            yield return mark;
        }
    }

    /// <summary>The \p switch's letters, such as <c>a--m</c> or <c>a-m</c>.</summary>
    private static (string, string)? Letters(string? spec)
    {
        if (spec is null)
        {
            return null;
        }

        string[] parts = spec.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? null : (parts[0][..1], parts[^1][..1]);
    }

    private static CultureInfo Culture(Document document, string? lcid)
    {
        try
        {
            if (lcid is not null && int.TryParse(lcid, CultureInfo.InvariantCulture, out int id) && id > 0)
            {
                return CultureInfo.GetCultureInfo(id);
            }

            if (document.Styles.DefaultRunFormat.Language is { Length: > 0 } language)
            {
                return CultureInfo.GetCultureInfo(language);
            }
        }
        catch (CultureNotFoundException)
        {
        }

        return CultureInfo.InvariantCulture;
    }

    private static IEnumerable<Entry> Sorted(IEnumerable<Entry> entries, CompareInfo compare)
    {
        return entries.OrderBy(e => e.Yomi ?? e.Text, Comparer<string>.Create((a, b) => compare.Compare(a, b, CompareOptions.IgnoreCase)))
            .ThenBy(e => e.Text, StringComparer.Ordinal);
    }

    /// <summary>The heading an entry is grouped under for \h: the letter or character it starts with (see <see cref="Letter"/>).</summary>
    private static string GroupOf(Entry entry, CompareInfo compare)
    {
        return Letter(entry.Yomi ?? entry.Text, compare);
    }

    /// <summary>
    /// The letter <paramref name="text"/> sorts under, as Word heads an index: its first character in upper case, a digit
    /// or symbol as it is. A letter whose accent the sort order does not count as a letter of its own goes under the plain
    /// letter (É, and in English Å, under E and A), and a ligature it sorts as two letters under the first (Æ under A in
    /// English, not in Norwegian).
    /// </summary>
    private static string Letter(string text, CompareInfo compare)
    {
        if (text.Length == 0)
        {
            return "";
        }

        // A whole character: a surrogate pair is one.
        string first = text[..FirstLength(text)];
        if (!char.IsLetter(first, 0))
        {
            return first;
        }

        string decomposed = first.Normalize(System.Text.NormalizationForm.FormD);
        string plain = decomposed[..FirstLength(decomposed)];
        if (plain != first && compare.Compare(plain, first, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0)
        {
            return plain.ToUpperInvariant();
        }

        if (first[0] > 'z' && !SortsAsLatinLetter(first, compare))
        {
            // A ligature the sort order reads as two letters, such as Æ (AE) in English, goes under the first of them.
            const CompareOptions loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            for (char a = 'A'; a <= 'Z'; a++)
            {
                for (char b = 'A'; b <= 'Z'; b++)
                {
                    if (compare.Compare(first, string.Concat(a.ToString(), b.ToString()), loose) == 0)
                    {
                        return a.ToString();
                    }
                }
            }
        }

        return first.ToUpperInvariant();
    }

    private static int FirstLength(string text)
    {
        return char.IsSurrogatePair(text, 0) ? 2 : 1;
    }

    /// <summary>Whether the sort order reads <paramref name="letter"/> as a plain Latin letter with a mark, as Ø in English, which keeps its own heading.</summary>
    private static bool SortsAsLatinLetter(string letter, CompareInfo compare)
    {
        for (char a = 'A'; a <= 'Z'; a++)
        {
            if (compare.Compare(letter, a.ToString(), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The \h text with its letter (the first) made the group's: <c>"A"</c> gives <c>B</c>, <c>" "</c> a blank line.</summary>
    private static string HeadingText(string format, string group)
    {
        for (int i = 0; i < format.Length; i++)
        {
            if (char.IsLetter(format[i]))
            {
                return string.Concat(format.AsSpan(0, i), group, format.AsSpan(i + 1));
            }
        }

        return format;
    }

    /// <summary>The value of the last SEQ field named <paramref name="name"/> before each node that needs one (\s).</summary>
    private static List<(int Order, int Value)> Sequences(Document document, string? name, Context context)
    {
        List<(int Order, int Value)> values = [];
        if (name is null)
        {
            return values;
        }

        foreach (Field field in document.GetFields().Where(f => f.Kind == FieldKind.Seq))
        {
            FieldCode code = FieldCode.Parse(field.Code);
            if (code.Arguments.Count > 0 && code.Arguments[0].Equals(name, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(field.Result.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                values.Add((context.OrderOf(field.Start), value));
            }
        }

        return values;
    }

    /// <summary>The SEQ value in force at <paramref name="order"/>: the last one before it.</summary>
    private static int? SequenceAt(List<(int Order, int Value)> sequences, int order)
    {
        int? found = null;
        int best = -1;
        foreach ((int at, int value) in sequences)
        {
            if (at < order && at > best)
            {
                best = at;
                found = value;
            }
        }

        return found;
    }

    /// <summary>The lines of an entry and its sub-entries, or one run-in line with \r.</summary>
    private static void Emit(Entry entry, int depth, FieldCode code, CompareInfo compare, List<(int Order, int Value)> sequences, List<(BuiltInStyle, List<Piece>)> lines)
    {
        List<Piece> pieces = [new Piece(entry.Text)];
        Locators(entry, code, sequences, pieces);
        if (code.Has("\\R") && depth == 0 && entry.Children.Count > 0)
        {
            // Run-in: the sub-entries follow on the main entry's line, after a colon, separated by semicolons.
            bool first = true;
            foreach (Entry child in Descendants(entry, compare))
            {
                pieces.Add(new Piece(first ? ": " : "; "));
                pieces.Add(new Piece(child.Text));
                Locators(child, code, sequences, pieces);
                first = false;
            }

            lines.Add((BuiltInStyle.Index1, pieces));
            return;
        }

        lines.Add((BuiltInStyle.Index1 + Math.Min(depth, 8), pieces));
        foreach (Entry child in Sorted(entry.Children.Values, compare))
        {
            Emit(child, depth + 1, code, compare, sequences, lines);
        }
    }

    /// <summary>An entry's sub-entries at every depth, each followed by its own, in sorted order.</summary>
    private static IEnumerable<Entry> Descendants(Entry entry, CompareInfo compare)
    {
        foreach (Entry child in Sorted(entry.Children.Values, compare))
        {
            yield return child;
            foreach (Entry grandchild in Descendants(child, compare))
            {
                yield return grandchild;
            }
        }
    }

    /// <summary>An entry's page numbers and cross references, with the field's separators.</summary>
    private static void Locators(Entry entry, FieldCode code, List<(int Order, int Value)> sequences, List<Piece> pieces)
    {
        string entrySeparator = code.Switch("\\E") ?? ", ";
        string listSeparator = code.Switch("\\L") ?? ", ";
        string rangeSeparator = code.Switch("\\G") ?? "–";
        string crossSeparator = code.Switch("\\K") ?? code.Switch("\\E") ?? ". ";
        string sequenceSeparator = code.Switch("\\D") ?? "-";
        bool chapters = code.Switch("\\S") is not null;

        List<(string Text, bool Bold, bool Italic)> pages = [];
        HashSet<string> seen = [];
        foreach (Mark mark in entry.Marks.OrderBy(m => m.From?.Index ?? int.MaxValue).ThenBy(m => m.To?.Index ?? -1))
        {
            if (mark.From is not { } from)
            {
                continue;
            }

            string text = Chapter(chapters, sequences, mark.Order, sequenceSeparator) + from.Number;
            if (mark.To is { } to && to.Index > from.Index)
            {
                text += rangeSeparator + Chapter(chapters, sequences, mark.EndOrder, sequenceSeparator) + to.Number;
            }

            if (seen.Add($"{text}|{mark.Bold}|{mark.Italic}"))
            {
                pages.Add((text, mark.Bold, mark.Italic));
            }
        }

        for (int i = 0; i < pages.Count; i++)
        {
            pieces.Add(new Piece(i == 0 ? entrySeparator : listSeparator));
            pieces.Add(new Piece(pages[i].Text, pages[i].Bold, pages[i].Italic));
        }

        for (int i = 0; i < entry.CrossReferences.Count; i++)
        {
            pieces.Add(new Piece(i == 0 ? crossSeparator : listSeparator));
            pieces.Add(new Piece(entry.CrossReferences[i]));
        }
    }

    /// <summary>The \s chapter number in force at <paramref name="order"/> and the \d separator, or nothing.</summary>
    private static string Chapter(bool chapters, List<(int Order, int Value)> sequences, int order, string separator)
    {
        return chapters && SequenceAt(sequences, order) is { } chapter ? chapter.ToString(CultureInfo.InvariantCulture) + separator : "";
    }

    /// <summary>The runs (and tabs, for tab characters) of a line.</summary>
    private static IEnumerable<Inline> Inlines(Document document, List<Piece> pieces)
    {
        foreach (Piece piece in pieces)
        {
            string[] parts = piece.Text.Split('\t');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                {
                    yield return new Tab(document);
                }

                if (parts[i].Length == 0)
                {
                    continue;
                }

                Run run = new(document, parts[i]);
                if (piece.Bold)
                {
                    run.Format.Bold = true;
                }

                if (piece.Italic)
                {
                    run.Format.Italic = true;
                }

                yield return run;
            }
        }
    }

    /// <summary>
    /// The \c switch: the columns of the section the index is in, when the index is all the section holds (as Word lays an
    /// index out in a section of its own); an index sharing its section with other text leaves the section as it is.
    /// </summary>
    private static void Columns(Field field, FieldCode code)
    {
        if (code.Switch("\\C") is not { } value || !int.TryParse(value, CultureInfo.InvariantCulture, out int columns)
            || field.Start.GetAncestor<Section>() is not { } section)
        {
            return;
        }

        HashSet<Node> own = [.. field.ResultNodes, field.Start.Paragraph!, field.End.Paragraph!];
        if (section.Body.Blocks.All(b => own.Contains(b) || (b is Paragraph p && FieldUpdater.VisibleText(p).Length == 0 && !p.Descendants().Any(n => n is FieldStart))))
        {
            section.PageSetup.ColumnCount = Math.Clamp(columns, 1, 4);
        }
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
}
