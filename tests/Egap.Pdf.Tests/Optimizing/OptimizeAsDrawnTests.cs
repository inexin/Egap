using Egami;
using Egami.Drawing;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Optimizing;

/// <summary>PdfDocument.OptimizeAsDrawn and FinishOptimize: images encoded once, as drawn.</summary>
public sealed class OptimizeAsDrawnTests
{
    [Fact]
    public void WritesEachImageOnceAtTheSizeItIsShown()
    {
        EncodedImage photo = Photo(1200, 800);
        using PdfDocument pdf = PdfDocument.Create();
        pdf.OptimizeAsDrawn(PdfOptimizeOptions.Ebook);
        Assert.Same(PdfOptimizeOptions.Ebook, pdf.OptimizingAsDrawn);
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 400, 400));
        using (PdfCanvas canvas = new(page))
        {
            Assert.Same(PdfOptimizeOptions.Ebook, canvas.OptimizingAsDrawn);
            canvas.DrawImage(photo, new RectF(0, 0, 144, 96));    // 2 by 1.33 inches: 1200 samples are 600 dpi
        }

        PdfOptimizeReport report = pdf.FinishOptimize(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(pdf.OptimizingAsDrawn);
        Assert.Same(report, pdf.LastOptimizeReport);
        PdfOptimizedImage image = Assert.Single(report.Images);
        Assert.Equal((1200, 300), (image.OldWidth, image.NewWidth));
        Assert.True(report.BytesAfter > 0);
        PdfStream stream = (PdfStream)Assert.Single(page.Resources!.Get<PdfDictionary>("XObject")!.Entries).Value.Resolve();
        Assert.Equal("DCTDecode", stream.Dictionary.GetName("Filter")!.Value);
        Assert.Equal(300, stream.Dictionary.GetInt("Width"));
    }

    [Fact]
    public void ASaveFinishesWhatWasNotFinished()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.OptimizeAsDrawn(PdfOptimizeOptions.Screen);
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 400, 400));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawImage(Photo(600, 400), new RectF(0, 0, 72, 48));
        }

        using MemoryStream saved = new();
        pdf.Save(saved);

        Assert.Null(pdf.OptimizingAsDrawn);
        Assert.Equal(0, pdf.LastOptimizeReport!.BytesAfter);
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());
        PdfStream stream = reopened.Pages[0].GetImages()[0].Image.Stream!;
        Assert.Equal(96, stream.Dictionary.GetInt("Width"));    // one inch at Screen's 96 dpi
        Assert.NotEmpty(stream.GetDecodedBytes());
    }

    [Fact]
    public void ChecksTheOrderOfCalls()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Assert.Throws<InvalidOperationException>(() => pdf.FinishOptimize(cancellationToken: TestContext.Current.CancellationToken));
        pdf.OptimizeAsDrawn(PdfOptimizeOptions.Lossless);
        Assert.Throws<InvalidOperationException>(() => pdf.OptimizeAsDrawn(PdfOptimizeOptions.Lossless));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfDocument.Create().OptimizeAsDrawn(PdfOptimizeOptions.Ebook with { JpegQuality = 0 }));
    }

    /// <summary>A JPEG photo: smooth gradients with a little noise.</summary>
    private static EncodedImage Photo(int width, int height)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
        Random random = new(5);
        for (int y = 0; y < height; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                int noise = random.Next(-8, 9);
                row[x] = new Rgb8((byte)Math.Clamp((x * 255 / width) + noise, 0, 255), (byte)Math.Clamp((y * 255 / height) + noise, 0, 255), 128);
            }
        }

        using MemoryStream jpeg = new();
        raster.Save(jpeg, "jpg");
        return EncodedImage.Load(jpeg.ToArray());
    }

    [Fact]
    public void ACancelledFinishIsFinishedByTheNextSave()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.OptimizeAsDrawn(PdfOptimizeOptions.Screen);
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 400, 400));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawImage(Photo(600, 400), new RectF(0, 0, 72, 48));
        }

        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => pdf.FinishOptimize(cancellationToken: cancelled.Token));
        using MemoryStream saved = new();
        pdf.Save(saved);

        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());
        Assert.Equal(96, reopened.Pages[0].GetImages()[0].Image.Stream!.Dictionary.GetInt("Width"));
    }
}
