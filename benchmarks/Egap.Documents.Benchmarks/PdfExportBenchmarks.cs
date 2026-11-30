using BenchmarkDotNet.Attributes;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Exporting to PDF as before, with no optimize options: the HTML sample's text (<see cref="Text"/>) and a document of six
/// photos and a chart (<see cref="Photos"/>), laid out once in setup so only the export is timed.
/// </summary>
[MemoryDiagnoser]
public class PdfExportBenchmarks : IDisposable
{
    private readonly MemoryStream output = new();
    private DocumentLayout text = null!;
    private DocumentLayout photos = null!;

    [GlobalSetup]
    public void Setup()
    {
        text = HtmlFormat.Parse(Samples.Html(Samples.Sections("Small"))).Layout(ExportSamples.Isolated);
        photos = ExportSamples.Photos().Layout(ExportSamples.Isolated);
    }

    public void Dispose()
    {
        output.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public long Text() => Save(text);

    [Benchmark]
    public long Photos() => Save(photos);

    private long Save(DocumentLayout layout)
    {
        output.SetLength(0);
        using Egap.Pdf.PdfDocument pdf = layout.ToPdf();
        pdf.Save(output);
        return output.Length;
    }
}

/// <summary>The documents the PDF export benchmarks write.</summary>
internal static class ExportSamples
{
    public static LayoutOptions Isolated { get; } = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    /// <summary>Two pages: six 2000 by 1400 JPEG photos at quality 92, each shown 250 points wide, and a PNG chart.</summary>
    public static Document Photos()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 6; i++)
        {
            using Raster<Rgb8> photo = Photo(2000, 1400, i);
            using MemoryStream jpeg = new();
            photo.Save(jpeg, JpegFormat.Info, new JpegWriterOptions { Quality = 92 });
            body.AddParagraph("Photo " + (i + 1));
            body.AddParagraph().AddPicture(new ImageData(jpeg.ToArray(), "image/jpeg"), 250, 175);
        }

        using Raster<Rgb8> chart = Raster.Create<Rgb8>(900, 600);
        for (int y = 0; y < 600; y++)
        {
            Span<Rgb8> row = chart.Row(y);
            for (int x = 0; x < 900; x++)
            {
                row[x] = 600 - y < ((x / 150) + 2) * 50 ? new Rgb8(60, 120, 200) : new Rgb8(255, 255, 255);
            }
        }

        using MemoryStream png = new();
        chart.Save(png, "png");
        body.AddParagraph().AddPicture(new ImageData(png.ToArray(), "image/png"), 300, 200);
        return document;
    }

    /// <summary>A made-up photograph: soft gradients, a ripple and fine grain.</summary>
    private static Raster<Rgb8> Photo(int width, int height, int seed)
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
}
