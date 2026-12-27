using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Canvas;

/// <summary>The PDF page writer: one PDF page per page begun, text kept as text, and an abort that writes nothing.</summary>
public sealed class PdfPageWriterTests
{
    private static readonly SolidPaint Black = new(new RgbaF32(0, 0, 0, 1));
    private static readonly Typeface Noto = Typeface.FromFile(System.IO.Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"));

    [Fact]
    public void WritesAPagePerPageWithItsSizeTextAndTitle()
    {
        using MemoryStream output = new();
        using (PdfPageWriter writer = new(output, new PdfPageWriterOptions { Title = "Invoice", Author = "Accounts" }))
        {
            writer.BeginPage(612, 792).DrawText("First page", new Vector2(72, 72), new Font(Noto, 12), Black);
            writer.EndPage();
            writer.BeginPage(842, 595).DrawText("Second page", new Vector2(72, 72), new Font(Noto, 12), Black);
            writer.EndPage();
            Assert.Equal(0, output.Length);
        }

        using PdfDocument pdf = PdfDocument.Open(output.ToArray());
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(new PdfRectangle(0, 0, 612, 792), pdf.Pages[0].MediaBox);
        Assert.Equal(new PdfRectangle(0, 0, 842, 595), pdf.Pages[1].MediaBox);
        Assert.Equal("First page", pdf.Pages[0].ExtractText().Trim());
        Assert.Equal("Second page", pdf.Pages[1].ExtractText().Trim());
        Assert.Equal(("Invoice", "Accounts"), (pdf.Metadata.Title, pdf.Metadata.Author));
    }

    [Fact]
    public void DrawsInUnitsOfTheResolutionFromTheTopLeft()
    {
        using MemoryStream output = new();
        using (PdfPageWriter writer = new(output))
        {
            // 600 units per inch: a 600-unit square one inch from the top left is the page's top-left inch in points.
            Egami.Drawing.Canvas page = writer.BeginPage(200, 200, 600);
            Assert.Equal((200 * 600 / 72f, 200 * 600 / 72f), (page.Width, page.Height));
            page.FillRect(new RectF(600, 600, 600, 600), Black);
        }

        using PdfDocument pdf = PdfDocument.Open(output.ToArray());
        using Egami.Raster<Rgba8> image = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        Assert.Equal(0, image.GetPixel(100, 100).R);       // inside: 72 to 144 points from the top left
        Assert.Equal(255, image.GetPixel(100, 60).R);      // above it
        Assert.Equal(255, image.GetPixel(150, 100).R);     // right of it
    }

    [Fact]
    public void APictureIsDrawnAtTheResolutionOfThePage()
    {
        PictureRecorder recorder = new(new RectF(0, 0, 600, 600));
        recorder.FillRect(new RectF(0, 0, 600, 600), new SolidPaint(new RgbaF32(1, 0, 0, 1)) { Blur = new MaskBlur(4) });
        Picture picture = recorder.Finish();
        using MemoryStream output = new();
        using (PdfPageWriter writer = new(output))
        {
            writer.BeginPage(200, 200, 600).DrawPicture(picture);
            writer.EndPage();
        }

        using PdfDocument pdf = PdfDocument.Open(output.ToArray());
        PdfImage image = Assert.Single(pdf.Pages[0].GetImages().Select(i => i.Image).DistinctBy(i => i.Width));

        // 600 units at 600 per inch are an inch, so about as many pixels as the fallback resolution of 300.
        Assert.InRange(image.Width, 250, 350);
    }

    [Fact]
    public void WritesAFileOnlyWhenClosed()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egap-page-writer-{Guid.NewGuid():N}.pdf");
        try
        {
            PdfPageWriter aborted = new(path);
            aborted.BeginPage(100, 100).FillRect(new RectF(0, 0, 10, 10), Black);
            aborted.Abort();
            aborted.Dispose();
            Assert.False(File.Exists(path));

            using (PdfPageWriter writer = new(path))
            {
                writer.BeginPage(100, 100);
            }

            using PdfDocument pdf = PdfDocument.Open(path);
            Assert.Single(pdf.Pages);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AddsPagesToADocumentAndRemovesThemOnAbort()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        using (PdfPageWriter writer = new(pdf))
        {
            writer.BeginPage(300, 300);
            writer.EndPage();
        }

        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(new PdfRectangle(0, 0, 300, 300), pdf.Pages[1].MediaBox);

        PdfPageWriter aborted = new(pdf);
        aborted.BeginPage(300, 300);
        aborted.EndPage();
        aborted.BeginPage(300, 300);
        aborted.Abort();
        aborted.Dispose();
        Assert.Equal(2, pdf.Pages.Count);
        using MemoryStream saved = new();
        pdf.Save(saved);    // the writer neither saved nor disposed the caller's document
    }
}
