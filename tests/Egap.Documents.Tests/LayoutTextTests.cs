using System.Text;

using Egami;
using Egami.Pixels;

using Egap.Documents.Layout;

using Xunit;

namespace Egap.Documents.Tests;

/// <summary>What a paragraph's text holds in layout: tabs with their formatting, deleted fields and unmarked notes.</summary>
public class LayoutTextTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    [Theory]
    [InlineData("docx")]
    [InlineData("rtf")]
    public void ATabTakesItsOwnFormatting(string format)
    {
        Document document;
        if (format == "docx")
        {
            document = OfficeMathTests.LoadDocx("""<w:p><w:r><w:t>a</w:t></w:r><w:r><w:rPr><w:u w:val="single"/></w:rPr><w:tab/></w:r><w:r><w:t>b</w:t></w:r></w:p>""");
        }
        else
        {
            using MemoryStream stream = new(Encoding.ASCII.GetBytes("""{\rtf1\ansi a\ul\tab\ulnone b\par}"""));
            document = Document.Load(stream);
        }

        foreach (Document laidOut in new[] { document, document.Clone() })
        {
            PageLayout page = laidOut.Layout(Isolated).Pages[0];
            LineBox line = page.BodyLines.First();
            Raster<Rgba8> drawn = page.Render(72);
            bool underlined = false;
            for (int y = (int)line.Bounds.Y; y <= (int)line.Bounds.Bottom; y++)
            {
                // Between the letter and the next tab stop, half an inch along, only the underline draws.
                underlined |= drawn.GetPixel((int)line.Bounds.X + 20, y).R < 200;
            }

            Assert.True(underlined, "the tab's underline is not drawn");
        }
    }

    [Fact]
    public void ADeletedPageFieldShowsNothing()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("page ");
        paragraph.AddField(FieldKind.Page);
        foreach (Inline inline in paragraph.Inlines.Skip(1))
        {
            inline.Revision = new Revision(RevisionKind.Deletion, "Ann");
        }

        LineBox line = document.Layout(Isolated).Pages[0].BodyLines.Single();

        Assert.Equal("page", line.Text.TrimEnd());
    }

    [Theory]
    [InlineData("text")]
    [InlineData("")]
    public void AFootnoteWithAnEmptyMarkIsPrinted(string text)
    {
        Document document = new();
        Footnote note = document.AddSection().Body.AddParagraph(text).AddFootnote("at the foot");
        note.CustomMark = "";

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Contains(
            layout.Pages[0].Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes).SelectMany(a => a.Descendants().OfType<LineBox>()),
            l => l.Text == "at the foot");
    }
}
