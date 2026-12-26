using System.Globalization;
using System.Text;

using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Fonts.Shaping;
using Egami.Fonts.Substitutes;
using Egami.Pixels;

using EgamiEmphasisMark = Egami.Fonts.Layout.EmphasisMark;
using EgamiKashidaLevel = Egami.Fonts.Layout.KashidaLevel;
using EgamiParagraph = Egami.Fonts.Layout.Paragraph;
using EgamiParagraphStyle = Egami.Fonts.Layout.ParagraphStyle;
using EgamiRubyPosition = Egami.Fonts.Layout.RubyPosition;
using EgamiTab = Egami.Fonts.Layout.TabStop;
using EgamiTabAlignment = Egami.Fonts.Layout.TabAlignment;
using EgamiTextDirection = Egami.Fonts.Unicode.TextDirection;
using EgamiWordBreak = Egami.Fonts.Layout.WordBreak;

namespace Egap.Documents.Layout;

/// <summary>Where a stretch of the laid-out text came from: an inline of the model and the offset in its text.</summary>
/// <param name="Start">The first UTF-16 index in the laid-out text.</param>
/// <param name="Length">The number of UTF-16 units.</param>
/// <param name="Node">The inline (a run, tab, break, note mark, field result run or object).</param>
/// <param name="NodeOffset">The offset in the node's own text where the stretch starts.</param>
internal readonly record struct InlineSpan(int Start, int Length, Inline Node, int NodeOffset);

/// <summary>A floating picture, shape or island anchored in a paragraph, placed by the page flow, not the line.</summary>
/// <param name="Anchor">The text index of its anchor.</param>
/// <param name="Node">The inline.</param>
/// <param name="Placement">Where it floats.</param>
/// <param name="Width">Its width in points.</param>
/// <param name="Height">Its height in points.</param>
internal readonly record struct FloatingObject(int Anchor, Inline Node, FloatingPlacement Placement, double Width, double Height);

/// <summary>
/// A model paragraph ready for Egami's line layout (Build Plan task 16): its visible text with the list label in front, one
/// text style per run from the effective formatting, the paragraph style (alignment, tabs, direction, fallback), and the
/// maps back from text to model nodes. Indents, spacing and the line spacing rule stay here for the page flow to apply.
/// </summary>
internal sealed class ParagraphContent
{
    public required Paragraph Source { get; init; }

    public required EgamiParagraph Text { get; init; }

    public required ResolvedParagraphFormat Format { get; init; }

    /// <summary>The list label's length at the start of the text (with its tab or space), 0 for none.</summary>
    public required int LabelLength { get; init; }

    public required IReadOnlyList<InlineSpan> Spans { get; init; }

    /// <summary>Text indices just after a page or column break.</summary>
    public required IReadOnlyList<(int Index, BreakKind Kind)> Breaks { get; init; }

    /// <summary>The page or column break at <paramref name="index"/> of the text, the breaks being in its order.</summary>
    internal bool TryGetBreak(int index, out BreakKind kind)
    {
        int low = 0, high = Breaks.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            int at = Breaks[middle].Index;
            if (at == index)
            {
                kind = Breaks[middle].Kind;
                return true;
            }

            if (at < index)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        kind = default;
        return false;
    }

    /// <summary>Inline objects by placeholder index, in text order.</summary>
    public required IReadOnlyList<Inline> InlineObjects { get; init; }

    public required IReadOnlyList<FloatingObject> Floats { get; init; }

    /// <summary>Fields whose result the layout fills in (PAGE, NUMPAGES, SECTIONPAGES), with where their result sits.</summary>
    public required IReadOnlyList<(Field Field, int Start, int Length)> PageFields { get; init; }

    /// <summary>The largest font size in the paragraph (its mark when empty), for an empty line's height.</summary>
    public required double MaxFontSize { get; init; }

    /// <summary>Whether the paragraph holds a footnote's reference.</summary>
    public bool HasFootnote { get; init; }

    /// <summary>The footnotes whose mark is empty, which have no span, with where they are in the text; null for none.</summary>
    public IReadOnlyList<(int Index, Footnote Note)>? UnmarkedNotes { get; init; }

    /// <summary>Whether the paragraph has tracked changes: of its inlines, their formatting, its mark or its formatting.</summary>
    public bool HasRevisions { get; init; }

    /// <summary>
    /// The text ranges with tracked changes, for change bars (zero length where text was taken out); null unless changes are
    /// shown (<see cref="RevisionView.Markup"/> or <see cref="RevisionView.Simple"/>).
    /// </summary>
    public IReadOnlyList<(int Start, int Length)>? Changes { get; init; }

    /// <summary>
    /// The places of the changes that show in balloons (<see cref="LayoutOptions.RevisionBalloons"/>), in text order; null
    /// for none.
    /// </summary>
    public IReadOnlyList<RevisionAnchor>? Anchors { get; init; }

    /// <summary>
    /// Whether the paragraph leaves the page: its text and its mark were deleted and deletions show in balloons
    /// (<see cref="RevisionBalloons.Revisions"/>), so Word prints the next paragraph in its place, with the deletion's
    /// anchor at its start.
    /// </summary>
    public bool Vanishes { get; init; }

    /// <summary>
    /// The languages of words the paragraph would hyphenate automatically that have no hyphenation dictionary, or null; for
    /// <see cref="LayoutWarningKind.HyphenationDictionaryMissing"/>.
    /// </summary>
    public IReadOnlyList<string>? MissingDictionaries { get; init; }

    /// <summary>The ruby of each of the text's ruby annotations, in their order, or null for none.</summary>
    public IReadOnlyList<Ruby>? Rubies { get; init; }

    /// <summary>
    /// The paragraph's tab stops as the text layout has them (from the first line's start), each with the leader that fills
    /// the space before it, in order; null when no stop has a leader.
    /// </summary>
    internal (float Position, TabLeader Leader)[]? TabLeaders { get; init; }

    /// <summary>The font of the paragraph mark, for leaders on a line with no text to take one from; null without leaders.</summary>
    internal Font? LeaderFont { get; init; }

    /// <summary>The lines last broken for this content, at the width and grid step they were broken for; layout keeps them here.</summary>
    internal (double Width, double Step, object Lines)? Broken { get; set; }

    /// <summary>
    /// The document grid's step the lines round up to (Word's <c>w:docGrid</c>), 0 for none: set by the layout from the
    /// paragraph's section and place each time it takes the content.
    /// </summary>
    internal double GridStep { get; set; }

    /// <summary>The text's narrowest and widest widths, unwrapped and wrapped at every opportunity, once measured.</summary>
    internal (double Min, double Max)? IntrinsicWidths { get; set; }

    /// <summary>The text's narrowest and widest widths (CSS min-content and max-content), measured once.</summary>
    internal (double Min, double Max) Intrinsic()
    {
        if (IntrinsicWidths is not { } widths)
        {
            Egami.Fonts.Layout.TextLayout layout = Text.Layout(float.PositiveInfinity);
            widths = (layout.MinIntrinsicWidth, layout.MaxIntrinsicWidth);
            if (Text.Style.TextIndent.Size != 0)
            {
                // Egami counts a line's indent in its intrinsic widths. Tables and boxes size by the text alone and add the
                // paragraph's indents themselves: the widest line, and the widest piece between break opportunities (each
                // alone on a line in a box with no room).
                float piece = 0;
                foreach (Egami.Fonts.Layout.TextLine line in Text.Layout(0).Lines)
                {
                    piece = Math.Max(piece, line.Width);
                }

                widths = (Math.Min(piece, layout.LongestLine), layout.LongestLine);
            }

            IntrinsicWidths = widths;
        }

        return widths;
    }

    /// <summary>
    /// Whether Egami's text indent (<c>ParagraphStyle.TextIndent</c>) does the paragraph's first line or hanging indent. A
    /// right-to-left paragraph's indents stay physical here: the left indent and the first line's are taken off the left
    /// edge, where Egami's text indent sits at the start edge, which is the right one.
    /// </summary>
    internal bool TextIndented => !Format.Bidi;

    /// <summary>
    /// Where the box of a first line or of the lines after it starts, from the column's left edge: at the left indent, or where
    /// a first line that hangs out past it starts. Every line of a paragraph with a text indent has the same box.
    /// </summary>
    internal double BoxStart(bool firstLine) =>
        TextIndented ? Format.LeftIndent + Math.Min(0, Format.FirstLineIndent) : Format.LeftIndent + (firstLine ? Format.FirstLineIndent : 0);

    /// <summary>
    /// The width a line is given in a column <paramref name="columnWidth"/> wide: the width of the box, the indent of the line
    /// (<see cref="IndentOf"/>) still in it. The first line of a hanging indent has the whole box, the others the box less the
    /// hang; a first line indent takes the room off the first line alone.
    /// </summary>
    internal double LineWidth(double columnWidth, bool firstLine) => TextIndented
        ? Math.Max(1, columnWidth - Format.LeftIndent - Format.RightIndent + Math.Max(0, -Format.FirstLineIndent))
        : Math.Max(1, columnWidth - Format.LeftIndent - (firstLine ? Format.FirstLineIndent : 0) - Format.RightIndent);

    /// <summary>The indent Egami puts on a first line or on the lines after it (<see cref="TextIndented"/>).</summary>
    internal double IndentOf(bool firstLine) =>
        !TextIndented ? 0 : firstLine ? Math.Max(0, Format.FirstLineIndent) : Math.Max(0, -Format.FirstLineIndent);

    /// <summary>The text with its stops moved for the column width it was last asked for.</summary>
    private (double Width, EgamiParagraph Text)? clamped;

    /// <summary>
    /// The text to break in a column <paramref name="columnWidth"/> wide. Word 2013 and later (compatibility mode 15) take a
    /// right, centred or decimal tab stop past the column as a right stop at the right indent, so the text after the tab ends
    /// there; earlier modes keep it where it is (see <see cref="TailStop"/>).
    /// </summary>
    internal EgamiParagraph TextFor(double columnWidth)
    {
        if (!TextIndented || Source.Document.Settings.CompatibilityMode < 15 || !Format.TabStops.Any(s => IsAligned(s) && s.Position > columnWidth + 0.01))
        {
            return Text;
        }

        if (clamped is not { } last || last.Width != columnWidth)
        {
            double lineStart = BoxStart(false);
            float edge = (float)LineWidth(columnWidth, firstLine: false);
            double past = columnWidth - lineStart;
            List<Egami.Fonts.Layout.TabStop> stops = [.. Text.Style.TabStops!.Where(s => s.Position <= past + 0.01 && Math.Abs(s.Position - edge) >= 0.01f)];
            stops.Add(new Egami.Fonts.Layout.TabStop(edge, Egami.Fonts.Layout.TabAlignment.End));
            stops.Sort((a, b) => a.Position.CompareTo(b.Position));
            last = (columnWidth, ParagraphBridge.CreateShaped(Text.RichText, Text.Style with { TabStops = stops }));
            clamped = last;
        }

        return last.Text;
    }

    /// <summary>
    /// The width a line needs to end at a right tab stop past the box: Word keeps the text after such a tab on the line, past
    /// the right indent and, before compatibility mode 15, past the column. Null when no right stop is past the box, or the
    /// paragraph is centred or right aligned.
    /// </summary>
    internal double? TailStop(double columnWidth)
    {
        if (!TextIndented || Format.Alignment is ParagraphAlignment.Center or ParagraphAlignment.Right or ParagraphAlignment.Distribute)
        {
            return null;
        }

        double box = LineWidth(columnWidth, firstLine: false);
        double lineStart = BoxStart(false);
        bool clamps = Source.Document.Settings.CompatibilityMode >= 15;
        double? tail = null;
        foreach (TabStop stop in Format.TabStops)
        {
            double position = stop.Position - lineStart;
            if (stop.Alignment == TabAlignment.Right && position > box + 0.01 && !(clamps && stop.Position > columnWidth + 0.01))
            {
                tail = Math.Max(tail ?? 0, position);
            }
        }

        return tail;
    }

    private static bool IsAligned(TabStop stop) => stop.Alignment is TabAlignment.Right or TabAlignment.Center or TabAlignment.Decimal;
}

/// <summary>Builds <see cref="ParagraphContent"/> from model paragraphs with one <see cref="FontProvider"/>.</summary>
/// <param name="fonts">The fonts.</param>
/// <param name="document">The document.</param>
/// <param name="view">How tracked changes show.</param>
/// <param name="dictionaries">The hyphenation dictionaries (<see cref="LayoutOptions.Hyphenation"/>), or null for none.</param>
/// <param name="lineFill">How lines are filled (<see cref="LayoutOptions.LineFill"/>).</param>
/// <param name="balloons">Which changes <see cref="RevisionView.Markup"/> shows in balloons (<see cref="LayoutOptions.RevisionBalloons"/>).</param>
internal sealed class ParagraphBridge(FontProvider fonts, Document document, RevisionView view = RevisionView.Final,
    HyphenationDictionaries? dictionaries = null, LineFill lineFill = LineFill.Greedy, RevisionBalloons balloons = RevisionBalloons.Inline)
{
    /// <summary>
    /// The authors' colours in order: the first author of the document's changes gets the first. The first two are the ones
    /// Word's PDF export with markup uses; the rest are Egap's own.
    /// </summary>
    internal static readonly Rgba8[] AuthorColors =
    [
        new(0xD1, 0x34, 0x38, 255), new(0x00, 0x78, 0xD4, 255), new(0, 128, 0, 255), new(128, 0, 160, 255),
        new(210, 105, 0, 255), new(0, 128, 128, 255), new(190, 0, 120, 255), new(120, 80, 30, 255),
    ];

    /// <summary>The colour of moved text, whoever moved it, as Word marks moves.</summary>
    internal static readonly Rgba8 MoveColor = new(0x2C, 0x62, 0x34, 255);

    private readonly Dictionary<ResolvedRunFormat, SharedStyle> runStyles = new(ResolvedRunFormat.ContentComparer);
    private readonly Dictionary<FamilyKey, IReadOnlyList<FontFamily>> families = new(FamilyKeyComparer.Instance);
    private Dictionary<string, int>? authors;

    /// <summary>The document's hyphenation settings as Egami's options, with the <see cref="DocumentSettings"/> version they
    /// were made for.</summary>
    private (long Version, HyphenationOptions Options)? hyphenation;

    /// <summary>The same options without a hyphenation zone, for justified paragraphs whose spaces shrink, made when needed.</summary>
    private (long Version, HyphenationOptions Options)? hyphenationNoZone;

    /// <summary>How tracked changes show: <see cref="RevisionView.Final"/>, <see cref="RevisionView.Simple"/> or <see cref="RevisionView.Markup"/>.</summary>
    public RevisionView View => view;

    /// <summary>Which changes <see cref="RevisionView.Markup"/> shows in balloons.</summary>
    public RevisionBalloons Balloons => balloons;

    /// <summary>The hyphenation dictionaries, or null for none.</summary>
    public HyphenationDictionaries? Dictionaries => dictionaries;

    /// <summary>How lines are filled.</summary>
    public LineFill LineFill => lineFill;

    /// <param name="paragraph">The paragraph.</param>
    /// <param name="pageField">The text of a page field (PAGE, NUMPAGES, SECTIONPAGES, PAGEREF) on the page being laid out, or null to show its stored result.</param>
    /// <param name="noteMark">A note's mark to put in front, for the first paragraph of a footnote or endnote.</param>
    public ParagraphContent Build(Paragraph paragraph, Func<Field, string?>? pageField = null, Footnote? noteMark = null)
    {
        ResolvedParagraphFormat format = paragraph.GetEffectiveFormat();
        (float? characterStep, gridSpacing) = CharacterGrid(paragraph, format);
        gridParagraph = paragraph;
        RichTextBuilder text = new();
        List<InlineSpan> spans = [];
        List<(int, BreakKind)> breaks = [];
        List<Inline> objects = [];
        List<FloatingObject> floats = [];
        List<(Field, int, int)> pageFields = [];
        List<(int, Footnote)>? unmarkedNotes = null;
        bool hasFootnote = false;
        double maxSize = 0;
        Stack<(FieldStart Start, bool InCode, int ResultStart)> fields = new();
        int replacing = 0;
        TextStyle? last = null;
        TextStyle? mark = null;
        bool afterDisplay = false;
        bool markup = view == RevisionView.Markup;
        bool hasRevisions = false;
        // Markup marks insertions and deletions, and formatting changes, unless the document's revision view hides them.
        // Balloons take deleted text out of the line, and formatting changes out of the text's marks, each leaving an anchor.
        MarkupVisibility visibility = document.Settings.MarkupVisibility;
        bool marksInsertions = markup && visibility.InsertionsAndDeletions;
        bool deletedInLine = marksInsertions && balloons != RevisionBalloons.Revisions;
        bool deletionAnchors = marksInsertions && balloons == RevisionBalloons.Revisions;
        bool marksFormatInLine = markup && visibility.Formatting && balloons == RevisionBalloons.Inline;
        bool formatAnchors = markup && visibility.Formatting && balloons != RevisionBalloons.Inline;
        List<(int, int)>? changes = markup || view == RevisionView.Simple ? [] : null;
        List<RevisionAnchor>? anchors = null;
        List<Ruby>? rubies = null;
        Revision? marking = null;
        FormatRevision? formatMarking = null;

        // Word justifies the line before a break like a wrapped line, unless the break ends it with U+2029 (Egami's
        // JustifyLineBreaks): a manual line break or display equation unless doNotExpandShiftReturn is set, a page or column
        // break below compatibility mode 15.
        WordCompatibility compatibility = document.Settings.WordCompatibility;
        bool wordLike = compatibility.JustifiesLikeWord;
        bool wordJustified = wordLike && format.Alignment is ParagraphAlignment.Justify or ParagraphAlignment.Distribute;
        string lineBreak = wordJustified && compatibility.DoNotExpandShiftReturn ? "\u2029" : "\n";
        string pageBreak = wordJustified && document.Settings.CompatibilityMode >= 15 ? "\u2029" : "\n";
        bool endsInLineBreak = false;
        bool endsInBreak = false;

        int labelLength = 0;
        if (paragraph.ListLabel is { } label && label.Text.Length + 1 is int length)
        {
            TextStyle labelStyle = LabelStyle(paragraph, label);

            // Numbering a tracked change added shows as inserted, its tab too, as Word marks it.
            bool inserted = marksInsertions && paragraph.FormatRevision is { OldFormat: ParagraphFormat { List: null } } && paragraph.Format.List is not null;
            if (inserted)
            {
                labelStyle = Marked(labelStyle, new Revision(RevisionKind.Insertion, paragraph.FormatRevision!.Author, paragraph.FormatRevision.Date), null);
                changes?.Add((0, 1));
            }

            text.Push(labelStyle).Append(Symbols(label.Text, label.Format.RunFormat.FontAscii ?? ""));
            switch (label.Format.Suffix)
            {
                case ListLabelSuffix.Tab:
                    // Word leaves the tab after an underlined label plain, unless its underlineTabInNumList says otherwise.
                    if (!inserted && labelStyle.Decoration is { } decoration && decoration.Lines.HasFlag(TextDecorationLines.Underline) && !compatibility.UnderlineTabInNumberedList)
                    {
                        TextDecorationLines rest = decoration.Lines & ~TextDecorationLines.Underline;
                        text.Push(labelStyle with { Decoration = rest == TextDecorationLines.None ? null : decoration with { Lines = rest } }).Append("\t");
                        text.Pop();
                    }
                    else
                    {
                        text.Append("\t");
                    }

                    break;
                case ListLabelSuffix.Space:
                    text.Append(" ");
                    break;
            }

            text.Pop();
            labelLength = text.Length;
            _ = length;
        }

        // A mark of the note's own is often written at the start of its text, and is not shown twice.
        if (noteMark is not null && !(noteMark.CustomMark is { Length: > 0 } custom && paragraph.GetText().AsSpan().TrimStart().StartsWith(custom, StringComparison.Ordinal)))
        {
            // The note's own text starts with its mark, as Word's footnoteRef shows it.
            TextStyle markStyle = Mark();
            float markSize = markStyle.Size ?? 10;
            AddText(noteMark.Mark, noteMark, markStyle with { Size = markSize * 0.65f, BaselineShift = -markSize * 0.35f });
        }

        if (formatAnchors && paragraph.FormatRevision is { } paragraphFormat)
        {
            AddAnchor(paragraph, null, paragraphFormat, "");
        }

        // The rows deleted just above this row, which the table leaves out with deletions in balloons, anchor here: at the
        // start of the next row's first cell, each with its first cell's text.
        if (deletionAnchors && paragraph is { Parent: Cell { Parent: Row { Parent: Table table } row } cell } && cell == row.Cells[0] && cell.Blocks.Count > 0 && paragraph == cell.Blocks[0])
        {
            int index = table.Rows.IndexOf(row);
            int first = index;
            while (first > 0 && table.Rows[first - 1].Revision is { Removes: true })
            {
                first--;
            }

            for (int r = first; r < index; r++)
            {
                Row deleted = table.Rows[r];
                string cellText = deleted.Cells.Count == 0 ? "" : string.Concat(deleted.Cells[0].Descendants<Run>().Select(run => run.Text));
                AddAnchor(deleted, deleted.Revision, null, cellText).Text = cellText;
            }
        }

        Walk(paragraph.Inlines);
        int inlinesEnd = text.Length;

        if (wordLike && endsInLineBreak)
        {
            // Word shows an empty line after a manual line break that ends the paragraph; Egami adds none after a break at
            // the end of the text, so a zero-width space makes it (and the line before is not the last line).
            text.Push(Mark()).Append("\u200B").Pop();
        }

        if (maxSize == 0)
        {
            // An empty paragraph is as tall as its mark's font.
            maxSize = MarkSize(paragraph);
            if (text.Length == 0)
            {
                // An empty paragraph still has a line, as tall as its mark's font: a zero-width space gives Egami one.
                last = Mark();
                text.Push(last).Append("\u200B").Pop();
            }
        }

        if (paragraph.MarkRevision is not null || paragraph.FormatRevision is not null)
        {
            hasRevisions = true;

            // A change to the mark is on the last line; Word bars a formatting change's first line.
            if (paragraph.MarkRevision is not null && (!markup || visibility.InsertionsAndDeletions))
            {
                changes?.Add((Math.Max(0, text.Length - 1), 1));
            }

            if (paragraph.FormatRevision is not null && (!markup || visibility.Formatting))
            {
                changes?.Add((0, 1));
            }
            if (deletionAnchors && paragraph.MarkRevision is { Removes: true } markRevision)
            {
                // A deleted paragraph mark shows as a pilcrow, after the paragraph's deleted text when one change took both.
                AddAnchor(paragraph, markRevision, null, "\u00B6", inlinesEnd);
            }
        }

        RichText rich = text.ToRichText();
        // Text outside every span (a placeholder's character) takes the default style, which must name fonts.
        EgamiParagraphStyle paragraphStyle = ParagraphStyleOf(format, Mark(), labelLength > 0, BreakLanguage(paragraph, rich.Text),
            document.SpaceShrinks?.TryGetValue(paragraph, out float shrink) == true ? shrink : null);
        if (characterStep is not null)
        {
            paragraphStyle = paragraphStyle with { CharacterStep = characterStep };
        }

        IReadOnlyList<string>? unhyphenated = paragraphStyle.Hyphens == Hyphens.Auto ? MissingDictionaries(rich, labelLength) : null;
        (float Position, TabLeader Leader)[]? leaders = LeadersOf(format, paragraphStyle);
        return new ParagraphContent
        {
            Source = paragraph,
            Text = CreateShaped(rich, paragraphStyle),
            Format = format,
            LabelLength = labelLength,
            Spans = spans,
            Breaks = breaks,
            InlineObjects = objects,
            Floats = floats,
            PageFields = pageFields,
            UnmarkedNotes = unmarkedNotes,
            HasFootnote = hasFootnote,
            MaxFontSize = maxSize,
            HasRevisions = hasRevisions,
            Changes = changes,
            Anchors = anchors,
            Vanishes = deletionAnchors && paragraph.MarkRevision is { Removes: true } && labelLength == 0 && objects.Count == 0 && floats.Count == 0
                && spans.Count == 0,
            MissingDictionaries = unhyphenated,
            Rubies = rubies,
            TabLeaders = leaders,
            LeaderFont = leaders is null ? null : MarkFont(paragraph),
        };

        // A DISPLAYBARCODE field's picture, when the field is not inside another field's code and names a symbol.
        Picture? Barcode(FieldStart start)
        {
            // The code's first run names the field: a cheap test before gathering the field, which walks the story.
            if (start.NextSibling is not Run { Text: var first } || !first.AsSpan().TrimStart().StartsWith("DISPLAYBARCODE", StringComparison.OrdinalIgnoreCase)
                || fields.Any(f => f.InCode) || start.GetField() is not { Kind: FieldKind.DisplayBarcode } field)
            {
                return null;
            }

            return BarcodeField.Picture(field, (family, size) => new Font(fonts.Resolve(family.Length > 0 ? family : null, default).Typeface, size));
        }

        // The mark's style, resolved once for the paragraph.
        TextStyle Mark()
        {
            return mark ??= MarkStyle(paragraph);
        }

        void Walk(IEnumerable<Inline> inlines)
        {
            foreach (Inline inline in inlines)
            {
                bool inCode = (fields.Count > 0 && fields.Peek().InCode) || replacing > 0;
                Revision? revision = inline.Revision;
                if (revision is not null)
                {
                    hasRevisions = true;
                    if (revision.Removes && !deletedInLine && inline is not (FieldStart or FieldSeparator or FieldEnd))
                    {
                        // The final and simple views show the document with its changes accepted; balloons show deleted text
                        // in the margin, so it leaves the line, which breaks as if it were not there.
                        changes?.Add((text.Length, 0));
                        if (deletionAnchors)
                        {
                            AddAnchor(inline, revision, null, inline is Run removed ? removed.Text : inline.GetText());
                        }

                        continue;
                    }

                    if (deletionAnchors && revision.Kind == RevisionKind.MoveTo)
                    {
                        // Moved text stays in the line where it went; a balloon there says it moved.
                        AddAnchor(inline, revision, null, "");
                    }
                }

                // Markup marks an inline by its own change, or else by the change of the hyperlink or field around it.
                Revision? outer = marking;
                if (revision is not null)
                {
                    marking = revision;
                }

                switch (inline)
                {
                    case FieldStart start:
                        fields.Push((start, true, text.Length));
                        break;
                    case FieldSeparator:
                        if (fields.Count > 0)
                        {
                            (FieldStart start, _, _) = fields.Pop();

                            // The result of a field inside another field's code is part of that code, which does not show.
                            bool nested = fields.Count > 0 && fields.Peek().InCode;
                            fields.Push((start, nested, text.Length));

                            // A deleted field shows nothing where deletions leave the line, like its stored result.
                            bool removed = !deletedInLine && (start.Revision?.Removes == true || revision?.Removes == true);
                            if (!removed && !nested && replacing == 0 && pageField is not null && start.GetField() is { } field && Paginator.ShowsPageText(field)
                                && pageField(field) is { } value)
                            {
                                // The layout's own number stands in for the stored result, in the result's first run's style.
                                ResolvedRunFormat? resultFormat = field.ResultNodes.OfType<Run>().FirstOrDefault()?.GetEffectiveFormat();
                                AddText(value, start, resultFormat is null ? last ?? Mark() : Style(paragraph, resultFormat));
                                replacing = fields.Count;
                            }
                            else if (!removed && !nested && replacing == 0 && Barcode(start) is { } barcode)
                            {
                                // A barcode field shows its symbol, as Word draws it, in place of any stored result.
                                AddObject(barcode, null, barcode.Width, barcode.Height);
                                replacing = fields.Count;
                            }
                        }

                        break;
                    case FieldEnd:
                        if (fields.Count > 0)
                        {
                            if (replacing == fields.Count)
                            {
                                replacing = 0;
                            }

                            (FieldStart start, bool code, int resultStart) = fields.Pop();
                            bool removed = !deletedInLine && (start.Revision?.Removes == true || revision?.Removes == true);
                            if (!removed && code && replacing == 0 && !(fields.Count > 0 && fields.Peek().InCode) && Barcode(start) is { } barcode)
                            {
                                // A barcode field without a separator, as Word writes them, has no result to stand in for.
                                AddObject(barcode, null, barcode.Width, barcode.Height);
                            }
                            else if (!removed && !code && start.GetField() is { } field && Paginator.ShowsPageText(field))
                            {
                                pageFields.Add((field, resultStart, text.Length - resultStart));
                            }
                        }

                        break;
                    case Run run when !inCode:
                        AddRun(run);
                        break;
                    case Tab tab when !inCode:
                        AddTab(tab);
                        break;
                    case Break breakNode when !inCode:
                        // A break right after a display equation ends the equation's line (Word writes a w:br on each side
                        // of one in a paragraph's text), so the equation needs no break of its own.
                        afterDisplay = false;
                        AddText(breakNode.Kind == BreakKind.Line ? lineBreak : pageBreak, breakNode, last ?? Mark());
                        endsInBreak = true;
                        if (breakNode.Kind != BreakKind.Line)
                        {
                            breaks.Add((text.Length, breakNode.Kind));
                        }
                        else
                        {
                            endsInLineBreak = true;
                        }

                        break;
                    case Ruby ruby when !inCode:
                        {
                            // The base's text goes in as usual; the annotation sits over the whole of it.
                            int start = text.Length;
                            Walk(ruby.Inlines);
                            if (text.Length > start && ruby.Text.Length > 0)
                            {
                                text.AddRuby(Annotation(ruby, start, text.Length - start));
                                (rubies ??= []).Add(ruby);
                            }

                            break;
                        }

                    case CompositeInline composite:
                        Walk(composite.Inlines);
                        break;
                    case Footnote note when !inCode:
                        {
                            TextStyle style = (last ?? Mark()) with { };
                            float size = style.Size ?? 10;
                            AddText(note.Mark, note, style with { Size = size * 0.65f, BaselineShift = -size * 0.35f });
                            hasFootnote |= note.Kind == NoteKind.Footnote;
                            if (note.Mark.Length == 0)
                            {
                                (unmarkedNotes ??= []).Add((text.Length, note));
                            }

                            break;
                        }

                    case Picture picture when !inCode:
                        AddObject(picture, picture.Floating, picture.Width, picture.Height);
                        break;
                    case Shape shape when !inCode:
                        AddObject(shape, shape.Floating, shape.Width, shape.Height);
                        break;
                    case Island { Kind: IslandKind.Math } island when !inCode && OfficeMath.MathRendering.Layout(island, fonts, document, (last ?? Mark()).Size ?? 10, MathRoom()) is { } math:
                        {
                            // A display equation takes a line of its own; the paginator places it across the line.
                            bool display = OfficeMath.MathRendering.IsDisplay(island);
                            if (display && text.Length > labelLength && !endsInBreak)
                            {
                                BreakAfterDisplay();
                                text.Push(last ?? Mark()).Append(lineBreak).Pop();
                            }

                            BreakAfterDisplay();
                            endsInLineBreak = endsInBreak = false;
                            spans.Add(new InlineSpan(text.Length, 1, island, 0));
                            objects.Add(island);
                            text.AddPlaceholder(new Placeholder(math.Width, math.Height, PlaceholderAlignment.Baseline, math.Ascent));
                            maxSize = Math.Max(maxSize, (last ?? Mark()).Size ?? 10);
                            afterDisplay = display;
                            break;
                        }

                    case Island island when !inCode:
                        if (island.Width > 0 && island.Height > 0)
                        {
                            AddObject(island, island.Floating, island.Width, island.Height);
                        }
                        else if (island.Text.Length > 0)
                        {
                            AddText(island.Text, island, last ?? Mark());
                        }

                        break;
                }

                marking = outer;
            }
        }

        // The room a display equation breaks its lines to fit: the section's text width inside the paragraph's indents.
        float MathRoom() => (float)Math.Max(36, Docx.ContainerTables.TextWidth(paragraph) - Math.Max(0, format.LeftIndent) - Math.Max(0, format.RightIndent));

        // A tab read with formatting is drawn with it (an underlined tab is a form's blank line), else with the mark's.
        void AddTab(Tab tab)
        {
            if (tab.Formatting is not { } formatting)
            {
                AddText("\t", tab, Style(tab.Paragraph, null));
                return;
            }

            ResolvedRunFormat resolved = FormatResolver.ResolveRunIn(formatting, paragraph);
            if (!resolved.Hidden)
            {
                maxSize = Math.Max(maxSize, resolved.Size);
                AddText("\t", tab, Style(paragraph, resolved));
            }
        }

        void AddRun(Run run)
        {
            ResolvedRunFormat runFormat = run.GetEffectiveFormat();
            if (run.FormatRevision is not null)
            {
                hasRevisions = true;
            }

            if (runFormat.Hidden || run.Text.Length == 0)
            {
                return;
            }

            formatMarking = changes is not null ? run.FormatRevision : null;
            if (formatAnchors && run.FormatRevision is { } runFormatRevision)
            {
                // Runs next to each other with the same change share one anchor.
                RevisionAnchor anchor = anchors is [.., { Format: { } previous } lastAnchor] && lastAnchor.End == text.Length && previous == runFormatRevision
                    ? lastAnchor
                    : AddAnchor(run, null, runFormatRevision, "");
                AddRunText(run, runFormat);
                anchor.End = text.Length;
            }
            else
            {
                AddRunText(run, runFormat);
            }

            formatMarking = null;
        }

        void AddRunText(Run run, ResolvedRunFormat runFormat)
        {
            TextStyle style = Style(paragraph, runFormat);
            maxSize = Math.Max(maxSize, runFormat.Size);
            string value = Symbols(run.Text, runFormat.FontAscii);
            if (value.Length == run.Text.Length)
            {
                AddCased(run, runFormat, style, value, 0);
                return;
            }

            // A symbol that takes two units where the run has one goes in by itself, so what follows keeps its offsets.
            int done = 0, node = 0;
            for (int at = 0, i = 0; i < run.Text.Length; i++)
            {
                int units = run.Text[i] is >= '\uF020' and <= '\uF0FF' && char.IsHighSurrogate(value[at]) ? 2 : 1;
                if (units == 2)
                {
                    AddCased(run, runFormat, style, value[done..at], node);
                    AddCased(run, runFormat, style, value.Substring(at, 2), i);
                    done = at + 2;
                    node = i + 1;
                }

                at += units;
            }

            AddCased(run, runFormat, style, value[done..], node);
        }

        void AddCased(Run run, ResolvedRunFormat runFormat, TextStyle style, string value, int nodeOffset)
        {
            if (runFormat.AllCaps)
            {
                AddText(value.ToUpperInvariant(), run, style, nodeOffset);
            }
            else if (runFormat.SmallCaps)
            {
                // Small capitals: lowercase letters as capitals at four fifths of the size, the rest as is.
                int i = 0;
                while (i < value.Length)
                {
                    bool lower = char.IsLower(value[i]);
                    int j = i;
                    while (j < value.Length && char.IsLower(value[j]) == lower)
                    {
                        j++;
                    }

                    string piece = value[i..j];
                    AddText(lower ? piece.ToUpperInvariant() : piece, run, lower ? style with { Size = (style.Size ?? 10) * 0.8f } : style, nodeOffset + i);
                    i = j;
                }
            }
            else
            {
                AddText(value, run, style, nodeOffset);
            }
        }

        void AddText(string value, Inline node, TextStyle style, int nodeOffset = 0)
        {
            if (value.Length == 0)
            {
                return;
            }

            Revision? insertion = marksInsertions ? marking : null;
            FormatRevision? formatChange = marksFormatInLine ? formatMarking : null;
            if (insertion is not null || formatChange is not null)
            {
                style = Marked(style, insertion, formatChange);
            }

            BreakAfterDisplay();

            // Egami shapes a run past 65536 characters only with a fresh shaping buffer (its limit is the last text's), so
            // very long text goes in pieces that differ by a letter spacing no eye sees, which keeps them separate runs.
            const int Piece = 30_000;
            if (value.Length > Piece)
            {
                for (int start = 0, index = 0, length; start < value.Length; start += length, index++)
                {
                    length = Math.Min(Piece, value.Length - start);
                    if (length > 1 && char.IsHighSurrogate(value[start + length - 1]))
                    {
                        length--;
                    }

                    TextStyle pieceStyle = index % 2 == 0 ? style : style with { LetterSpacing = (style.LetterSpacing ?? 0) + 0.0001f };
                    AddText(value.Substring(start, length), node, pieceStyle, nodeOffset + start);
                }

                return;
            }

            // Word bars only the kinds of change the markup shows.
            if (changes is not null && ((marking is not null && (!markup || visibility.InsertionsAndDeletions)) || (formatMarking is not null && (!markup || visibility.Formatting))))
            {
                changes.Add((text.Length, value.Length));
            }

            spans.Add(new InlineSpan(text.Length, value.Length, node, nodeOffset));
            text.Push(style).Append(value).Pop();
            last = style;
            endsInLineBreak = endsInBreak = false;
        }

        // An anchor at the text's end for a change shown in a balloon. A deletion right after another of the same change joins
        // it: one change over several inlines (or a paragraph's text and its mark) shows in one balloon. So does the next inline
        // of a move's destination.
        RevisionAnchor AddAnchor(Node node, Revision? revision, FormatRevision? formatRevision, string removed, int? at = null)
        {
            int index = at ?? text.Length;
            if (revision is not null && node is not Row && anchors is [.., { Revision: { } previous, Node: not Row } lastAnchor] && previous == revision
                && (lastAnchor.Index == index || revision.Kind == RevisionKind.MoveTo))
            {
                lastAnchor.Text += removed;
                return lastAnchor;
            }

            Rgba8 color = revision?.Kind is RevisionKind.MoveFrom or RevisionKind.MoveTo ? MoveColor : AuthorColor(revision?.Author ?? formatRevision!.Author);
            RevisionAnchor anchor = new(index, node, revision, formatRevision, removed, color);
            (anchors ??= []).Add(anchor);
            return anchor;
        }

        void BreakAfterDisplay()
        {
            if (afterDisplay)
            {
                afterDisplay = false;
                text.Push(last ?? Mark()).Append(lineBreak).Pop();
            }
        }

        void AddObject(Inline node, FloatingPlacement? floating, double width, double height)
        {
            BreakAfterDisplay();
            if (changes is not null && marking is not null)
            {
                changes.Add((text.Length, floating is null ? 1 : 0));
            }

            if (floating is not null)
            {
                floats.Add(new FloatingObject(text.Length, node, floating, width, height));
                return;
            }

            spans.Add(new InlineSpan(text.Length, 1, node, 0));
            objects.Add(node);
            text.AddPlaceholder(new Placeholder((float)width, (float)height, PlaceholderAlignment.AboveBaseline));
            endsInLineBreak = endsInBreak = false;
        }
    }

    /// <summary>
    /// <paramref name="style"/> marked up as a tracked change shows, in its author's colour: inserted text underlined,
    /// deleted text struck through, text whose formatting changed in its new look with a dotted underline. Moved text is
    /// green, whoever moved it, with a double line.
    /// </summary>
    private TextStyle Marked(TextStyle style, Revision? revision, FormatRevision? format)
    {
        bool moved = revision?.Kind is RevisionKind.MoveFrom or RevisionKind.MoveTo;
        Rgba8 color = moved ? MoveColor : AuthorColor(revision?.Author ?? format!.Author);
        TextDecorationLines lines = style.Decoration?.Lines ?? TextDecorationLines.None;
        TextDecorationStyle decoration = style.Decoration?.Style ?? TextDecorationStyle.Solid;
        if (revision is not null)
        {
            lines |= revision.Removes ? TextDecorationLines.LineThrough : TextDecorationLines.Underline;
            if (moved)
            {
                decoration = TextDecorationStyle.Double;
            }
        }
        else if (!lines.HasFlag(TextDecorationLines.Underline))
        {
            lines |= TextDecorationLines.Underline;
            decoration = TextDecorationStyle.Dotted;
        }

        return style with
        {
            Color = revision is null ? style.Color : color,
            Decoration = new TextDecoration { Lines = lines, Style = decoration, Color = color },
        };
    }

    /// <summary>The authors of a document's changes, each with its place in the order they first appear.</summary>
    internal static Dictionary<string, int> AuthorOrder(Document document)
    {
        Dictionary<string, int> order = new(StringComparer.Ordinal);
        foreach (TrackedChange change in document.Revisions)
        {
            order.TryAdd(change.Author, order.Count);
        }

        return order;
    }

    /// <summary>The colour of an author's changes: the palette's, in the order authors first appear, round again past eight.</summary>
    internal Rgba8 AuthorColor(string author)
    {
        authors ??= AuthorOrder(document);
        if (!authors.TryGetValue(author, out int index))
        {
            index = authors.Count;
            authors[author] = index;
        }

        return AuthorColors[index % AuthorColors.Length];
    }

    /// <summary>The paragraph <see cref="gridSpacing"/> is for.</summary>
    private Paragraph? gridParagraph;

    /// <summary>The letter spacing a character grid adds to every character of <see cref="gridParagraph"/>, in points.</summary>
    private float gridSpacing;

    /// <summary>The letter spacing <paramref name="paragraph"/>'s character grid adds to every character (see
    /// <see cref="CharacterGrid"/>).</summary>
    private float GridSpacing(Paragraph? paragraph)
    {
        if (paragraph is null)
        {
            return 0;
        }

        if (!ReferenceEquals(paragraph, gridParagraph))
        {
            gridSpacing = CharacterGrid(paragraph, paragraph.GetEffectiveFormat()).Spacing;
            gridParagraph = paragraph;
        }

        return gridSpacing;
    }

    /// <summary>
    /// How Word's character grid sets a paragraph's characters, for a paragraph that snaps to its section's document grid
    /// (<see cref="Paginator.GridSectionOf"/>): a grid of lines and characters adds its character space
    /// (<see cref="PageSetup.GridCharacterSpace"/>, in 4096ths of a point) after every character, and a grid that snaps
    /// characters gives each East Asian character, and each run of other text, whole cells: the default font size plus the
    /// character space, stretched so a whole number of cells fills the text width.
    /// </summary>
    private (float? Step, float Spacing) CharacterGrid(Paragraph paragraph, ResolvedParagraphFormat format)
    {
        if (!format.SnapToGrid || Paginator.GridSectionOf(paragraph) is not { } section)
        {
            return (null, 0);
        }

        double space = (section.PageSetup.GridCharacterSpace ?? 0) / 4096.0;
        switch (section.PageSetup.DocumentGrid)
        {
            case DocumentGridType.LinesAndCharacters:
                return (null, (float)space);
            case DocumentGridType.SnapToCharacters:
                double pitch = (document.Styles.DefaultRunFormat.Size ?? 10) + space;
                Geometry geometry = Geometry.Of(section, 1);
                double width = geometry.Columns.Count > 0 ? geometry.Columns[0].Width : geometry.BodyRight - geometry.BodyLeft;
                // A hair under the exact cell, so a line of whole cells still fits after the widths are summed in floats.
                return pitch > 0 && width > 0 ? ((float)(width / Math.Max(1, Math.Floor((width / pitch) + 1e-6)) * (1 - 1e-5)), 0) : (null, 0);
            default:
                return (null, 0);
        }
    }

    /// <summary>The text style of a run (or, without one, of the paragraph's mark).</summary>
    public TextStyle Style(Paragraph? paragraph, ResolvedRunFormat? format)
    {
        if (format is null)
        {
            return paragraph is null ? new TextStyle() : MarkStyle(paragraph);
        }

        // Runs whose resolved formatting is the same (the cells of a table column mostly are) share one style, unless a
        // character grid spaces the letters of their paragraph. Egami joins neighbouring runs that hold the very same style, so
        // a paragraph takes the shared style once and a copy for each further run: its text is laid out as it always was.
        if (paragraph is null || GridSpacing(paragraph) != 0)
        {
            return BuildStyle(paragraph, format);
        }

        if (!runStyles.TryGetValue(format, out SharedStyle? shared))
        {
            runStyles[format] = shared = new SharedStyle(BuildStyle(paragraph, format));
        }

        if (ReferenceEquals(shared.Paragraph, paragraph))
        {
            return shared.Style with { };
        }

        shared.Paragraph = paragraph;
        return shared.Style;
    }

    /// <summary>A text style kept for runs that resolve alike, and the paragraph that last took it.</summary>
    private sealed class SharedStyle(TextStyle style)
    {
        public TextStyle Style { get; } = style;

        public Paragraph? Paragraph { get; set; }
    }

    private TextStyle BuildStyle(Paragraph? paragraph, ResolvedRunFormat format)
    {
        bool bold = format.Bold;
        FontStyle fontStyle = new(Weight: bold ? 700 : 400, Slant: format.Italic ? FontSlant.Italic : FontSlant.Upright);
        float size = (float)Math.Max(1, format.Size);
        TextDecorationLines lines = TextDecorationLines.None;
        TextDecorationStyle decorationStyle = TextDecorationStyle.Solid;
        if (format.Underline != UnderlineStyle.None)
        {
            lines |= TextDecorationLines.Underline;
            decorationStyle = format.Underline switch
            {
                UnderlineStyle.Double or UnderlineStyle.WavyDouble => TextDecorationStyle.Double,
                UnderlineStyle.Dotted or UnderlineStyle.DottedHeavy => TextDecorationStyle.Dotted,
                UnderlineStyle.Dash or UnderlineStyle.DashedHeavy or UnderlineStyle.DashLong or UnderlineStyle.DashLongHeavy
                    or UnderlineStyle.DotDash or UnderlineStyle.DashDotHeavy or UnderlineStyle.DotDotDash or UnderlineStyle.DashDotDotHeavy => TextDecorationStyle.Dashed,
                UnderlineStyle.Wave or UnderlineStyle.WavyHeavy => TextDecorationStyle.Wavy,
                _ => TextDecorationStyle.Solid,
            };
        }

        if (format.Overline)
        {
            lines |= TextDecorationLines.Overline;
        }

        if (format.Strikethrough || format.DoubleStrikethrough)
        {
            lines |= TextDecorationLines.LineThrough;
            if (format.DoubleStrikethrough && format.Underline == UnderlineStyle.None)
            {
                decorationStyle = TextDecorationStyle.Double;
            }
        }

        float shift = format.VerticalPosition switch
        {
            VerticalTextPosition.Superscript => -size * 0.33f,
            VerticalTextPosition.Subscript => size * 0.14f,
            _ => 0,
        } - (float)format.Position;
        if (format.VerticalPosition != VerticalTextPosition.Baseline)
        {
            size *= 0.65f;
        }

        Theme theme = document.Theme;
        Rgba8? background = format.Highlight != HighlightColor.None ? HighlightRgb(format.Highlight)
            : format.Shading is { } shading && shading.Fill.Kind != DocumentColorKind.Auto ? shading.Fill.Resolve(theme, default) : null;
        return new TextStyle
        {
            FontFamilies = Families(format.FontAscii, format.FontEastAsia, format.FontComplexScript, fontStyle),
            Size = size,
            FontStyle = fontStyle,
            Language = format.Language,
            Color = format.TextColor,
            Background = background,
            Decoration = lines == TextDecorationLines.None ? null : new TextDecoration
            {
                Lines = lines,
                Style = decorationStyle,
                Color = format.UnderlineColor.Kind == DocumentColorKind.Auto ? null : format.UnderlineColor.Resolve(theme, format.TextColor),
            },
            LetterSpacing = format.Spacing + GridSpacing(paragraph) is var spacing && spacing != 0 ? (float)spacing : null,
            WordSpacing = format.WordSpacing == 0 ? null : (float)format.WordSpacing,
            BaselineShift = shift == 0 ? null : shift,
            Emphasis = format.Emphasis == EmphasisMark.None ? null : Emphasis(format.Emphasis),
            CombineUpright = format.CombineUpright ? TextCombine.All : null,

            // Word kerns only text at or above the run's kerning size (w:kern), and sets no standard ligatures by default;
            // the run's own features come after, so they win, unless Word's enableOpenTypeFeatures is off.
            Features = WithOwn(format.Kerning > 0 && size >= format.Kerning ? NoLigatures : NoKerningNoLigatures,
                document.Settings.WordCompatibility.EnableOpenTypeFeatures ? format.Features : FontFeatures.None),
        };
    }

    /// <summary>
    /// A ruby's annotation over the text from <paramref name="start"/>: Word's size (<c>w:hps</c>) and raise (<c>w:hpsRaise</c>,
    /// which Egami takes less the ruby's size, as the gap above the base), alignment, and the fonts, weight, slant and colour
    /// its text format sets over its base's.
    /// </summary>
    private RubyAnnotation Annotation(Ruby ruby, int start, int length)
    {
        float? size = ruby.FontSize is double s ? (float)s : null;
        float? offset = ruby.Raise is double raise && size is float rubySize ? Math.Max(0, (float)raise - rubySize) : null;
        TextStyle? style = size is null ? null : new TextStyle { Size = size };
        RunFormat own = ruby.TextFormat;
        if (!own.IsEmpty && ruby.Runs.FirstOrDefault()?.GetEffectiveFormat() is { } under)
        {
            bool fonts = own.FontAscii is not null || own.FontEastAsia is not null || own.FontComplexScript is not null;
            bool shape = own.Bold is not null || own.Italic is not null;
            FontStyle fontStyle = new(Weight: (own.Bold ?? under.Bold) ? 700 : 400, Slant: (own.Italic ?? under.Italic) ? FontSlant.Italic : FontSlant.Upright);
            style = new TextStyle
            {
                Size = size,
                FontFamilies = fonts || shape ? Families(own.FontAscii ?? under.FontAscii, own.FontEastAsia ?? under.FontEastAsia, own.FontComplexScript ?? under.FontComplexScript, fontStyle) : null,
                FontStyle = shape ? fontStyle : null,
                Color = own.Color is { Kind: not DocumentColorKind.Auto } color ? color.Resolve(document.Theme, default) : null,
            };
        }

        return new RubyAnnotation(start, length, ruby.Text)
        {
            Style = style,
            Position = ruby.Position == RubyPosition.Under ? EgamiRubyPosition.Under : EgamiRubyPosition.Over,
            Align = ruby.Alignment switch
            {
                RubyAlignment.DistributeLetter => RubyAlign.SpaceBetween,
                RubyAlignment.DistributeSpace => RubyAlign.SpaceAround,
                RubyAlignment.Left => RubyAlign.Start,
                RubyAlignment.Right or RubyAlignment.RightVertical => RubyAlign.End,
                _ => RubyAlign.Center,
            },
            Offset = offset,
        };
    }

    /// <summary>Word's emphasis marks as Egami draws them: filled dots, sesame marks or open circles.</summary>
    private static TextEmphasis? Emphasis(EmphasisMark mark) => mark switch
    {
        EmphasisMark.Dot => DotEmphasis,
        EmphasisMark.Comma => SesameEmphasis,
        EmphasisMark.Circle => CircleEmphasis,
        EmphasisMark.UnderDot => UnderDotEmphasis,
        _ => null,
    };

    private static readonly TextEmphasis DotEmphasis = new() { Mark = EgamiEmphasisMark.Dot, Filled = true };
    private static readonly TextEmphasis SesameEmphasis = new() { Mark = EgamiEmphasisMark.Sesame, Filled = true };
    private static readonly TextEmphasis CircleEmphasis = new() { Mark = EgamiEmphasisMark.Circle, Filled = false };
    private static readonly TextEmphasis UnderDotEmphasis = new() { Mark = EgamiEmphasisMark.Dot, Filled = true, Position = EmphasisPosition.Under };

    /// <summary>Ruby as Word lays it out: the base spreads to a wider ruby, which never hangs over the characters beside it.</summary>
    private static readonly RubyOptions WordRuby = new() { Overhang = RubyOverhang.None };

    /// <summary>How far default tab stops are laid out: past the widest page Word allows (22 inches).</summary>
    private const double DefaultStopsReach = 1584;

    private const double LeastDefaultTabStop = 1;

    /// <summary>
    /// The default tab stops alone, by the interval and box edge they were made for, shared by paragraphs with no stops of
    /// their own.
    /// </summary>
    private readonly Dictionary<(double Interval, double Origin), List<EgamiTab>> defaultTabs = [];

    /// <summary>How many of those lists are kept: a document has a few indents, and more are made again.</summary>
    private const int MaxDefaultTabLists = 64;

    private static readonly FontFeature[] NoLigatures = [FontFeature.Parse("liga=0"), FontFeature.Parse("clig=0")];

    /// <summary>The default features with the run's own added after them.</summary>
    private static FontFeature[] WithOwn(FontFeature[] defaults, FontFeatures own)
    {
        if (own.Count == 0)
        {
            return defaults;
        }

        FontFeature[] all = new FontFeature[defaults.Length + own.Count];
        defaults.CopyTo(all, 0);
        for (int i = 0; i < own.Count; i++)
        {
            all[defaults.Length + i] = FontFeature.Parse(own[i].Tag.TrimEnd() + "=" + own[i].Value.ToString(CultureInfo.InvariantCulture));
        }

        return all;
    }

    private static readonly FontFeature[] NoKerningNoLigatures = [FontFeature.Parse("kern=0"), .. NoLigatures];

    /// <summary>
    /// Egami's paragraph, shaped. Egami's shaping buffer is reused per thread and keeps the length limit its last text set
    /// (256 times its length, at least 65536) while it loads the next, so a run longer than that throws its internal
    /// LayoutLimitException. Shaping a text 1/200 of the length first raises the limit, and the second attempt goes through
    /// (an Egami follow-up: the limit should be reset before loading).
    /// </summary>
    internal static EgamiParagraph CreateShaped(RichText rich, EgamiParagraphStyle style)
    {
        try
        {
            return EgamiParagraph.Create(rich, style);
        }
        catch (Exception e) when (e.GetType().Name == "LayoutLimitException")
        {
            if (SubstituteFonts.Collection.Match("Liberation Sans", default) is { } match)
            {
                _ = TextShaper.Shape(new string('x', (rich.Text.Length / 200) + 1), new Font(match.Typeface, 10));
            }

            return EgamiParagraph.Create(rich, style);
        }
    }

    /// <summary>The style of a paragraph's mark: its style's run formatting with the mark's own over it.</summary>
    public TextStyle MarkStyle(Paragraph paragraph)
    {
        // The mark resolves like a run would at the end of the paragraph.
        Run probe = new(paragraph.Document, "");
        probe.Format.Apply(paragraph.MarkFormat);
        ResolvedRunFormat resolved = FormatResolver.ResolveRunIn(probe, paragraph);
        return Style(null, resolved) with { };
    }

    private Font MarkFont(Paragraph paragraph)
    {
        Run probe = new(paragraph.Document, "");
        probe.Format.Apply(paragraph.MarkFormat);
        ResolvedRunFormat format = FormatResolver.ResolveRunIn(probe, paragraph);
        FontStyle fontStyle = new(Weight: format.Bold ? 700 : 400, Slant: format.Italic ? FontSlant.Italic : FontSlant.Upright);
        return new Font(fonts.Resolve(format.FontAscii, fontStyle).Typeface, (float)Math.Max(1, format.Size));
    }

    private static double MarkSize(Paragraph paragraph)
    {
        Run probe = new(paragraph.Document, "");
        probe.Format.Apply(paragraph.MarkFormat);
        return FormatResolver.ResolveRunIn(probe, paragraph).Size;
    }

    private TextStyle LabelStyle(Paragraph paragraph, ListLabel label)
    {
        // The label takes the mark's formatting with the list level's run formatting over it.
        Run probe = new(paragraph.Document, "");
        probe.Format.Apply(paragraph.MarkFormat);
        probe.Format.Apply(label.Format.RunFormat);
        return Style(paragraph, FormatResolver.ResolveRunIn(probe, paragraph));
    }

    /// <summary>What <see cref="Families"/> caches by: the three font names (compared without case) and the weight and slant.</summary>
    private readonly record struct FamilyKey(string Ascii, string EastAsia, string Complex, int Weight, FontSlant Slant);

    private sealed class FamilyKeyComparer : IEqualityComparer<FamilyKey>
    {
        public static FamilyKeyComparer Instance { get; } = new();

        public bool Equals(FamilyKey x, FamilyKey y) =>
            x.Weight == y.Weight && x.Slant == y.Slant
            && string.Equals(x.Ascii, y.Ascii, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.EastAsia, y.EastAsia, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Complex, y.Complex, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(FamilyKey key)
        {
            HashCode hash = new();
            hash.Add(key.Ascii, StringComparer.OrdinalIgnoreCase);
            hash.Add(key.EastAsia, StringComparer.OrdinalIgnoreCase);
            hash.Add(key.Complex, StringComparer.OrdinalIgnoreCase);
            hash.Add(key.Weight);
            hash.Add(key.Slant);
            return hash.ToHashCode();
        }
    }

    private IReadOnlyList<FontFamily> Families(string ascii, string eastAsia, string complex, FontStyle style)
    {
        FamilyKey key = new(ascii, eastAsia, complex, style.Weight, style.Slant);
        if (!families.TryGetValue(key, out IReadOnlyList<FontFamily>? list))
        {
            List<FontFamily> result = [];
            foreach (string name in (ReadOnlySpan<string>)[ascii, eastAsia, complex])
            {
                if (fonts.ResolveFamily(name, style) is { } family && !result.Contains(family))
                {
                    result.Add(family);
                }
            }

            if (result.Count == 0 && fonts.ResolveFamily("Liberation Sans", style) is { } fallback)
            {
                result.Add(fallback);
            }

            list = result;
            families[key] = list;
        }

        return list;
    }

    /// <summary>
    /// The languages of the paragraph's words that <see cref="Dictionaries"/> has no hyphenator for, each once, or null when
    /// it has one for every language (text with no language is not hyphenated and not counted).
    /// </summary>
    /// <summary>A symbol font's characters as they are drawn: mapped to Unicode, unless an installed font draws them itself.</summary>
    private string Symbols(string text, string font) =>
        SymbolFonts.Map(text, font, SymbolFonts.KeepsOwnGlyphs(font) ? fonts.FaceOf(font) : null);

    private List<string>? MissingDictionaries(RichText rich, int labelLength)
    {
        List<string>? missing = null;
        string text = rich.Text;
        foreach (StyleSpan span in rich.Spans)
        {
            if (span.End <= labelLength || span.Style.Language is not { Length: > 0 } language
                || (missing is not null && missing.Contains(language, StringComparer.OrdinalIgnoreCase))
                || !text.AsSpan(Math.Max(span.Start, labelLength), span.End - Math.Max(span.Start, labelLength)).ContainsAnyExcept(NotWords)
                || dictionaries!.TryGet(language, out _))
            {
                continue;
            }

            (missing ??= []).Add(language);
        }

        return missing;
    }

    /// <summary>Text with no word to hyphenate: spaces, tabs, digits and common punctuation.</summary>
    private static readonly System.Buffers.SearchValues<char> NotWords = System.Buffers.SearchValues.Create(" 	 ​0123456789.,;:!?-()[]\"'–—‘’“”");

    /// <summary>
    /// The document's hyphenation settings as Egami's options, made again when the settings change; with
    /// <paramref name="noZone"/>, without the hyphenation zone. Word 2013 and later hyphenate justified lines whose spaces
    /// shrink (<see cref="WordCompatibility.ShrinkJustifiedSpaces"/>) whatever room the line leaves: its PDFs of justified
    /// German, English and Norwegian prose hyphenate lines that leave as little as 11 points of an 18-point zone.
    /// </summary>
    private HyphenationOptions HyphenationOf(DocumentSettings settings, bool noZone = false)
    {
        if (noZone)
        {
            if (hyphenationNoZone is { } zoneless && zoneless.Version == document.FormattingVersion)
            {
                return zoneless.Options;
            }

            HyphenationOptions without = HyphenationOf(settings) with { Zone = 0 };
            hyphenationNoZone = (document.FormattingVersion, without);
            return without;
        }

        if (hyphenation is { } made && made.Version == document.FormattingVersion)
        {
            return made.Options;
        }

        HyphenationOptions options = new()
        {
            Dictionaries = dictionaries!,
            MaxConsecutiveLines = settings.ConsecutiveHyphenLimit,
            Zone = (float)settings.HyphenationZone,
            HyphenateCapitalized = settings.HyphenateCapitals,

            // Word carries at least three letters to the next line, whatever the language's patterns allow (its PDFs of
            // German and Norwegian prose never break before a last syllable of two letters, as "Anla-ge"); the letters kept
            // before the hyphen are the dictionary's, two in every language Word was checked in.
            MinAfter = 3,
        };
        hyphenation = (document.FormattingVersion, options);
        return options;
    }

    /// <summary>The document's hyphenation options with a paragraph's own limits (CSS hyphenate-limit-chars), when it has any.</summary>
    private static HyphenationOptions WithLimits(HyphenationOptions options, ResolvedParagraphFormat format)
    {
        if (format.HyphenationMinWordLength is null && format.HyphenationMinBefore is null && format.HyphenationMinAfter is null)
        {
            return options;
        }

        return options with
        {
            MinWordLength = format.HyphenationMinWordLength ?? options.MinWordLength,
            MinBefore = format.HyphenationMinBefore is int before ? Math.Min(before, 255) : options.MinBefore,
            MinAfter = format.HyphenationMinAfter is int after ? Math.Min(after, 255) : options.MinAfter,
        };
    }

    /// <summary>The leaders of the stops the text layout tabs to, or null when the paragraph's stops have none.</summary>
    private static (float Position, TabLeader Leader)[]? LeadersOf(ResolvedParagraphFormat format, EgamiParagraphStyle style)
    {
        if (style.TabStops is not { } stops || !format.TabStops.Any(s => s.Leader != TabLeader.None && s.Alignment is not (TabAlignment.Clear or TabAlignment.Bar)))
        {
            return null;
        }

        double lineStart = format.LeftIndent + (format.Bidi ? format.FirstLineIndent : Math.Min(0, format.FirstLineIndent));
        var leaders = new (float Position, TabLeader Leader)[stops.Count];
        for (int i = 0; i < stops.Count; i++)
        {
            float position = stops[i].Position;
            TabLeader leader = TabLeader.None;
            foreach (TabStop stop in format.TabStops)
            {
                if (stop.Alignment is not (TabAlignment.Clear or TabAlignment.Bar) && Math.Abs(stop.Position - lineStart - position) < 0.01)
                {
                    leader = stop.Leader;
                }
            }

            leaders[i] = (position, leader);
        }

        return leaders;
    }

    /// <summary>
    /// The language whose line breaking rules the paragraph follows: its mark's East Asian language (Word's
    /// <c>w:lang w:eastAsia</c>), so Chinese and Japanese text breaks by those languages' rules, as Word's kinsoku does. Only
    /// a paragraph with Chinese or Japanese characters gets one: the rules also let some dashes start a line, which Word keeps
    /// for East Asian text.
    /// </summary>
    private static string? BreakLanguage(Paragraph paragraph, string text)
    {
        if (text.AsSpan().IndexOfAnyInRange('\u3040', '\u9FFF') < 0 && text.AsSpan().IndexOfAnyInRange('\uF900', '\uFAFF') < 0
            && text.AsSpan().IndexOfAnyInRange('\uFF01', '\uFF64') < 0)
        {
            return null;
        }

        Run probe = new(paragraph.Document, "");
        probe.Format.Apply(paragraph.MarkFormat);
        return FormatResolver.ResolveRunIn(probe, paragraph).LanguageEastAsia;
    }

    private EgamiParagraphStyle ParagraphStyleOf(ResolvedParagraphFormat format, TextStyle? defaultStyle, bool labelled = false, string? breakLanguage = null, float? spaceShrink = null)
    {
        // Tab stops are measured from the box's start edge, which is the left indent (less a first line that hangs out past it).
        // A right-to-left paragraph has no text indent: its lines start at the first line's start.
        double lineStart = format.LeftIndent + (format.Bidi ? format.FirstLineIndent : Math.Min(0, format.FirstLineIndent));
        List<EgamiTab> tabs = [];
        foreach (TabStop stop in format.TabStops)
        {
            if (stop.Alignment is TabAlignment.Clear or TabAlignment.Bar)
            {
                continue;
            }

            float position = (float)(stop.Position - lineStart);
            if (position > 0)
            {
                tabs.Add(new EgamiTab(position, stop.Alignment switch
                {
                    TabAlignment.Center => EgamiTabAlignment.Center,
                    TabAlignment.Right => EgamiTabAlignment.End,
                    TabAlignment.Decimal => EgamiTabAlignment.Decimal,
                    _ => EgamiTabAlignment.Start,
                }));
            }
        }

        // A hanging indent is a tab stop of its own in Word: the first tab after a list label reaches the text indent, unless
        // Word's doNotUseIndentAsNumberingTabStop sends a label's tab on to the next stop.
        if (format.FirstLineIndent < 0 && !(labelled && document.Settings.WordCompatibility.DoNotUseIndentAsNumberingTabStop) && -format.FirstLineIndent is double hanging && !tabs.Exists(t => Math.Abs(t.Position - hanging) < 0.01))
        {
            tabs.Add(new EgamiTab((float)hanging));
        }

        tabs.Sort((a, b) => a.Position.CompareTo(b.Position));

        // Word's default stops every DefaultTabStop points after the last explicit one. Egami's TabSize counts spaces of the
        // default font (CSS tab-size), so the stops are given explicitly, as far as any page reaches.
        // At least a point apart, however small the file says: finer stops add nothing to see and there is one for each.
        double interval = document.Settings.DefaultTabStop > 0 ? Math.Max(document.Settings.DefaultTabStop, LeastDefaultTabStop) : 36;
        // Word counts them from the margin, whatever the indent; elsewhere (CSS's tab-size) they count from the box's edge.
        double origin = !format.Bidi && document.Settings.WordCompatibility.SpacesLikeWord ? lineStart : 0;
        IReadOnlyList<EgamiTab> stops = tabs;
        if (tabs.Count == 0 && defaultTabs.TryGetValue((interval, origin), out List<EgamiTab>? shared))
        {
            // Most paragraphs have only the default stops; those with one box edge share a list.
            stops = shared;
        }
        else
        {
            bool onlyDefaults = tabs.Count == 0;
            double after = tabs.Count > 0 ? tabs[^1].Position : 0;
            // Nor from further before the margin than they reach after it, however far out an indent is.
            double from = Math.Clamp(origin + after, -DefaultStopsReach, DefaultStopsReach);
            for (double stop = (Math.Floor(from / interval) + 1) * interval; stop <= DefaultStopsReach; stop += interval)
            {
                if (stop - origin > 0.01)
                {
                    tabs.Add(new EgamiTab((float)(stop - origin)));
                }
            }

            if (onlyDefaults && defaultTabs.Count < MaxDefaultTabLists)
            {
                defaultTabs[(interval, origin)] = tabs;
            }
        }

        bool autoHyphens = dictionaries is not null && document.Settings.AutoHyphenation && !format.SuppressAutoHyphens;
        bool wordJustified = document.Settings.WordCompatibility.JustifiesLikeWord && format.Alignment is ParagraphAlignment.Justify or ParagraphAlignment.Distribute;
        bool shrinks = format.Alignment is ParagraphAlignment.Justify or ParagraphAlignment.Distribute
            && document.Settings.WordCompatibility.ShrinkJustifiedSpaces;
        return new EgamiParagraphStyle
        {
            DefaultStyle = defaultStyle ?? new TextStyle(),
            Direction = format.Bidi ? EgamiTextDirection.RightToLeft : EgamiTextDirection.LeftToRight,
            Align = format.Alignment switch
            {
                ParagraphAlignment.Center => TextAlign.Center,
                ParagraphAlignment.Right => TextAlign.End,
                ParagraphAlignment.Justify or ParagraphAlignment.Distribute => TextAlign.Justify,
                _ => TextAlign.Start,
            },
            AlignLast = format.Alignment == ParagraphAlignment.Distribute ? TextAlignLast.Justify : TextAlignLast.Auto,
            // Word stretches the line before a manual line break (the break's character says which, see Build) and never a
            // no-break space.
            JustifyLineBreaks = wordJustified,
            StretchNoBreakSpaces = !wordJustified,
            Justify = format.Alignment == ParagraphAlignment.Justify && format.Kashida != KashidaLevel.None ? TextJustify.Kashida : TextJustify.Auto,
            // Word 2013 and later fit one more word on a justified line when its spaces can shrink to take it.
            SpaceShrink = shrinks ? spaceShrink ?? 0.25f : 0,
            Kashida = format.Kashida switch
            {
                KashidaLevel.Low => EgamiKashidaLevel.Low,
                KashidaLevel.High => EgamiKashidaLevel.High,
                _ => EgamiKashidaLevel.Medium,
            },
            TabSize = (float)interval,
            TabStops = stops,
            // A first line indent indents the first line, a hanging one every line after it; Egami takes it off the line's room.
            TextIndent = format.Bidi ? default : format.FirstLineIndent switch
            {
                > 0 => new TextIndent((float)format.FirstLineIndent),
                < 0 => new TextIndent((float)-format.FirstLineIndent, Hanging: true),
                _ => default,
            },
            // An optional hyphen (U+00AD: Word's w:softHyphen, RTF's \-, DOC's 0x1F) that ends a line shows as a hyphen-minus, as
            // Word 16 draws it; LibreOffice and browsers draw one there too.
            Hyphen = format.HyphenCharacter ?? "-",

            // Word hyphenates automatically where the settings ask for it and the paragraph does not suppress it, with the
            // settings' limit of lines in a row, zone and capitals switch.
            Hyphens = autoHyphens ? Hyphens.Auto : Hyphens.Manual,
            Hyphenation = autoHyphens ? WithLimits(HyphenationOf(document.Settings, noZone: shrinks), format) : null,
            LineFill = format.LineFill ?? lineFill,
            Fallback = fonts.Fallback,
            Ruby = WordRuby,
            MaxLines = format.MaxLines > 0 ? format.MaxLines : null,
            Ellipsis = format.MaxLines > 0 ? "\u2026" : null,
            LineBreaking = LineBreakingOf(format, document.Settings, breakLanguage),

            // Word's East Asian typography, in paragraphs with Chinese, Japanese or Korean text: punctuation hangs past justified
            // lines (overflowPunct), opening punctuation is trimmed at a line's start (topLinePunct) and a quarter em goes
            // between East Asian characters and Latin letters or digits (autoSpaceDE, autoSpaceDN).
            HangingPunctuation = breakLanguage is not null && format.OverflowPunctuation && format.Alignment is ParagraphAlignment.Justify or ParagraphAlignment.Distribute
                ? HangingPunctuation.AllowEnd : HangingPunctuation.None,
            HangingCharacters = WordHangingCharacters,
            SpacingTrim = breakLanguage is not null && format.TopLinePunctuation ? TextSpacingTrim.TrimStart : TextSpacingTrim.SpaceAll,
            Autospace = breakLanguage is null ? TextAutospace.None
                : (format.AutoSpaceEastAsianText ? TextAutospace.IdeographAlpha : TextAutospace.None) | (format.AutoSpaceEastAsianDigits ? TextAutospace.IdeographNumeric : TextAutospace.None),
            AutospaceSize = 0.25f,
            // Word 2013 and later compress ideographic and fullwidth commas and full stops by up to half to fit a justified line
            // (characterSpacingControl); brackets keep their width. Files in older modes lay out as if uncompressed.
            PunctuationShrink = breakLanguage is not null && document.Settings.PunctuationCompression != PunctuationCompression.None
                && document.Settings.CompatibilityMode >= 15 ? 0.5f : 0,
            PunctuationShrinkCharacters = WordCompressedCharacters,
        };
    }

    /// <summary>The punctuation Word compresses on justified lines: ideographic and fullwidth commas and full stops.</summary>
    private const string WordCompressedCharacters = "\u3001\u3002\uFF0C\uFF0E";

    /// <summary>The punctuation Word lets hang past a justified line's end: ideographic and fullwidth commas and full stops and
    /// the closing corner brackets.</summary>
    private const string WordHangingCharacters = "\u3001\u3002\uFF0C\uFF0E\u300D\u300F";

    /// <summary>
    /// How a paragraph's lines break: <see cref="ResolvedParagraphFormat.WordBreak"/>, and in East Asian text
    /// (<paramref name="breakLanguage"/> set) Word's kinsoku: off, the document's custom lists for the language, or the strict
    /// rules.
    /// </summary>
    private static LineBreakOptions LineBreakingOf(ResolvedParagraphFormat format, DocumentSettings settings, string? breakLanguage)
    {
        LineBreakOptions options = format.WordBreak switch
        {
            WordBreak.BreakAll => new LineBreakOptions(EgamiWordBreak.BreakAll, OverflowWrap.Normal, LineBreakStrictness.Auto, breakLanguage),
            WordBreak.KeepAll => new LineBreakOptions(EgamiWordBreak.KeepAll, OverflowWrap.Normal, LineBreakStrictness.Auto, breakLanguage),
            WordBreak.Anywhere => new LineBreakOptions(EgamiWordBreak.Normal, OverflowWrap.Anywhere, LineBreakStrictness.Auto, breakLanguage),
            _ => breakLanguage is null ? default : new LineBreakOptions(Language: breakLanguage),
        };
        if (breakLanguage is null)
        {
            return options;
        }

        if (!format.Kinsoku)
        {
            return options with { NoBreakBefore = "", NoBreakAfter = "" };
        }

        if ((settings.NoLineBreaksBefore is not null || settings.NoLineBreaksAfter is not null) && SameLanguage(settings.NoLineBreaksLanguage, breakLanguage))
        {
            return options with { NoBreakBefore = settings.NoLineBreaksBefore, NoBreakAfter = settings.NoLineBreaksAfter };
        }

        return settings.StrictFirstAndLastCharacters ? options with { Strictness = LineBreakStrictness.Strict } : options;
    }

    /// <summary>Whether a kinsoku list's language (null for any) covers a paragraph's, by primary language subtag.</summary>
    private static bool SameLanguage(string? list, string language)
    {
        if (list is null)
        {
            return true;
        }

        int a = list.IndexOf('-'), b = language.IndexOf('-');
        return list.AsSpan(0, a < 0 ? list.Length : a).Equals(language.AsSpan(0, b < 0 ? language.Length : b), StringComparison.OrdinalIgnoreCase);
    }

    internal static Rgba8 HighlightRgb(HighlightColor color)
    {
        return color switch
        {
            HighlightColor.Black => new Rgba8(0, 0, 0, 255),
            HighlightColor.Blue => new Rgba8(0, 0, 255, 255),
            HighlightColor.Cyan => new Rgba8(0, 255, 255, 255),
            HighlightColor.Green => new Rgba8(0, 255, 0, 255),
            HighlightColor.Magenta => new Rgba8(255, 0, 255, 255),
            HighlightColor.Red => new Rgba8(255, 0, 0, 255),
            HighlightColor.White => new Rgba8(255, 255, 255, 255),
            HighlightColor.DarkBlue => new Rgba8(0, 0, 128, 255),
            HighlightColor.DarkCyan => new Rgba8(0, 128, 128, 255),
            HighlightColor.DarkGreen => new Rgba8(0, 128, 0, 255),
            HighlightColor.DarkMagenta => new Rgba8(128, 0, 128, 255),
            HighlightColor.DarkRed => new Rgba8(128, 0, 0, 255),
            HighlightColor.DarkYellow => new Rgba8(128, 128, 0, 255),
            HighlightColor.DarkGray => new Rgba8(128, 128, 128, 255),
            HighlightColor.LightGray => new Rgba8(192, 192, 192, 255),
            _ => new Rgba8(255, 255, 0, 255),
        };
    }
}
