using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Table layout (Phase 6 Build Plan task 18).</summary>
public class TableLayoutTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static IEnumerable<RowBox> Rows(DocumentLayout layout, Table table)
    {
        return layout.FindBoxes(table).SelectMany(b => b.Box.Children).OfType<RowBox>();
    }

    [Fact]
    public void AutofitGivesWideContentMoreRoom()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(1, 2);
        table.Rows[0].Cells[0].Paragraphs.Single().AddRun("x");
        table.Rows[0].Cells[1].Paragraphs.Single().AddRun("a much longer stretch of text that wants a wide column");

        DocumentLayout layout = document.Layout(Isolated);

        CellBox[] cells = [.. Rows(layout, table).Single().Children.Cast<CellBox>()];
        Assert.True(cells[1].Bounds.Width > cells[0].Bounds.Width * 3);
        Assert.True(cells[0].Bounds.Width + cells[1].Bounds.Width <= 468 + 0.5);
    }

    [Fact]
    public void GridWidthsAndPercentTables()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(1, 2);
        table.Grid = [100, 200];
        table.Rows[0].Cells[0].Format.Width = TableWidth.Points(100);
        table.Rows[0].Cells[1].Format.Width = TableWidth.Points(200);
        table.Format.Width = TableWidth.Percent(50);

        DocumentLayout layout = document.Layout(Isolated);

        CellBox[] cells = [.. Rows(layout, table).Single().Children.Cast<CellBox>()];
        Assert.Equal(78, cells[0].Bounds.Width, 1);
        Assert.Equal(156, cells[1].Bounds.Width, 1);
    }

    [Fact]
    public void AnAutofitTableWithoutCellWidthsFitsItsContentNotItsGrid()
    {
        // Word's PDF of a DOCX whose autofit tables have an even grid (4680 twips twice, as Egap writes) and no w:tcW: the
        // columns follow the content, "Row 0" narrow beside a long cell that then takes the rest of the line, and a table of
        // single letters as narrow as they are. A fixed layout, or a width on a cell, keeps the grid.
        Document document = new();
        Body body = document.AddSection().Body;
        Table wide = body.AddTable(1, 2);
        wide.Grid = [234, 234];
        wide.Rows[0].Cells[0].Paragraphs.Single().AddRun("Row 0");
        wide.Rows[0].Cells[1].Paragraphs.Single().AddRun("Two lines: The finance officer agreed to circulate revised figures before the next meeting, and the board to read them.");
        Table narrow = body.AddTable(1, 2);
        narrow.Grid = [234, 234];
        narrow.Rows[0].Cells[0].Paragraphs.Single().AddRun("a");
        narrow.Rows[0].Cells[1].Paragraphs.Single().AddRun("b");
        Table fixedLayout = body.AddTable(1, 2);
        fixedLayout.Grid = [234, 234];
        fixedLayout.Format.Layout = TableLayoutKind.Fixed;
        fixedLayout.Rows[0].Cells[0].Paragraphs.Single().AddRun("a");
        Table oneWidth = body.AddTable(1, 2);
        oneWidth.Grid = [234, 234];
        oneWidth.Rows[0].Cells[0].Format.Width = TableWidth.Points(234);
        oneWidth.Rows[0].Cells[0].Paragraphs.Single().AddRun("a");

        DocumentLayout layout = document.Layout(Isolated);

        CellBox[] Cells(Table table) => [.. Rows(layout, table).Single().Children.Cast<CellBox>()];
        CellBox[] fitted = Cells(wide);
        Assert.True(fitted[0].Bounds.Width < 70, $"{fitted[0].Bounds.Width}");
        Assert.Equal(468, fitted[0].Bounds.Width + fitted[1].Bounds.Width, 1);
        Assert.True(Cells(narrow).Sum(c => c.Bounds.Width) < 60, $"{Cells(narrow).Sum(c => c.Bounds.Width)}");
        Assert.All(Cells(fixedLayout), c => Assert.Equal(234, c.Bounds.Width, 1));
        Assert.All(Cells(oneWidth), c => Assert.Equal(234, c.Bounds.Width, 1));
    }

    [Fact]
    public void VerticalMergeSpansRows()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(3, 2);
        table.Grid = [100, 100];
        table.Rows[0].Cells[0].Format.VerticalMerge = VerticalMerge.Restart;
        table.Rows[1].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;
        table.Rows[2].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;

        DocumentLayout layout = document.Layout(Isolated);

        RowBox[] rows = [.. Rows(layout, table)];
        CellBox merged = (CellBox)rows[0].Children[0];
        Assert.Equal(rows.Sum(r => r.Bounds.Height), merged.Bounds.Height, 1);
        Assert.Single(rows[1].Children);
    }

    [Fact]
    public void AMergedCellTallerThanAPageGoesOnFromRowToPage()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(2, 2);
        table.Grid = [200, 200];
        table.Rows[0].Cells[0].Format.VerticalMerge = VerticalMerge.Restart;
        table.Rows[1].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;
        for (int i = 0; i < 110; i++)
        {
            table.Rows[0].Cells[0].AddParagraph("m" + i);
        }

        table.Rows[0].Cells[1].Paragraphs.Single().AddRun("one");
        table.Rows[1].Cells[1].Paragraphs.Single().AddRun("two");

        DocumentLayout layout = document.Layout(Isolated);

        AssertLinesOnTheBody(layout, "m", 110);
    }

    [Fact]
    public void AMergedCellBesideABreakingRowStaysOnThePageWithRowsAfterIt()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(3, 2);
        table.Grid = [200, 200];
        for (int r = 0; r < 3; r++)
        {
            table.Rows[r].Cells[0].Format.VerticalMerge = r == 0 ? VerticalMerge.Restart : VerticalMerge.Continue;
        }

        for (int i = 0; i < 80; i++)
        {
            table.Rows[0].Cells[0].AddParagraph("m" + i);
        }

        for (int i = 0; i < 100; i++)
        {
            table.Rows[1].Cells[1].AddParagraph("o" + i);
        }

        DocumentLayout layout = document.Layout(Isolated);

        AssertLinesOnTheBody(layout, "m", 80);
        AssertLinesOnTheBody(layout, "o", 100);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(52)]
    public void ANestedTableWithMergedCellsGoesOnToTheNextPage(int lines)
    {
        Document document = new();
        Table outer = document.AddSection().Body.AddTable(1, 1);
        Cell cell = outer.Rows[0].Cells[0];
        for (int i = 0; i < lines; i++)
        {
            cell.AddParagraph("f" + i);
        }

        Table nested = cell.Blocks.Add(new Table(document));
        for (int r = 0; r < 12; r++)
        {
            Row row = nested.Rows.Add(new Row(document));
            row.Cells.Add(new Cell(document)).AddParagraph(r == 0 ? "merged" : "");
            row.Cells.Add(new Cell(document)).AddParagraph("n" + r);
            row.Cells[0].Format.VerticalMerge = r == 0 ? VerticalMerge.Restart : VerticalMerge.Continue;
        }

        cell.AddParagraph("after");

        DocumentLayout layout = document.Layout(Isolated);

        AssertLinesOnTheBody(layout, "n", 12);
        AssertLinesOnTheBody(layout, "after", 1);
    }

    [Fact]
    public void TheRestOfAMergedCellMakesItsLastRowTallEnough()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 28; i++)
        {
            body.AddParagraph("f" + i);
        }

        Table table = body.AddTable(2, 2);
        table.Grid = [200, 200];
        table.Rows[0].Cells[0].Format.VerticalMerge = VerticalMerge.Restart;
        table.Rows[1].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;
        table.Rows[0].Format.Height = 250;
        List<Picture> pictures = [];
        for (int i = 0; i < 3; i++)
        {
            Paragraph paragraph = i == 0 ? table.Rows[0].Cells[0].Paragraphs.Single() : table.Rows[0].Cells[0].AddParagraph();
            pictures.Add(paragraph.AddPicture(Pixel, 100, 200));
        }

        body.AddParagraph("after");

        DocumentLayout layout = document.Layout(Isolated);

        PageLayout last = layout.Pages[^1];
        LineBox after = last.BodyLines.Single(l => l.Text == "after");
        double lowest = layout.Pages.SelectMany((page, index) => index == layout.Pages.Count - 1
            ? page.Boxes.SelectMany(b => b.Descendants()).OfType<ObjectBox>()
            : []).Max(o => o.Bounds.Bottom);
        Assert.True(after.Bounds.Y >= lowest - 0.5, $"the text starts at {after.Bounds.Y}, a picture ends at {lowest}");
    }

    /// <summary>A table whose first column is one merged cell, after <paramref name="filler"/> lines.</summary>
    private static Table MergedColumn(Document document, int filler, int rows)
    {
        Body body = document.AddSection().Body;
        for (int i = 0; i < filler; i++)
        {
            body.AddParagraph("f" + i);
        }

        Table table = body.AddTable(rows, 2);
        table.Grid = [200, 200];
        for (int r = 0; r < rows; r++)
        {
            table.Rows[r].Cells[0].Format.VerticalMerge = r == 0 ? VerticalMerge.Restart : VerticalMerge.Continue;
        }

        return table;
    }

    private static void AddLines(Cell cell, string prefix, int count)
    {
        cell.Paragraphs.Single().AddRun(prefix + 0);
        for (int i = 1; i < count; i++)
        {
            cell.AddParagraph(prefix + i);
        }
    }

    [Fact]
    public void TheRestOfAMergedCellInAFloatingTableStaysOnThePages()
    {
        Document document = new();
        Table table = MergedColumn(document, 0, 2);
        table.Format.Position = new TablePosition();
        AddLines(table.Rows[0].Cells[0], "m", 100);
        table.Rows[0].Cells[1].Paragraphs.Single().AddRun("a");
        table.Rows[1].Cells[1].Paragraphs.Single().AddRun("b");

        DocumentLayout layout = document.Layout(Isolated);

        LineBox[] lines = [.. layout.FindBoxes(table).SelectMany(t => t.Box.Descendants()).OfType<LineBox>().Where(l => l.Text.StartsWith('m'))];
        Assert.Equal(100, lines.Length);
        Assert.All(lines, line => Assert.True(line.Bounds.Bottom <= 720.5, $"{line.Text} ends at {line.Bounds.Bottom}"));
    }

    [Fact]
    public void AMergedCellGoingOnLeavesExactRowsTheirHeight()
    {
        Document document = new();
        Table table = MergedColumn(document, 26, 10);
        foreach (Row row in table.Rows)
        {
            row.Format.Height = 20;
            row.Format.HeightRule = RowHeightRule.Exactly;
        }

        AddLines(table.Rows[0].Cells[0], "m", 30);

        DocumentLayout layout = document.Layout(Isolated);

        Assert.True(layout.Pages.Count > 1);
        Assert.All(Rows(layout, table), row => Assert.Equal(20, row.Bounds.Height, 0.01));
    }

    [Fact]
    public void AMergedCellThatEndedKeepsItsBoxWhileTheRowGoesOn()
    {
        Document document = new();
        Table table = MergedColumn(document, 40, 2);
        table.Rows[0].Cells[0].Paragraphs.Single().AddRun("label");
        for (int i = 0; i < 6; i++)
        {
            table.Rows[0].Cells[1].Paragraphs.Single().AddRun("x ");
        }

        AddLines(table.Rows[1].Cells[1], "b", 100);

        DocumentLayout layout = document.Layout(Isolated);

        RowBox[] parts = [.. Rows(layout, table).Where(r => r.Node == table.Rows[1])];
        Assert.True(parts.Length >= 2, $"{parts.Length} parts");
        Assert.All(parts, part => Assert.Contains(part.Children.OfType<CellBox>(), c => c.Node == table.Rows[0].Cells[0]));
    }

    [Fact]
    public void AMergedCellBesideTheRestOfARowReachesTheRowsBelow()
    {
        Document document = new();
        Table table = MergedColumn(document, 0, 5);
        table.Rows[0].Cells[0].Paragraphs.Single().AddRun("label");
        AddLines(table.Rows[1].Cells[1], "b", 60);
        for (int r = 2; r < 5; r++)
        {
            table.Rows[r].Cells[1].Paragraphs.Single().AddRun("c" + r);
        }

        DocumentLayout layout = document.Layout(Isolated);

        RowBox last = Rows(layout, table).Single(r => r.Node == table.Rows[4]);
        TableBox part = layout.FindBoxes(table).Select(t => (TableBox)t.Box).Last();
        CellBox merged = part.Children.OfType<RowBox>().SelectMany(r => r.Children.OfType<CellBox>()).Single(c => c.Node == table.Rows[0].Cells[0]);
        Assert.Equal(last.Bounds.Bottom, merged.Bounds.Bottom, 0.01);
    }

    private static readonly ImageData Pixel = ImageData.FromBytes(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="))!;

    /// <summary>The lines starting with <paramref name="prefix"/> and a number (or being it) are all there, each on the body.</summary>
    private static void AssertLinesOnTheBody(DocumentLayout layout, string prefix, int count)
    {
        LineBox[] lines = [.. layout.Pages.SelectMany(p => p.BodyLines).Where(l => l.Text == prefix || (l.Text.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(l.Text[prefix.Length..], out _)))];
        Assert.Equal(count, lines.Length);
        Assert.All(lines, line => Assert.True(line.Bounds.Bottom <= 720.5, $"{line.Text} ends at {line.Bounds.Bottom}"));
    }

    [Fact]
    public void HeaderRowsRepeatAndRowsSplit()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(40, 2);
        table.Grid = [200, 200];
        table.Rows[0].Format.IsHeader = true;
        table.Rows[0].Cells[0].Paragraphs.Single().AddRun("Header");
        for (int i = 0; i < 30; i++)
        {
            table.Rows[20].Cells[1].AddParagraph("a line inside one tall cell " + i);
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.True(layout.Pages.Count >= 2);
        RowBox[] rows = [.. Rows(layout, table)];
        Assert.Contains(rows, r => r.IsRepeatedHeader);
        Assert.True(layout.FindBoxes(table.Rows[20]).Count >= 2, "the tall row splits across pages");
        Assert.All(layout.Pages.SelectMany(p => p.BodyLines), line => Assert.True(line.Bounds.Bottom <= 720.5));
    }

    [Fact]
    public void RowsThatMayNotSplitMoveWhole()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 38; i++)
        {
            body.AddParagraph("filler " + i);
        }

        Table table = body.AddTable(1, 1);
        table.Rows[0].Format.CantSplit = true;
        for (int i = 0; i < 10; i++)
        {
            table.Rows[0].Cells[0].AddParagraph("kept together " + i);
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Single(layout.FindBoxes(table.Rows[0]));
        Assert.Equal(1, layout.PageOf(table.Rows[0])!.Index);
    }

    [Fact]
    public void BordersComeFromCellThenTable()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(2, 2);
        Border outside = new(BorderStyle.Single, 1);
        Border inside = new(BorderStyle.Dotted, 0.5);
        Border own = new(BorderStyle.Double, 1.5);
        table.Format.BorderTop = outside;
        table.Format.BorderLeft = outside;
        table.Format.BorderInsideHorizontal = inside;
        table.Format.BorderInsideVertical = inside;
        table.Rows[1].Cells[1].Format.BorderBottom = own;
        table.Rows[0].Cells[0].Format.Shading = new Shading(ShadingPattern.Clear, DocumentColor.FromHex("FF0000"));

        DocumentLayout layout = document.Layout(Isolated);

        CellBox[][] cells = [.. Rows(layout, table).Select(r => r.Children.Cast<CellBox>().ToArray())];
        Assert.Equal(outside, cells[0][0].Borders.Top);
        Assert.Equal(outside, cells[0][0].Borders.Left);
        Assert.Equal(inside, cells[0][0].Borders.Bottom);
        Assert.Equal(inside, cells[0][1].Borders.Left);
        Assert.Equal(own, cells[1][1].Borders.Bottom);
        Assert.Equal(255, cells[0][0].Fill!.Value.R);
    }

    [Fact]
    public void HorizontalBordersTakeRoomAsInWord()
    {
        // Word adds each horizontal border's width to the row below it (the top border to the first row, the bottom border
        // below the last), puts the text under it, and leaves rows of exact height alone; a double border takes three widths.
        static (RowBox[] Rows, LineBox[] Lines) Lay(Action<Table> setUp)
        {
            Document document = new();
            Table table = document.AddSection().Body.AddTable(3, 1);
            foreach (Row row in table.Rows)
            {
                row.Cells[0].Paragraphs.Single().AddRun("x");
            }

            setUp(table);
            DocumentLayout layout = document.Layout(Isolated);
            return ([.. Rows(layout, table)], [.. layout.Pages[0].BodyLines]);
        }

        (RowBox[] plain, LineBox[] plainLines) = Lay(_ => { });
        (RowBox[] ruled, LineBox[] ruledLines) = Lay(t =>
        {
            t.Format.BorderTop = new Border(BorderStyle.Single, 1.5);
            t.Format.BorderInsideHorizontal = new Border(BorderStyle.Single, 0.5);
            t.Format.BorderBottom = new Border(BorderStyle.Double, 0.75);
        });

        Assert.Equal(plain[0].Bounds.Height + 1.5, ruled[0].Bounds.Height, 2);
        Assert.Equal(plain[1].Bounds.Height + 0.5, ruled[1].Bounds.Height, 2);
        Assert.Equal(plain[2].Bounds.Height + 0.5 + 2.25, ruled[2].Bounds.Height, 2);
        Assert.Equal(plainLines[0].Baseline + 1.5, ruledLines[0].Baseline, 2);
        Assert.Equal(plainLines[1].Baseline + 2, ruledLines[1].Baseline, 2);

        (RowBox[] exact, _) = Lay(t =>
        {
            t.Format.BorderInsideHorizontal = new Border(BorderStyle.Single, 1);
            t.Rows[1].Format.Height = 30;
            t.Rows[1].Format.HeightRule = RowHeightRule.Exactly;
        });
        Assert.Equal(30, exact[1].Bounds.Height, 2);
        Assert.Equal(plain[2].Bounds.Height + 1, exact[2].Bounds.Height, 2);

        (RowBox[] atLeast, _) = Lay(t =>
        {
            t.Format.BorderInsideHorizontal = new Border(BorderStyle.Single, 1);
            t.Rows[1].Format.Height = 30;
            t.Rows[1].Format.HeightRule = RowHeightRule.AtLeast;
        });
        Assert.Equal(31, atLeast[1].Bounds.Height, 2);
    }

    [Fact]
    public void BeforeMode15OnlyTablesInTheFlowMoveByTheirCellMargin()
    {
        // Word below mode 15 lines a left-aligned table's first cell text up with its indent and moves a right-aligned table
        // right by its first cell's left margin; a table in a cell keeps its edge where the cell's text starts.
        Document document = new();
        document.Settings.CompatibilityMode = 14;
        Body body = document.AddSection().Body;
        Table left = body.AddTable(1, 1);
        left.Grid = [100];
        left.Format.Layout = TableLayoutKind.Fixed;
        Table right = body.AddTable(1, 1);
        right.Grid = [100];
        right.Format.Layout = TableLayoutKind.Fixed;
        right.Format.Alignment = TableAlignment.Right;
        right.Format.CellMarginLeft = 4;
        right.Format.CellMarginRight = 9;
        Table outer = body.AddTable(1, 1);
        outer.Grid = [300];
        outer.Format.Layout = TableLayoutKind.Fixed;
        Table nested = outer.Rows[0].Cells[0].AddTable(1, 1);
        nested.Grid = [100];
        nested.Format.Layout = TableLayoutKind.Fixed;

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(72 - 5.4, Rows(layout, left).Single().Bounds.X, 2);
        Assert.Equal(72 + 468 + 4, Rows(layout, right).Single().Bounds.Right, 2);
        double cellText = Rows(layout, outer).Single().Bounds.X + 5.4;
        Assert.Equal(cellText, Rows(layout, nested).Single().Bounds.X, 2);
    }

    [Theory]
    [InlineData(14, 72 - 5.4, 1.5)]
    [InlineData(15, 72 + 1.5, 1.5)]
    public void Word2013LayoutMovesALeftAlignedTableRightByHalfItsLeftBorder(int mode, double edge, double nestedShift)
    {
        // From mode 15 Word moves a left-aligned table right by half its left border; a table in a cell moves so in every mode.
        Document document = new();
        document.Settings.CompatibilityMode = mode;
        Body body = document.AddSection().Body;
        Table outer = body.AddTable(1, 1);
        outer.Grid = [300];
        outer.Format.Layout = TableLayoutKind.Fixed;
        outer.Format.BorderLeft = new Border(BorderStyle.Single, 3);
        Table nested = outer.Rows[0].Cells[0].AddTable(1, 1);
        nested.Grid = [100];
        nested.Format.Layout = TableLayoutKind.Fixed;
        nested.Format.BorderLeft = new Border(BorderStyle.Single, 3);

        DocumentLayout layout = document.Layout(Isolated);

        double outerEdge = Rows(layout, outer).Single().Bounds.X;
        Assert.Equal(edge, outerEdge, 2);
        Assert.Equal(outerEdge + 5.4 + nestedShift, Rows(layout, nested).Single().Bounds.X, 2);
    }

    [Theory]
    [InlineData(14, 0.5 * (468 + 10.8 + 7.2))]
    [InlineData(15, 0.5 * 468)]
    public void BeforeMode15APercentageWidthIsAShareOfTheTextWidthAndTheCellMargins(int mode, double width)
    {
        // Word's older layout measures a table to its cells' text, so 50 % is half the text width and the margins outside it.
        Document document = new();
        document.Settings.CompatibilityMode = mode;
        Table table = document.AddSection().Body.AddTable(1, 2);
        table.Grid = [75, 75];
        table.Format.Width = new TableWidth(WidthUnit.Percent, 50);
        table.Format.CellMarginLeft = 10.8;
        table.Format.CellMarginRight = 7.2;

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(width, Rows(layout, table).Single().Bounds.Width, 1);
    }

    [Fact]
    public void ARowWithGridBeforeStartsAfterTheGridColumnsItSkips()
    {
        // Word starts such a row after the skipped columns' grid widths; columns that every row skips fall away.
        Document document = new();
        Table table = document.AddSection().Body.AddTable(2, 3);
        table.Grid = [50, 75, 100];
        table.Format.Layout = TableLayoutKind.Fixed;
        table.Rows[0].Cells[0].Remove();
        table.Rows[0].Format.GridBefore = 1;
        Table skipped = document.Sections[0].Body.AddTable(2, 2);
        skipped.Grid = [50, 75, 100];
        skipped.Format.Layout = TableLayoutKind.Fixed;
        foreach (Row row in skipped.Rows)
        {
            row.Format.GridBefore = 1;
        }

        DocumentLayout layout = document.Layout(Isolated);

        RowBox[] rows = [.. Rows(layout, table)];
        Assert.Equal(rows[1].Children[0].Bounds.X + 50, rows[0].Children[0].Bounds.X, 2);
        Assert.Equal(75, rows[0].Children[0].Bounds.Width, 2);
        RowBox[] skippedRows = [.. Rows(layout, skipped)];
        Assert.Equal(72, skippedRows[0].Children[0].Bounds.X, 2);
        Assert.Equal(175, skippedRows[0].Bounds.Width, 2);
    }

    [Fact]
    public void ATableFromDocxWithoutCellMarginsHasNone()
    {
        // Word gives no cell margin to a table that its file and styles give none; tables made in code keep Word's 0.08 in.
        Document fromDocx = OfficeMathTests.LoadDocx("""
            <w:tbl><w:tblPr><w:tblW w:w="2000" w:type="dxa"/><w:tblLayout w:type="fixed"/></w:tblPr><w:tblGrid><w:gridCol w:w="2000"/></w:tblGrid>
            <w:tr><w:tc><w:p><w:r><w:t>x</w:t></w:r></w:p></w:tc></w:tr></w:tbl><w:p/>
            """);
        Table table = fromDocx.Sections[0].Body.Tables.Single();
        DocumentLayout layout = fromDocx.Layout(Isolated);
        RowBox row = Rows(layout, table).Single();
        LineBox line = layout.Pages[0].BodyLines.First(l => l.Text.StartsWith('x'));
        Assert.Equal(row.Bounds.X, line.Bounds.X, 2);
        Assert.Equal(72, row.Bounds.X, 2);

        Document inCode = new();
        Table made = inCode.AddSection().Body.AddTable(1, 1);
        made.Rows[0].Cells[0].Paragraphs.Single().AddRun("x");
        DocumentLayout madeLayout = inCode.Layout(Isolated);
        Assert.Equal(Rows(madeLayout, made).Single().Bounds.X + 5.4, madeLayout.Pages[0].BodyLines.First(l => l.Text.StartsWith('x')).Bounds.X, 2);
    }

    [Fact]
    public void HeaderRowsTallerThanThePageStopRepeating()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(6, 1);
        table.Rows[0].Format.IsHeader = true;
        table.Rows[0].Format.Height = 700;
        table.Rows[0].Format.HeightRule = RowHeightRule.Exactly;
        foreach (Row row in table.Rows.Skip(1))
        {
            row.Format.Height = 300;
            row.Format.HeightRule = RowHeightRule.Exactly;
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(6, Rows(layout, table).Count(r => !r.IsRepeatedHeader));
        Assert.True(layout.Pages.Count < 10);
    }
}
