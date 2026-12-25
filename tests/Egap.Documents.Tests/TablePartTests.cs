using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Tables that go on in another column or page, and the content of their cells.</summary>
public sealed class TablePartTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    private const double BodyBottom = 300 - 36;

    [Fact]
    public void ATableGoingOnInTheNextColumnIsThereAcross()
    {
        (Document document, Body body) = Page();
        document.Sections[0].PageSetup.ColumnCount = 2;
        Table table = body.AddTable(20, 1);
        for (int i = 0; i < 20; i++)
        {
            table.Rows[i].Cells[0].AddParagraph("r" + i);
        }

        DocumentLayout layout = document.Layout(Isolated);

        List<LayoutBox> parts = [.. layout.FindBoxes(table).Select(p => p.Box)];
        Assert.True(parts.Count >= 2);
        Assert.True(parts[1].Bounds.X >= parts[0].Bounds.Right - 0.01, $"{parts[1].Bounds} beside {parts[0].Bounds}");
        Assert.All(parts[1].Descendants().OfType<LineBox>(), l => Assert.True(l.Bounds.X >= parts[1].Bounds.X - 0.01));
    }

    [Fact]
    public void ARowWithNoRoomForALineAtTheFootMovesOn()
    {
        (Document document, Body body) = Page();
        Spacer(body, 225);
        Table table = body.AddTable(1, 2);
        Fill(table.Rows[0].Cells[0], "a", 3);
        Fill(table.Rows[0].Cells[1], "b", 3);

        DocumentLayout layout = document.Layout(Isolated);

        AssertAllInBody(layout, ("a", 3), ("b", 3));
        Assert.All(layout.Pages.SelectMany(p => p.BodyLines), l => Assert.True(l.Bounds.Bottom <= BodyBottom + 0.01, $"a line ends at {l.Bounds.Bottom}"));
        Assert.Equal(1, Assert.Single(layout.FindBoxes(table)).Page.Index);
    }

    [Theory]
    [InlineData(VerticalAlignment.Top)]
    [InlineData(VerticalAlignment.Center)]
    public void AMergedCellIsCutAtThePagesLastRow(VerticalAlignment alignment)
    {
        (Document document, Body body) = Page();
        Table table = Merged(body, 30);
        Cell merged = table.Rows[0].Cells[0];
        merged.Format.VerticalAlignment = alignment;
        merged.AddParagraph("category");

        DocumentLayout layout = document.Layout(Isolated);

        AssertAllInBody(layout, ("category", null));
        AssertCellsInBody(layout);
        List<(LayoutBox Box, PageLayout Page)> parts = [.. layout.FindBoxes(merged).Select(p => (p.Box, p.Page))];
        Assert.Equal(layout.Pages.Count, parts.Count);
        Assert.Equal(0, layout.PageOf(merged.Blocks[^1])!.Index);
    }

    [Fact]
    public void AMergedCellsTextGoesOnToTheNextPage()
    {
        (Document document, Body body) = Page();
        Table table = Merged(body, 30);
        Fill(table.Rows[0].Cells[0], "m", 25);

        DocumentLayout layout = document.Layout(Isolated);

        AssertAllInBody(layout, ("m", 25));
        AssertCellsInBody(layout);
    }

    [Fact]
    public void AFloatingTablesMergedCellGoesOnToTheNextPage()
    {
        (Document document, Body body) = Page();
        Table table = Merged(body, 30);
        table.Format.Position = new TablePosition();
        Fill(table.Rows[0].Cells[0], "m", 25);

        DocumentLayout layout = document.Layout(Isolated);

        AssertAllInBody(layout, ("m", 25));
        AssertCellsInBody(layout);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void ANestedRowTallerThanAPageSplits(double above)
    {
        (Document document, Body body) = Page();
        Spacer(body, above);
        Table outer = body.AddTable(1, 1);
        Table nested = outer.Rows[0].Cells[0].AddTable(1, 1);
        Fill(nested.Rows[0].Cells[0], "n", 40);
        outer.Rows[0].Cells[0].AddParagraph("after");

        DocumentLayout layout = document.Layout(Isolated);

        AssertAllInBody(layout, ("n", 40), ("after", null));
    }

    [Fact]
    public void TablesAndControlsInAControlInACellAreLaidOut()
    {
        (Document document, Body body) = Page();
        Table table = body.AddTable(1, 1);
        ContentControl control = new(document);
        table.Rows[0].Cells[0].Blocks.Add(control);
        Table nested = new(document);
        nested.AddRow(1).Cells[0].AddParagraph("in a table");
        control.Blocks.Add(nested);
        ContentControl inner = new(document);
        control.Blocks.Add(inner);
        inner.AddParagraph("in a control");

        DocumentLayout layout = document.Layout(Isolated);

        AssertAllInBody(layout, ("in a table", null), ("in a control", null));
    }

    [Fact]
    public void AControlsTextInACellBreaksAcrossPages()
    {
        (Document document, Body body) = Page();
        Table table = body.AddTable(1, 1);
        ContentControl control = new(document);
        table.Rows[0].Cells[0].Blocks.Add(control);
        for (int i = 0; i < 30; i++)
        {
            control.AddParagraph($"c {i}");
        }

        DocumentLayout layout = document.Layout(Isolated);

        AssertAllInBody(layout, ("c", 30));
    }

    [Fact]
    public void AlignedCellsKeepTheirInlineObjectsAndTables()
    {
        (Document document, Body body) = Page();
        Table table = body.AddTable(1, 2);
        Cell logo = table.Rows[0].Cells[0];
        logo.Format.VerticalAlignment = VerticalAlignment.Bottom;
        Shape shape = new(document, ShapeKind.Rectangle, 40, 40);
        logo.AddParagraph().Inlines.Add(shape);
        Table nested = logo.AddTable(1, 1);
        nested.Rows[0].Cells[0].AddParagraph("nested");
        Fill(table.Rows[0].Cells[1], "tall", 8);

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect cell = layout.FindBoxes(logo).Single().Box.Bounds;
        LayoutRect picture = layout.FindBoxes(shape).Single().Box.Bounds;
        LayoutRect inside = layout.FindBoxes(nested).Single().Box.Bounds;
        Assert.True(picture.Y > cell.Y + 20, $"picture moved down: {picture} in {cell}");
        Assert.True(inside.Y >= picture.Bottom - 0.01 && inside.Bottom <= cell.Bottom + 0.01, $"table under it: {inside} in {cell}");
    }

    [Fact]
    public void AColumnOfBoxedTextIsFittedToIt()
    {
        (Document document, Body body) = Page();
        Table table = body.AddTable(1, 2);
        ContentControl boxed = new(document) { Box = BoxStyle.Padded(4) };
        table.Rows[0].Cells[0].Blocks.Add(boxed);
        boxed.AddParagraph("Some words here");
        table.Rows[0].Cells[1].AddParagraph(string.Join(" ", Enumerable.Repeat("a paragraph longer than the page is wide", 4)));

        DocumentLayout layout = document.Layout(Isolated);

        double width = layout.FindBoxes(table.Rows[0].Cells[0]).Single().Box.Bounds.Width;
        Assert.True(width > 40, $"{width}");
    }

    [Fact]
    public void UnequalColumnsAreAtMostFortyFive()
    {
        (Document document, Body body) = Page();
        document.Sections[0].PageSetup.EqualColumnWidths = false;
        document.Sections[0].PageSetup.Columns = [.. Enumerable.Repeat(new TextColumn(1, 1), 200)];
        body.AddParagraph("x");

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(45, layout.Pages[0].Boxes.OfType<AreaBox>().Count(a => a.Area == PageArea.Body));
    }

    [Theory]
    [InlineData(150, 60)]
    [InlineData(60, 150)]
    public void AMergedCellsTextIsThereOnceAcrossColumnsOfDifferentWidths(int first, int second)
    {
        (Document document, Body body) = Page();
        PageSetup setup = document.Sections[0].PageSetup;
        setup.ColumnCount = 2;
        setup.EqualColumnWidths = false;
        setup.Columns = [new TextColumn(first, 18), new TextColumn(second, 0)];
        Table table = Merged(body, 40);
        Cell merged = table.Rows[0].Cells[0];
        string[] words = [.. Enumerable.Range(0, 90).Select(i => "w" + i)];
        merged.AddParagraph(string.Join(" ", words));

        using CancellationTokenSource cancel = new(TimeSpan.FromSeconds(30));
        DocumentLayout layout = document.Layout(Isolated, cancel.Token);

        IEnumerable<string> laid = layout.FindBoxes(merged).SelectMany(p => p.Box.Descendants()).OfType<LineBox>()
            .SelectMany(l => l.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(w => w.StartsWith('w'));
        Assert.Equal(words, laid);
    }

    /// <summary>A table of two columns whose first cell is merged down all its rows.</summary>
    private static Table Merged(Body body, int rows)
    {
        Table table = body.AddTable(rows, 2);
        for (int i = 0; i < rows; i++)
        {
            table.Rows[i].Cells[0].Format.VerticalMerge = i == 0 ? VerticalMerge.Restart : VerticalMerge.Continue;
            table.Rows[i].Cells[1].AddParagraph("row " + i);
        }

        return table;
    }

    /// <summary>A paragraph that takes <paramref name="height"/> points at the top of the page.</summary>
    private static void Spacer(Body body, double height)
    {
        if (height > 0)
        {
            Paragraph paragraph = body.AddParagraph();
            paragraph.Format.LineSpacingRule = LineSpacingRule.Exactly;
            paragraph.Format.LineSpacing = height;
            paragraph.Format.SpaceAfter = 0;
        }
    }

    private static void Fill(BlockContainer container, string name, int lines)
    {
        for (int i = 0; i < lines; i++)
        {
            container.AddParagraph($"{name} {i}");
        }
    }

    private static void AssertCellsInBody(DocumentLayout layout)
    {
        foreach (LayoutBox box in layout.Pages.SelectMany(p => p.Boxes).SelectMany(b => b.Descendants()).Where(b => b is CellBox))
        {
            Assert.True(box.Bounds.Bottom <= BodyBottom + 0.5, $"a cell ends at {box.Bounds.Bottom}");
        }
    }

    /// <summary>Every expected line is on a page once, inside its body; a count of null is the name alone.</summary>
    private static void AssertAllInBody(DocumentLayout layout, params (string Name, int? Lines)[] expected)
    {
        List<LineBox> lines = [.. layout.Pages.SelectMany(p => p.Boxes).SelectMany(b => b.Descendants()).OfType<LineBox>()];
        foreach ((string name, int? count) in expected)
        {
            for (int i = 0; i < (count ?? 1); i++)
            {
                string text = count is null ? name : $"{name} {i}";
                LineBox line = Assert.Single(lines, l => l.Text == text);
                Assert.True(line.Bounds.Bottom <= BodyBottom + 0.01, $"{text} ends at {line.Bounds.Bottom}");
            }
        }
    }

    private static (Document, Body) Page()
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.PageWidth = section.PageSetup.PageHeight = 300;
        section.PageSetup.MarginTop = section.PageSetup.MarginBottom = section.PageSetup.MarginLeft = section.PageSetup.MarginRight = 36;
        return (document, section.Body);
    }
}
