using Egap.Documents.Docx;
using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Word's East Asian typography: kinsoku, custom kinsoku lists and autospace.</summary>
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
}
