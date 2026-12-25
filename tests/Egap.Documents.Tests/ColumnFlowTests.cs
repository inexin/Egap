using Egap.Documents.Layout;

using Xunit;

namespace Egap.Documents.Tests;

/// <summary>Where text goes on from a column, and where a section that goes on on the same page starts.</summary>
public class ColumnFlowTests
{
    private const double BodyBottom = 264;

    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    [Fact]
    public void ASplitParagraphGoesOnInTheNextColumn()
    {
        Document document = new();
        Section section = Add(document);
        section.PageSetup.ColumnCount = 2;
        Spacer(section.Body, 190);
        Paragraph paragraph = section.Body.AddParagraph(string.Join(" ", Enumerable.Repeat("word", 40)));

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Single(layout.Pages);
        Assert.Contains(layout.FindBoxes(paragraph), p => p.Box.Bounds.X > 100);
    }

    [Fact]
    public void ASectionAfterColumnsStartsBelowTheLongest()
    {
        Document document = new();
        Section columns = Add(document);
        columns.PageSetup.ColumnCount = 2;
        for (int i = 0; i < 12; i++)
        {
            columns.Body.AddParagraph("c" + i);
        }

        Section after = Add(document);
        after.PageSetup.SectionStart = SectionStart.Continuous;
        Paragraph paragraph = after.Body.AddParagraph("after");

        DocumentLayout layout = document.Layout(Isolated);

        double lowest = layout.Pages[0].BodyLines.Where(l => l.Text != "after").Max(l => l.Bounds.Bottom);
        LineBox line = layout.Pages.SelectMany(p => p.BodyLines).Single(l => l.Text == "after");
        Assert.True(layout.PageOf(paragraph)!.Index > 0 || line.Bounds.Y >= lowest - 0.01, $"it starts at {line.Bounds.Y}, above {lowest}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASectionWithNoRoomAtTheFootStartsOnTheNextPage(bool row)
    {
        Document document = new();
        Spacer(Add(document).Body, 223);
        Section after = Add(document);
        after.PageSetup.SectionStart = SectionStart.Continuous;
        if (row)
        {
            Table table = after.Body.AddTable(1, 1);
            table.Rows[0].Format.Height = 100;
            table.Rows[0].Format.HeightRule = RowHeightRule.Exactly;
            table.Rows[0].Cells[0].AddParagraph("after");
        }
        else
        {
            after.Body.AddParagraph("after");
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(2, layout.Pages.Count);
        Assert.All(
            layout.Pages.SelectMany(p => p.Boxes).SelectMany(b => b.Descendants()).Where(b => b is LineBox or RowBox),
            b => Assert.True(b.Bounds.Bottom <= BodyBottom + 0.01, $"a box ends at {b.Bounds.Bottom}"));
    }

    [Fact]
    public void AnItemThatEndedIsNotLaidAgainWhenItsNeighbourWaits()
    {
        Document document = new();
        Spacer(Add(document).Body, 100);
        Section after = Add(document);
        after.PageSetup.SectionStart = SectionStart.Continuous;
        after.PageSetup.ColumnCount = 2;
        FlexContainer flex = new(document);
        after.Body.Blocks.Add(flex);
        FlexItem tall = flex.AddItem();
        tall.AddParagraph("first");
        Paragraph line = tall.AddParagraph("tall");
        line.Format.LineSpacingRule = LineSpacingRule.Exactly;
        line.Format.LineSpacing = 170;
        flex.AddItem().AddParagraph("short");

        using CancellationTokenSource cancel = new(TimeSpan.FromSeconds(30));
        DocumentLayout layout = document.Layout(Isolated, cancel.Token);

        List<LineBox> lines = [.. layout.Pages.SelectMany(p => p.Boxes).SelectMany(b => b.Descendants()).OfType<LineBox>()];
        Assert.Single(lines, l => l.Text == "short");
        Assert.Single(lines, l => l.Text == "tall");
    }

    private static void Spacer(Body body, double height)
    {
        Paragraph paragraph = body.AddParagraph();
        paragraph.Format.LineSpacingRule = LineSpacingRule.Exactly;
        paragraph.Format.LineSpacing = height;
        paragraph.Format.SpaceAfter = 0;
    }

    private static Section Add(Document document)
    {
        Section section = document.AddSection();
        section.PageSetup.PageWidth = section.PageSetup.PageHeight = 300;
        section.PageSetup.MarginTop = section.PageSetup.MarginBottom = section.PageSetup.MarginLeft = section.PageSetup.MarginRight = 36;
        return section;
    }
}
