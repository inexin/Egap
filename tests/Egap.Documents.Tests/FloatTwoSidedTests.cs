using Egap.Documents.Layout;
using Egap.Documents.Reports;

namespace Egap.Documents.Tests;

/// <summary>
/// Text on both sides of a float with <see cref="WrapSide.Both"/>, and of a floating table read from Word, as Word lays it
/// out. The numbers are Word's, measured on its PDF export of a 144-point picture or table on a Letter page with 1-inch
/// margins, its left edge <c>gap</c> points into the body: a line in the gap on the left and one on the right at the same
/// baseline, the left one first; a side narrower than 18 points left empty, in compatibility modes 14 and 15 alike.
/// </summary>
public class FloatTwoSidedTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };
    private static readonly ImageData Pixel = new(new byte[] { 1 }, "image/png");
    private const double Margin = 72;
    private const double Size = 144;
    private static readonly string Text = string.Join(" ", Enumerable.Repeat("a few words go on both sides of it in this text", 30));

    [Fact]
    public void TextGoesOnBothSidesOfAPicture()
    {
        // Word, gap 54: "aliqua ut" at 72 to 126 and "enim ad minim ..." from 270.1 to 540 on one baseline, then the next row.
        (Document document, Picture picture) = WithPicture(54, WrapSide.Both);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        List<LineBox[]> beside = [.. Rows(layout).Where(r => r[0].Bounds.Y < bounds.Bottom)];
        Assert.True(beside.Count >= 8, $"{beside.Count} rows beside the picture");
        Assert.All(beside, row =>
        {
            Assert.Equal(2, row.Length);
            Assert.Equal(Margin, row[0].Bounds.X, 1);
            Assert.Equal(54, row[0].Bounds.Width, 1);
            Assert.Equal(Margin + 54 + Size, row[1].Bounds.X, 1);
            Assert.Equal(612 - Margin - (Margin + 54 + Size), row[1].Bounds.Width, 1);
            Assert.Equal(row[0].Baseline, row[1].Baseline, 3);
            Assert.True(row[0].Line.End <= row[1].Line.Start, "the left gap's line comes first in the text");
        });

        // Below the picture the lines are full width again, one to a row, each below the tallest line of the row above.
        LineBox[] below = [.. Rows(layout).Where(r => r[0].Bounds.Y >= bounds.Bottom).Select(r => Assert.Single(r))];
        Assert.NotEmpty(below);
        Assert.All(below, l => Assert.Equal(Margin, l.Bounds.X, 1));
        Assert.True(below[0].Bounds.Y >= beside[^1].Max(l => l.Bounds.Bottom) - 0.01);
    }

    [Theory]
    [InlineData(17, false)]
    [InlineData(18, true)]
    [InlineData(27, true)]
    public void ASideNarrowerThanAQuarterInchStaysEmpty(double gap, bool filled)
    {
        // Word fills a gap of 18 points with "a" and "I", and leaves one of 17 empty.
        (Document document, Picture picture) = WithPicture(gap, WrapSide.Both, string.Join(" ", Enumerable.Repeat("I a", 200)));

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        LineBox[] beside = [.. layout.Pages[0].BodyLines.Where(l => l.Bounds.Y < bounds.Bottom)];
        Assert.Equal(filled, beside.Any(l => l.Bounds.X < bounds.X));
        Assert.All(beside.Where(l => l.Bounds.X < bounds.X), l => Assert.Equal(gap, l.Bounds.Width, 1));
    }

    [Fact]
    public void AGapIsLeftEmptyWhenTheNextWordDoesNotFit()
    {
        // Word leaves the gap on the left empty for a word wider than it and sets the word on the right.
        (Document document, Picture picture) = WithPicture(54, WrapSide.Both, "Incomprehensibilities " + Text);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        LineBox first = Assert.Single(Rows(layout)[0]);
        Assert.Equal(bounds.Right, first.Bounds.X, 1);
        Assert.StartsWith("Incomprehensibilities", first.Text, StringComparison.Ordinal);
        Assert.Equal(2, Rows(layout)[1].Length);
    }

    [Fact]
    public void LargestSideKeepsTheTextOnOneSide()
    {
        (Document document, Picture picture) = WithPicture(54, WrapSide.Largest);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        Assert.All(layout.Pages[0].BodyLines.Where(l => l.Bounds.Y < bounds.Bottom), l => Assert.Equal(bounds.Right, l.Bounds.X, 1));
    }

    [Fact]
    public void AFloatingTableFromWordHasTextOnBothSides()
    {
        // Word, a table 144 points wide at 54: "aliqua ut" at 72 to 125.4 and "enim ad minim ..." from 271 (Word's table
        // edge takes in its border).
        Document document = new();
        Body body = Body(document);
        Table table = body.AddTable(8, 1);
        table.Grid = [Size];
        table.Format.Layout = TableLayoutKind.Fixed;
        table.Format.Position = new TablePosition { HorizontalAnchor = HorizontalAnchor.Margin, HorizontalOffset = 54, VerticalAnchor = VerticalAnchor.Paragraph };
        body.AddParagraph(Text);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(table).Single().Box.Bounds;
        LineBox[][] beside = [.. Rows(layout).Where(r => r[0].Bounds.Y < bounds.Bottom)];
        Assert.NotEmpty(beside);
        Assert.All(beside, row =>
        {
            Assert.Equal(2, row.Length);
            Assert.Equal(Margin, row[0].Bounds.X, 1);
            Assert.Equal(Margin + 54 + Size, row[1].Bounds.X, 1);
        });
    }

    [Fact]
    public void AReportsFloatingTableKeepsTheTextOnOneSide()
    {
        Document document = Report.Create(r => r.Page(p => p.Content().Column(c =>
        {
            c.Item().Table(t => t.Columns(1).Floating(new TablePosition { HorizontalAlignment = FloatingAlignment.Center }).Rows([1, 2, 3, 4, 5, 6], i => [i]));
            c.Item().Text(Text);
        })));

        DocumentLayout layout = document.Layout(Isolated);

        Table table = document.Sections[0].Body.Descendants().OfType<Table>().Single();
        LayoutRect bounds = layout.FindBoxes(table).Single().Box.Bounds;
        Assert.All(Rows(layout).Where(r => r[0].Bounds.Y < bounds.Bottom), row => Assert.Single(row));
    }

    private static (Document Document, Picture Picture) WithPicture(double gap, WrapSide side, string? text = null)
    {
        Document document = new();
        Paragraph paragraph = Body(document).AddParagraph();
        Picture picture = paragraph.AddPicture(Pixel, Size, Size);
        picture.Floating = new FloatingPlacement
        {
            HorizontalAnchor = HorizontalAnchor.Margin,
            HorizontalOffset = gap,
            VerticalAnchor = VerticalAnchor.Paragraph,
            Wrap = WrapMode.Square,
            WrapSide = side,
            DistanceLeft = 0,
            DistanceRight = 0,
        };
        paragraph.AddRun(text ?? Text);
        return (document, picture);
    }

    /// <summary>The first page's body lines outside tables in rows: those at one top, left to right.</summary>
    private static List<LineBox[]> Rows(DocumentLayout layout)
    {
        return [.. layout.Pages[0].BodyLines.Where(l => l.Node is not Paragraph { Parent: Cell }).GroupBy(l => Math.Round(l.Bounds.Y, 2)).OrderBy(g => g.Key).Select(g => g.OrderBy(l => l.Bounds.X).ToArray())];
    }

    private static Body Body(Document document)
    {
        Section section = document.AddSection();
        section.PageSetup.PageWidth = 612;
        section.PageSetup.PageHeight = 792;
        section.PageSetup.MarginLeft = Margin;
        section.PageSetup.MarginRight = Margin;
        section.PageSetup.MarginTop = Margin;
        section.PageSetup.MarginBottom = Margin;
        return section.Body;
    }
}
