using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>
/// Floats in table cells, as Word lays them out. The numbers are Word's, measured on its PDF export of a two-column table
/// (234-point columns, cell margins 5.4 points) on a Letter page with 1-inch margins, a 72-point picture or a floating table
/// in the first cell: column, margin and text anchors are the cell's text area, page anchors its outer edges, a paragraph
/// anchor the paragraph in the cell; the float stays within the cell; the cell's lines wrap around it on both sides; the
/// row grows to hold a float text wraps around, not one behind or in front of the text; a floating table is kept whole.
/// </summary>
public class FloatInCellTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };
    private static readonly ImageData Pixel = new(new byte[] { 1 }, "image/png");
    private const double CellLeft = 72;
    private const double TextLeft = 77.4;
    private const double CellRight = 306;
    private static readonly string Text = string.Join(" ", Enumerable.Repeat("a few words go on both sides of it in this cell", 6));

    [Fact]
    public void APictureInACellIsPlacedAgainstTheCellAndItsTextWrapsAround()
    {
        // Word, column anchor 36 and paragraph anchor 18: the picture at the cell's text left + 36 (113.4), 18 below the
        // paragraph's top; the cell's lines on both sides of it.
        (Document document, Table table, Picture picture) = WithPicture(HorizontalAnchor.Column, 36, VerticalAnchor.Paragraph, 18);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect cell = layout.FindBoxes(table.Rows[0].Cells[0]).Single().Box.Bounds;
        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        Assert.Equal(TextLeft + 36, bounds.X, 1);
        Assert.Equal(cell.Y + 18, bounds.Y, 1);
        List<LineBox[]> beside = [.. CellRows(layout, table).Where(r => r[0].Bounds.Bottom > bounds.Y && r[0].Bounds.Y < bounds.Bottom)];
        Assert.NotEmpty(beside);
        Assert.All(beside, row =>
        {
            Assert.Equal(2, row.Length);
            Assert.Equal(TextLeft, row[0].Bounds.X, 1);
            Assert.Equal(36, row[0].Bounds.Width, 1);
            Assert.Equal(bounds.Right, row[1].Bounds.X, 1);
            Assert.Equal(CellRight - 5.4 - bounds.Right, row[1].Bounds.Width, 1);
        });

        // Above it the lines are the cell's width; no line of the other cell or below the table moves.
        LineBox first = CellRows(layout, table)[0].Single();
        Assert.Equal(CellRight - 5.4 - TextLeft, first.Bounds.Width, 1);
        Assert.Empty(layout.Warnings);
    }

    [Theory]
    [InlineData(0, 0, CellLeft)]
    [InlineData(1, 100, 306 + 100)]

    // Past the cell's right edge: back to end at it (Word: 234 = 306 - 72).
    [InlineData(0, 200, CellRight - 72)]
    public void PageAnchorsInACellAreTheCellsEdges(int column, double offset, double x)
    {
        (Document document, Table table, Picture picture) = WithPicture(HorizontalAnchor.Page, offset, VerticalAnchor.Page, 200, column);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect row = layout.FindBoxes(table.Rows[0]).Single().Box.Bounds;
        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        Assert.Equal(x, bounds.X, 1);
        Assert.Equal(row.Y + 200, bounds.Y, 1);
        Assert.True(row.Bottom >= bounds.Bottom - 0.01, "the row holds the picture");
    }

    [Fact]
    public void MarginAnchorsInACellAreItsTextAreaAndTop()
    {
        // Word: 113.4 across (the text left + 36) and the row's top + 36 down.
        (Document document, Table table, Picture picture) = WithPicture(HorizontalAnchor.Margin, 36, VerticalAnchor.Margin, 36);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect row = layout.FindBoxes(table.Rows[0]).Single().Box.Bounds;
        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        Assert.Equal(TextLeft + 36, bounds.X, 1);
        Assert.Equal(row.Y + 36, bounds.Y, 1);
    }

    [Theory]
    [InlineData(WrapMode.Square, true)]
    [InlineData(WrapMode.TopAndBottom, true)]
    [InlineData(WrapMode.BehindText, false)]
    [InlineData(WrapMode.InFrontOfText, false)]
    public void TheRowGrowsToHoldAFloatTextWrapsAround(WrapMode wrap, bool grows)
    {
        // Word, a picture 300 points tall beside a few words: the row ends at its bottom when text wraps around it, and
        // after the words when the picture is behind or in front of them.
        (Document document, Table table, Picture picture) = WithPicture(HorizontalAnchor.Column, 36, VerticalAnchor.Paragraph, 0, height: 300, wrap: wrap, text: "a few words");

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect row = layout.FindBoxes(table.Rows[0]).Single().Box.Bounds;
        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        Assert.Equal(grows, row.Bottom >= bounds.Bottom - 0.01);
        Assert.Equal(grows, row.Height > 250);
    }

    [Theory]
    [InlineData(WrapMode.Square, 0)]
    [InlineData(WrapMode.InFrontOfText, -36)]
    public void AFloatTextWrapsAroundDoesNotGoAboveTheCell(WrapMode wrap, double below)
    {
        // Word, a paragraph anchor 36 points up: a square-wrapped picture stops at the cell's top, one in front goes above.
        (Document document, Table table, Picture picture) = WithPicture(HorizontalAnchor.Column, 36, VerticalAnchor.Paragraph, -36, wrap: wrap);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect row = layout.FindBoxes(table.Rows[0]).Single().Box.Bounds;
        Assert.Equal(row.Y + below, layout.FindBoxes(picture).Single().Box.Bounds.Y, 1);
    }

    [Fact]
    public void AFloatInAContentControlInACellIsPlacedInTheCell()
    {
        (Document document, Table table) = WithTable();
        Cell cell = table.Rows[0].Cells[0];
        Paragraph paragraph = cell.Blocks.Add(new ContentControl(document)).AddParagraph();
        Picture picture = paragraph.AddPicture(Pixel, 72, 72);
        picture.Floating = new FloatingPlacement { HorizontalAnchor = HorizontalAnchor.Column, HorizontalOffset = 36, VerticalAnchor = VerticalAnchor.Paragraph, Wrap = WrapMode.Square, DistanceLeft = 0, DistanceRight = 0 };
        paragraph.AddRun(Text);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        Assert.Equal(TextLeft + 36, bounds.X, 1);
        LayoutRect row = layout.FindBoxes(table.Rows[0]).Single().Box.Bounds;
        Assert.True(row.Bottom >= bounds.Bottom - 0.01, "the row holds the picture");
        LineBox[] lines = [.. layout.Pages[0].BodyLines.Where(l => l.Node == paragraph && l.Bounds.Y < bounds.Bottom)];
        Assert.Contains(lines, l => l.Bounds.X >= bounds.Right - 0.01);
        Assert.Contains(lines, l => l.Bounds.Right <= bounds.X + 0.01);
    }

    [Fact]
    public void TextGoesBelowATopAndBottomFloatInACell()
    {
        (Document document, Table table, Picture picture) = WithPicture(HorizontalAnchor.Column, 0, VerticalAnchor.Paragraph, 0, wrap: WrapMode.TopAndBottom);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        Assert.All(CellRows(layout, table), row => Assert.True(Assert.Single(row).Bounds.Y >= bounds.Bottom - 0.01));
    }

    [Fact]
    public void AFloatingTableInACellFloatsThereWhole()
    {
        // Word, a floating table 100 points wide with 15 rows at text anchors 36 and 0: at the cell's text left + 36, the
        // cell's text on both sides, the row as tall as the table.
        (Document document, Table outer) = WithTable();
        Cell cell = outer.Rows[0].Cells[0];
        Table inner = new(document);
        cell.Blocks.Insert(0, inner);
        inner.Grid = [100];
        inner.Format.Layout = TableLayoutKind.Fixed;
        inner.Format.Position = new TablePosition { HorizontalAnchor = HorizontalAnchor.Column, HorizontalOffset = 36, VerticalAnchor = VerticalAnchor.Paragraph };
        for (int i = 0; i < 15; i++)
        {
            Row row = new(document);
            row.Format.Height = 18;
            row.Format.HeightRule = RowHeightRule.Exactly;
            inner.Rows.Add(row);
            row.Cells.Add(new Cell(document));
            row.Cells[0].AddParagraph($"F{i + 1}");
        }

        cell.Paragraphs.Last().AddRun(Text);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(inner).Single().Box.Bounds;
        LayoutRect outerRow = layout.FindBoxes(outer.Rows[0]).Single().Box.Bounds;
        Assert.Equal(TextLeft + 36, bounds.X, 1);
        Assert.Equal(outerRow.Y, bounds.Y, 1);
        Assert.Equal(15 * 18, bounds.Height, 1);
        Assert.True(outerRow.Bottom >= bounds.Bottom - 0.01, "the row holds the table");
        LineBox[] first = CellRows(layout, outer)[0];
        Assert.Equal(2, first.Length);
        Assert.Equal(bounds.Right, first[1].Bounds.X, 1);
        Assert.Empty(layout.Warnings);
    }

    [Fact]
    public void ARowWithTextAroundAFloatSplitsAndGoesOnWithItsLines()
    {
        // The row does not fit below the paragraphs before it: it breaks, the picture and the lines beside it on the first
        // page, the rest of the cell's text on the next, every line once.
        (Document document, Table table, Picture picture) = WithPicture(HorizontalAnchor.Column, 36, VerticalAnchor.Paragraph, 0, text: string.Join(" ", Enumerable.Repeat(Text, 4)));
        Body body = document.Sections[0].Body;
        for (int i = 0; i < 22; i++)
        {
            body.Blocks.Insert(0, new Paragraph(document));
            ((Paragraph)body.Blocks[0]).AddRun("A line before the table.");
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(0, layout.FindBoxes(picture).Single().Page.Index);
        Assert.Equal([0, 1], layout.FindBoxes(table.Rows[0]).Select(f => f.Page.Index));
        List<LineBox[]> rows = CellRows(layout, table);
        Assert.Contains(rows, r => r.Length == 2);
        LineBox[] lines = [.. rows.SelectMany(r => r).OrderBy(l => l.Line.Start)];
        for (int i = 1; i < lines.Length; i++)
        {
            Assert.Equal(lines[i - 1].Line.End, lines[i].Line.Start);
        }

        Assert.Equal(0, lines[0].Line.Start);
        Assert.Equal(lines[0].Content.Text.Text.Length, lines[^1].Line.End);
    }

    [Fact]
    public void Word2010PlacesAFloatNotLaidOutInTheCellOnThePage()
    {
        // Word in compatibility mode 14 with layoutInCell off: the column anchor is the body's column (72 + 36) and the
        // cell's text does not wrap.
        (Document document, Table table, Picture picture) = WithPicture(HorizontalAnchor.Column, 36, VerticalAnchor.Paragraph, 18);
        document.Settings.CompatibilityMode = 14;
        picture.Floating = picture.Floating! with { LayoutInCell = false };

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(picture).Single().Box.Bounds;
        Assert.Equal(72 + 36, bounds.X, 1);
        Assert.All(CellRows(layout, table), row => Assert.Single(row));
    }

    private static (Document Document, Table Table, Picture Picture) WithPicture(HorizontalAnchor horizontal, double x, VerticalAnchor vertical, double y, int column = 0, double height = 72, WrapMode wrap = WrapMode.Square, string? text = null)
    {
        (Document document, Table table) = WithTable();
        Paragraph paragraph = table.Rows[0].Cells[column].Paragraphs.Single();
        Picture picture = paragraph.AddPicture(Pixel, 72, height);
        picture.Floating = new FloatingPlacement
        {
            HorizontalAnchor = horizontal,
            HorizontalOffset = x,
            VerticalAnchor = vertical,
            VerticalOffset = y,
            Wrap = wrap,
            WrapSide = WrapSide.Both,
            DistanceLeft = 0,
            DistanceRight = 0,
            DistanceTop = 0,
            DistanceBottom = 0,
        };
        table.Rows[0].Cells[0].Paragraphs.Single().AddRun(text ?? Text);
        return (document, table, picture);
    }

    private static (Document Document, Table Table) WithTable()
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.PageWidth = 612;
        section.PageSetup.PageHeight = 792;
        section.PageSetup.MarginLeft = 72;
        section.PageSetup.MarginRight = 72;
        section.PageSetup.MarginTop = 72;
        section.PageSetup.MarginBottom = 72;
        section.Body.AddParagraph("Before the table.");
        Table table = section.Body.AddTable(1, 2);
        table.Grid = [234, 234];
        table.Format.Layout = TableLayoutKind.Fixed;
        table.Rows[0].Cells[1].Paragraphs.Single().AddRun("Second cell text.");
        section.Body.AddParagraph("After the table.");
        return (document, table);
    }

    /// <summary>The first cell's lines in rows, page by page: those at one top, left to right.</summary>
    private static List<LineBox[]> CellRows(DocumentLayout layout, Table table)
    {
        Cell cell = table.Rows[0].Cells[0];
        return [.. layout.Pages.SelectMany(p => p.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().Where(l => l.Node is Paragraph { Parent: { } parent } && parent == cell)
            .GroupBy(l => Math.Round(l.Bounds.Y, 2)).OrderBy(g => g.Key).Select(g => g.OrderBy(l => l.Bounds.X).ToArray()))];
    }
}
