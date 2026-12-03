using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Html.Tests;

/// <summary>PDF files an HTML page shows (img, object, embed, iframe) read as PDF pictures.</summary>
public sealed class HtmlPdfPictureTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    /// <summary>A PDF of <paramref name="count"/> Letter pages, each saying "Source page N".</summary>
    private static byte[] Pages(int count)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 1; i <= count; i++)
        {
            Paragraph paragraph = body.AddParagraph($"Source page {i}");
            if (i < count)
            {
                paragraph.AddBreak(BreakKind.Page);
            }
        }

        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Layout = Isolated });
        return stream.ToArray();
    }

    private static readonly byte[] Source = Pages(2);

    private static Document Parse(string body, out IReadOnlyList<ConversionWarning> warnings, List<string>? asked = null) =>
        HtmlFormat.Parse($"<!DOCTYPE html><html><body>{body}</body></html>", out warnings, new HtmlLoadOptions
        {
            BaseUri = new Uri("https://example.com/docs/"),
            ResourceResolver = uri =>
            {
                asked?.Add(uri.AbsoluteUri);
                return uri.AbsolutePath.EndsWith("/file.pdf", StringComparison.Ordinal) || uri.AbsolutePath.EndsWith("/get", StringComparison.Ordinal) ? Source : null;
            },
        });

    [Theory]
    [InlineData("""<img src="file.pdf#page=2" alt="Form">""")]
    [InlineData("""<object data="file.pdf#page=2" title="Form"></object>""")]
    [InlineData("""<object data="get?id=7#page=2" type="application/pdf" title="Form"></object>""")]
    [InlineData("""<embed src="file.pdf#page=2" title="Form">""")]
    [InlineData("""<iframe src="file.pdf#page=2" title="Form"></iframe>""")]
    public void APdfBecomesAPdfPictureOfThePageNamed(string html)
    {
        Document document = Parse(html, out IReadOnlyList<ConversionWarning> warnings);

        Picture picture = Assert.Single(document.Descendants<Picture>());
        Assert.True(picture.IsPdfPage);
        Assert.Equal(2, picture.PdfPageNumber);
        Assert.Equal("Form", picture.Description);
        // The page's own size, as wide as the text at most: a Letter page is taller than it is wide by 792 to 612.
        Assert.InRange(picture.Width, 400, 612);
        Assert.Equal(792.0 / 612, picture.Height / picture.Width, 6);
        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.DrawingDropped);
    }

    [Fact]
    public void AttributesAndStylesSizeThePage()
    {
        Document document = Parse("""
            <img src="file.pdf" width="408">
            <iframe src="file.pdf" style="height: 198pt"></iframe>
            <img src="file.pdf#page=9">
            """, out _);

        Picture[] pictures = [.. document.Descendants<Picture>()];
        Assert.Equal(3, pictures.Length);
        // 408 CSS pixels are 306 points.
        Assert.Equal((306.0, 396.0), (Math.Round(pictures[0].Width, 3), Math.Round(pictures[0].Height, 3)));
        Assert.Equal((153.0, 198.0), (Math.Round(pictures[1].Width, 3), Math.Round(pictures[1].Height, 3)));

        // No #page fragment, or a page the file does not have: page 1.
        Assert.All(pictures, p => Assert.Equal(1, p.PdfPageNumber));
    }

    [Fact]
    public void ADataUrlPdfIsRead()
    {
        string url = "data:application/pdf;base64," + Convert.ToBase64String(Source);
        Document document = Parse($"""<embed src="{url}" type="application/pdf">""", out _);
        Assert.True(Assert.Single(document.Descendants<Picture>()).IsPdfPage);
    }

    [Fact]
    public void OtherEmbeddedContentStaysOutAsBefore()
    {
        List<string> asked = [];
        Document document = Parse("""
            <iframe src="page.html"></iframe>
            <object data="movie.swf"></object>
            <embed src="clip.mp4">
            <iframe src="missing.pdf"></iframe>
            """, out IReadOnlyList<ConversionWarning> warnings, asked);

        Assert.Empty(document.Descendants<Picture>());
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.DrawingDropped);

        // Only the PDF is fetched: the page, the movie and the clip are never asked for.
        Assert.Equal(["https://example.com/docs/missing.pdf"], asked);
    }

    [Fact]
    public void APdfFetchedWithoutAPdfNameStaysOut()
    {
        // An object that names neither a PDF path nor the PDF type is not fetched, even when its bytes would be a PDF.
        List<string> asked = [];
        Document document = Parse("""<object data="get?id=7"></object>""", out _, asked);
        Assert.Empty(document.Descendants<Picture>());
        Assert.Empty(asked);
    }

    [Fact]
    public void APdfExportDrawsThePageAsVectors()
    {
        Document document = Parse("""<p>Before</p><img src="file.pdf#page=2" width="300">""", out _);
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Layout = Isolated });
        using PdfDocument pdf = PdfDocument.Open(stream.ToArray());

        string text = pdf.Pages[0].ExtractText();
        Assert.Contains("Source page 2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Source page 1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void HtmlStillWritesAPng()
    {
        Document document = Parse("""<img src="file.pdf#page=2">""", out _);
        using MemoryStream stream = new();
        HtmlFormat.Save(document, stream);
        string html = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("data:image/png", html, StringComparison.Ordinal);
        Assert.DoesNotContain("application/pdf", html, StringComparison.Ordinal);
    }
}
