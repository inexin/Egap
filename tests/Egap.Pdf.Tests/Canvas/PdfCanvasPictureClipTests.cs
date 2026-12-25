using System.Numerics;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Canvas;

/// <summary>A picture's form is the same wherever it is drawn: the clip it is first drawn under does not cut it.</summary>
public sealed class PdfCanvasPictureClipTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    public void ALayerInAPictureDrawnUnderAClipIsKept(int origin)
    {
        RectF box = new(origin, origin, 100, 100);
        PictureRecorder recorder = new(box);
        recorder.SaveLayer(new LayerOptions { Opacity = 0.5f });
        recorder.FillRect(box, new SolidPaint(new RgbaF32(0, 0, 0, 1)));
        recorder.Restore();
        Picture picture = recorder.Finish();
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 500, 500));
        using (PdfCanvas canvas = new(page))
        {
            foreach (int at in (int[])[300, 50])
            {
                canvas.Save();
                canvas.ClipRect(new RectF(at, at, 100, 100));
                canvas.DrawPicture(picture, Matrix3x2.CreateTranslation(at - origin, at - origin));
                canvas.Restore();
            }
        }

        using Raster<Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 72 });

        Assert.InRange(raster.GetPixel(350, 350).R, 100, 160);
        Assert.InRange(raster.GetPixel(100, 100).R, 100, 160);
        Assert.Equal(255, raster.GetPixel(250, 250).R);
    }
}
