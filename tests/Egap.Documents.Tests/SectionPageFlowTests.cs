using System.Diagnostics;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Headers and footers across sections and special pages, and note marks after changes.</summary>
public sealed class SectionPageFlowTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static readonly ImageData Pixel = new(new byte[] { 1 }, "image/png");

    private static Paragraph Story(Section section, HeaderFooterKind kind, string text) =>
        section.HeadersFooters.GetOrAdd(kind).AddParagraph(text);

    private static Picture Floating(Document document, Paragraph paragraph)
    {
        Picture picture = paragraph.Inlines.Add(new Picture(document, Pixel, 40, 40));
        picture.Floating = new FloatingPlacement { Wrap = WrapMode.InFrontOfText };
        return picture;
    }

    [Fact]
    public void AHeaderReplacedOnTheLastPageTakesItsFloatingPictureWithIt()
    {
        Document document = new();
        Section section = document.AddSection();
        Picture primary = Floating(document, Story(section, HeaderFooterKind.HeaderPrimary, "primary"));
        Picture last = Floating(document, Story(section, HeaderFooterKind.HeaderLast, "last"));
        section.Body.AddParagraph("body");

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Empty(layout.FindBoxes(primary));
        Assert.Single(layout.FindBoxes(last));
    }

    [Fact]
    public void AContinuousSectionGivesTheLastPageItsLastPageHeader()
    {
        Document document = new();
        Section first = document.AddSection();
        Story(first, HeaderFooterKind.HeaderPrimary, "primary");
        first.Body.AddParagraph("one");
        Section second = document.AddSection();
        second.PageSetup.SectionStart = SectionStart.Continuous;
        Paragraph ending = Story(second, HeaderFooterKind.HeaderLast, "ending");
        second.Body.AddParagraph("two");

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Single(layout.Pages);
        Assert.NotEmpty(layout.FindBoxes(ending));
    }

    [Fact]
    public void ABlankPageBeforeASectionLeavesItsFirstPageTheFirstPageHeader()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("one");
        Section second = document.AddSection();
        second.PageSetup.SectionStart = SectionStart.OddPage;
        second.PageSetup.DifferentFirstPage = true;
        Story(second, HeaderFooterKind.HeaderPrimary, "primary");
        Paragraph first = Story(second, HeaderFooterKind.HeaderFirst, "first");
        second.Body.AddParagraph("two");

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(3, layout.Pages.Count);
        Assert.Contains(layout.FindBoxes(first), b => ReferenceEquals(b.Page, layout.Pages[2]));
    }

    [Fact]
    public void NoteMarksAreRenumberedWhenANoteIsRemoved()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Footnote removed = body.AddParagraph("a").AddFootnote("first");
        Paragraph kept = body.AddParagraph("b");
        kept.AddFootnote("second");
        document.Layout(Isolated);

        removed.Remove();

        Assert.Equal("b1", Text(document.Layout(Isolated), kept));
        document.Settings.FootnoteNumberStyle = NumberStyle.UpperLetter;
        Assert.Equal("bA", Text(document.Layout(Isolated), kept));
    }

    private static string Text(DocumentLayout layout, Paragraph paragraph) =>
        layout.FindBoxes(paragraph).Select(b => b.Box).OfType<LineBox>().First().Content.Text.Text;

    [Fact]
    [Trait("Category", "Timing")]
    public void ManySectionsLayOutInTimeInStepWithTheirCount()
    {
        static TimeSpan Time(int sections)
        {
            Document document = new();
            for (int i = 0; i < sections; i++)
            {
                document.AddSection().Body.AddParagraph("x");
            }

            Stopwatch watch = Stopwatch.StartNew();
            document.Layout(Isolated);
            return watch.Elapsed;
        }

        Time(500);
        TimeSpan few = Time(1000);
        TimeSpan many = Time(8000);

        Assert.True(many < few * 24, $"{few} then {many}");
    }
}
