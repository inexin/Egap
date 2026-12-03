using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Ocr;
using Egami.Pixels;

using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>Scanned PDF pages made slides, with and without OCR.</summary>
public sealed class PdfScansToPresentationTests
{
    private static readonly XNamespace A = PptxNames.A;

    /// <summary>Reads two lines at fixed places of whatever image it gets.</summary>
    private sealed class FakeEngine : IOcrEngine
    {
        public OcrEngineInfo Info { get; } = new("fake");

        public Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken cancellationToken = default)
        {
            float w = request.Image.Width, h = request.Image.Height;
            OcrLine Line(float top, params string[] words) => new([.. words.Select((word, i) =>
                new OcrWord(word, OcrQuad.FromBounds((0.1f + (i * 0.2f)) * w, top * h, 0.15f * w, 0.02f * h), 0.9))]);
            return Task.FromResult(new OcrResult([Line(0.1f, "Scanned", "invoice"), Line(0.15f, "Total", "1,250.00")]));
        }
    }

    [Fact]
    public async Task FromPdfAsyncPutsTheTextReadOverTheScanUndrawn()
    {
        using PdfDocument pdf = PdfDocument.Open(Scan());

        Presentation deck = await Presentation.FromPdfAsync(pdf, new PdfToPresentationOptions { OcrEngine = new FakeEngine() },
            TestContext.Current.CancellationToken);

        Slide slide = deck.Slides[0];
        Assert.NotNull(slide.Xml.Root!.Descendants(PptxNames.P + "bg").SingleOrDefault());
        List<XElement> runs = [.. slide.ShapeTree.Descendants(A + "r")];
        Assert.Contains(runs, r => r.Element(A + "t")!.Value.Contains("Scanned", StringComparison.Ordinal));
        Assert.Contains(runs, r => r.Element(A + "t")!.Value.Contains("1,250.00", StringComparison.Ordinal));

        // Not drawn: the scan shows the text already.
        Assert.All(runs, r => Assert.Equal("0", (string?)r.Descendants(A + "alpha").SingleOrDefault()?.Attribute("val")));
    }

    [Fact]
    public void FromPdfLeavesAScanItsPictureAlone()
    {
        using PdfDocument pdf = PdfDocument.Open(Scan());

        Slide slide = Presentation.FromPdf(pdf, new PdfToPresentationOptions { OcrEngine = new FakeEngine() }).Slides[0];

        Assert.Empty(slide.ShapeTree.Descendants(A + "r"));
    }

    private static byte[] Scan()
    {
        using PdfDocument created = PdfDocument.Create();
        PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, 595, 842));
        using (PdfCanvas canvas = new(page))
        {
            using Raster<Rgba8> scan = Raster.Create<Rgba8>(60, 80, new Rgba8(240, 240, 230, 255));
            canvas.DrawImage(scan, new RectF(0, 0, 595, 842));
        }

        using MemoryStream saved = new();
        created.Save(saved);
        return saved.ToArray();
    }
}
