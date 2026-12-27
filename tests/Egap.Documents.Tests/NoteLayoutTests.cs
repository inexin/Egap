using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Footnotes and endnotes in layout (Phase 6 Build Plan task 20).</summary>
public class NoteLayoutTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    [Fact]
    public void FootnotesSitAtTheFootOfTheirPage()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Footnote first = body.AddParagraph("Text with a note").AddFootnote(" The note's text.");
        for (int i = 0; i < 60; i++)
        {
            body.AddParagraph("filler " + i);
        }

        Footnote second = body.AddParagraph("A later note").AddFootnote(" Second.");

        DocumentLayout layout = document.Layout(Isolated);

        AreaBox notes = layout.Pages[0].Boxes.OfType<AreaBox>().Single(a => a.Area == PageArea.Notes);
        LineBox note = notes.Descendants().OfType<LineBox>().Single();
        Assert.Equal("1 The note's text.", note.Text);
        Assert.True(notes.Bounds.Bottom <= 720 + 0.01);
        Assert.All(layout.Pages[0].BodyLines, l => Assert.True(l.Bounds.Bottom <= notes.Bounds.Y + 0.01));
        PageLayout secondPage = layout.PageOf(second.Paragraph!)!;
        Assert.Contains(secondPage.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes).SelectMany(a => a.Descendants().OfType<LineBox>()), l => l.Text == "2 Second.");
        Assert.Same(first.Story.Paragraphs.Single(), note.Node);
    }

    [Theory]
    [InlineData("1", "1984 edition", "11984 edition")]
    [InlineData("a", "as above", "aas above")]
    [InlineData("*", "* Starred", "* Starred")]
    public void ANoteShowsItsCustomMarkOnce(string mark, string text, string shown)
    {
        Document document = new();
        Footnote note = document.AddSection().Body.AddParagraph("Text").AddFootnote(text);
        note.CustomMark = mark;

        DocumentLayout layout = document.Layout(Isolated);

        LineBox line = layout.Pages[0].Boxes.OfType<AreaBox>().Single(a => a.Area == PageArea.Notes).Descendants().OfType<LineBox>().Single();
        Assert.Equal(shown, line.Text);
    }

    [Fact]
    public void ALineMovesWithItsNoteWhenTheNoteDoesNotFit()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 44; i++)
        {
            body.AddParagraph("filler " + i);
        }

        Paragraph last = body.AddParagraph("reference");
        Footnote note = last.AddFootnote(string.Join(" ", Enumerable.Repeat("a long note", 60)));

        DocumentLayout layout = document.Layout(Isolated);

        PageLayout page = layout.PageOf(last)!;
        Assert.Contains(page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes).SelectMany(a => a.Descendants()), b => b.Node == note.Story.Paragraphs.Single());
        Assert.All(page.BodyLines, l => Assert.True(l.Bounds.Bottom <= page.Boxes.OfType<AreaBox>().Single(a => a.Area == PageArea.Notes).Bounds.Y + 0.01));
    }

    [Theory]
    [InlineData(7, 3)]
    [InlineData(8, 5)]
    [InlineData(8, 2)]
    public void AKeptParagraphMovesWhenTooFewLinesOfTheNextOneFitAfterIt(int filled, int lines)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.PageHeight = 144 + 121;
        Paragraph Line(string text)
        {
            Paragraph paragraph = section.Body.AddParagraph(text);
            paragraph.Format.SpaceAfter = 0;
            paragraph.Format.LineSpacingRule = LineSpacingRule.Exactly;
            paragraph.Format.LineSpacing = 12;
            paragraph.Format.WidowControl = true;
            return paragraph;
        }

        for (int i = 0; i < filled; i++)
        {
            Line("filler " + i);
        }

        Paragraph heading = Line("heading");
        heading.Format.KeepWithNext = true;
        Paragraph next = Line("line");
        for (int j = 1; j < lines; j++)
        {
            next.AddBreak();
            next.AddRun("line");
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Same(layout.Pages[1], layout.PageOf(heading));
    }

    [Fact]
    public void APicturePlacedAgainGoesOnWithItsParagraphToTheNextPage()
    {
        // A two-column section that starts near the foot of the page: the paragraph fits neither column.
        Document document = new();
        Section first = document.AddSection();
        first.PageSetup.PageHeight = 144 + 121;
        for (int i = 0; i < 8; i++)
        {
            Line(first, "filler " + i);
        }

        Section section = document.AddSection();
        section.PageSetup.PageHeight = 144 + 121;
        section.PageSetup.SectionStart = SectionStart.Continuous;
        section.PageSetup.EqualColumnWidths = false;
        section.PageSetup.Columns = [new TextColumn(216, 36), new TextColumn(216, 0)];
        Paragraph paragraph = Line(section, "line");
        paragraph.Format.KeepTogether = true;
        for (int i = 1; i < 5; i++)
        {
            paragraph.AddBreak();
            paragraph.AddRun("line");
        }

        Picture picture = paragraph.AddPicture(new ImageData(new byte[] { 1 }, "image/png"), 10, 10);
        picture.Floating = new FloatingPlacement { HorizontalAnchor = HorizontalAnchor.Column, HorizontalOffset = 180, VerticalAnchor = VerticalAnchor.Paragraph, Wrap = WrapMode.InFrontOfText };

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Same(layout.PageOf(paragraph), layout.FindBoxes(picture).Single().Page);

        static Paragraph Line(Section section, string text)
        {
            Paragraph paragraph = section.Body.AddParagraph(text);
            paragraph.Format.SpaceAfter = 0;
            paragraph.Format.LineSpacingRule = LineSpacingRule.Exactly;
            paragraph.Format.LineSpacing = 12;
            return paragraph;
        }
    }

    [Fact]
    public void ALongFlexItemLeavesRoomOnlyForTheNotesOfItsOwnPage()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        FlexItem item = body.Blocks.Add(new FlexContainer(document)).AddItem();
        for (int i = 0; i < 60; i++)
        {
            item.AddParagraph("line " + i).AddFootnote("note " + i);
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.InRange(layout.Pages.Count, 2, 6);
        foreach (PageLayout page in layout.Pages)
        {
            List<LineBox> notes = [.. page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes).SelectMany(a => a.Descendants().OfType<LineBox>())];
            double top = notes.Min(n => n.Bounds.Y);
            Assert.All(page.BodyLines, l => Assert.True(l.Bounds.Bottom <= top + 0.01, $"line at {l.Bounds} under the notes at {top}"));
            Assert.Equal(page.BodyLines.Count(), notes.Count);
        }
    }

    [Fact]
    public void EndnotesFollowTheText()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Body").AddFootnote(" An endnote.", NoteKind.Endnote);
        body.AddParagraph("More body");

        DocumentLayout layout = document.Layout(Isolated);

        string[] lines = [.. layout.Pages[^1].BodyLines.Select(l => l.Text)];
        Assert.Equal("i An endnote.", lines[^1]);
        Assert.DoesNotContain(layout.Pages[0].Boxes.OfType<AreaBox>(), a => a.Area == PageArea.Notes);
    }
}
