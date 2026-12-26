using System.Globalization;

namespace Egap.Documents;

/// <summary>
/// Recomputes the fields Egap understands (Phase 6 design Q8): dates and times, document properties, REF, NOTEREF, SEQ,
/// STYLEREF, HYPERLINK, IF, formulas (= fields), TOC and, after the others, INDEX. Nested fields are updated before the field holding them, so an IF
/// or a formula reads their new results. Page fields (PAGE, NUMPAGES, SECTIONPAGES, PAGEREF) are left to
/// the layout engine; locked fields and fields Egap does not know keep their stored result. What one update writes is
/// bounded (<see cref="FieldUpdateOptions.MaxResultCharacters"/>).
/// </summary>
internal sealed partial class FieldUpdater
{
    /// <summary>Word's result for a DOCVARIABLE field naming a variable the document does not have.</summary>
    internal const string NoDocumentVariable = "Error! No document variable supplied.";

    /// <summary>The characters a result may have without counting against what is left of the update's limit.</summary>
    private const int SmallResult = 1024;

    /// <summary>The characters a tab or break in a result counts as.</summary>
    private const int BreakCost = 100;

    /// <summary>Word's result for a DOCVARIABLE field that names no variable.</summary>
    internal const string DocumentVariableNotDefined = "Error! Document Variable not defined.";

    private static readonly System.Buffers.SearchValues<char> Breaks = System.Buffers.SearchValues.Create("\t\n\v\f\r\u000E");
    private static readonly System.Buffers.SearchValues<char> FormulaOperators = System.Buffers.SearchValues.Create("+-*/^%()");
    private readonly Document document;
    private readonly DateTimeOffset now;
    private readonly FieldUpdateOptions options;
    private readonly FieldInclude? including;
    private int[]? includes;
    private readonly Dictionary<FieldStart, int> sequenceValues = [];
    private Dictionary<string, (Bookmark Bookmark, bool[]? Fields)>? bookmarks;

    // The body's paragraphs as STYLEREF reads them, and each table's cells as formulas count them.
    private BodyParagraphs? paragraphs;
    private Dictionary<Table, FormulaEvaluator.TableCells>? tables;

    // The updater of the whole update, which counts what it and the updaters of included text write.
    private readonly FieldUpdater total;
    private long written;
    private bool full;
    private FieldWork? work;

    // The INDEX fields met, built after every other field from layout; null in updates without one.
    private List<FieldStart>? indexes;

    // Lists of captions met while updating in order, built after the captions they copy, which mostly follow them.
    private List<FieldStart>? captionLists;
    private bool deferCaptionLists;

    private FieldUpdater(Document document, DateTimeOffset now, FieldUpdateOptions? options = null, FieldInclude? including = null, int[]? includes = null, FieldUpdater? total = null)
    {
        this.total = total ?? this;
        this.document = document;
        this.now = now;
        this.options = options ?? Defaults;
        this.including = including;

        // How many documents this update has included, shared with the updaters of included text; made at the first
        // INCLUDETEXT field, so updates without one allocate nothing for it.
        this.includes = includes;
    }

    private static FieldUpdateOptions Defaults { get; } = new();

    public static int Update(Document document, DateTimeOffset now)
    {
        return new FieldUpdater(document, now).Run();
    }

    public static int Update(Document document, FieldUpdateOptions options)
    {
        return new FieldUpdater(document, options.Now ?? DateTimeOffset.Now, options).Run();
    }

    /// <summary>Recomputes one field, as <see cref="Update(Document, DateTimeOffset)"/> would.</summary>
    public static bool UpdateOne(Field field, DateTimeOffset now)
    {
        return UpdateOne(field, now, null);
    }

    /// <summary>Recomputes one field with <paramref name="options"/>.</summary>
    public static bool UpdateOne(Field field, FieldUpdateOptions options)
    {
        return UpdateOne(field, options.Now ?? DateTimeOffset.Now, options);
    }

    private static bool UpdateOne(Field field, DateTimeOffset now, FieldUpdateOptions? options)
    {
        if (field.Start.IsLocked || field.Start.Parent is null)
        {
            return false;
        }

        if (field.Kind == FieldKind.Index)
        {
            return DocumentIndex.Update(field.Start.Document, [field.Start]) > 0;
        }

        FieldUpdater updater = new(field.Start.Document, now, options);
        if (field.Kind == FieldKind.Seq)
        {
            updater.NumberSequences([.. field.Start.Document.GetFields()]);
        }

        if (!updater.Update(field))
        {
            return false;
        }

        field.Start.IsDirty = false;
        return true;
    }

    private int Run()
    {
        List<Field> fields = [.. document.GetFields()];
        NumberSequences(fields);
        int updated = Run(fields);
        if (indexes is not null)
        {
            // Indexes last: they list the pages of the entries, after every other field has its new result.
            updated += DocumentIndex.Update(document, indexes);
        }

        return updated;
    }

    /// <summary>Updates <paramref name="fields"/> of the document, nested ones first.</summary>
    private int Run(List<Field> fields)
    {
        int updated = 0;

        // In the order the fields end: document order, with nested fields before the field holding them, as Word updates.
        Dictionary<Node, int> order = [];
        foreach (Node node in document.Descendants())
        {
            if (node is FieldEnd)
            {
                order[node] = order.Count;
            }
        }

        fields.Sort((a, b) => order.GetValueOrDefault(a.End).CompareTo(order.GetValueOrDefault(b.End)));
        deferCaptionLists = true;
        for (int i = 0; i < fields.Count; i++)
        {
            Field field = fields[i].Start.GetField() ?? fields[i];
            if (field.Start.IsLocked || field.Start.Parent is null)
            {
                continue;
            }

            if (Update(field))
            {
                field.Start.IsDirty = false;
                updated++;
            }
        }

        deferCaptionLists = false;
        foreach (FieldStart start in captionLists ?? [])
        {
            if (start.Parent is not null && start.GetField() is { } field && Update(field))
            {
                start.IsDirty = false;
                updated++;
            }
        }

        return updated;
    }

    private bool Update(Field field)
    {
        FieldKind kind = field.Kind;
        if (kind is FieldKind.Formula or FieldKind.If)
        {
            return UpdateCalculation(field, kind);
        }

        FieldCode code = FieldCode.Parse(field.Code);
        switch (kind)
        {
            case FieldKind.Toc when deferCaptionLists && code.Has("\\C"):
                (captionLists ??= []).Add(field.Start);
                return false;
            case FieldKind.Toc:
                bool built = TableOfContents.Build(field, code);
                Forget();
                return built;
            case FieldKind.Index:
                if (including is null)
                {
                    (indexes ??= []).Add(field.Start);
                }

                return false;
            case FieldKind.IndexEntry:
                return false;
            case FieldKind.Include when code.Instruction == "INCLUDETEXT":
                bool included = IncludeText(field, code);
                Forget();
                return included;
            case FieldKind.Page or FieldKind.NumPages or FieldKind.SectionPages or FieldKind.PageRef:
                return false;
            case FieldKind.Ref when code.Has("\\N") || code.Has("\\R") || code.Has("\\W") || code.Has("\\P"):
                // A paragraph's number, or "above" and "below", is not worked out: the text would be the wrong result.
                return false;
            case FieldKind.Ref or FieldKind.StyleRef when total.full:
            case FieldKind.If or FieldKind.Formula when Work.Spent:
                return false;
            case FieldKind.DocVariable when code.Arguments.Count == 0 || !document.Variables.ContainsKey(code.Arguments[0]):
                // Word's texts for a field without a name and for a variable the document does not have; no switch changes them.
                Write(field, code.Arguments.Count == 0 ? DocumentVariableNotDefined : NoDocumentVariable);
                return true;
        }

        string? result = kind switch
        {
            FieldKind.Date => FormatDate(now, code, "M/d/yyyy"),
            FieldKind.Time => FormatDate(now, code, "h:mm am/pm"),
            FieldKind.CreateDate => document.Properties.Created is { } created ? FormatDate(created, code, "M/d/yyyy h:mm:ss am/pm") : null,
            FieldKind.SaveDate => document.Properties.Saved is { } saved ? FormatDate(saved, code, "M/d/yyyy h:mm:ss am/pm") : null,
            FieldKind.PrintDate => document.Properties.Printed is { } printed ? FormatDate(printed, code, "M/d/yyyy h:mm:ss am/pm") : null,
            FieldKind.Author => document.Properties.Author ?? "",
            FieldKind.Title => document.Properties.Title ?? "",
            FieldKind.Subject => document.Properties.Subject ?? "",
            FieldKind.Keywords => document.Properties.Keywords ?? "",
            FieldKind.Comments => document.Properties.Comments ?? "",
            FieldKind.LastSavedBy => document.Properties.LastSavedBy ?? "",
            FieldKind.FileName => document.FileName is { } name ? (code.Has("\\P") ? name : Path.GetFileName(name)) : null,
            FieldKind.DocProperty => code.Arguments.Count > 0 ? DocProperty(code) : null,
            FieldKind.DocVariable => document.Variables[code.Arguments[0]],
            FieldKind.Ref => Ref(code),
            FieldKind.NoteRef => NoteRef(code),
            FieldKind.Seq => sequenceValues.TryGetValue(field.Start, out int value) && !code.Has("\\H") ? value.ToString(CultureInfo.InvariantCulture) : code.Has("\\H") ? "" : null,
            FieldKind.StyleRef => StyleRef(field, code),
            FieldKind.Hyperlink => field.Result.Length > 0 ? null : code.Arguments.FirstOrDefault(),
            _ => null,
        };
        if (result is null || !Fits(result))
        {
            return false;
        }

        if (code.Switch("\\#") is { } picture && double.TryParse(result, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            result = FieldCode.FormatNumber(number, picture);
        }

        Write(field, code.ApplyGeneralFormat(result));
        return true;
    }

    /// <summary><see cref="SetResult"/>, forgetting what was gathered from the parts the old result takes with it.</summary>
    private void Write(Field field, string text)
    {
        foreach (Node node in field.ResultNodes)
        {
            if (node is BookmarkStart or BookmarkEnd)
            {
                bookmarks = null;
            }
            else if (node is Block)
            {
                paragraphs = null;
                tables = null;
            }
        }

        SetResult(field, text);
    }

    /// <summary>Drops everything gathered from the document, after a change that adds bookmarks, paragraphs or tables.</summary>
    private void Forget()
    {
        bookmarks = null;
        paragraphs = null;
        tables = null;
    }

    /// <summary>
    /// A DOCPROPERTY field's text: a date property by Word's name for it, or what <see cref="DocumentProperties.Get"/> has.
    /// Null, keeping the stored result, for a property the document does not have (one only Word computes, say).
    /// </summary>
    private string? DocProperty(FieldCode code)
    {
        string name = code.Arguments[0], known = name.ToUpperInvariant();
        DocumentProperties properties = document.Properties;
        DateTimeOffset? date = known switch
        {
            "CREATETIME" => properties.Created,
            "LASTSAVEDTIME" => properties.Saved,
            "LASTPRINTED" => properties.Printed,
            _ => null,
        };
        if (date is { } value)
        {
            return FormatDate(value, code, "M/d/yyyy h:mm:ss am/pm");
        }

        // The core properties Egap holds show empty when they are not set.
        return properties.Get(name)
            ?? (known is "TITLE" or "SUBJECT" or "AUTHOR" or "CREATOR" or "KEYWORDS" or "COMMENTS" or "DESCRIPTION" or "CATEGORY" or "LASTSAVEDBY" ? "" : null);
    }

    /// <summary>
    /// SEQ values in document order: each name counts up, \r restarts, \c repeats the last value, and \s starts again
    /// after a heading of its level or above.
    /// </summary>
    private void NumberSequences(List<Field> fields)
    {
        Dictionary<string, (int Value, FieldStart Last)> counters = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<FieldStart, (int Headings, int[] LastAtLevel)>? positions = null;
        foreach (Field field in fields)
        {
            if (field.Kind != FieldKind.Seq)
            {
                continue;
            }

            FieldCode code = FieldCode.Parse(field.Code);
            if (code.Arguments.Count == 0)
            {
                continue;
            }

            string name = code.Arguments[0];
            bool counted = counters.TryGetValue(name, out (int Value, FieldStart Last) counter);
            int value = counter.Value;
            if (code.Switch("\\R") is { } reset && int.TryParse(reset, CultureInfo.InvariantCulture, out int start))
            {
                value = start;
            }
            else if (!code.Has("\\C"))
            {
                if (counted && code.Switch("\\S") is { } heading && int.TryParse(heading, CultureInfo.InvariantCulture, out int level) && level is >= 1 and <= 9)
                {
                    positions ??= HeadingsBeforeFields();
                    if (positions.TryGetValue(field.Start, out var here) && positions.TryGetValue(counter.Last, out var last)
                        && here.LastAtLevel[level - 1] > last.Headings)
                    {
                        value = 0;
                    }
                }

                value++;
            }

            counters[name] = (value, field.Start);
            sequenceValues[field.Start] = value;
        }
    }

    /// <summary>
    /// For each field, how many body headings come before it and, for each level, which of them was the last of that level
    /// or above.
    /// </summary>
    private Dictionary<FieldStart, (int Headings, int[] LastAtLevel)> HeadingsBeforeFields()
    {
        Dictionary<FieldStart, (int, int[])> positions = [];
        int headings = 0;
        int[] last = new int[9];
        foreach (Node node in document.Descendants())
        {
            if (node is FieldStart start)
            {
                positions[start] = (headings, last);
            }
            else if (node is Paragraph paragraph && paragraph.GetEffectiveFormat().OutlineLevel is >= 0 and < 9 and int level && paragraph.OwnerStory is Body)
            {
                last = [.. last];
                Array.Fill(last, ++headings, level, 9 - level);
            }
        }

        return positions;
    }

    private string? Ref(FieldCode code)
    {
        return code.Arguments.Count > 0 && Bookmark(code.Arguments[0]) is { } bookmark ? BookmarkText(bookmark) : null;
    }

    private string? NoteRef(FieldCode code)
    {
        if (code.Arguments.Count == 0 || Bookmark(code.Arguments[0]) is not { } bookmark)
        {
            return null;
        }

        Footnote? note = bookmark.Start.NextSibling as Footnote;
        for (Node? node = bookmark.Start.NextSibling; note is null && node is not null && node != bookmark.End; node = node.NextSibling)
        {
            note = node as Footnote ?? node.Descendants<Footnote>().FirstOrDefault();
        }

        return note?.Mark;
    }

    /// <summary>
    /// The text of the nearest paragraph with the style at or before the field, or the first after it; with \n, \s, \r or
    /// \w, that paragraph's number. Null, keeping the stored result, when there is none to give.
    /// </summary>
    private string? StyleRef(Field field, FieldCode code)
    {
        if (code.Arguments.Count == 0 || FindStyle(code.Arguments[0]) is not { } style || field.Start.Paragraph is not { } here)
        {
            return null;
        }

        paragraphs ??= new BodyParagraphs(document);
        if (paragraphs.Nearest(style, here) is not { } found)
        {
            return null;
        }

        bool own = code.Has("\\N") || code.Has("\\S");
        bool full = code.Has("\\R") || code.Has("\\W");
        if (!own && !full)
        {
            return VisibleText(found);
        }

        // \t drops the words of a number, such as "Chapter", which is not worked out here.
        if (paragraphs.Number(found) is not { } number || (code.Has("\\T") && number.Label.Any(char.IsLetter)) || (full && !number.Full))
        {
            return null;
        }

        return number.Label.TrimEnd('.');
    }

    /// <summary>A STYLEREF argument's style: a digit from 1 to 9 names the heading of that level, else a style id or name.</summary>
    private Style? FindStyle(string name)
    {
        Style? heading = name is [>= '1' and <= '9'] ? document.Styles.GetByName("heading " + name) : null;
        return heading ?? document.Styles[name] ?? document.Styles.GetByName(name);
    }

    /// <summary>
    /// A formula or an IF field, whose operands are read from the code with nested fields' new results in place: a formula
    /// shows its value in its \# picture (two decimals at most without one) or Word's error text.
    /// </summary>
    private bool UpdateCalculation(Field field, FieldKind kind)
    {
        // An IF takes a nested field's result as one operand, whatever spaces and quotes it holds.
        List<(int Start, int Length)>? nested = null;
        string resolved = kind == FieldKind.If ? field.Resolve(out nested) : field.Code;
        FieldCode code = FieldCode.Parse(resolved, nested);
        string? result;
        if (kind == FieldKind.If)
        {
            result = If(field, code);
        }
        else
        {
            int equals = resolved.IndexOf('=', StringComparison.Ordinal);
            int switches = resolved.IndexOf('\\', equals + 1);
            string expression = switches < 0 ? resolved[(equals + 1)..] : resolved[(equals + 1)..switches];
            (double value, string? error, NumberLook look) = FormulaEvaluator.EvaluateWithLook(expression, document, field.Start, Bookmark, tables ??= [], Work);
            if (Work.Spent)
            {
                return false;
            }

            if (error is not null)
            {
                Write(field, error);
                return true;
            }

            char decimalSymbol = document.Settings.DecimalSymbol;
            result = code.Switch("\\#") is { Length: > 0 } picture ? NumberPicture.Format(value, picture, decimalSymbol) : FormulaEvaluator.FormatDefault(value, decimalSymbol, look);
            Write(field, code.ApplyGeneralFormat(result));
            return true;
        }

        if (result is null || !Fits(result))
        {
            return false;
        }

        if (code.Switch("\\#") is { } numberPicture && double.TryParse(result, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            result = FieldCode.FormatNumber(number, numberPicture);
        }

        Write(field, code.ApplyGeneralFormat(result));
        return true;
    }

    /// <summary>
    /// IF left operator right "true text" "false text": numbers (a bookmark's, a nested field's or a formula's) compare as
    /// numbers; otherwise = and &lt;&gt; compare text with * and ? wildcards.
    /// </summary>
    private string? If(Field field, FieldCode code)
    {
        // The false text may be left out: the field then shows nothing when the test fails.
        if (code.Arguments.Count < 4)
        {
            return null;
        }

        string left = Operand(code.Arguments[0]), op = code.Arguments[1], right = Operand(code.Arguments[2]);
        double? first = Number(left), second = Number(right);
        bool numeric = first is not null && second is not null;
        double a = first ?? 0, b = second ?? 0;
        int comparison = numeric ? a.CompareTo(b) : string.Compare(left, right, StringComparison.Ordinal);
        bool? matches = !numeric && op is "=" or "<>" ? Wildcard(left, right, Work) : comparison == 0;
        if (matches is null || Work.Spent)
        {
            return null;
        }

        bool truth = op switch
        {
            "=" => matches.Value,
            "<>" => !matches.Value,
            "<" => comparison < 0,
            ">" => comparison > 0,
            "<=" => comparison <= 0,
            ">=" => comparison >= 0,
            _ => false,
        };
        return truth ? code.Arguments[3] : code.Arguments.Count > 4 ? code.Arguments[4] : "";

        // A bookmark's name stands for its text.
        string Operand(string text)
        {
            if (text.Length == 0 || !(char.IsLetter(text[0]) || text[0] == '_') || Bookmark(text) is not { } bookmark)
            {
                return text;
            }

            string read = BookmarkText(bookmark);
            Work.Take(read.Length);
            return read;
        }

        double? Number(string text)
        {
            if (FormulaEvaluator.ParseNumber(text, document.Settings.DecimalSymbol) is double value)
            {
                return value;
            }

            if (text.AsSpan().IndexOfAny(FormulaOperators) < 0)
            {
                return null;
            }

            (double result, string? error) = FormulaEvaluator.Evaluate(text, document, field.Start, Bookmark, tables ??= [], Work);
            return error is null ? result : null;
        }
    }

    // What is left of the whole update's work on operands, shared with the updaters of included text.
    private FieldWork Work => total.work ??= new FieldWork(total.options.MaxOperandWork);

    /// <summary>
    /// Counts a result against the update's limit, false when it is too long for what is left. Fields that copy text from
    /// the document can double it at every step of a chain; small results are always written.
    /// </summary>
    private bool Fits(string result)
    {
        // A tab or break becomes nodes of its own, which take far more memory than a character of a run.
        long cost = result.Length;
        for (ReadOnlySpan<char> rest = result; rest.IndexOfAny(Breaks) is int at and >= 0; rest = rest[(at + 1)..])
        {
            cost += BreakCost;
        }

        if (cost > SmallResult && total.written + cost > options.MaxResultCharacters)
        {
            total.full = true;
            return false;
        }

        total.written += cost;
        return true;
    }

    /// <summary>The bookmark named <paramref name="name"/>, as <see cref="Document.GetBookmark"/> finds it, from one walk of the document.</summary>
    private Bookmark? Bookmark(string name)
    {
        bookmarks ??= GatherBookmarks();
        return bookmarks.TryGetValue(name, out (Bookmark Bookmark, bool[]? Fields) found) ? found.Bookmark : null;
    }

    /// <summary>A bookmark's text on one line, walking from the bookmark's start rather than from the top of its story.</summary>
    private string BookmarkText(Bookmark bookmark)
    {
        bookmarks ??= GatherBookmarks();
        string text = bookmarks.TryGetValue(bookmark.Name, out (Bookmark Bookmark, bool[]? Fields) found) && found.Bookmark.Start == bookmark.Start && found.Fields is { } fields && bookmark.End is { } end
            ? TextRange.Between(bookmark.Start, end, fields)
            : bookmark.Text;
        return text.Replace(ControlChar.ParagraphBreak, ' ');
    }

    /// <summary>
    /// The first bookmark of each name with, for one whose end follows its start in the same story, the fields its start is
    /// inside, from one walk of the document.
    /// </summary>
    private Dictionary<string, (Bookmark Bookmark, bool[]? Fields)> GatherBookmarks()
    {
        Dictionary<(Story?, string), (BookmarkEnd End, int At)> ends = [];
        List<(BookmarkStart Start, int At, bool[] Fields)> starts = [];
        // Fields are counted in each story by itself: a field left open in a header holds nothing in the body. The sections'
        // bodies are one.
        Dictionary<Node, FieldLevels> levels = [];
        int at = 0;
        foreach (Node node in document.Descendants())
        {
            at++;
            if (node is BookmarkStart start)
            {
                starts.Add((start, at, Levels(start).Snapshot()));
            }
            else if (node is BookmarkEnd end)
            {
                ends.TryAdd((end.OwnerStory, end.Name), (end, at));
            }
            else if (node is FieldStart or FieldSeparator or FieldEnd)
            {
                Levels(node).See(node);
            }
        }

        Dictionary<string, (Bookmark, bool[]?)> found = new(StringComparer.OrdinalIgnoreCase);
        foreach ((BookmarkStart start, int startAt, bool[] fields) in starts)
        {
            (BookmarkEnd End, int At) end = ends.GetValueOrDefault((start.OwnerStory, start.Name));
            found.TryAdd(start.Name, (new Bookmark(start, end.End), end.End is not null && end.At > startAt ? fields : null));
        }

        return found;

        ref FieldLevels Levels(Node node) => ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(
            levels, node.OwnerStory is { } story and not Body ? story : document, out _);
    }

    /// <summary>
    /// Whether <paramref name="text"/> is <paramref name="pattern"/>, where <c>*</c> stands for any characters and <c>?</c> for
    /// one, neither for a line feed. Null when telling would take more work than any real field needs.
    /// </summary>
    private static bool? Wildcard(string text, string pattern, FieldWork work)
    {
        // Each step moves on in the text or the pattern, or takes up one more character into the last star.
        long allowed = Math.Min(20_000_000, work.Left), budget = allowed;
        ReadOnlySpan<char> rest = text.AsSpan();
        if (rest.EndsWith("\n") && !pattern.EndsWith('\n'))
        {
            rest = rest[..^1];
        }

        int t = 0, p = 0, star = -1, taken = 0;
        while (t < rest.Length)
        {
            if (--budget < 0)
            {
                work.Take(allowed + 1);
                return null;
            }

            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                taken = t;
            }
            else if (p < pattern.Length && (pattern[p] == rest[t] || (pattern[p] == '?' && rest[t] != '\n')))
            {
                t++;
                p++;
            }
            else if (star >= 0 && rest[taken] != '\n')
            {
                p = star + 1;
                t = ++taken;
            }
            else
            {
                work.Take(allowed - budget);
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        work.Take(allowed - budget);
        return p == pattern.Length;
    }

    private static string FormatDate(DateTimeOffset value, FieldCode code, string fallback)
    {
        return FieldCode.FormatDate(value, code.Switch("\\@") ?? fallback);
    }

    /// <summary>The text of a paragraph without field codes, for STYLEREF and the table of contents.</summary>
    internal static string VisibleText(Paragraph paragraph)
    {
        System.Text.StringBuilder text = new();
        int depth = 0;
        bool inCode = false;
        Stack<bool> codes = new();
        foreach (Node node in paragraph.Descendants())
        {
            switch (node)
            {
                case FieldStart:
                    codes.Push(inCode);
                    inCode = true;
                    depth++;
                    break;
                case FieldSeparator when depth > 0:
                    // A nested field's result is still in the code of a field whose own separator is yet to come.
                    inCode = codes.Peek();
                    break;
                case FieldEnd when depth > 0:
                    depth--;
                    inCode = codes.Pop();
                    break;
                case Run run when !inCode && node.OwnerStory == paragraph.OwnerStory:
                    text.Append(run.Text);
                    break;
                case Tab when !inCode:
                    text.Append(' ');
                    break;
            }
        }

        return text.ToString().Trim();
    }

    /// <summary>
    /// Replaces a field's result with <paramref name="text"/>, formatted as the old result's first run (Word's MERGEFORMAT
    /// keeps the formatting much the same way) and with its character style, adding a separator when the field had none.
    /// Tabs and breaks in the text become <see cref="Tab"/> and <see cref="Break"/> inlines.
    /// </summary>
    internal static void SetResult(Field field, string text)
    {
        Run? old = field.ResultNodes.OfType<Run>().FirstOrDefault();
        RunFormat? keep = old is null ? null : CopyOf(old.Format);
        CharacterStyle? style = old?.Style;
        Inline after = ClearResult(field);
        foreach (Inline inline in TextInlines(field.Start.Document, text, keep, style))
        {
            Insert(after, inline);
            after = inline;
        }
    }

    /// <summary>
    /// <paramref name="text"/> as inlines: runs, with a <see cref="Tab"/> for each tab and a <see cref="Break"/> for each
    /// line, page or column break in it (a CR LF pair is one line break). Text without any is one run.
    /// </summary>
    internal static IEnumerable<Inline> TextInlines(Document document, string text, RunFormat? format, CharacterStyle? style)
    {
        int start = text.AsSpan().IndexOfAny(Breaks);
        if (start < 0)
        {
            yield return NewRun(text);
            yield break;
        }

        for (int from = 0; from <= text.Length;)
        {
            int next = text.AsSpan(from).IndexOfAny(Breaks);
            int end = next < 0 ? text.Length : from + next;
            if (end > from)
            {
                yield return NewRun(text[from..end]);
            }

            if (next < 0)
            {
                yield break;
            }

            char c = text[end];
            Inline special = c switch
            {
                '\t' => new Tab(document),
                '\f' => new Break(document, BreakKind.Page),
                ControlChar.ColumnBreak => new Break(document, BreakKind.Column),
                _ => new Break(document, BreakKind.Line),
            };
            if (special is Tab tab && (format is not null || style is not null))
            {
                tab.Formatting = NewRun("");
            }

            yield return special;
            from = end + (c == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
        }

        Run NewRun(string value)
        {
            Run run = new(document, value) { Style = style };
            if (format is not null)
            {
                run.Format.Apply(format);
            }

            return run;
        }
    }

    /// <summary>
    /// Removes everything between the separator and the end (adding a separator when there is none), joining the end's
    /// paragraph to the separator's when the result spanned paragraphs.
    /// </summary>
    internal static FieldSeparator ClearResult(Field field)
    {
        FieldSeparator separator = field.Separator ?? InsertSeparator(field);
        FieldEnd end = field.End;
        if (separator.Parent == end.Parent)
        {
            while (separator.NextSibling is Inline next && next != end)
            {
                next.Remove();
            }

            return separator;
        }

        Paragraph? first = separator.Paragraph;
        Paragraph? last = end.Paragraph;
        if (first is null || last is null || first.Parent != last.Parent || separator.Parent != first || end.Parent != last)
        {
            // Parts in different containers (a hyperlink, a cell): clear what follows the separator in its own container only.
            while (separator.NextSibling is Inline next and not FieldEnd)
            {
                next.Remove();
            }

            return separator;
        }

        while (separator.NextSibling is Inline next)
        {
            next.Remove();
        }

        while (first.NextSibling is { } between && between != last)
        {
            between.Remove();
        }

        while (last.Inlines.Count > 0 && last.Inlines[0] != end)
        {
            last.Inlines.RemoveAt(0);
        }

        List<Inline> rest = [.. last.Inlines];
        last.Remove();
        foreach (Inline inline in rest)
        {
            inline.Remove();
            first.Inlines.Add(inline);
        }

        return separator;
    }

    /// <summary>Puts <paramref name="inline"/> right after <paramref name="after"/> in the same collection.</summary>
    internal static void Insert(Inline after, Inline inline)
    {
        switch (after.Parent)
        {
            case Paragraph paragraph:
                paragraph.Inlines.Insert(after.IndexInParent + 1, inline);
                break;
            case CompositeInline composite:
                composite.Inlines.Insert(after.IndexInParent + 1, inline);
                break;
        }
    }

    private static FieldSeparator InsertSeparator(Field field)
    {
        FieldSeparator separator = new(field.Start.Document);
        switch (field.End.Parent)
        {
            case Paragraph paragraph:
                paragraph.Inlines.Insert(field.End.IndexInParent, separator);
                break;
            case CompositeInline composite:
                composite.Inlines.Insert(field.End.IndexInParent, separator);
                break;
        }

        return separator;
    }

    private static RunFormat CopyOf(RunFormat format)
    {
        RunFormat copy = new();
        copy.CopyRaw(format);
        return copy;
    }
}

/// <summary>
/// What one update may still spend on the operands of IF and formula fields: the steps of wildcard comparisons and the
/// characters of bookmarks' and long cells' text read.
/// </summary>
internal sealed class FieldWork(long left)
{
    public long Left { get; private set; } = Math.Max(0, left);

    /// <summary>Whether something was asked for that was no longer there.</summary>
    public bool Spent { get; private set; }

    public bool Take(long units)
    {
        if (units > Left)
        {
            Left = 0;
            Spent = true;
            return false;
        }

        Left -= units;
        return true;
    }
}
