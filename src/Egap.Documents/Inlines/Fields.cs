using System.Text;

namespace Egap.Documents;

/// <summary>
/// The kind of a field, from the first word of its code. Fields Egap does not know are <see cref="Unknown"/> and keep their
/// stored result (Phase 6 design Q8).
/// </summary>
public enum FieldKind
{
    /// <summary>A field whose code Egap does not know.</summary>
    Unknown,

    /// <summary>PAGE: the page number.</summary>
    Page,

    /// <summary>NUMPAGES: the number of pages.</summary>
    NumPages,

    /// <summary>SECTIONPAGES: the number of pages in the section.</summary>
    SectionPages,

    /// <summary>PAGEREF: the page a bookmark is on.</summary>
    PageRef,

    /// <summary>REF: a bookmark's text.</summary>
    Ref,

    /// <summary>NOTEREF: a footnote's or endnote's number.</summary>
    NoteRef,

    /// <summary>SEQ: a numbered sequence, such as figure numbers.</summary>
    Seq,

    /// <summary>STYLEREF: the text of the nearest paragraph with a style.</summary>
    StyleRef,

    /// <summary>HYPERLINK: a link.</summary>
    Hyperlink,

    /// <summary>IF: a comparison choosing between two texts.</summary>
    If,

    /// <summary>TOC: a table of contents.</summary>
    Toc,

    /// <summary>DATE: today's date.</summary>
    Date,

    /// <summary>TIME: the time now.</summary>
    Time,

    /// <summary>CREATEDATE: when the document was made.</summary>
    CreateDate,

    /// <summary>SAVEDATE: when the document was last saved.</summary>
    SaveDate,

    /// <summary>PRINTDATE: when the document was last printed.</summary>
    PrintDate,

    /// <summary>AUTHOR: the document's author.</summary>
    Author,

    /// <summary>TITLE: the document's title.</summary>
    Title,

    /// <summary>SUBJECT: the document's subject.</summary>
    Subject,

    /// <summary>KEYWORDS: the document's keywords.</summary>
    Keywords,

    /// <summary>COMMENTS: the document's comments property.</summary>
    Comments,

    /// <summary>LASTSAVEDBY: who last saved the document.</summary>
    LastSavedBy,

    /// <summary>FILENAME: the file's name.</summary>
    FileName,

    /// <summary>DOCPROPERTY: a document property by name.</summary>
    DocProperty,

    /// <summary>MERGEFIELD: a mail merge field (kept, not merged).</summary>
    MergeField,

    /// <summary>FORMTEXT, FORMCHECKBOX or FORMDROPDOWN: a legacy form field.</summary>
    FormField,

    /// <summary>SYMBOL: a character from a font.</summary>
    Symbol,

    /// <summary>INCLUDEPICTURE, INCLUDETEXT and other links to outside content (kept, never fetched).</summary>
    Include,

    /// <summary>EQ, the old equation field (kept).</summary>
    Equation,

    /// <summary>DISPLAYBARCODE: a barcode of the field's data, which layout and PDF export draw in place of its result.</summary>
    DisplayBarcode,

    /// <summary>MERGEBARCODE: a barcode of a mail merge field's value; a mail merge makes it a DISPLAYBARCODE field.</summary>
    MergeBarcode,

    /// <summary>
    /// = (formula): a calculation, such as <c>= SUM(ABOVE) \# "#,##0.00"</c>, over numbers, bookmarks, nested fields and,
    /// in a table, the table's cells.
    /// </summary>
    Formula,

    /// <summary>DOCVARIABLE: a document variable's value (<see cref="Document.Variables"/>).</summary>
    DocVariable,

    /// <summary>
    /// INDEX: an index built from the document's XE fields, with the pages they are on; updating it lays the document out.
    /// </summary>
    Index,

    /// <summary>XE: an index entry, such as <c>XE "Fruit:Apple" \b</c>, which shows nothing and which INDEX fields list.</summary>
    IndexEntry,
}

/// <summary>
/// The start of a field (Word's fldChar begin). A field is a start, its code (runs), an optional separator, its result
/// (runs, maybe over several paragraphs) and an end; <see cref="GetField"/> gathers them.
/// </summary>
public sealed class FieldStart : Inline
{
    private bool locked;
    private bool dirty;

    /// <summary>A field start of <paramref name="document"/>, not yet in a paragraph.</summary>
    public FieldStart(Document document)
        : base(document)
    {
    }

    /// <summary>The field is locked: updating it leaves the result as it is.</summary>
    public bool IsLocked
    {
        get => locked;
        set => SetProperty(ref locked, value);
    }

    /// <summary>The result is out of date and should be updated before it is shown.</summary>
    public bool IsDirty
    {
        get => dirty;
        set => SetProperty(ref dirty, value);
    }

    /// <summary>
    /// The field this start begins, its parts found in document order; null when its end is missing, or when fields nest
    /// more than 64 deep inside it (Word stops at 20).
    /// </summary>
    public Field? GetField()
    {
        return Field.From(this);
    }

    /// <inheritdoc/>
    public override FieldStart Clone(bool deep = true)
    {
        return (FieldStart)base.Clone(deep);
    }

    private protected override VisitorAction VisitStart(DocumentVisitor visitor)
    {
        return visitor.VisitFieldStart(this);
    }

    private protected override Node CloneShallow(CloneContext context)
    {
        return CopyInline(new FieldStart(context.Target) { locked = locked, dirty = dirty });
    }
}

/// <summary>The separator between a field's code and its result (Word's fldChar separate).</summary>
public sealed class FieldSeparator : Inline
{
    /// <summary>A field separator of <paramref name="document"/>, not yet in a paragraph.</summary>
    public FieldSeparator(Document document)
        : base(document)
    {
    }

    /// <inheritdoc/>
    public override FieldSeparator Clone(bool deep = true)
    {
        return (FieldSeparator)base.Clone(deep);
    }

    private protected override VisitorAction VisitStart(DocumentVisitor visitor)
    {
        return visitor.VisitFieldSeparator(this);
    }

    private protected override Node CloneShallow(CloneContext context)
    {
        return CopyInline(new FieldSeparator(context.Target));
    }
}

/// <summary>The end of a field (Word's fldChar end).</summary>
public sealed class FieldEnd : Inline
{
    /// <summary>A field end of <paramref name="document"/>, not yet in a paragraph.</summary>
    public FieldEnd(Document document)
        : base(document)
    {
    }

    /// <inheritdoc/>
    public override FieldEnd Clone(bool deep = true)
    {
        return (FieldEnd)base.Clone(deep);
    }

    private protected override VisitorAction VisitStart(DocumentVisitor visitor)
    {
        return visitor.VisitFieldEnd(this);
    }

    private protected override Node CloneShallow(CloneContext context)
    {
        return CopyInline(new FieldEnd(context.Target));
    }
}

/// <summary>
/// A field as a whole: its start, separator and end and the nodes between them. The code is the text between the start
/// and the separator (or the end); the result is between the separator and the end. Fields nest, as in Word.
/// </summary>
public sealed class Field
{
    private Field(FieldStart start, FieldSeparator? separator, FieldEnd end, List<Inline> code, List<Node> result)
    {
        Start = start;
        Separator = separator;
        End = end;
        CodeNodes = code;
        ResultNodes = result;
    }

    /// <summary>The field's start.</summary>
    public FieldStart Start { get; }

    /// <summary>The separator, or null for a field with no result.</summary>
    public FieldSeparator? Separator { get; }

    /// <summary>The field's end.</summary>
    public FieldEnd End { get; }

    /// <summary>The inlines of the code, nested fields included.</summary>
    public IReadOnlyList<Inline> CodeNodes { get; }

    /// <summary>The inlines and paragraphs of the result, in document order (paragraph marks count as paragraphs).</summary>
    public IReadOnlyList<Node> ResultNodes { get; }

    /// <summary>The code, such as " PAGE \* MERGEFORMAT ", nested fields' results in place of the fields.</summary>
    public string Code => CodeNodes is [Run only] ? only.Text : Resolve(out _);

    /// <summary>The kind, from the code's first word.</summary>
    public FieldKind Kind => KindOf(CodeNodes is [Run only] ? only.Text : CodeHead());

    /// <summary>The start of <see cref="Code"/>, far enough to hold its first word, so naming the kind does not join all of it.</summary>
    private string CodeHead()
    {
        // Longer than any keyword: a first word cut off here names no field, as the whole word would not.
        const int Longest = 32;
        StringBuilder head = new();
        FieldLevels levels = default;
        foreach (Inline inline in CodeNodes)
        {
            if (levels.See(inline) || levels.InCode)
            {
                continue;
            }

            string? text = TextOf(inline);
            if (text is null)
            {
                continue;
            }

            foreach (char c in text)
            {
                if (head.Length == 0 && char.IsWhiteSpace(c))
                {
                    continue;
                }

                head.Append(c);
                if (c is ' ' or '\t' or '\\' or '"' || head.Length >= Longest || head[0] == '=')
                {
                    return head.ToString();
                }
            }
        }

        return head.ToString();
    }

    /// <summary>
    /// <see cref="Code"/>, and where in it each nested field's result is (null when the code has none), so that a result can
    /// be read as one operand.
    /// </summary>
    internal string Resolve(out List<(int Start, int Length)>? nested)
    {
        nested = null;
        StringBuilder text = new();
        FieldLevels levels = default;
        int resultStart = 0;
        foreach (Inline inline in CodeNodes)
        {
            bool outside = levels.Depth == 0;
            if (levels.See(inline))
            {
                if (outside)
                {
                    resultStart = text.Length;
                }
                else if (levels.Depth == 0)
                {
                    (nested ??= []).Add((resultStart, text.Length - resultStart));
                }
            }
            else if (!levels.InCode && TextOf(inline) is { } value)
            {
                text.Append(value);
            }
        }

        return text.ToString();
    }

    /// <summary>The text an inline of a field stands for: a run's, a tab or a break character, or null.</summary>
    private static string? TextOf(Node node)
    {
        return node switch
        {
            Run run => run.Text,
            Tab => "\t",
            Break b => b.Kind == BreakKind.Page ? "\f" : b.Kind == BreakKind.Column ? "\u000E" : "\v",
            _ => null,
        };
    }

    /// <summary>
    /// Recomputes this field's result, as <see cref="Document.UpdateFields(DateTimeOffset?)"/> does for every field: a table of contents is
    /// rebuilt from the headings, for example. Page fields are filled by layout instead.
    /// </summary>
    /// <param name="now">The time DATE and TIME show; the current time when null.</param>
    /// <returns>False when the field is locked, no longer in the document, or of a kind Egap does not compute.</returns>
    public bool Update(DateTimeOffset? now = null)
    {
        return FieldUpdater.UpdateOne(this, now ?? DateTimeOffset.Now);
    }

    /// <summary>
    /// Recomputes this field's result as <see cref="Update(DateTimeOffset?)"/> does, with <paramref name="options"/>. An
    /// INCLUDETEXT field reads its document only through <see cref="FieldUpdateOptions.IncludeResolver"/>; without one it
    /// keeps its result.
    /// </summary>
    /// <returns>False when the field is locked, no longer in the document, or of a kind Egap does not compute.</returns>
    public bool Update(FieldUpdateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return FieldUpdater.UpdateOne(this, options);
    }

    /// <summary>The result's text, paragraph breaks as <see cref="ControlChar.ParagraphBreak"/>; nested fields show their results.</summary>
    public string Result
    {
        get
        {
            StringBuilder text = new();
            FieldLevels levels = default;
            foreach (Node node in ResultNodes)
            {
                if (node is Paragraph)
                {
                    text.Append(ControlChar.ParagraphBreak);
                }
                else if (!levels.See(node) && !levels.InCode && TextOf(node) is { } value)
                {
                    text.Append(value);
                }
            }

            return text.ToString();
        }
    }

    /// <summary>The kind a field code names, by its first word (case-insensitive).</summary>
    public static FieldKind KindOf(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        ReadOnlySpan<char> trimmed = code.AsSpan().TrimStart();
        if (trimmed.Length > 0 && trimmed[0] == '=')
        {
            return FieldKind.Formula;
        }

        string word = code.TrimStart().Split([' ', '\t', '\\', '"'], 2)[0].ToUpperInvariant();
        return word switch
        {
            "PAGE" => FieldKind.Page,
            "NUMPAGES" => FieldKind.NumPages,
            "SECTIONPAGES" => FieldKind.SectionPages,
            "PAGEREF" => FieldKind.PageRef,
            "REF" => FieldKind.Ref,
            "NOTEREF" => FieldKind.NoteRef,
            "SEQ" => FieldKind.Seq,
            "STYLEREF" => FieldKind.StyleRef,
            "HYPERLINK" => FieldKind.Hyperlink,
            "IF" => FieldKind.If,
            "TOC" => FieldKind.Toc,
            "DATE" => FieldKind.Date,
            "TIME" => FieldKind.Time,
            "CREATEDATE" => FieldKind.CreateDate,
            "SAVEDATE" => FieldKind.SaveDate,
            "PRINTDATE" => FieldKind.PrintDate,
            "AUTHOR" => FieldKind.Author,
            "TITLE" => FieldKind.Title,
            "SUBJECT" => FieldKind.Subject,
            "KEYWORDS" => FieldKind.Keywords,
            "COMMENTS" => FieldKind.Comments,
            "LASTSAVEDBY" => FieldKind.LastSavedBy,
            "FILENAME" => FieldKind.FileName,
            "DOCPROPERTY" => FieldKind.DocProperty,
            "DOCVARIABLE" => FieldKind.DocVariable,
            "INDEX" => FieldKind.Index,
            "XE" => FieldKind.IndexEntry,
            "MERGEFIELD" => FieldKind.MergeField,
            "FORMTEXT" or "FORMCHECKBOX" or "FORMDROPDOWN" => FieldKind.FormField,
            "SYMBOL" => FieldKind.Symbol,
            "INCLUDEPICTURE" or "INCLUDETEXT" or "LINK" or "DDE" or "DDEAUTO" => FieldKind.Include,
            "EQ" => FieldKind.Equation,
            "DISPLAYBARCODE" => FieldKind.DisplayBarcode,
            "MERGEBARCODE" => FieldKind.MergeBarcode,
            _ => FieldKind.Unknown,
        };
    }

    /// <summary>
    /// How many levels of fields may nest inside a field. A field holding more is not read as one, so no node is walked for
    /// more than this many fields around it. Word allows 20.
    /// </summary>
    private const int MaxNesting = 64;

    /// <summary>The field <paramref name="start"/> begins: walks forward in document order, counting nested starts.</summary>
    internal static Field? From(FieldStart start)
    {
        if (start.GetAncestor<Story>() is not { } story)
        {
            return FromSiblings(start);
        }

        // Known to have no field: found once for the whole story, so starts without ends are not each walked to its end.
        if (story.EndedFields is { } ended && ended.Version == story.Version && !ended.Starts.Contains(start))
        {
            return null;
        }

        int depth = 0;
        bool inResult = false;
        FieldSeparator? separator = null;
        List<Inline> code = [];
        List<Node> result = [];

        // From the start on, not from the story's top: a document of many fields would walk it once for each.
        foreach (Node node in Node.After(start, story))
        {
            // Notes, comments and text boxes inside the story have their own fields.
            if (node.OwnerStory != story)
            {
                continue;
            }

            switch (node)
            {
                case FieldStart:
                    if (++depth > MaxNesting)
                    {
                        return Missing(story);
                    }

                    break;
                case FieldSeparator s when depth == 0 && separator is null:
                    separator = s;
                    inResult = true;
                    continue;
                case FieldEnd e when depth == 0:
                    return new Field(start, separator, e, code, result);
                case FieldEnd:
                    depth--;
                    break;
            }

            if (inResult)
            {
                // A paragraph met inside the result means the previous one ended: count its mark.
                if (node is not Paragraph || result.Count > 0)
                {
                    result.Add(node);
                }
            }
            else if (node is Inline inline)
            {
                code.Add(inline);
            }
        }

        return Missing(story);
    }

    /// <summary>
    /// Whether what follows <paramref name="start"/> may be a field's code: it has an end, or a separator that closes the code
    /// while the end is in another section's story. Found once for the story's version.
    /// </summary>
    internal static bool BeginsCode(Story story, FieldStart start)
    {
        EndedFieldStarts fields = Ends(story);
        return fields.Starts.Contains(start) || fields.Separated?.Contains(start) == true;
    }

    /// <summary>
    /// Keeps what was found for <paramref name="version"/> of a story through changes that add and remove no field character.
    /// </summary>
    internal static void KeepEnds(Story story, long version)
    {
        if (story.EndedFields is { } fields && fields.Version == version && story.Version != version)
        {
            story.EndedFields = fields with { Version = story.Version };
        }
    }

    private static EndedFieldStarts Ends(Story story)
    {
        if (story.EndedFields?.Version != story.Version)
        {
            story.EndedFields = EndedStarts(story);
        }

        return story.EndedFields;
    }

    /// <summary>Notes which of <paramref name="story"/>'s field starts have fields, after one turned out to have none.</summary>
    private static Field? Missing(Story story)
    {
        Ends(story);
        return null;
    }

    /// <summary>The starts in <paramref name="story"/> that have an end and no more than <see cref="MaxNesting"/> levels inside, in one walk.</summary>
    private static EndedFieldStarts EndedStarts(Story story)
    {
        HashSet<FieldStart> ended = [];
        Stack<(FieldStart Start, int Height, bool Separated)> open = new();
        foreach (Node node in story.Descendants())
        {
            if (node is FieldStart start && start.OwnerStory == story)
            {
                open.Push((start, 0, false));
            }
            else if (node is FieldSeparator && node.OwnerStory == story && open.TryPop(out (FieldStart Start, int Height, bool Separated) code))
            {
                open.Push((code.Start, code.Height, true));
            }
            else if (node is FieldEnd && node.OwnerStory == story && open.TryPop(out (FieldStart Start, int Height, bool Separated) field))
            {
                if (field.Height <= MaxNesting)
                {
                    ended.Add(field.Start);
                }

                if (open.TryPop(out (FieldStart Start, int Height, bool Separated) outer))
                {
                    open.Push((outer.Start, Math.Max(outer.Height, field.Height + 1), outer.Separated));
                }
            }
        }

        // The starts left open whose code a separator closes.
        HashSet<FieldStart>? separated = null;
        foreach ((FieldStart start, _, bool closed) in open)
        {
            if (closed)
            {
                (separated ??= []).Add(start);
            }
        }

        return new EndedFieldStarts(story.Version, ended, separated);
    }

    /// <summary>A field in a paragraph not yet in a story: its parts must be in that paragraph.</summary>
    private static Field? FromSiblings(FieldStart start)
    {
        if (start.Parent is null)
        {
            return null;
        }

        int depth = 0;
        FieldSeparator? separator = null;
        List<Inline> code = [];
        List<Node> result = [];
        for (Node? node = start.NextSibling; node is not null; node = node.NextSibling)
        {
            switch (node)
            {
                case FieldStart:
                    if (++depth > MaxNesting)
                    {
                        return null;
                    }

                    break;
                case FieldSeparator s when depth == 0 && separator is null:
                    separator = s;
                    continue;
                case FieldEnd e when depth == 0:
                    return new Field(start, separator, e, code, result);
                case FieldEnd:
                    depth--;
                    break;
            }

            if (separator is null)
            {
                code.Add((Inline)node);
            }
            else
            {
                result.Add(node);
            }
        }

        return null;
    }
}

/// <summary>
/// Where a walk over inlines is among the fields it has met: how deep, and whether the text there is some field's code.
/// Allocates nothing until a field starts.
/// </summary>
internal struct FieldLevels
{
    private Stack<bool>? open;
    private int codes;

    /// <summary>The levels as they are at a place inside fields: true for each, outermost first, that is in its code.</summary>
    public FieldLevels(IReadOnlyList<bool> inCode)
    {
        foreach (bool code in inCode)
        {
            (open ??= new()).Push(code);
            codes += code ? 1 : 0;
        }
    }

    /// <summary>How many fields the place is inside.</summary>
    public readonly int Depth => open?.Count ?? 0;

    /// <summary>Whether any of those fields is in its code there.</summary>
    public readonly bool InCode => codes > 0;

    /// <summary>Each field's state, outermost first.</summary>
    public readonly bool[] Snapshot()
    {
        if (open is not { Count: > 0 })
        {
            return [];
        }

        bool[] state = [.. open];
        Array.Reverse(state);
        return state;
    }

    /// <summary>Takes a field's start, separator or end into account; false for any other node.</summary>
    public bool See(Node node)
    {
        switch (node)
        {
            case FieldStart:
                (open ??= new()).Push(true);
                codes++;
                return true;
            case FieldSeparator:
                if (open is { Count: > 0 } && open.Peek())
                {
                    open.Pop();
                    open.Push(false);
                    codes--;
                }

                return true;
            case FieldEnd:
                if (open is { Count: > 0 } && open.Pop())
                {
                    codes--;
                }

                return true;
            default:
                return false;
        }
    }
}

/// <summary>The field starts of a story that begin fields, as of the story's <paramref name="Version"/>.</summary>
internal sealed record EndedFieldStarts(long Version, HashSet<FieldStart> Starts, HashSet<FieldStart>? Separated);
