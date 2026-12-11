namespace Egap.Documents;

/// <summary>
/// Word's compatibility options that change how Egap lays a document out, one named flag each (Word's <c>w:compat</c>
/// settings). A flag's value is the one the file or code set, else the default for the document's
/// <see cref="DocumentSettings.CompatibilityMode"/>, so changing the mode changes every flag nobody set. Word's other
/// compatibility options are read too, kept for round trips and listed in <see cref="OtherSettings"/>.
/// </summary>
/// <remarks>
/// A new document has Word 2013's settings: <see cref="OverrideTableStyleFontSizeAndJustification"/> and
/// <see cref="EnableOpenTypeFeatures"/> and <see cref="DoNotFlipMirrorIndents"/> on, and Word's
/// <c>differentiateMultirowTableHeaders</c> in <see cref="OtherSettings"/>. A DOCX file's flags are what its settings part says; a flag the file does not
/// set is off, as ECMA-376 and Word's own extensions define it.
/// </remarks>
public sealed class WordCompatibility
{
    /// <summary>The flags, each with its name in DOCX and whether that name is a <c>w:compatSetting</c> (else a <c>w:compat</c> child).</summary>
    internal static readonly (string Name, bool IsSetting)[] Flags =
    [
        ("allowSpaceOfSameStyleInTable", false),
        ("doNotUseIndentAsNumberingTabStop", false),
        ("splitPgBreakAndParaMark", false),
        ("doNotBreakWrappedTables", false),
        ("overrideTableStyleFontSizeAndJustification", true),
        ("enableOpenTypeFeatures", true),
        ("allowTextAfterFloatingTableBreak", true),
        ("", false),
        ("", false),
        ("doNotExpandShiftReturn", false),
        ("doNotUseHTMLParagraphAutoSpacing", false),
        ("doNotVertAlignInTxbx", false),
        ("underlineTabInNumList", false),
        ("adjustLineHeightInTable", false),
        ("ulTrailSpace", false),
        ("doNotFlipMirrorIndents", true),
        ("useWord2013TrackBottomHyphenation", true),
        ("allowHyphenationAtTrackBottom", true),
    ];

    internal const int AllowSpaceOfSameStyleInTableId = 0;
    internal const int DoNotUseIndentAsNumberingTabStopId = 1;
    internal const int SplitPageBreakAndParagraphMarkId = 2;
    internal const int DoNotBreakWrappedTablesId = 3;
    internal const int OverrideTableStyleFontSizeAndJustificationId = 4;
    internal const int EnableOpenTypeFeaturesId = 5;
    internal const int AllowTextAfterFloatingTableBreakId = 6;
    internal const int TableIndentFromCellTextId = 7;
    internal const int ShrinkJustifiedSpacesId = 8;
    internal const int DoNotExpandShiftReturnId = 9;
    internal const int DoNotUseHtmlParagraphAutoSpacingId = 10;
    internal const int DoNotVerticallyAlignInTextBoxId = 11;
    internal const int UnderlineTabInNumberedListId = 12;
    internal const int AdjustLineHeightInTableId = 13;
    internal const int UnderlineTrailingSpacesId = 14;
    internal const int DoNotFlipMirrorIndentsId = 15;
    internal const int UseWord2013TrackBottomHyphenationId = 16;
    internal const int AllowHyphenationAtTrackBottomId = 17;

    private readonly DocumentSettings settings;
    private readonly Document document;
    private readonly bool?[] explicitValues = new bool?[Flags.Length];
    private readonly Dictionary<string, string> other = new(StringComparer.Ordinal);

    internal WordCompatibility(DocumentSettings settings, Document document)
    {
        this.settings = settings;
        this.document = document;
        explicitValues[OverrideTableStyleFontSizeAndJustificationId] = true;
        explicitValues[EnableOpenTypeFeaturesId] = true;
        explicitValues[DoNotFlipMirrorIndentsId] = true;
        other["differentiateMultirowTableHeaders"] = "1";
    }

    /// <summary>
    /// Contextual spacing (<see cref="ParagraphFormat.ContextualSpacing"/>) is ignored in table cells, so paragraphs of the
    /// same style there keep their space (Word's <c>allowSpaceOfSameStyleInTable</c>).
    /// </summary>
    public bool AllowSpaceOfSameStyleInTable
    {
        get => Get(AllowSpaceOfSameStyleInTableId);
        set => Set(AllowSpaceOfSameStyleInTableId, value);
    }

    /// <summary>
    /// A hanging indent is not a tab stop for the tab after a list label, which then goes to the next tab stop
    /// (Word's <c>doNotUseIndentAsNumberingTabStop</c>).
    /// </summary>
    public bool DoNotUseIndentAsNumberingTabStop
    {
        get => Get(DoNotUseIndentAsNumberingTabStopId);
        set => Set(DoNotUseIndentAsNumberingTabStopId, value);
    }

    /// <summary>
    /// The paragraph mark after a page break that ends a paragraph moves to the next page and takes a line there, as before
    /// Word 2013 (Word's <c>splitPgBreakAndParaMark</c>).
    /// </summary>
    public bool SplitPageBreakAndParagraphMark
    {
        get => Get(SplitPageBreakAndParagraphMarkId);
        set => Set(SplitPageBreakAndParagraphMarkId, value);
    }

    /// <summary>A floating table is kept on one page instead of continuing on the next (Word's <c>doNotBreakWrappedTables</c>).</summary>
    public bool DoNotBreakWrappedTables
    {
        get => Get(DoNotBreakWrappedTablesId);
        set => Set(DoNotBreakWrappedTablesId, value);
    }

    /// <summary>
    /// A table style's font size and alignment win over the default paragraph style's, as the style hierarchy says. When off,
    /// as in files older than Word 2010, a default paragraph style of 11 or 12 points leaves table text at the table style's
    /// size, and a left-aligned default paragraph style leaves it at the table style's alignment (Word's
    /// <c>overrideTableStyleFontSizeAndJustification</c>).
    /// </summary>
    public bool OverrideTableStyleFontSizeAndJustification
    {
        get => Get(OverrideTableStyleFontSizeAndJustificationId);
        set => Set(OverrideTableStyleFontSizeAndJustificationId, value);
    }

    /// <summary>
    /// The OpenType features runs ask for (<see cref="RunFormat.Features"/>: ligatures, contextual alternates, stylistic
    /// sets, number forms and spacing) are used. When off, as in files older than Word 2010, text is shaped without them
    /// (Word's <c>enableOpenTypeFeatures</c>); kerning (<see cref="RunFormat.Kerning"/>) still applies.
    /// </summary>
    public bool EnableOpenTypeFeatures
    {
        get => Get(EnableOpenTypeFeaturesId);
        set => Set(EnableOpenTypeFeaturesId, value);
    }

    /// <summary>Text may follow a floating table on the page where the table breaks (Word's <c>allowTextAfterFloatingTableBreak</c>).</summary>
    public bool AllowTextAfterFloatingTableBreak
    {
        get => Get(AllowTextAfterFloatingTableBreakId);
        set => Set(AllowTextAfterFloatingTableBreakId, value);
    }

    /// <summary>
    /// A left-aligned table's indent is measured to its first cell's text, so the table's edge sits the cell's left margin
    /// further left, and a right-aligned table's last cell's text ends at the right edge, the table its right margin further
    /// right; a table in a cell does not move. Word has no setting of its own for this: it is on below compatibility mode 15
    /// (Word 2013), and a value set here is not saved to DOCX.
    /// </summary>
    public bool TableIndentFromCellText
    {
        get => Get(TableIndentFromCellTextId);
        set => Set(TableIndentFromCellTextId, value);
    }

    /// <summary>
    /// A justified line takes one more word when its spaces can shrink to fit it, as Word 2013 and later lay justified
    /// paragraphs out: by up to a quarter of their width in all, and each by no more than half of what it would stretch had the
    /// line ended a word earlier. Such lines are hyphenated whatever room they leave, without
    /// <see cref="DocumentSettings.HyphenationZone"/>, as Word does. When off, as in Word 2010 and older, justified lines only
    /// stretch. Word has no setting of its
    /// own for this: it is on in compatibility mode 15 (Word 2013) and off below, and a value set here is not saved to DOCX.
    /// Documents read from ODT, HTML and Markdown have it off, as their own applications only stretch justified lines.
    /// </summary>
    public bool ShrinkJustifiedSpaces
    {
        get => Get(ShrinkJustifiedSpacesId);
        set => Set(ShrinkJustifiedSpacesId, value);
    }

    /// <summary>
    /// In a justified paragraph, the line before a manual line break (Shift+Enter, <see cref="BreakKind.Line"/>) or before a
    /// display equation is laid out like the paragraph's last line, at the start, instead of stretching to the width like a
    /// wrapped line (Word's <c>doNotExpandShiftReturn</c>). Off by default, also in new documents, as in Word. Page and column
    /// breaks do not follow it: in compatibility mode 15 (Word 2013) the line before them is laid out like a last line, below
    /// mode 15 it stretches. Distributed paragraphs stretch every line either way. DOC and RTF files store the setting the
    /// other way round (<c>fExpShRtn</c>, <c>\expshrtn</c>), so an RTF file without <c>\expshrtn</c> has it on, as Word reads
    /// it. Documents read from ODT, HTML, EPUB and Markdown lay lines before a break out like last lines, as their own
    /// applications do.
    /// </summary>
    public bool DoNotExpandShiftReturn
    {
        get => Get(DoNotExpandShiftReturnId);
        set => Set(DoNotExpandShiftReturnId, value);
    }

    /// <summary>
    /// Space before and after paragraphs adds up, and automatic spacing (<see cref="ParagraphFormat.SpaceBeforeAuto"/>,
    /// <see cref="ParagraphFormat.SpaceAfterAuto"/>) is a fixed 5 points before and 10 points after (Word's
    /// <c>doNotUseHTMLParagraphAutoSpacing</c>). Off by default, also in new documents, as in Word: then the space between two
    /// paragraphs is the larger of the first one's space after and the second one's space before, and automatic spacing
    /// follows HTML, as Word lays it out: 14 points, none between paragraphs of one list, before the first paragraph of the
    /// document, a header, a note or a text box, or at the top and bottom of a table cell. DOC files keep Word's default; an
    /// RTF file without <c>\htmautsp</c> has it on. Documents read from ODT, HTML, EPUB and Markdown keep their own spacing,
    /// which adds up.
    /// </summary>
    public bool DoNotUseHtmlParagraphAutoSpacing
    {
        get => Get(DoNotUseHtmlParagraphAutoSpacingId);
        set => Set(DoNotUseHtmlParagraphAutoSpacingId, value);
    }

    /// <summary>
    /// A text box's text is laid out from the top whatever its <see cref="Shape.TextVerticalAlignment"/> says, as Word does under
    /// its <c>doNotVertAlignInTxbx</c>. Off by default, so centred and bottom text boxes place their text as set. RTF stores it
    /// as <c>\notvatxbx</c>.
    /// </summary>
    public bool DoNotVerticallyAlignInTextBox
    {
        get => Get(DoNotVerticallyAlignInTextBoxId);
        set => Set(DoNotVerticallyAlignInTextBoxId, value);
    }

    /// <summary>
    /// The tab after an underlined list label is underlined too, as Word does under its <c>underlineTabInNumList</c>. Off by
    /// default: Word underlines the label's own text and leaves the tab's space after it plain.
    /// </summary>
    public bool UnderlineTabInNumberedList
    {
        get => Get(UnderlineTabInNumberedListId);
        set => Set(UnderlineTabInNumberedListId, value);
    }

    /// <summary>
    /// Lines in table cells snap to the section's document grid (<see cref="PageSetup.DocumentGrid"/>) as the body's lines do
    /// (Word's <c>adjustLineHeightInTable</c>). Off by default: Word lays a cell's lines out at their own height.
    /// </summary>
    public bool AdjustLineHeightInTable
    {
        get => Get(AdjustLineHeightInTableId);
        set => Set(AdjustLineHeightInTableId, value);
    }

    /// <summary>
    /// An underline runs on over the spaces at the end of a line (Word's <c>ulTrailSpace</c>). Off by default: Word ends the
    /// underline at a line's last character before its trailing spaces; a no-break space at the end stays underlined.
    /// </summary>
    public bool UnderlineTrailingSpaces
    {
        get => Get(UnderlineTrailingSpacesId);
        set => Set(UnderlineTrailingSpacesId, value);
    }

    /// <summary>
    /// Mirrored indents (<see cref="ParagraphFormat.MirrorIndents"/>) are inside and outside indents the way Word 2013 and later
    /// lay them out: on even pages the left and right indents swap, so the left indent is the inside one (Word's
    /// <c>doNotFlipMirrorIndents</c>). When off, below compatibility mode 15 (Word 2013), the indents swap on odd pages instead,
    /// as older Word versions lay them out; in mode 15 they swap on even pages either way. New documents have it on, as Word
    /// writes it.
    /// </summary>
    public bool DoNotFlipMirrorIndents
    {
        get => Get(DoNotFlipMirrorIndentsId);
        set => Set(DoNotFlipMirrorIndentsId, value);
    }

    /// <summary>
    /// In compatibility mode 15 (Word 2013), a line that ends in an automatic hyphen does not end a page or column: the whole
    /// line moves on to the next one, as Word 2013 and later lay it out (Word's <c>useWord2013TrackBottomHyphenation</c>). When
    /// off, the hyphenated word moves on and the rest of the line stays, re-broken without the hyphen. On when the file does not
    /// say, as Word reads it. <see cref="AllowHyphenationAtTrackBottom"/> turns the rule off; below mode 15 Word has no such
    /// rule and hyphenates the last line like any other.
    /// </summary>
    public bool UseWord2013TrackBottomHyphenation
    {
        get => Get(UseWord2013TrackBottomHyphenationId);
        set => Set(UseWord2013TrackBottomHyphenationId, value);
    }

    /// <summary>
    /// A line that ends in an automatic hyphen may end a page or column, as Word does under its
    /// <c>allowHyphenationAtTrackBottom</c>; <see cref="UseWord2013TrackBottomHyphenation"/> then does nothing. Off by default.
    /// </summary>
    public bool AllowHyphenationAtTrackBottom
    {
        get => Get(AllowHyphenationAtTrackBottomId);
        set => Set(AllowHyphenationAtTrackBottomId, value);
    }

    /// <summary>
    /// Word's compatibility options read from the file that Egap keeps but does not act on, by name: a <c>w:compat</c>
    /// child's local name with its value (<c>1</c> when on), or a <c>w:compatSetting</c>'s name with its <c>val</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string> OtherSettings => other;

    /// <summary>Forgets every flag value the file or code set, so each flag follows <see cref="DocumentSettings.CompatibilityMode"/>.</summary>
    public void ResetToModeDefaults()
    {
        if (Array.Exists(explicitValues, v => v is not null))
        {
            Array.Clear(explicitValues);
            document.NotifyFormattingChanged("Settings.WordCompatibility");
        }
    }

    /// <summary>The value a flag has when nobody set it, for <paramref name="mode"/>.</summary>
    internal static bool ModeDefault(int id, int mode)
    {
        return id switch
        {
            TableIndentFromCellTextId => mode < 15,
            ShrinkJustifiedSpacesId => mode >= 15,
            UseWord2013TrackBottomHyphenationId => true,
            _ => false,
        };
    }

    internal bool? GetExplicit(int id) => explicitValues[id];

    /// <summary>
    /// Whether justified lines before breaks and no-break spaces follow Word (<see cref="DoNotExpandShiftReturn"/>): true but
    /// for documents the ODT, HTML, EPUB and Markdown readers make, which justify as their applications do. Not saved.
    /// </summary>
    internal bool JustifiesLikeWord { get; set; } = true;

    /// <summary>
    /// Whether paragraph spacing follows Word (<see cref="DoNotUseHtmlParagraphAutoSpacing"/>): true but for documents the ODT,
    /// HTML, EPUB and Markdown readers make, whose space before and after adds up. Not saved.
    /// </summary>
    internal bool SpacesLikeWord { get; set; } = true;

    /// <summary>
    /// Whether decorations leave out a line's trailing spaces as Word does (<see cref="UnderlineTrailingSpaces"/>): true but for
    /// documents the ODT, HTML, EPUB and Markdown readers make, whose applications decorate them. Not saved.
    /// </summary>
    internal bool DecoratesLikeWord { get; set; } = true;

    /// <summary>
    /// Whether a table's borders take room of their own as Word gives it: horizontal borders add their width to the rows, and
    /// Word 2013's layout moves a left-aligned table right by half its left border. True but for documents the XSL-FO reader
    /// makes, which gives the borders room in the cells' margins itself. Not saved.
    /// </summary>
    internal bool BordersTakeRowRoom { get; set; } = true;

    /// <summary>
    /// The left and right cell margin a table falls back to when neither its cells, its own format nor its style give one:
    /// 5.4 pt (Word's 0.08 in), but 0 for documents the DOCX reader makes, as Word lays out a file that sets none. Not saved.
    /// </summary>
    internal double DefaultCellMargin { get; set; } = 5.4;

    /// <summary>Sets what a reader found, without a change notification.</summary>
    internal void Load(bool?[] values, IEnumerable<KeyValuePair<string, string>> others)
    {
        values.CopyTo(explicitValues, 0);
        other.Clear();
        foreach ((string name, string value) in others)
        {
            other[name] = value;
        }
    }

    internal void CopyFrom(WordCompatibility source)
    {
        Load(source.explicitValues, source.other);
        JustifiesLikeWord = source.JustifiesLikeWord;
        SpacesLikeWord = source.SpacesLikeWord;
        DecoratesLikeWord = source.DecoratesLikeWord;
        BordersTakeRowRoom = source.BordersTakeRowRoom;
        DefaultCellMargin = source.DefaultCellMargin;
    }

    private bool Get(int id)
    {
        return explicitValues[id] ?? ModeDefault(id, settings.CompatibilityMode);
    }

    private void Set(int id, bool value, [System.Runtime.CompilerServices.CallerMemberName] string property = "")
    {
        if (explicitValues[id] != value)
        {
            explicitValues[id] = value;
            document.NotifyFormattingChanged(ChangeNames[id] ??= "Settings.WordCompatibility." + property);
        }
    }

    // The change names, built once each, so readers that set a flag on every document allocate nothing for it.
    private static readonly string?[] ChangeNames = new string?[Flags.Length];
}
