using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Egap.Documents.Html.Tests;

/// <summary>Text and names from a document stay text where the HTML writer puts them: in the style sheet, attributes and headers.</summary>
public class HtmlEscapingTests
{
    private const string Markup = "</style><p>a & \"b\" \\ 'c' ]]>";
    private const string FontName = "A</style><p> & \\Co";

    private static Document WithHeader(string text)
    {
        Document document = new();
        Section section = document.AddSection();
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph(text);
        section.Body.AddParagraph("Body");
        return document;
    }

    private static Document WithStyleFont(string font)
    {
        Document document = new();
        ParagraphStyle style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        style.RunFormat.FontAscii = font;
        document.AddSection().Body.AddParagraph("Heading").Style = style;
        return document;
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void HeaderTextStaysInItsCssString()
    {
        string html = HtmlFormat.ToHtml(WithHeader(Markup));

        Assert.Equal(1, Count(html, "</style>"));
        Assert.DoesNotContain("<p>a", html, StringComparison.Ordinal);
        Section read = HtmlFormat.Parse(html).Sections[0];
        Assert.Equal(Markup, read.MarginBoxes[MarginBoxPosition.TopCenter]!.Paragraphs.First().GetText());
        Assert.Equal("Body", Assert.Single(read.Body.Paragraphs).GetText());
    }

    [Fact]
    public void FontNamesStayInTheirCssStrings()
    {
        Document document = WithStyleFont(FontName);
        document.Sections[0].Body.AddParagraph().AddRun("x").Format.FontAscii = FontName;

        string html = HtmlFormat.ToHtml(document);

        Assert.Equal(1, Count(html, "</style>"));
        Paragraph[] read = [.. HtmlFormat.Parse(html).Sections[0].Body.Paragraphs];
        Assert.Equal(2, read.Length);
        Assert.All(read, p => Assert.Equal(FontName, p.Runs.Single().GetEffectiveFormat().FontAscii));
    }

    [Fact]
    public void ASavedBookWithMarkupInAFontNameIsWellFormed()
    {
        using MemoryStream stream = new();
        EpubFormat.Save(WithStyleFont(FontName), stream);

        using ZipArchive zip = new(stream, ZipArchiveMode.Read);
        foreach (ZipArchiveEntry entry in zip.Entries.Where(e => e.Name.EndsWith(".xhtml", StringComparison.Ordinal)))
        {
            using Stream content = entry.Open();
            XDocument page = XDocument.Load(content);
            if (entry.Name.StartsWith("chapter", StringComparison.Ordinal))
            {
                Assert.DoesNotContain(page.Descendants(), e => e.Name.LocalName == "p");
            }
        }
    }

    [Fact]
    public void HyphenCharacterStaysInItsCssString()
    {
        Document document = new();
        ParagraphStyle style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        style.ParagraphFormat.HyphenCharacter = "</style>";
        document.AddSection().Body.AddParagraph("x").Style = style;

        string html = HtmlFormat.ToHtml(document);

        Assert.Equal(1, Count(html, "</style>"));
    }

    [Fact]
    public void GridAreaNamesStayOneValue()
    {
        Document document = HtmlFormat.Parse("<div style=\"display: grid; grid-template-areas: 'x y'\"><div style=\"grid-area: y\">G</div></div>");
        GridContainer grid = document.Descendants<GridContainer>().Single();
        grid.Items.Single().Area = "y; color: red";

        string html = HtmlFormat.ToHtml(document);

        Assert.DoesNotContain("; color: red", html, StringComparison.Ordinal);
    }

    [Fact]
    public void AContentTypeCannotAddHeadersToAWebArchive()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        ImageData image = new(new byte[] { 1, 2, 3 }, "image/png\r\nX-Added: 1");
        paragraph.Inlines.Add(new Picture(document, image, 10, 10));
        using MemoryStream stream = new();

        HtmlFormat.SaveMhtml(document, stream);

        string message = Encoding.ASCII.GetString(stream.ToArray());
        Assert.DoesNotContain("\nX-Added:", message, StringComparison.Ordinal);
        Assert.Contains("Content-Type: application/octet-stream", message, StringComparison.Ordinal);
    }

    [Fact]
    public void EquationsKeepNoEventHandlers()
    {
        Document document = HtmlFormat.Parse("<p><math onclick=\"f()\"><mi onmouseover=\"g()\" mathvariant=\"bold\">x</mi></math></p>");

        string html = HtmlFormat.ToHtml(document);

        Assert.DoesNotContain("onclick", html, StringComparison.Ordinal);
        Assert.DoesNotContain("onmouseover", html, StringComparison.Ordinal);
        Assert.Contains("mathvariant=\"bold\"", html, StringComparison.Ordinal);
    }
}
