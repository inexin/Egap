using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>The pictures made of a PDF page's figures: which stored image is given, and when the page is drawn instead.</summary>
public sealed class PdfFigurePictureTests
{
    [Fact]
    public void ImagesStackedWithOneMatrixKeepTheirOwnData()
    {
        using PdfDocument pdf = Page("q 200 0 0 100 100 500 cm /Im0 Do Q q 200 0 0 100 100 500 cm /Im1 Do Q", Jpeg(10, 5), Jpeg(20, 10));

        LayoutFigure figure = Figure(pdf);

        Assert.Equal([10, 20], figure.Images.Select(i => i.Image!.Width));
    }

    [Fact]
    public void ADrawingOverAPictureIsInTheFiguresImage()
    {
        using PdfDocument pdf = Page("q 200 0 0 100 100 500 cm /Im0 Do Q 1 0 0 RG 4 w 150 520 100 60 re S", Jpeg(10, 5));

        (ImageData image, int width, _) = Figure(pdf).Image(72)!.Value;

        Assert.Equal("image/png", image.ContentType);
        Assert.NotEqual(10, width);
    }

    [Fact]
    public void ACutPictureIsDrawnFromThePage()
    {
        using PdfDocument pdf = Page("q 100 500 100 100 re W n 200 0 0 100 100 500 cm /Im0 Do Q", Jpeg(10, 5));

        (_, int width, int height) = Figure(pdf).Image(72)!.Value;

        Assert.Equal((100, 100), (width, height));
    }

    [Fact]
    public void APictureRunningOffThePageShowsOnlyWhatIsOnThePage()
    {
        using PdfDocument pdf = Page("q 800 0 0 400 -200 300 cm /Im0 Do Q", Jpeg(10, 5));

        (_, int width, int height) = Figure(pdf).Image(72)!.Value;
        Document document = PdfToDocument.Convert(pdf, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((600, 400), (width, height));
        Assert.Equal("image/png", Assert.Single(document.Descendants<Picture>()).Image!.ContentType);
    }

    [Theory]
    [InlineData("[1 0]", "image/png")]
    [InlineData("[0 1]", "image/jpeg")]
    public void AJpegIsCopiedOnlyWhenItsSamplesAreShownAsStored(string decode, string contentType)
    {
        PdfStream jpeg = Jpeg(10, 5, gray: true);
        jpeg.Dictionary["Decode"] = new PdfArray(decode.Trim('[', ']').Split(' ').Select(n => (PdfObject)new PdfInteger(int.Parse(n, System.Globalization.CultureInfo.InvariantCulture))));
        using PdfDocument pdf = Page("q 200 0 0 100 100 500 cm /Im0 Do Q", jpeg);

        Document document = PdfToDocument.Convert(pdf, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(contentType, Assert.Single(document.Descendants<Picture>()).Image!.ContentType);
    }

    private static LayoutFigure Figure(PdfDocument pdf)
    {
        return Assert.Single(PdfLayoutAnalyzer.Analyze(pdf, cancellationToken: TestContext.Current.CancellationToken)[0].Elements.OfType<LayoutFigure>());
    }

    private static PdfDocument Page(string content, params PdfStream[] images)
    {
        PdfDocument pdf = RawPdf.Page(content);
        PdfDictionary objects = [];
        for (int i = 0; i < images.Length; i++)
        {
            objects[PdfName.Get("Im" + i)] = pdf.Objects.Add(images[i]);
        }

        pdf.Pages[0].Resources!["XObject"] = objects;
        return pdf;
    }

    private static PdfStream Jpeg(int width, int height, bool gray = false)
    {
        using MemoryStream saved = new();
        if (gray)
        {
            using Raster<Gray8> raster = Raster.Create<Gray8>(width, height);
            raster.Save(saved, JpegFormat.Info);
        }
        else
        {
            using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
            raster.Save(saved, JpegFormat.Info);
        }

        PdfStream stream = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(width),
            ["Height"] = new PdfInteger(height),
            ["ColorSpace"] = PdfName.Get(gray ? "DeviceGray" : "DeviceRGB"),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["Filter"] = PdfName.Get("DCTDecode"),
        });
        stream.SetEncodedBytes(saved.ToArray());
        return stream;
    }
}
