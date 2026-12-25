using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Content taller than the room left goes on in the next column or page, with none of it outside the body.</summary>
public sealed class PageSplitTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    private const double BodyBottom = 300 - 36;

    [Fact]
    public void AFlexLineMovedToTheNextPageStillSplits()
    {
        (Document document, Body body) = Page();
        FlexContainer flex = new(document) { Layout = new FlexLayout { Direction = FlexDirection.Column } };
        body.Blocks.Add(flex);
        Fill(flex.AddItem(), "first", 10);
        Fill(flex.AddItem(), "long", 30);

        AssertAllInBody(document.Layout(Isolated), ("first", 10), ("long", 30));
    }

    [Fact]
    public void AGridRowMovedToTheNextPageStillSplits()
    {
        (Document document, Body body) = Page();
        GridContainer grid = new(document);
        body.Blocks.Add(grid);
        Fill(grid.AddItem(), "first", 10);
        Fill(grid.AddItem(), "long", 30);

        AssertAllInBody(document.Layout(Isolated), ("first", 10), ("long", 30));
    }

    [Fact]
    public void GridRowsAnItemSpansAreSplitWhenTallerThanAPage()
    {
        (Document document, Body body) = Page();
        GridContainer grid = new(document) { Layout = new GridLayout { Columns = [GridTrack.Points(60), GridTrack.Fraction(1)] } };
        body.Blocks.Add(grid);
        GridItem nav = grid.AddItem("nav");
        (nav.Row, nav.Column, nav.RowSpan) = (1, 1, 2);
        GridItem main = grid.AddItem();
        (main.Row, main.Column) = (1, 2);
        GridItem aside = grid.AddItem();
        (aside.Row, aside.Column) = (2, 2);
        Fill(main, "main", 35);
        Fill(aside, "aside", 3);

        DocumentLayout layout = document.Layout(Isolated);

        AssertAllInBody(layout, ("main", 35), ("aside", 3));
        LineBox lastMain = Line(layout, "main 34"), firstAside = Line(layout, "aside 0");
        Assert.Equal(layout.PageOf(main.Blocks[^1])!.Index, layout.PageOf(aside.Blocks[0])!.Index);
        Assert.True(firstAside.Bounds.Y >= lastMain.Bounds.Bottom - 0.01, "the second row comes after the first");
    }

    [Fact]
    public void ManyHugeSpansArePlacedWithLittleWork()
    {
        Document document = new();
        GridContainer grid = new(document)
        {
            Layout = new GridLayout { AutoFlow = GridAutoFlow.RowDense, Columns = [.. Enumerable.Repeat(GridTrack.Points(1), 999)] },
        };
        GridItem first = grid.AddItem();
        (first.Row, first.Column) = (500, 999);
        GridItem second = grid.AddItem();
        (second.RowSpan, second.ColumnSpan) = (500, 999);

        long before = GC.GetAllocatedBytesForCurrentThread();
        GridPlacement placement = Paginator.PlaceGridItems(grid);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((500, 0), (placement.Slots[1].Row, placement.Slots[1].Column));
        Assert.True(allocated < 1_000_000, $"{allocated} bytes");
    }

    private static void Fill(BlockContainer container, string name, int lines)
    {
        for (int i = 0; i < lines; i++)
        {
            container.AddParagraph($"{name} {i}");
        }
    }

    private static LineBox Line(DocumentLayout layout, string text)
    {
        return layout.Pages.SelectMany(p => p.BodyLines).Single(l => l.Text == text);
    }

    /// <summary>Every line of each named run of paragraphs is on a page once, inside its body.</summary>
    private static void AssertAllInBody(DocumentLayout layout, params (string Name, int Lines)[] expected)
    {
        List<LineBox> lines = [.. layout.Pages.SelectMany(p => p.BodyLines)];
        foreach ((string name, int count) in expected)
        {
            for (int i = 0; i < count; i++)
            {
                LineBox line = Assert.Single(lines, l => l.Text == $"{name} {i}");
                Assert.True(line.Bounds.Bottom <= BodyBottom + 0.01, $"{name} {i} ends at {line.Bounds.Bottom}");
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
