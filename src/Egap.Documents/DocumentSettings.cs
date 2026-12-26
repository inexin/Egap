namespace Egap.Documents;

/// <summary>
/// Document-wide settings that change layout and numbering: the default tab stop, odd and even headers, footnote and endnote
/// numbering, change tracking, automatic hyphenation and Word's compatibility mode and options. Word's other settings are kept by the DOCX reader as extension
/// data on the document.
/// </summary>
public sealed class DocumentSettings
{
    private readonly Document document;
    private double defaultTabStop = 36;
    private bool evenAndOddHeaders;
    private NumberStyle footnoteNumberStyle = NumberStyle.Decimal;
    private NumberStyle endnoteNumberStyle = NumberStyle.LowerRoman;
    private int footnoteStartAt = 1;
    private int endnoteStartAt = 1;
    private bool trackRevisions;
    private MarkupVisibility markupVisibility = MarkupVisibility.All;
    private int compatibilityMode = 15;
    private bool mirrorMargins;
    private bool gutterAtTop;
    private bool autoHyphenation;
    private int consecutiveHyphenLimit;
    private double hyphenationZone = 18;
    private bool hyphenateCapitals = true;
    private string? noLineBreaksBefore;
    private string? noLineBreaksAfter;
    private string? noLineBreaksLanguage;
    private bool strictFirstAndLastCharacters;
    private PunctuationCompression punctuationCompression;

    internal DocumentSettings(Document document)
    {
        this.document = document;
        WordCompatibility = new WordCompatibility(this, document);
    }

    /// <summary>Word's compatibility options that change layout, each a named flag that follows <see cref="CompatibilityMode"/> unless set.</summary>
    public WordCompatibility WordCompatibility { get; }

    /// <summary>The distance between default tab stops, in points (Word's default 0.5 inch). Layout puts them at least a point apart.</summary>
    public double DefaultTabStop
    {
        get => defaultTabStop;
        set => Set(ref defaultTabStop, double.IsFinite(value) && value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>Odd and even pages have their own headers and footers.</summary>
    public bool EvenAndOddHeaders
    {
        get => evenAndOddHeaders;
        set => Set(ref evenAndOddHeaders, value);
    }

    /// <summary>How footnote marks are numbered.</summary>
    public NumberStyle FootnoteNumberStyle
    {
        get => footnoteNumberStyle;
        set => Set(ref footnoteNumberStyle, Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>How endnote marks are numbered.</summary>
    public NumberStyle EndnoteNumberStyle
    {
        get => endnoteNumberStyle;
        set => Set(ref endnoteNumberStyle, Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>The first footnote number.</summary>
    public int FootnoteStartAt
    {
        get => footnoteStartAt;
        set => Set(ref footnoteStartAt, value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>The first endnote number.</summary>
    public int EndnoteStartAt
    {
        get => endnoteStartAt;
        set => Set(ref endnoteStartAt, value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>Changes are tracked (a flag for editors and writers; the model does not record changes by itself).</summary>
    public bool TrackRevisions
    {
        get => trackRevisions;
        set => Set(ref trackRevisions, value);
    }

    /// <summary>
    /// Which kinds of markup the document asks to show (Word's Show Markup choices); everything by default.
    /// <see cref="RevisionView.Markup"/> leaves out the marks of the kinds turned off.
    /// </summary>
    public MarkupVisibility MarkupVisibility
    {
        get => markupVisibility;
        set => Set(ref markupVisibility, value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>Word's compatibility mode: 15 for Word 2013 and later, 14 for 2010, 12 for 2007, 11 and below for older layouts.</summary>
    public int CompatibilityMode
    {
        get => compatibilityMode;
        set => Set(ref compatibilityMode, value is >= 0 and <= 100 ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>
    /// Facing pages: on even pages the left and right margins (and the gutter) change places, so the gutter is always on the
    /// inside.
    /// </summary>
    public bool MirrorMargins
    {
        get => mirrorMargins;
        set => Set(ref mirrorMargins, value);
    }

    /// <summary>The sections' gutter (<see cref="PageSetup.Gutter"/>) is added to the top margin instead of the left.</summary>
    public bool GutterAtTop
    {
        get => gutterAtTop;
        set => Set(ref gutterAtTop, value);
    }

    /// <summary>
    /// Words are hyphenated automatically at line ends, in paragraphs that do not suppress it
    /// (<see cref="ParagraphFormat.SuppressAutoHyphens"/>). Off by default, as in Word.
    /// </summary>
    public bool AutoHyphenation
    {
        get => autoHyphenation;
        set => Set(ref autoHyphenation, value);
    }

    /// <summary>
    /// The characters that may not start a line in East Asian text where kinsoku applies (<see cref="ParagraphFormat.Kinsoku"/>),
    /// as Word's custom kinsoku list (<c>w:noLineBreaksBefore</c>) gives them; null for the language's own rules.
    /// </summary>
    public string? NoLineBreaksBefore
    {
        get => noLineBreaksBefore;
        set => Set(ref noLineBreaksBefore, value);
    }

    /// <summary>The characters that may not end a line in East Asian text where kinsoku applies (<c>w:noLineBreaksAfter</c>);
    /// null for the language's own rules.</summary>
    public string? NoLineBreaksAfter
    {
        get => noLineBreaksAfter;
        set => Set(ref noLineBreaksAfter, value);
    }

    /// <summary>The language <see cref="NoLineBreaksBefore"/> and <see cref="NoLineBreaksAfter"/> are for, such as
    /// <c>ja-JP</c>; null for every East Asian language.</summary>
    public string? NoLineBreaksLanguage
    {
        get => noLineBreaksLanguage;
        set => Set(ref noLineBreaksLanguage, value);
    }

    /// <summary>
    /// Whether East Asian lines follow the strict kinsoku rules, which also keep small kana and the prolonged sound mark from
    /// starting a line (Word's <c>strictFirstAndLastChars</c>).
    /// </summary>
    public bool StrictFirstAndLastCharacters
    {
        get => strictFirstAndLastCharacters;
        set => Set(ref strictFirstAndLastCharacters, value);
    }

    /// <summary>
    /// How East Asian punctuation compresses: with <see cref="PunctuationCompression.Punctuation"/>, fullwidth brackets, stops,
    /// commas and middle dots give up to half their width so a justified line with Chinese, Japanese or Korean text fits more,
    /// as Word compresses them (<c>w:characterSpacingControl</c>). None by default.
    /// </summary>
    public PunctuationCompression PunctuationCompression
    {
        get => punctuationCompression;
        set => Set(ref punctuationCompression, Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>The most lines in a row that may end in an automatic hyphen; 0 (the default) sets no limit.</summary>
    public int ConsecutiveHyphenLimit
    {
        get => consecutiveHyphenLimit;
        set => Set(ref consecutiveHyphenLimit, value is >= 0 and <= short.MaxValue ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>
    /// The hyphenation zone, in points: a word is hyphenated only when the space it would leave at the line end is wider than
    /// this. Word's default is 0.25 inch (18 points). It applies to ragged lines, and to justified ones whose spaces do not shrink;
    /// with <see cref="WordCompatibility.ShrinkJustifiedSpaces"/> on, Word 2013 and later hyphenate justified lines without it.
    /// </summary>
    public double HyphenationZone
    {
        get => hyphenationZone;
        set => Set(ref hyphenationZone, double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    /// <summary>Words in capitals are hyphenated too (the default); false is Word's "do not hyphenate caps".</summary>
    public bool HyphenateCapitals
    {
        get => hyphenateCapitals;
        set => Set(ref hyphenateCapitals, value);
    }

    /// <summary>The decimal symbol formula fields read and write (Word's w:decimalSymbol), a period unless the file names another.</summary>
    internal char DecimalSymbol { get; set; } = '.';

    /// <summary>The symbol between a formula function's arguments (Word's w:listSeparator), a comma unless the file names another.</summary>
    internal char ListSeparator { get; set; } = ',';

    // Whether note numbers start again in each section, as a file may say.
    internal bool FootnotesRestartEachSection { get; set; }

    internal bool EndnotesRestartEachSection { get; set; }

    internal void CopyFrom(DocumentSettings source)
    {
        FootnotesRestartEachSection = source.FootnotesRestartEachSection;
        EndnotesRestartEachSection = source.EndnotesRestartEachSection;
        DecimalSymbol = source.DecimalSymbol;
        ListSeparator = source.ListSeparator;
        defaultTabStop = source.defaultTabStop;
        evenAndOddHeaders = source.evenAndOddHeaders;
        footnoteNumberStyle = source.footnoteNumberStyle;
        endnoteNumberStyle = source.endnoteNumberStyle;
        footnoteStartAt = source.footnoteStartAt;
        endnoteStartAt = source.endnoteStartAt;
        trackRevisions = source.trackRevisions;
        compatibilityMode = source.compatibilityMode;
        mirrorMargins = source.mirrorMargins;
        markupVisibility = source.markupVisibility;
        gutterAtTop = source.gutterAtTop;
        autoHyphenation = source.autoHyphenation;
        consecutiveHyphenLimit = source.consecutiveHyphenLimit;
        hyphenationZone = source.hyphenationZone;
        hyphenateCapitals = source.hyphenateCapitals;
        noLineBreaksBefore = source.noLineBreaksBefore;
        noLineBreaksAfter = source.noLineBreaksAfter;
        noLineBreaksLanguage = source.noLineBreaksLanguage;
        strictFirstAndLastCharacters = source.strictFirstAndLastCharacters;
        punctuationCompression = source.punctuationCompression;
        WordCompatibility.CopyFrom(source.WordCompatibility);
    }

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string property = "")
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            document.NotifyFormattingChanged("Settings." + property);
        }
    }
}
