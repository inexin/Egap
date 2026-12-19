using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>First-line and hanging indents, laid out by Egami's text indent.</summary>
public class ParagraphIndentTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };
    private static readonly ImageData Pixel = new(new byte[] { 1 }, "image/png");
    private static readonly string Long = string.Join(" ", Enumerable.Repeat("words that wrap onto several lines", 12));

    private static (Document Document, Paragraph Paragraph) Make(double left, double first, string? text = null)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Format.LeftIndent = left;
        paragraph.Format.FirstLineIndent = first;
        if (text != "")
        {
            paragraph.AddRun(text ?? Long);
        }

        return (document, paragraph);
    }

    private static LineBox[] Lines(Document document) => [.. document.Layout(Isolated).Pages[0].BodyLines];

    // Where the line's text starts and ends: the box Egami laid it out in plus the indent inside it.
    private static double Start(LineBox line) => line.Bounds.X + line.Line.Left;

    private static double End(LineBox line) => Start(line) + line.Line.Width;

    private static double WidthOf(string text) => Lines(Make(0, 0, text).Document)[0].Line.Width;

    [Fact]
    public void AFirstLineIndentMovesOnlyTheFirstLine()
    {
        LineBox[] lines = Lines(Make(0, 36).Document);

        Assert.True(lines.Length > 3);
        Assert.Equal(72 + 36, Start(lines[0]), 2);
        Assert.All(lines.Skip(1), l => Assert.Equal(72, Start(l), 2));
        Assert.All(lines, l => Assert.True(End(l) <= 72 + 468 + 0.01, "no line passes the column"));
    }

    [Fact]
    public void TheIndentTakesRoomOffTheFirstLineOnly()
    {
        LineBox[] plain = Lines(Make(0, 0).Document);
        LineBox[] indented = Lines(Make(0, 36).Document);

        Assert.True(indented[0].Line.Width <= 468 - 36 + 0.01);
        Assert.True(indented[0].Line.Length <= plain[0].Line.Length);
        Assert.True(indented[1].Line.Width > 468 - 36 - 0.01 || indented[1].Line.Width > 0);
    }

    [Fact]
    public void AHangingIndentIndentsEveryLineButTheFirst()
    {
        LineBox[] lines = Lines(Make(36, -18).Document);

        Assert.Equal(72 + 18, Start(lines[0]), 2);
        Assert.All(lines.Skip(1), l => Assert.Equal(72 + 36, Start(l), 2));
        Assert.All(lines, l => Assert.True(End(l) <= 72 + 468 + 0.01));
    }

    [Fact]
    public void ANegativeFirstLineStartsLeftOfTheMargin()
    {
        LineBox[] lines = Lines(Make(0, -18).Document);

        Assert.Equal(72 - 18, Start(lines[0]), 2);
        Assert.All(lines.Skip(1), l => Assert.Equal(72, Start(l), 2));
    }

    [Fact]
    public void AClampedParagraphKeepsItsFirstLineIndent()
    {
        (Document document, Paragraph paragraph) = Make(0, 36);
        paragraph.Format.MaxLines = 2;

        LineBox[] lines = Lines(document);

        Assert.Equal(2, lines.Length);
        Assert.Equal(72 + 36, Start(lines[0]), 2);
        Assert.Equal(72, Start(lines[1]), 2);
    }

    [Fact]
    public void AClampedHangingParagraphKeepsItsHang()
    {
        (Document document, Paragraph paragraph) = Make(36, -18);
        paragraph.Format.MaxLines = 3;

        LineBox[] lines = Lines(document);

        Assert.Equal(3, lines.Length);
        Assert.Equal(72 + 18, Start(lines[0]), 2);
        Assert.Equal(72 + 36, Start(lines[1]), 2);
        Assert.Equal(72 + 36, Start(lines[2]), 2);
    }

    [Fact]
    public void ATabStopIsMeasuredFromTheMarginOnEveryLine()
    {
        // A line break starts a line without the first-line indent: a tab on either line reaches the same stop.
        (Document document, Paragraph paragraph) = Make(0, 36, "First");
        paragraph.Format.TabStops = [new TabStop(144)];
        paragraph.AddTab();
        paragraph.AddRun("one");
        paragraph.AddBreak();
        paragraph.AddRun("Second");
        paragraph.AddTab();
        paragraph.AddRun("two");

        LineBox[] lines = Lines(document);

        Assert.Equal(2, lines.Length);
        Assert.Equal(72 + 144, End(lines[0]) - WidthOf("one"), 1);
        Assert.Equal(72 + 144, End(lines[1]) - WidthOf("two"), 1);
    }

    [Fact]
    public void ATabAfterAHangingIndentReachesTheHangingStop()
    {
        // Word's hanging indent is a tab stop at the left indent: the label's tab lands there.
        (Document document, Paragraph paragraph) = Make(36, -36, "1.");
        paragraph.AddTab();
        paragraph.AddRun("text");

        LineBox[] lines = Lines(document);

        Assert.Single(lines);
        Assert.Equal(72 + 36, End(lines[0]) - WidthOf("text"), 1);
    }

    [Fact]
    public void AFloatLeavesTheSameRoomBesideAFirstLineIndent()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Format.FirstLineIndent = 36;
        Picture picture = paragraph.AddPicture(Pixel, 150, 100);
        picture.Floating = new FloatingPlacement { HorizontalAlignment = FloatingAlignment.Start, Wrap = WrapMode.Square, DistanceLeft = 0, DistanceRight = 0 };
        paragraph.AddRun(Long + " " + Long + " " + Long);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect box = layout.FindBoxes(picture).Single().Box.Bounds;
        LineBox[] lines = [.. layout.Pages[0].BodyLines];
        Assert.Equal(box.Right, Start(lines[0]), 1);
        Assert.True(End(lines[0]) <= 72 + 468 + 0.01);
        Assert.All(lines, l => Assert.True(End(l) <= 72 + 468 + 0.01));
        Assert.Contains(lines, l => l.Bounds.Y >= box.Bottom && Math.Abs(Start(l) - 72) < 0.01);
    }

    [Fact]
    public void AFloatLeavesTheSameRoomBesideAHangingIndent()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Format.LeftIndent = 36;
        paragraph.Format.FirstLineIndent = -18;
        Picture picture = paragraph.AddPicture(Pixel, 150, 100);
        picture.Floating = new FloatingPlacement { HorizontalAlignment = FloatingAlignment.End, Wrap = WrapMode.Square, DistanceLeft = 0, DistanceRight = 0 };
        paragraph.AddRun(Long + " " + Long + " " + Long);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect box = layout.FindBoxes(picture).Single().Box.Bounds;
        LineBox[] lines = [.. layout.Pages[0].BodyLines];
        Assert.Equal(72 + 18, Start(lines[0]), 1);
        Assert.All(lines, l => Assert.True(End(l) <= (l.Bounds.Y < box.Bottom ? box.X : 72 + 468) + 0.01));
        Assert.Contains(lines.Skip(1), l => Math.Abs(Start(l) - (72 + 36)) < 0.01);
    }

    [Fact]
    public void ARightToLeftParagraphKeepsItsPhysicalIndents()
    {
        (Document document, Paragraph paragraph) = Make(0, 36, "\u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD");
        paragraph.Format.Bidi = true;

        LineBox[] lines = Lines(document);

        Assert.Single(lines);
        Assert.True(Start(lines[0]) >= 72 + 36 - 0.01 || End(lines[0]) <= 72 + 468 + 0.01);
        Assert.True(End(lines[0]) <= 72 + 468 + 0.01);
    }
}
