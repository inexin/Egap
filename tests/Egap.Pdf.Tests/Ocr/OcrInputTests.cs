using System.Text;

using Egami;
using Egami.Ocr;
using Egami.Pixels;

using Egap.Pdf.Ocr;

namespace Egap.Pdf.Tests.Ocr;

/// <summary>OCR files that are unusual, and scans a page shows turned or mirrored.</summary>
public sealed class OcrInputTests
{
    private const string Page = "<div class='ocr_page' title='bbox 0 0 100 100'>";

    private static List<PdfOcrLine> Hocr(string body)
    {
        using MemoryStream input = new(Encoding.UTF8.GetBytes($"<html><body>{Page}{body}</div></body></html>"));
        return [.. PdfOcrLayer.ReadHocr(input, new PdfRectangle(0, 0, 100, 100))];
    }

    private static string Word(string text) => $"<span class='ocrx_word' title='bbox 1 1 9 9'>{text}</span>";

    [Fact]
    public void AWordInNestedLinesIsReadOnce()
    {
        List<PdfOcrLine> lines = Hocr($"<div class='ocr_textfloat' lang='nb'>{Word("a")}<span class='ocr_line'>{Word("b")}</span>{Word("c")}</div>");

        Assert.Equal(["a c", "b"], lines.Select(l => string.Join(' ', l.Words.Select(w => w.Text))));
        Assert.All(lines.SelectMany(l => l.Words), w => Assert.Equal("nb", w.Language));
    }

    [Fact]
    public void XmlNestedTooDeeplyIsRefused()
    {
        string deep = string.Concat(Enumerable.Repeat("<b>", 1100)) + "x" + string.Concat(Enumerable.Repeat("</b>", 1100));

        PdfException e = Assert.Throws<PdfException>(() => Hocr($"<span class='ocr_line'>{Word(deep)}</span>"));
        Assert.Contains("nested", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BoxesInOtherDigitsAreNotBoxes()
    {
        using MemoryStream input = new(Encoding.UTF8.GetBytes("<html><div class='ocr_page' title='bbox 0 0 \u0661\u0660\u0660 \u0661\u0660\u0660'/></html>"));
        Assert.Throws<PdfException>(() => PdfOcrLayer.ReadHocr(input, new PdfRectangle(0, 0, 100, 100)));
    }

    /// <summary>Records the image it is sent and reads nothing.</summary>
    private sealed class Recording : IOcrEngine
    {
        private static readonly int[] Halves = [0, 1];

        public OcrEngineInfo Info { get; } = new("recording");

        public int Width { get; private set; }

        public int Height { get; private set; }

        public (int X, int Y) Dark { get; private set; }

        public Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken cancellationToken = default)
        {
            Raster<Rgba8> image = (Raster<Rgba8>)request.Image;
            (Width, Height) = (image.Width, image.Height);

            // Which quarter of the image holds the dark mark.
            Dark = (from x in Halves
                    from y in Halves
                    where image.GetPixel((x * image.Width / 2) + (image.Width / 4), (y * image.Height / 2) + (image.Height / 4)).R < 128
                    select (x, y)).Single();
            return Task.FromResult(new OcrResult([]) { ImageSize = new Size(Width, Height) });
        }
    }

    [Theory]
    [InlineData(0, false, 0, 0, false)]
    [InlineData(90, false, 1, 0, true)]
    [InlineData(180, false, 1, 1, false)]
    [InlineData(270, false, 0, 1, true)]
    [InlineData(0, true, 1, 0, false)]
    [InlineData(90, true, 1, 1, true)]
    public async Task AScanIsReadAsThePageShowsIt(int rotate, bool mirrored, int darkX, int darkY, bool sideways)
    {
        // A scan with a dark mark in its top left quarter.
        const int width = 1700, height = 2200;
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height, new Rgb8(255, 255, 255));
        for (int y = height / 8; y < height * 3 / 8; y++)
        {
            raster.Row(y)[(width / 8)..(width * 3 / 8)].Fill(new Rgb8(0, 0, 0));
        }

        using MemoryStream png = new();
        raster.Save(png, "png");
        using PdfDocument pdf = PdfDocument.FromImages([png.ToArray()], new PdfImagePageOptions { Dpi = 200 });
        PdfPage page = pdf.Pages[0];
        if (mirrored)
        {
            // The same image placed from the right edge to the left.
            string content = Encoding.Latin1.GetString(page.GetContent().ToBytes());
            string name = content.Split('/')[1].Split(' ')[0];
            page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(FormattableString.Invariant($"q {-page.CropBox.Width} 0 0 {page.CropBox.Height} {page.CropBox.Width} 0 cm /{name} Do Q"))));
        }

        page.Rotate = rotate;
        Recording engine = new();

        PdfOcrReport report = await PdfOcr.MakeSearchableAsync(pdf, engine, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(PdfOcrImageSource.PageImage, report.Pages[0].Source);
        Assert.Equal(sideways ? (height, width) : (width, height), (engine.Width, engine.Height));
        Assert.Equal((darkX, darkY), engine.Dark);
    }
}
