using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Markdown.Tests;

/// <summary>Image links to PDF files read as PDF pictures.</summary>
public sealed class MarkdownPdfPictureTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    /// <summary>A PDF of two Letter pages, each saying "Source page N".</summary>
    private static readonly byte[] Source = Pages();

    private static byte[] Pages()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Source page 1").AddBreak(BreakKind.Page);
        body.AddParagraph("Source page 2");
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Layout = Isolated });
        return stream.ToArray();
    }

    private static Document Parse(string markdown, List<string> asked) =>
        MarkdownFormat.Parse(markdown, new MarkdownLoadOptions
        {
            ImageResolver = link =>
            {
                asked.Add(link);
                return link.StartsWith("form.pdf", StringComparison.Ordinal) ? new ImageData(Source, "application/octet-stream") : null;
            },
        });

    [Fact]
    public void APdfLinkBecomesAPdfPictureOfThePageNamed()
    {
        List<string> asked = [];
        Document document = Parse("![The form](form.pdf#page=2 \"Form\")", asked);

        Picture picture = Assert.Single(document.Descendants<Picture>());
        Assert.True(picture.IsPdfPage);
        Assert.Equal(2, picture.PdfPageNumber);
        Assert.Equal((612.0, 792.0), (picture.Width, picture.Height));
        Assert.Equal("The form", picture.Description);
        Assert.Equal("Form", picture.Title);

        // The resolver gets the file's link without the fragment.
        Assert.Equal(["form.pdf"], asked);
    }

    [Fact]
    public void APdfWithoutAFragmentShowsItsFirstPage()
    {
        List<string> asked = [];
        Picture plain = Assert.Single(Parse("![a](form.pdf)", asked).Descendants<Picture>());
        Picture beyond = Assert.Single(Parse("![a](form.pdf#page=7)", asked).Descendants<Picture>());

        Assert.Equal(1, plain.PdfPageNumber);
        Assert.Equal(1, beyond.PdfPageNumber);
    }

    [Fact]
    public void AResolverThatNamesThePageKeepsIt()
    {
        Document document = MarkdownFormat.Parse("![a](form.pdf)", new MarkdownLoadOptions { ImageResolver = _ => ImageData.FromPdf(Source, 2) });
        Assert.Equal(2, Assert.Single(document.Descendants<Picture>()).PdfPageNumber);
    }

    [Fact]
    public void APdfExportDrawsThePageAsVectors()
    {
        Document document = Parse("Before\n\n![a](form.pdf#page=2)", []);
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Layout = Isolated });
        using PdfDocument pdf = PdfDocument.Open(stream.ToArray());

        string text = string.Join("\n", pdf.Pages.Select(p => p.ExtractText()));
        Assert.Contains("Source page 2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Source page 1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownStillWritesAPng()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph().AddPicture(ImageData.FromPdf(Source, 2), 306, 396);
        List<MarkdownImage> images = [];
        MarkdownFormat.ToMarkdown(document, new MarkdownSaveOptions { ImageResolver = image => { images.Add(image); return image.SuggestedName; } });

        MarkdownImage image = Assert.Single(images);
        Assert.Equal("image/png", image.ContentType);
        Assert.EndsWith(".png", image.SuggestedName, StringComparison.Ordinal);

        // A picture read from a link writes that link back, page fragment and all.
        Assert.Contains("](form.pdf#page=2)", MarkdownFormat.ToMarkdown(Parse("![a](form.pdf#page=2)", [])), StringComparison.Ordinal);
    }
}
