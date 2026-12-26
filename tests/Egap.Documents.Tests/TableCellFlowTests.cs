using Egami;
using Egami.Pixels;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Paragraph spacing and borders in cells and stories, vertical merges, exact rows, floats and long cells.</summary>
public sealed class TableCellFlowTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static readonly ImageData Pixel = new(new byte[] { 1 }, "image/png");

    private static LayoutRect Box(DocumentLayout layout, Node node) => layout.FindBoxes(node)[0].Box.Bounds;

    [Fact]
    public void ContextualSpacingHoldsInAHeader()
    {
        Document document = new();
        Section section = document.AddSection();
        HeaderFooter header = section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary);
        Paragraph first = header.AddParagraph("one");
        Paragraph second = header.AddParagraph("two");
        foreach (Paragraph paragraph in new[] { first, second })
        {
            paragraph.Format.ContextualSpacing = true;
            paragraph.Format.SpaceAfter = paragraph.Format.SpaceBefore = 12;
        }

        section.Body.AddParagraph("body");
        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(Box(layout, first).Bottom, Box(layout, second).Y, 0.01);
    }

    [Fact]
    public void ABorderedParagraphsRowHoldsItsBorders()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(2, 1);
        Paragraph bordered = table.Rows[0].Cells[0].Paragraphs.First();
        bordered.AddRun("text");
        bordered.Format.BorderTop = bordered.Format.BorderBottom = new Border(BorderStyle.Single, 2) { Space = 4 };

        DocumentLayout layout = document.Layout(Isolated);
        LayoutRect text = layout.FindBoxes(bordered).Select(b => b.Box).OfType<LineBox>().Single().Bounds;
        LayoutRect row = Box(layout, table.Rows[0]);

        Assert.True(text.Y - row.Y >= 6 - 0.01, $"{text.Y - row.Y} above");
        Assert.True(row.Bottom - text.Bottom >= 6 - 0.01, $"{row.Bottom - text.Bottom} below");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AContinuedCellWithNothingToContinueShowsItsText(int row)
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(2, 1);
        table.Rows[row].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;
        Paragraph shown = table.Rows[row].Cells[0].Paragraphs.First();
        shown.AddRun("kept");

        Assert.NotEmpty(document.Layout(Isolated).FindBoxes(shown));
    }

    [Theory]
    [InlineData(VerticalAlignment.Top)]
    [InlineData(VerticalAlignment.Center)]
    public void EverythingInAnAlignedCellMovesWithIt(VerticalAlignment alignment)
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(1, 1);
        table.Rows[0].Format.Height = 200;
        Cell cell = table.Rows[0].Cells[0];
        cell.Format.VerticalAlignment = alignment;
        Paragraph before = cell.Paragraphs.First();
        before.AddRun("before");
        before.Format.SpaceAfter = 0;
        Table nested = cell.AddTable(1, 1);
        Paragraph inside = nested.Rows[0].Cells[0].Paragraphs.First();
        inside.AddRun("inside");
        cell.AddParagraph("after");

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(Box(layout, before).Bottom, Box(layout, nested).Y, 0.01);
        Assert.Equal(Box(layout, nested).Y, Box(layout, inside).Y, 0.01);
    }

    [Fact]
    public void AnExactRowHidesWhatDoesNotFitIt()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(1, 1);
        table.Rows[0].Format.Height = 16;
        table.Rows[0].Format.HeightRule = RowHeightRule.Exactly;
        Cell cell = table.Rows[0].Cells[0];
        for (int i = 0; i < 6; i++)
        {
            cell.AddParagraph("MMMMMMMM");
        }

        DocumentLayout layout = document.Layout(Isolated);
        using Raster<Rgba8> page = layout.Pages[0].Render(72);
        LayoutRect row = Box(layout, table.Rows[0]);

        for (int y = (int)row.Bottom + 2; y < row.Bottom + 60; y++)
        {
            for (int x = (int)row.X + 3; x < row.X + 60; x++)
            {
                Assert.Equal(255, page.GetPixel(x, y).R);
            }
        }
    }

    [Fact]
    public void AFloatMovesWithItsParagraphToTheNextPartOfACell()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(1, 1);
        Cell cell = table.Rows[0].Cells[0];
        for (int i = 0; i < 44; i++)
        {
            cell.AddParagraph("line");
        }

        Paragraph anchor = cell.AddParagraph("anchor");
        anchor.Format.SpaceBefore = 60;
        Picture picture = anchor.Inlines.Add(new Picture(document, Pixel, 40, 40));
        picture.Floating = new FloatingPlacement { VerticalAnchor = VerticalAnchor.Paragraph, HorizontalAnchor = HorizontalAnchor.Column, Wrap = WrapMode.InFrontOfText };

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(2, layout.Pages.Count);
        Assert.Same(layout.Pages[1], Assert.Single(layout.FindBoxes(anchor).Select(b => b.Page).Distinct()));
        Assert.Same(layout.Pages[1], Assert.Single(layout.FindBoxes(picture)).Page);
    }

    [Fact]
    public void ALongCellTakesMemoryInStepWithItsLength()
    {
        static Document Cells(int lines)
        {
            Document document = new();
            Cell cell = document.AddSection().Body.AddTable(1, 1).Rows[0].Cells[0];
            for (int i = 0; i < lines; i++)
            {
                cell.AddParagraph("line");
            }

            return document;
        }

        static long Allocated(Document document)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            document.Layout(Isolated);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Allocated(Cells(200));
        long half = Allocated(Cells(2000));
        long whole = Allocated(Cells(4000));

        Assert.True(whole < half * 2.4, $"{half} then {whole}");
    }
}
