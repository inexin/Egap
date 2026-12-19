using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>
/// Right tab stops past the right indent or the column. Word keeps the text after such a tab on its line; in compatibility
/// mode 15 a stop past the column is taken at the right indent (checked against Word 16's PDFs).
/// </summary>
public class TabPastMarginTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    // Letter paper with 72-point margins: the column is 468 points wide, from 72 to 540.
    private static (Document Document, Paragraph Paragraph) Make(int mode, double stop, double right = 0, TabAlignment alignment = TabAlignment.Right, string title = "Title")
    {
        Document document = new();
        document.Settings.CompatibilityMode = mode;
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Format.RightIndent = right;
        paragraph.Format.TabStops = [new TabStop(stop, alignment, TabLeader.Dot)];
        paragraph.AddRun(title);
        paragraph.AddTab();
        paragraph.AddRun("12");
        return (document, paragraph);
    }

    private static LineBox[] Lines(Document document) => [.. document.Layout(Isolated).Pages[0].BodyLines];

    private static double End(LineBox line) => line.Bounds.X + line.Line.Left + line.Line.Width;

    [Theory]
    [InlineData(15, 495, 0, 540)]
    [InlineData(15, 700, 0, 540)]
    [InlineData(15, 495, 36, 504)]
    [InlineData(15, 450, 36, 522)]
    [InlineData(14, 495, 0, 567)]
    [InlineData(12, 495, 36, 567)]
    [InlineData(12, 450, 36, 522)]
    public void TextAfterARightTabPastTheBoxStaysOnItsLine(int mode, double stop, double right, double end)
    {
        (Document document, _) = Make(mode, stop, right);

        LineBox line = Assert.Single(Lines(document));

        Assert.Equal(end, End(line), 1);
    }

    [Theory]
    [InlineData(TabAlignment.Center)]
    [InlineData(TabAlignment.Decimal)]
    public void InMode15ACentredOrDecimalStopPastTheColumnEndsTheTextAtTheRightIndent(TabAlignment alignment)
    {
        (Document document, _) = Make(15, 495, 36, alignment);

        LineBox line = Assert.Single(Lines(document));

        Assert.Equal(504, End(line), 1);
    }

    [Fact]
    public void AWrappedTitleKeepsItsPageNumberOnItsLastLine()
    {
        (Document document, Paragraph paragraph) = Make(12, 441, 36, title: string.Join(" ", Enumerable.Repeat("a rather long heading", 6)));
        paragraph.Format.LeftIndent = 45;
        paragraph.Format.FirstLineIndent = -45;

        LineBox[] lines = Lines(document);

        Assert.Equal(2, lines.Length);
        Assert.True(End(lines[0]) <= 540 - 36 + 0.01);
        Assert.EndsWith("12", lines[1].Text, StringComparison.Ordinal);
        Assert.Equal(72 + 441, End(lines[1]), 1);
    }

    [Fact]
    public void ALeftTabPastTheColumnStillWraps()
    {
        (Document document, _) = Make(15, 495, alignment: TabAlignment.Left);

        Assert.Equal(2, Lines(document).Length);
    }
}
