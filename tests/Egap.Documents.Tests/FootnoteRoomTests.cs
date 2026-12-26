using Egap.Documents.Layout;

using Xunit;

namespace Egap.Documents.Tests;

/// <summary>Footnotes are on the page of their reference, under the text, in its column.</summary>
public class FootnoteRoomTests
{
    private const double BodyBottom = 264;

    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    public enum Holder
    {
        Frame,
        CellControl,
        FlexItem,
        ScaledGroup,
    }

    [Theory]
    [InlineData(Holder.Frame)]
    [InlineData(Holder.CellControl)]
    [InlineData(Holder.FlexItem)]
    [InlineData(Holder.ScaledGroup)]
    public void AFootnoteIsPrintedWhereverItsReferenceIs(Holder holder)
    {
        (Document document, Body body) = Page();
        Paragraph paragraph;
        switch (holder)
        {
            case Holder.Frame:
                paragraph = body.AddParagraph("framed");
                paragraph.Format.Frame = new FramePosition { Width = 100 };
                break;
            case Holder.CellControl:
                ContentControl control = new(document);
                body.AddTable(1, 1).Rows[0].Cells[0].Blocks.Add(control);
                paragraph = control.AddParagraph("in a control");
                break;
            case Holder.FlexItem:
                FlexContainer flex = new(document);
                body.Blocks.Add(flex);
                paragraph = flex.AddItem().AddParagraph("in an item");
                break;
            default:
                ContentControl group = new(document) { Paging = new GroupPaging { ScaleToFit = true } };
                body.Blocks.Add(group);
                for (int i = 0; i < 14; i++)
                {
                    group.AddParagraph("line " + i);
                }

                paragraph = group.AddParagraph("scaled");
                break;
        }

        paragraph.AddFootnote(" the note");

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Single(NoteLines(layout.Pages[0]), l => l.Text == "1 the note");
    }

    [Fact]
    public void AFootnoteIsPrintedOnItsOwnPageOnly()
    {
        (Document document, Body body) = Page();
        body.AddParagraph("text").AddFootnote(" the note");
        for (int i = 0; i < 30; i++)
        {
            body.AddParagraph("line " + i);
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.True(layout.Pages.Count > 1);
        Assert.Equal(1, layout.Pages.Sum(p => NoteLines(p).Count(l => l.Text == "1 the note")));
        Assert.Single(NoteLines(layout.Pages[0]));
    }

    [Fact]
    public void TableRowsLeaveRoomForTheirFootnotes()
    {
        (Document document, Body body) = Page();
        Table table = body.AddTable(14, 1);
        for (int i = 0; i < 14; i++)
        {
            table.Rows[i].Cells[0].Blocks.Clear();
            Paragraph paragraph = table.Rows[i].Cells[0].AddParagraph("row " + i);
            if (i == 9)
            {
                paragraph.AddFootnote("first<br>second".Replace("<br>", "\v", StringComparison.Ordinal));
            }
        }

        DocumentLayout layout = document.Layout(Isolated);

        AssertNoteClear(layout);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void ARowMovedOnTakesItsFootnoteWithIt(int lines)
    {
        (Document document, Body body) = Page();
        Spacer(body, 210);
        Table table = body.AddTable(1, 1);
        Cell cell = table.Rows[0].Cells[0];
        cell.Blocks.Clear();
        Paragraph paragraph = cell.AddParagraph("moved");
        paragraph.AddFootnote(" the note");
        for (int i = 1; i < lines; i++)
        {
            cell.AddParagraph("more " + i);
        }

        DocumentLayout layout = document.Layout(Isolated);

        int at = layout.PageOf(paragraph)!.Index;
        Assert.Equal(at, Assert.Single(layout.Pages, p => NoteLines(p).Any()).Index);
        AssertNoteClear(layout);
    }

    [Fact]
    public void AColumnsFootnoteStaysUnderItsColumn()
    {
        (Document document, Body body) = Page();
        document.Sections[0].PageSetup.ColumnCount = 2;
        for (int i = 0; i < 14; i++)
        {
            Paragraph paragraph = body.AddParagraph("l" + i);
            if (i == 12)
            {
                paragraph.AddFootnote(" the note");
            }
        }

        DocumentLayout layout = document.Layout(Isolated);

        AreaBox notes = Assert.Single(layout.Pages[0].Boxes.OfType<AreaBox>(), a => a.Area == PageArea.Notes);
        Assert.True(notes.Bounds.X > 100, $"the note is at {notes.Bounds.X}");
        Assert.True(notes.Bounds.Width < 120, $"the note is {notes.Bounds.Width} wide");
        AssertNoteClear(layout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFloatInAColumnsNoteStaysWithItsColumnWhenThePageGoesOnInOne(bool table)
    {
        (Document document, Body body) = Page();
        document.Sections[0].PageSetup.ColumnCount = 2;
        for (int i = 0; i < 14; i++)
        {
            body.AddParagraph("l" + i);
        }

        Footnote note = body.Paragraphs.Last().AddFootnote(" the note");
        Shape shape = new(document, ShapeKind.Rectangle, 20, 20) { Floating = new FloatingPlacement() };
        note.Story.Blocks.OfType<Paragraph>().First().Inlines.Add(shape);
        if (table)
        {
            Table grid = note.Story.Blocks.Add(new Table(document));
            grid.Rows.Add(new Row(document)).Cells.Add(new Cell(document)).AddParagraph("cell");
        }

        Section after = document.AddSection();
        after.PageSetup.PageWidth = after.PageSetup.PageHeight = 300;
        after.PageSetup.SectionStart = SectionStart.Continuous;
        after.Body.AddParagraph("one column");

        DocumentLayout layout = document.Layout(Isolated);

        LayoutRect placed = layout.FindBoxes(shape).Single().Box.Bounds;
        Assert.True(placed.X > 100, $"the shape is at {placed.X}");
    }

    private static IEnumerable<LineBox> NoteLines(PageLayout page)
    {
        return page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes).SelectMany(a => a.Descendants().OfType<LineBox>());
    }

    /// <summary>No footnote area covers a line of the body.</summary>
    private static void AssertNoteClear(DocumentLayout layout)
    {
        foreach (PageLayout page in layout.Pages)
        {
            foreach (AreaBox notes in page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes))
            {
                LayoutRect area = notes.Bounds;
                Assert.Equal(BodyBottom, area.Bottom, 1);
                Assert.All(page.BodyLines, l => Assert.False(
                    l.Bounds.Bottom > area.Y + 0.01 && l.Bounds.X < area.Right - 0.01 && l.Bounds.Right > area.X + 0.01,
                    $"{l.Text} ends at {l.Bounds.Bottom}, the notes start at {area.Y}"));
            }
        }
    }

    private static void Spacer(Body body, double height)
    {
        Paragraph paragraph = body.AddParagraph();
        paragraph.Format.LineSpacingRule = LineSpacingRule.Exactly;
        paragraph.Format.LineSpacing = height;
        paragraph.Format.SpaceAfter = 0;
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
