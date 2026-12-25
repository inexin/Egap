using Egami;
using Egami.Pixels;

using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>The pictures made of a page's images when it is converted: what the page shows, not only what is stored.</summary>
public sealed class PagePictureTests
{
    [Fact]
    public void ACroppedImageIsAPictureOfWhatTheCropShows()
    {
        using PdfDocument pdf = Page("q 100 400 200 150 re W n 600 0 0 450 0 250 cm /Im0 Do Q");

        Picture picture = Convert(pdf);

        Assert.Equal(200, picture.Width, 1.0);
        Assert.Equal(150, picture.Height, 1.0);
    }

    [Fact]
    public void AScanWithTheWritingMaskedOverItsPaperKeepsTheWriting()
    {
        using PdfDocument pdf = Page("q 612 0 0 792 0 0 cm /Im0 Do Q q 0 g 612 0 0 792 0 0 cm /Mask Do Q");

        Picture picture = Convert(pdf);

        using Raster<Rgb8> raster = Raster.Load<Rgb8>(picture.Image.Bytes.ToArray());
        Assert.True(raster.GetPixel(raster.Width / 4, raster.Height / 2).R < 60);
        Assert.True(raster.GetPixel(raster.Width * 3 / 4, raster.Height / 2).R > 200);
    }

    [Fact]
    public void ABareScanKeepsItsStoredPixels()
    {
        using PdfDocument pdf = Page("q 612 0 0 792 0 0 cm /Im0 Do Q");

        using Raster<Rgb8> raster = Raster.Load<Rgb8>(Convert(pdf).Image.Bytes.ToArray());

        Assert.Equal((8, 8), (raster.Width, raster.Height));
    }

    private static Picture Convert(PdfDocument pdf)
    {
        Document document = PdfToDocument.Convert(pdf, new PdfToDocumentOptions());
        return Assert.Single(document.Sections.SelectMany(s => s.Body.Descendants().OfType<Picture>()));
    }

    /// <summary>A page running <paramref name="content"/>: <c>/Im0</c> white paper, <c>/Mask</c> a stencil that paints its left half.</summary>
    private static PdfDocument Page(string content)
    {
        PdfDocument pdf = RawPdf.Page(content);
        byte[] white = [.. Enumerable.Repeat((byte)255, 8 * 8 * 3)];
        PdfStream paper = new();
        paper.SetDecodedBytes(white);
        paper.Dictionary["Type"] = PdfName.Get("XObject");
        paper.Dictionary["Subtype"] = PdfName.Get("Image");
        paper.Dictionary["Width"] = new PdfInteger(8);
        paper.Dictionary["Height"] = new PdfInteger(8);
        paper.Dictionary["ColorSpace"] = PdfName.Get("DeviceRGB");
        paper.Dictionary["BitsPerComponent"] = new PdfInteger(8);

        // One byte a row, its four left bits 0: the samples that paint.
        PdfStream mask = new();
        mask.SetDecodedBytes([.. Enumerable.Repeat((byte)0x0F, 8)]);
        mask.Dictionary["Type"] = PdfName.Get("XObject");
        mask.Dictionary["Subtype"] = PdfName.Get("Image");
        mask.Dictionary["Width"] = new PdfInteger(8);
        mask.Dictionary["Height"] = new PdfInteger(8);
        mask.Dictionary["ImageMask"] = PdfBoolean.True;
        mask.Dictionary["BitsPerComponent"] = new PdfInteger(1);

        pdf.Pages[0].Resources!["XObject"] = new PdfDictionary { ["Im0"] = pdf.Objects.Add(paper), ["Mask"] = pdf.Objects.Add(mask) };
        return pdf;
    }
}
