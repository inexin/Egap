using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>
/// Floating tables in headers and footers, as Word lays them out. Measured on Word's PDF export of a Letter page with
/// 1-inch margins and the header and footer half an inch from the edges, a floating table 100 points wide in the header or
/// footer before a paragraph of text: the table is placed on the page by its anchors (a text anchor's top is the
/// paragraph after it, its column and text anchors the margins), on every page that shows the header; the body's text
/// wraps around it on both sides; in compatibility mode 15 the header's or footer's text does too, and not in mode 14;
/// the header does not grow to hold the table.
/// </summary>
public class FloatInHeaderTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };
    private const double Margin = 72;
    private const double HeaderTop = 36;
    private static readonly string Words = string.Join(" ", Enumerable.Repeat("lorem ipsum dolor sit amet in consectetur adipiscing elit id sed do eiusmod tempor", 5));

    [Fact]
    public void AHeaderTableIsPlacedOnEveryPageAndTheBodyWrapsAroundIt()
    {
        // Word, page anchors 150 across and 100 down: the table on each page at 150, 100, the body's lines beside it on both
        // sides (72 to 150 and from 250), none over it.
        (Document document, Table table, _) = WithHeaderTable(new TablePosition { HorizontalAnchor = HorizontalAnchor.Page, HorizontalOffset = 150, VerticalAnchor = VerticalAnchor.Page, VerticalOffset = 100 }, pages: 2);

        DocumentLayout layout = document.Layout(Isolated);

        Assert.True(layout.Pages.Count >= 2);
        IReadOnlyList<(PageLayout Page, LayoutBox Box)> placed = layout.FindBoxes(table);
        Assert.Equal(layout.Pages.Count, placed.Count);
        foreach ((PageLayout page, LayoutBox box) in placed)
        {
            Assert.Equal(150, box.Bounds.X, 1);
            Assert.Equal(100, box.Bounds.Y, 1);
            List<LineBox> beside = [.. BodyLines(page).Where(l => l.Bounds.Bottom > box.Bounds.Y + 0.01 && l.Bounds.Y < box.Bounds.Bottom - 0.01)];
            Assert.NotEmpty(beside);
            Assert.All(beside, l => Assert.True(l.Bounds.Right <= box.Bounds.X + 0.01 || l.Bounds.X >= box.Bounds.Right - 0.01, $"line {l.Bounds} over the table {box.Bounds}"));
            Assert.Contains(beside, l => l.Bounds.Right <= box.Bounds.X + 0.01);
            Assert.Contains(beside, l => l.Bounds.X >= box.Bounds.Right - 0.01);
        }

        Assert.Empty(layout.Warnings);
    }

    [Theory]
    [InlineData(15, true)]
    [InlineData(14, false)]
    public void TheHeadersTextWrapsAroundItsTableFromMode15(int mode, bool wraps)
    {
        // Word, text anchors 36 across and 0 down: the table at the header's top, 36 in from the margin (the first cell's
        // text there in mode 14); in mode 15 the header's lines go on both sides of it, in mode 14 across it.
        (Document document, Table table, HeaderFooter header) = WithHeaderTable(new TablePosition { HorizontalAnchor = HorizontalAnchor.Column, HorizontalOffset = 36, VerticalAnchor = VerticalAnchor.Paragraph });
        document.Settings.CompatibilityMode = mode;

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(table)[0].Box.Bounds;
        Assert.Equal(Margin + 36 - (mode < 15 ? 5.4 : 0), bounds.X, 1);
        Assert.Equal(HeaderTop, bounds.Y, 1);
        List<LineBox> lines = [.. ((ParagraphBox)layout.FindBoxes(header.Paragraphs.Last()).First(b => b.Box is ParagraphBox).Box).Lines];
        List<LineBox> beside = [.. lines.Where(l => l.Bounds.Bottom > bounds.Y + 0.01 && l.Bounds.Y < bounds.Bottom - 0.01)];
        Assert.NotEmpty(beside);
        bool clear = beside.TrueForAll(l => l.Bounds.Right <= bounds.X + 0.01 || l.Bounds.X >= bounds.Right - 0.01);
        Assert.Equal(wraps, clear);
        Assert.Empty(layout.Warnings);
    }

    [Fact]
    public void AHeaderFloatOverOneColumnLeavesThatColumnEmpty()
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.EqualColumnWidths = false;
        section.PageSetup.Columns = [new TextColumn(216, 36), new TextColumn(216, 0)];
        Table table = section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddTable(1, 1);
        table.Grid = [216];
        table.Format.Layout = TableLayoutKind.Fixed;
        table.Format.Position = new TablePosition { HorizontalAnchor = HorizontalAnchor.Page, HorizontalOffset = 324, VerticalAnchor = VerticalAnchor.Page };
        table.Rows[0].Format.Height = 790;
        table.Rows[0].Format.HeightRule = RowHeightRule.Exactly;
        for (int i = 0; i < 100; i++)
        {
            section.Body.AddParagraph("line " + i);
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.All(layout.Pages.SelectMany(p => p.BodyLines), l => Assert.True(l.Bounds.X < 306, $"line at {l.Bounds} under the header's picture"));
        Assert.Equal(100, layout.Pages.Sum(p => p.BodyLines.Count()));
    }

    [Fact]
    public void TheHeaderDoesNotGrowToHoldItsTable()
    {
        // Word: a table of six 18-point rows under a one-line header reaches down to 144; the body still starts at the top
        // margin and wraps around it.
        (Document document, Table table, _) = WithHeaderTable(new TablePosition { HorizontalAnchor = HorizontalAnchor.Column, HorizontalOffset = 36, VerticalAnchor = VerticalAnchor.Paragraph }, rows: 6, headerText: "Header text.");

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(table)[0].Box.Bounds;
        Assert.Equal(HeaderTop + 108, bounds.Bottom, 1);
        PageLayout page = layout.Pages[0];
        Assert.Equal(Margin, page.Boxes.OfType<AreaBox>().Single(a => a.Area == PageArea.Body).Bounds.Y, 1);
        Assert.Contains(BodyLines(page), l => l.Bounds.Y < bounds.Bottom && l.Bounds.X >= bounds.Right - 0.01);
    }

    [Fact]
    public void Mode14PutsAMarginAnchorWithNoOffsetAtTheParagraph()
    {
        // Word 2010: a margin anchor 0 down puts the table at the header's top (36), not at the top margin (72); 5 down is
        // the top margin + 5.
        (Document document, Table table, _) = WithHeaderTable(new TablePosition { HorizontalAnchor = HorizontalAnchor.Margin, HorizontalOffset = 36, VerticalAnchor = VerticalAnchor.Margin });
        document.Settings.CompatibilityMode = 14;

        Assert.Equal(HeaderTop, document.Layout(Isolated).FindBoxes(table)[0].Box.Bounds.Y, 1);

        table.Format.Position = table.Format.Position! with { VerticalOffset = 5 };
        Assert.Equal(Margin + 5, document.Layout(Isolated).FindBoxes(table)[0].Box.Bounds.Y, 1);

        document.Settings.CompatibilityMode = 15;
        table.Format.Position = table.Format.Position with { VerticalOffset = 0 };
        Assert.Equal(Margin, document.Layout(Isolated).FindBoxes(table)[0].Box.Bounds.Y, 1);
    }

    [Fact]
    public void AFootersTextWrapsAroundItsTableAndTheFooterGrowsUpwards()
    {
        // Word, page anchors 300 across and 690 down: the footer's lines on both sides of the table, more of them, so the
        // footer starts higher and still ends half an inch above the page's foot; the body's last lines wrap too.
        Document document = new();
        Section section = Page(document);
        section.Body.AddParagraph(Words);
        HeaderFooter footer = section.HeadersFooters.GetOrAdd(HeaderFooterKind.FooterPrimary);
        Table table = AddTable(footer, new TablePosition { HorizontalAnchor = HorizontalAnchor.Page, HorizontalOffset = 300, VerticalAnchor = VerticalAnchor.Page, VerticalOffset = 690 }, 3);
        Paragraph text = footer.AddParagraph("Footer text " + Words);
        text.Format.SpaceAfter = 0;

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect bounds = layout.FindBoxes(table).Single().Box.Bounds;
        Assert.Equal(690, bounds.Y, 1);
        AreaBox area = layout.Pages[0].Boxes.OfType<AreaBox>().Single(a => a.Area == PageArea.Footer);
        Assert.Equal(792 - 36, area.Bounds.Bottom, 1);
        List<LineBox> lines = [.. ((ParagraphBox)layout.FindBoxes(text).First(b => b.Box is ParagraphBox).Box).Lines];
        Assert.Equal(area.Bounds.Bottom, lines.Max(l => l.Bounds.Bottom), 1);
        List<LineBox> beside = [.. lines.Where(l => l.Bounds.Bottom > bounds.Y + 0.01 && l.Bounds.Y < bounds.Bottom - 0.01)];
        Assert.Contains(beside, l => l.Bounds.Right <= bounds.X + 0.01);
        Assert.Contains(beside, l => l.Bounds.X >= bounds.Right - 0.01);
        Assert.All(beside, l => Assert.True(l.Bounds.Right <= bounds.X + 0.01 || l.Bounds.X >= bounds.Right - 0.01));
    }

    [Fact]
    public void AFirstPageHeadersTableIsOnlyOnTheFirstPage()
    {
        (Document document, Table table, _) = WithHeaderTable(new TablePosition { VerticalAnchor = VerticalAnchor.Paragraph }, pages: 2, kind: HeaderFooterKind.HeaderFirst);
        document.Sections[0].PageSetup.DifferentFirstPage = true;

        DocumentLayout layout = document.Layout(Isolated);

        Assert.True(layout.Pages.Count >= 2);
        Assert.Equal(0, layout.FindBoxes(table).Single().Page.Index);
    }

    [Fact]
    public void AParagraphGoingOnOntoAPageWithAHeaderTableWrapsAroundIt()
    {
        // The first page's header has no table; the even page's has one that reaches into the body, and the paragraph that
        // goes on from the first page flows around it.
        (Document document, Table table, _) = WithHeaderTable(new TablePosition { HorizontalAnchor = HorizontalAnchor.Page, HorizontalOffset = 150, VerticalAnchor = VerticalAnchor.Page, VerticalOffset = 72 }, pages: 2, kind: HeaderFooterKind.HeaderEven);
        document.Settings.EvenAndOddHeaders = true;

        DocumentLayout layout = document.Layout(Isolated);

        (PageLayout page, LayoutBox box) = layout.FindBoxes(table)[0];
        Assert.Equal(1, page.Index);
        Assert.Contains(document.Sections[0].Body.Paragraphs, p => layout.FindBoxes(p).Select(b => b.Page.Index).Distinct().Count() == 2);
        List<LineBox> beside = [.. BodyLines(page).Where(l => l.Bounds.Bottom > box.Bounds.Y + 0.01 && l.Bounds.Y < box.Bounds.Bottom - 0.01)];
        Assert.NotEmpty(beside);
        Assert.All(beside, l => Assert.True(l.Bounds.Right <= box.Bounds.X + 0.01 || l.Bounds.X >= box.Bounds.Right - 0.01, $"line {l.Bounds} over the table {box.Bounds}"));
    }

    [Fact]
    public void TextAroundFloatsKeepsItsFirstLineWithTheRest()
    {
        // With a header table on the page the body flows around floats: a paragraph whose first line alone would end the page
        // goes to the next page whole (widow and orphan control), as without floats.
        Document document = new();
        Section section = Page(document);
        HeaderFooter header = section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary);
        AddTable(header, new TablePosition { HorizontalAnchor = HorizontalAnchor.Page, HorizontalOffset = 300, VerticalAnchor = VerticalAnchor.Page, VerticalOffset = 100 }, 3);
        header.AddParagraph("Header text.");
        for (int i = 0; i < 80; i++)
        {
            section.Body.AddParagraph(i % 2 == 0 ? Words : "One line.");
        }

        DocumentLayout layout = document.Layout(Isolated);

        foreach (Paragraph paragraph in section.Body.Paragraphs)
        {
            List<(PageLayout Page, LayoutBox Box)> parts = [.. layout.FindBoxes(paragraph).Where(p => p.Box is ParagraphBox)];
            if (parts.Count > 1)
            {
                Assert.True(((ParagraphBox)parts[0].Box).Lines.Count > 1, "an orphan first line");
                Assert.True(((ParagraphBox)parts[^1].Box).Lines.Count > 1, "a widow last line");
            }
        }
    }

    [Fact]
    public void AFloatingTableInAHeadersFloatingTableFloatsInItsCell()
    {
        // A header's floating table floats, and so does one in its cell, against the cell: neither warns.
        (Document document, Table table, _) = WithHeaderTable(new TablePosition { VerticalAnchor = VerticalAnchor.Paragraph });
        Cell cell = table.Rows[0].Cells[0];
        Table inner = new(document);
        cell.Blocks.Add(inner);
        inner.Rows.Add(new Row(document));
        inner.Rows[0].Cells.Add(new Cell(document));
        inner.Rows[0].Cells[0].AddParagraph("inner");
        inner.Format.Position = new TablePosition { VerticalAnchor = VerticalAnchor.Page, VerticalOffset = 500 };

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Empty(layout.Warnings);
        LayoutRect cellBox = layout.FindBoxes(cell)[0].Box.Bounds;
        Assert.Equal(cellBox.Y + 500, layout.FindBoxes(inner)[0].Box.Bounds.Y, 1);
    }

    private static (Document Document, Table Table, HeaderFooter Header) WithHeaderTable(TablePosition position, int pages = 1, int rows = 3, string? headerText = null, HeaderFooterKind kind = HeaderFooterKind.HeaderPrimary)
    {
        Document document = new();
        document.Settings.CompatibilityMode = 15;
        Section section = Page(document);
        for (int i = 0; i < pages * 12; i++)
        {
            section.Body.AddParagraph(Words);
        }

        HeaderFooter header = section.HeadersFooters.GetOrAdd(kind);
        Table table = AddTable(header, position, rows);
        header.AddParagraph(headerText ?? "Header text " + Words);
        return (document, table, header);
    }

    private static Table AddTable(HeaderFooter story, TablePosition position, int rows)
    {
        Table table = story.AddTable(rows, 1);
        table.Grid = [100];
        table.Format.Layout = TableLayoutKind.Fixed;
        table.Format.Position = position with { DistanceLeft = 0, DistanceRight = 0, DistanceTop = 0, DistanceBottom = 0 };
        for (int r = 0; r < rows; r++)
        {
            table.Rows[r].Format.Height = 18;
            table.Rows[r].Format.HeightRule = RowHeightRule.Exactly;
            table.Rows[r].Cells[0].Paragraphs.Single().AddRun($"H{r + 1}");
        }

        return table;
    }

    private static Section Page(Document document)
    {
        Section section = document.AddSection();
        section.PageSetup.PageWidth = 612;
        section.PageSetup.PageHeight = 792;
        section.PageSetup.MarginLeft = Margin;
        section.PageSetup.MarginRight = Margin;
        section.PageSetup.MarginTop = Margin;
        section.PageSetup.MarginBottom = Margin;
        section.PageSetup.HeaderDistance = HeaderTop;
        section.PageSetup.FooterDistance = 36;
        return section;
    }

    private static List<LineBox> BodyLines(PageLayout page)
    {
        return [.. page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Body).SelectMany(a => a.Descendants()).OfType<LineBox>()];
    }
}
