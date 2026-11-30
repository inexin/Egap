using Egami;
using Egami.Analysis;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>Images made smaller as a document is exported (<see cref="PdfExportOptions.Optimize"/>).</summary>
public sealed class PdfExportOptimizeTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };
    private static readonly PdfSaveOptions Deterministic = new() { Deterministic = true };

    /// <summary>A made-up photograph: soft gradients, a ripple and fine grain, which JPEG suits and Flate does not.</summary>
    internal static Raster<Rgb8> Photo(int width, int height, int seed)
    {
        Random random = new(seed);
        Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                double u = (double)x / width, v = (double)y / height;
                double ripple = 30 * Math.Sin((u * 9) + (v * 5) + seed) * Math.Cos(v * 7);
                int grain = random.Next(-12, 13);
                row[x] = new Rgb8(
                    (byte)Math.Clamp((int)((200 * u) + 30 + ripple) + grain, 0, 255),
                    (byte)Math.Clamp((int)((160 * v) + 50 - ripple) + grain, 0, 255),
                    (byte)Math.Clamp((int)((120 * (1 - u)) + (80 * v)) + grain, 0, 255));
            }
        }

        return raster;
    }

    /// <summary>A flat-colour picture, as a chart or a screenshot: few colours in large areas.</summary>
    internal static Raster<Rgb8> Chart(int width, int height)
    {
        Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
        Rgb8[] colours = [new(230, 80, 60), new(60, 120, 200), new(90, 170, 90), new(240, 190, 50)];
        for (int y = 0; y < height; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                int bar = x * 8 / width;
                row[x] = height - y < (bar + 2) * height / 11 ? colours[bar % 4] : new Rgb8(255, 255, 255);
            }
        }

        return raster;
    }

    internal static byte[] Encode(Raster raster, string format, int quality = 92)
    {
        using MemoryStream stream = new();
        if (format == "jpeg")
        {
            raster.Save(stream, JpegFormat.Info, new JpegWriterOptions { Quality = quality });
        }
        else
        {
            raster.Save(stream, format);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Two pages of pictures: a large high-quality JPEG photo shown small, a PNG photo, a flat-colour PNG chart and a small
    /// JPEG already at screen resolution.
    /// </summary>
    internal static Document Photos()
    {
        using Raster<Rgb8> big = Photo(2000, 1400, 1);
        using Raster<Rgb8> png = Photo(1200, 800, 2);
        using Raster<Rgb8> chart = Chart(900, 600);
        using Raster<Rgb8> small = Photo(240, 160, 3);
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Photos");
        body.AddParagraph().AddPicture(new ImageData(Encode(big, "jpeg", 95), "image/jpeg"), 300, 210);
        body.AddParagraph().AddPicture(new ImageData(Encode(png, "png"), "image/png"), 240, 160);
        Paragraph next = body.AddParagraph("Charts");
        next.Format.PageBreakBefore = true;
        body.AddParagraph().AddPicture(new ImageData(Encode(chart, "png"), "image/png"), 300, 200);
        body.AddParagraph().AddPicture(new ImageData(Encode(small, "jpeg", 70), "image/jpeg"), 180, 120);
        return document;
    }

    private static byte[] Save(Document document, PdfOptimizeOptions? optimize)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { Layout = Isolated, Save = Deterministic, Optimize = optimize });
        return stream.ToArray();
    }

    private static Raster<Rgba8> Render(byte[] pdf, int page)
    {
        using PdfDocument document = PdfDocument.Open(pdf);
        return document.Pages[page].Render(new PdfRenderOptions { Dpi = 150 }, TestContext.Current.CancellationToken);
    }

    private static double Ssim(byte[] expected, byte[] actual)
    {
        double worst = 1;
        for (int page = 0; page < 2; page++)
        {
            using Raster<Rgba8> a = Render(expected, page);
            using Raster<Rgba8> b = Render(actual, page);
            worst = Math.Min(worst, Raster.Compare(a, b, new CompareOptions { Ssim = true }).Overall.Ssim);
        }

        return worst;
    }

    [Fact]
    public void WithoutOptimizeTheFileIsTheSame()
    {
        Document document = Photos();

        Assert.Equal(Save(document, null), Save(document, null));
        Assert.Null(document.ToPdf(new PdfExportOptions { Layout = Isolated }).LastOptimizeReport);
    }

    [Theory]
    [InlineData("print", 0.97)]
    [InlineData("ebook", 0.95)]
    [InlineData("screen", 0.9)]
    public void APresetShrinksTheFileAndKeepsItsLook(string preset, double ssim)
    {
        Document document = Photos();
        PdfOptimizeOptions options = Preset(preset);

        byte[] plain = Save(document, null);
        byte[] small = Save(document, options);

        Assert.True(small.Length < plain.Length * 0.6, $"{preset}: {small.Length} of {plain.Length} bytes");
        double measured = Ssim(plain, small);
        Assert.True(measured >= ssim, $"{preset}: SSIM {measured:0.0000}");
    }

    [Fact]
    public void SmallerPresetsGiveSmallerFiles()
    {
        Document document = Photos();

        int print = Save(document, PdfOptimizeOptions.Print).Length;
        int ebook = Save(document, PdfOptimizeOptions.Ebook).Length;
        int screen = Save(document, PdfOptimizeOptions.Screen).Length;

        Assert.True(print > ebook && ebook > screen, $"{print} {ebook} {screen}");
    }

    [Fact]
    public void LosslessKeepsEveryPixel()
    {
        Document document = Photos();

        byte[] plain = Save(document, null);
        byte[] lossless = Save(document, PdfOptimizeOptions.Lossless);

        Assert.True(lossless.Length <= plain.Length, $"{lossless.Length} of {plain.Length} bytes");
        for (int page = 0; page < 2; page++)
        {
            using Raster<Rgba8> a = Render(plain, page);
            using Raster<Rgba8> b = Render(lossless, page);
            Assert.Equal(0, Raster.Compare(a, b, CompareOptions.Default).DifferentPixels);
        }
    }

    [Fact]
    public void AJpegAtTheTargetIsNotReencoded()
    {
        // The 240 by 160 JPEG at quality 70 is shown at 96 dpi: under Ebook's 150 dpi and quality 75 it keeps its samples.
        Document document = Photos();
        byte[] stored = ((Picture)document.Sections[0].Body.Descendants().OfType<Picture>().Last()).Image.Bytes.ToArray();

        using PdfDocument pdf = PdfDocument.Open(Save(document, PdfOptimizeOptions.Ebook));
        PdfImage image = pdf.Pages[1].GetImages().Select(i => i.Image).Single(i => i.Width == 240);

        Assert.Equal("DCTDecode", image.ImageCodec?.Value);
        Assert.Equal(160, image.Height);
        using Raster<Rgb8> expected = Raster.Load<Rgb8>(stored);
        using Raster<Rgb8> actual = Raster.Load<Rgb8>(image.Stream!.GetEncodedBytes());
        Assert.Equal(0, Raster.Compare(expected, actual, CompareOptions.Default).DifferentPixels);
    }

    [Fact]
    public void ALargePhotoIsDownsampledToTheTarget()
    {
        using PdfDocument pdf = PdfDocument.Open(Save(Photos(), PdfOptimizeOptions.Ebook));

        // 2000 samples across 300 points is 480 dpi: Ebook writes it at 150 dpi, 625 samples.
        PdfImage image = pdf.Pages[0].GetImages().Select(i => i.Image).MaxBy(i => i.Width)!;
        Assert.Equal(625, image.Width);
        Assert.Equal("DCTDecode", image.ImageCodec?.Value);
    }

    [Fact]
    public void TheChartStaysLossless()
    {
        using PdfDocument pdf = PdfDocument.Open(Save(Photos(), PdfOptimizeOptions.Screen));

        PdfImage chart = pdf.Pages[1].GetImages().Select(i => i.Image).MaxBy(i => i.Width)!;
        Assert.NotEqual("DCTDecode", chart.ImageCodec?.Value);
        Assert.Equal(400, chart.Width);
    }

    [Theory]
    [InlineData("image/png", "lossless", 600)]
    [InlineData("image/png", "ebook", 600)]
    [InlineData("image/jpeg", "lossless", 1200)]
    [InlineData("image/jpeg", "print", 600)]
    public void CroppedPartsLeaveTheFile(string type, string preset, int width)
    {
        // The middle half of a 1200 by 800 photo, shown at 300 by 200 points: 600 samples across at 144 dpi.
        using Raster<Rgb8> photo = Photo(1200, 800, 4);
        Document document = new();
        Picture picture = document.AddSection().Body.AddParagraph().AddPicture(new ImageData(Encode(photo, type == "image/png" ? "png" : "jpeg"), type), 300, 200);
        picture.Crop = (0.25, 0.25, 0.25, 0.25);

        using PdfDocument pdf = PdfDocument.Open(Save(document, Preset(preset)));

        PdfImage image = Assert.Single(pdf.Pages[0].GetImages()).Image;
        Assert.Equal(width, image.Width);
        Assert.Equal(width * 2 / 3, image.Height);
    }

    [Fact]
    public void ACroppedPictureShowsItsPart()
    {
        // The left half of the picture is red, the right half blue; the crop keeps the right half.
        using Raster<Rgb8> halves = Raster.Create<Rgb8>(400, 200);
        for (int y = 0; y < 200; y++)
        {
            Span<Rgb8> row = halves.Row(y);
            for (int x = 0; x < 400; x++)
            {
                row[x] = x < 200 ? new Rgb8(255, 0, 0) : new Rgb8(0, 0, 255);
            }
        }

        Document document = new();
        Picture picture = document.AddSection().Body.AddParagraph().AddPicture(new ImageData(Encode(halves, "png"), "image/png"), 200, 100);
        picture.Crop = (0.5, 0, 0, 0);

        using PdfDocument pdf = PdfDocument.Open(Save(document, PdfOptimizeOptions.Lossless));
        PdfPlacedImage placed = Assert.Single(pdf.Pages[0].GetImages());
        using Raster<Rgb8> samples = placed.Image.ToRaster<Rgb8>();

        Assert.Equal(200, samples.Width);
        Assert.All(new[] { samples.GetPixel(0, 0), samples.GetPixel(199, 199) }, p => Assert.Equal(new Rgb8(0, 0, 255), p));
    }

    [Fact]
    public void StampsGoOnBeforeTheOptimizerRuns()
    {
        using PdfDocument pdf = Photos().ToPdf(new PdfExportOptions
        {
            Layout = Isolated,
            Optimize = PdfOptimizeOptions.Ebook,
            Stamps = [PdfStamp.Watermark("DRAFT {page}")],
        });

        Assert.NotNull(pdf.LastOptimizeReport);
        Assert.Contains("DRAFT 1", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Contains(pdf.LastOptimizeReport!.Images, i => i.OldWidth == 2000);
    }

    [Fact]
    public void ToPdfReportsWhatWasDone()
    {
        using PdfDocument pdf = Photos().ToPdf(new PdfExportOptions { Layout = Isolated, Optimize = PdfOptimizeOptions.Ebook });

        PdfOptimizeReport report = Assert.IsType<PdfOptimizeReport>(pdf.LastOptimizeReport);
        Assert.Equal(0, report.BytesBefore);
        Assert.True(report.BytesAfter > 0);
        PdfOptimizedImage big = Assert.Single(report.Images, i => i.OldWidth == 2000);
        Assert.Equal((1, 625, "JPEG"), (big.Page, big.NewWidth, big.Encoding));
        Assert.Equal(480, big.OldResolution!.Value, 0);
        Assert.Equal(150, big.NewResolution!.Value, 0);
        Assert.True(report.Savings.ImageBytes > 0);
    }

    [Fact]
    public void AnOutOfRangeOptionThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Save(Photos(), PdfOptimizeOptions.Ebook with { JpegQuality = 0 }));
    }

    [Fact]
    public void OptimizingAtExportAllocatesLessThanAfterwards()
    {
        Document document = Photos();
        document.Layout(Isolated);
        _ = Save(document, PdfOptimizeOptions.Ebook);

        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = Save(document, PdfOptimizeOptions.Ebook);
        long atExport = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        using (PdfDocument pdf = PdfDocument.Open(Save(document, null)))
        {
            pdf.Optimize(PdfOptimizeOptions.Ebook, TestContext.Current.CancellationToken);
            using MemoryStream stream = new();
            pdf.Save(stream, Deterministic);
        }

        long afterwards = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(atExport < afterwards, $"{atExport} at export, {afterwards} afterwards");
    }

    private static PdfOptimizeOptions Preset(string name) => name switch
    {
        "lossless" => PdfOptimizeOptions.Lossless,
        "print" => PdfOptimizeOptions.Print,
        "ebook" => PdfOptimizeOptions.Ebook,
        _ => PdfOptimizeOptions.Screen,
    };
}
