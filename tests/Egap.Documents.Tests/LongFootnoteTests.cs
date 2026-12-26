using Egami.Fonts.Layout;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Footnotes longer than a page, and what a footnote holds that depends on its page.</summary>
public sealed class LongFootnoteTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static string TextOf(IEnumerable<LayoutBox> boxes) => string.Concat(Lines(boxes).Select(l => string.Concat(
        l.Line.Runs.Where(r => r.Glyphs is not null).Select(r => l.Content.Text.Text[r.Glyphs!.Clusters[0]..(r.Glyphs.Clusters[^1] + 1)]))));

    private static IEnumerable<LineBox> Lines(IEnumerable<LayoutBox> boxes) => boxes.SelectMany(b => b switch
    {
        AreaBox area => Lines(area.Children),
        ParagraphBox paragraph => paragraph.Lines,
        _ => [],
    });

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void AFootnoteLongerThanThePageGoesOnOnTheNextPages(int notes)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.PageHeight = 400;
        Paragraph paragraph = section.Body.AddParagraph("body");
        List<Paragraph> noted = [];
        for (int n = 0; n < notes; n++)
        {
            Footnote note = paragraph.AddFootnote($"note {n} line 0");
            for (int i = 1; i < 90 / notes; i++)
            {
                noted.Add((Paragraph)note.Story.AddParagraph($"note {n} line {i}"));
            }
        }

        section.Body.AddParagraph("after");

        DocumentLayout layout = document.Layout(Isolated);

        Assert.True(layout.Pages.Count > 2);
        foreach (PageLayout page in layout.Pages)
        {
            LineBox[] all = [.. Lines(page.Boxes)];
            Assert.All(all, line => Assert.InRange(line.Bounds.Y, 72 - 0.01, 328));
            Assert.All(all, line => Assert.True(line.Bounds.Bottom <= 328.01, $"{line.Bounds.Bottom}"));
            double notesTop = Lines(page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes)).Select(l => l.Bounds.Y).FirstOrDefault(double.MaxValue);
            Assert.All(page.BodyLines, line => Assert.True(line.Bounds.Bottom <= notesTop + 0.01));
        }

        Assert.All(noted, p => Assert.Single(layout.FindBoxes(p), b => b.Box is LineBox));
    }

    [Fact]
    public void APageFieldAndAFloatingPictureInAFootnoteAreOnTheNotesPage()
    {
        Document document = new();
        Section section = document.AddSection();
        Footnote note = section.Body.AddParagraph("body").AddFootnote("on page ");
        Paragraph text = (Paragraph)note.Story.Blocks[0];
        text.AddField("PAGE", "9");
        Picture picture = text.Inlines.Add(new Picture(document, new ImageData(new byte[] { 1 }, "image/png"), 20, 20));
        picture.Floating = new FloatingPlacement { Wrap = WrapMode.InFrontOfText, VerticalAnchor = VerticalAnchor.Page, VerticalOffset = 100 };
        for (int i = 0; i < 2; i++)
        {
            section.Body.AddParagraph("next").Format.PageBreakBefore = true;
        }

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Same(layout.Pages[0], Assert.Single(layout.FindBoxes(picture)).Page);
        Assert.EndsWith("on page 1", TextOf(layout.Pages[0].Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes)), StringComparison.Ordinal);
    }
}
