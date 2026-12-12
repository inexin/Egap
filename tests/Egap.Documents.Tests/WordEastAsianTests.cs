using Egap.Documents.Docx;
using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Word's East Asian typography: kinsoku, custom kinsoku lists, autospace, punctuation compression and the character
/// grid.</summary>
public class WordEastAsianTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static Document Japanese(string text, Action<ParagraphFormat>? format = null)
    {
        Document document = new();
        document.Styles.DefaultRunFormat.LanguageEastAsia = "ja-JP";
        Paragraph paragraph = document.AddSection().Body.AddParagraph(text);
        format?.Invoke(paragraph.Format);
        return document;
    }

    private static Document RoundTrip(Document document)
    {
        using MemoryStream stream = new();
        DocxFormat.Save(document, stream);
        return DocxFormat.Load(new MemoryStream(stream.ToArray()));
    }

    [Fact]
    public void ParagraphFlagsGoThroughDocx()
    {
        Document document = Japanese("人", f =>
        {
            f.Kinsoku = false;
            f.OverflowPunctuation = false;
            f.TopLinePunctuation = true;
            f.AutoSpaceEastAsianText = false;
            f.AutoSpaceEastAsianDigits = false;
        });

        ParagraphFormat read = RoundTrip(document).Sections[0].Body.Paragraphs.First().Format;

        Assert.False(read.Kinsoku);
        Assert.False(read.OverflowPunctuation);
        Assert.True(read.TopLinePunctuation);
        Assert.False(read.AutoSpaceEastAsianText);
        Assert.False(read.AutoSpaceEastAsianDigits);
    }

    [Fact]
    public void KinsokuSettingsGoThroughDocx()
    {
        Document document = Japanese("人");
        document.Settings.NoLineBreaksBefore = "。」";
        document.Settings.NoLineBreaksAfter = "「";
        document.Settings.NoLineBreaksLanguage = "ja-JP";
        document.Settings.StrictFirstAndLastCharacters = true;

        DocumentSettings read = RoundTrip(document).Settings;

        Assert.Equal("。」", read.NoLineBreaksBefore);
        Assert.Equal("「", read.NoLineBreaksAfter);
        Assert.Equal("ja-JP", read.NoLineBreaksLanguage);
        Assert.True(read.StrictFirstAndLastCharacters);
    }

    [Fact]
    public void FlagsDefaultToWords()
    {
        ResolvedParagraphFormat format = Japanese("人").Sections[0].Body.Paragraphs.First().GetEffectiveFormat();

        Assert.True(format.Kinsoku);
        Assert.True(format.OverflowPunctuation);
        Assert.False(format.TopLinePunctuation);
        Assert.True(format.AutoSpaceEastAsianText);
        Assert.True(format.AutoSpaceEastAsianDigits);
    }

    private static List<LineBox> Lines(Document document)
    {
        return [.. document.Layout(Isolated).Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>()];
    }

    [Fact]
    public void AutospaceSeparatesKanjiFromLatin()
    {
        double spaced = Lines(Japanese("人abc"))[0].Line.Width;
        double plain = Lines(Japanese("人abc", f => f.AutoSpaceEastAsianText = false))[0].Line.Width;

        Assert.True(spaced > plain + 1, $"{spaced} {plain}");
    }

    [Fact]
    public void KinsokuOffLetsClosingPunctuationStartALine()
    {
        // A full line of ideographs, then a closing bracket where the next line would start.
        int perLine = Lines(Japanese(new string('人', 200)))[1].Line.Start;
        string text = new string('人', perLine) + "」人";

        Assert.Equal(perLine - 1, Lines(Japanese(text))[1].Line.Start);
        Assert.Equal(perLine, Lines(Japanese(text, f => f.Kinsoku = false))[1].Line.Start);
    }

    [Fact]
    public void CustomListsReplaceTheRules()
    {
        int perLine = Lines(Japanese(new string('人', 200)))[1].Line.Start;
        string text = new string('人', perLine) + "」人";
        Document custom = Japanese(text);
        custom.Settings.NoLineBreaksBefore = "。";

        Assert.Equal(perLine, Lines(custom)[1].Line.Start);
    }

    private static Egami.Fonts.Layout.ParagraphStyle StyleOf(Document document)
    {
        ParagraphBridge bridge = new(new FontProvider(document, FontSettings.Portable), document);
        return bridge.Build(document.Sections[0].Body.Paragraphs.First()).Text.Style;
    }

    [Fact]
    public void PunctuationCompressionGoesThroughDocx()
    {
        Document document = Japanese("\u4EBA");
        Assert.Equal(PunctuationCompression.None, RoundTrip(document).Settings.PunctuationCompression);

        document.Settings.PunctuationCompression = PunctuationCompression.PunctuationAndJapaneseKana;
        Assert.Equal(PunctuationCompression.PunctuationAndJapaneseKana, RoundTrip(document).Settings.PunctuationCompression);
    }

    [Fact]
    public void CompressionShrinksCommasAndStopsOfJustifiedLinesFromWord2013()
    {
        Document document = Japanese("\u4EBA\u3001", f => f.Alignment = ParagraphAlignment.Justify);
        Assert.Equal(0, StyleOf(document).PunctuationShrink);

        document.Settings.PunctuationCompression = PunctuationCompression.Punctuation;
        Assert.Equal(0.5f, StyleOf(document).PunctuationShrink);
        Assert.Equal("\u3001\u3002\uFF0C\uFF0E", StyleOf(document).PunctuationShrinkCharacters);

        // Older files lay out uncompressed, and so does text without East Asian characters.
        document.Settings.CompatibilityMode = 14;
        Assert.Equal(0, StyleOf(document).PunctuationShrink);
        document.Settings.CompatibilityMode = 15;
        Document latin = Japanese("abc");
        latin.Settings.PunctuationCompression = PunctuationCompression.Punctuation;
        Assert.Equal(0, StyleOf(latin).PunctuationShrink);
    }

    private static Document Gridded(string text, DocumentGridType grid, int characterSpace)
    {
        Document document = Japanese(text);
        document.Styles.DefaultRunFormat.Size = 10.5;
        PageSetup setup = document.Sections[0].PageSetup;
        setup.DocumentGrid = grid;
        setup.GridLinePitch = 18;
        setup.GridCharacterSpace = characterSpace;
        return document;
    }

    [Fact]
    public void SnapToCharactersSetsTheCharacterStep()
    {
        // 468 points of text, 11.5-point pitch: 40 cells of 11.7 points.
        Assert.Equal(11.7f, StyleOf(Gridded("\u4EBA", DocumentGridType.SnapToCharacters, 4096)).CharacterStep!.Value, 3);
        Assert.Null(StyleOf(Gridded("\u4EBA", DocumentGridType.Lines, 4096)).CharacterStep);

        Document off = Gridded("\u4EBA", DocumentGridType.SnapToCharacters, 4096);
        off.Sections[0].Body.Paragraphs.First().Format.SnapToGrid = false;
        Assert.Null(StyleOf(off).CharacterStep);

        // Forty characters to a line.
        Assert.Equal(40, Lines(Gridded(new string('\u4EBA', 60), DocumentGridType.SnapToCharacters, 4096))[1].Line.Start);
    }

    [Fact]
    public void LinesAndCharactersSpaceEveryCharacter()
    {
        double plain = Lines(Gridded("\u4EBAab", DocumentGridType.Lines, 4096))[0].Line.Width;
        double spaced = Lines(Gridded("\u4EBAab", DocumentGridType.LinesAndCharacters, 4096))[0].Line.Width;

        Assert.Equal(plain + 3, spaced, 1);
    }
}
