using System.Numerics;
using System.Text;

using Egami;
using Egami.Drawing;
using Egami.Colors;
using Egami.Fonts;
using Egami.Operations;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Canvas;

/// <summary>What is drawn on a PDF canvas is what a raster canvas would show: layers, sweeps, paints and tags.</summary>
public sealed class PdfCanvasFidelityTests
{
    private static readonly SolidPaint Black = new(new RgbaF32(0, 0, 0, 1));
    private static readonly SolidPaint Red = new(new RgbaF32(1, 0, 0, 1));
    private static readonly Typeface Noto = Typeface.FromFile(System.IO.Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AKnockoutLayerSaysSo(bool knockout)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page))
        {
            canvas.SaveLayer(new LayerOptions { Opacity = 0.5f, Knockout = knockout });
            canvas.FillRect(new RectF(0, 0, 10, 10), Black);
            canvas.Restore();
        }

        PdfStream form = (PdfStream)page.Resources!.Get<PdfDictionary>("XObject")!.Entries.Single().Value.Resolve()!;
        Assert.Equal(knockout, form.Dictionary.Get<PdfDictionary>("Group")!.GetBool("K") == true);
    }

    [Fact]
    public void ASoftMaskThatThrowsLeavesThePagesDrawingInPlace()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page))
        {
            canvas.FillRect(new RectF(0, 0, 10, 10), Black);
            SoftMask mask = new(m =>
            {
                m.SaveLayer(0.5f);
                m.FillRect(new RectF(0, 0, 50, 50), Black);
                throw new InvalidOperationException("mask");
            });
            Assert.Throws<InvalidOperationException>(() => canvas.SaveLayer(new LayerOptions { Mask = mask }));
            canvas.FillRect(new RectF(20, 20, 10, 10), Black);
            canvas.Restore();
            canvas.FillRect(new RectF(40, 40, 10, 10), Black);
        }

        using Raster<Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 72 });
        Assert.Equal(0, raster.GetPixel(5, 5).R);
        Assert.Equal(0, raster.GetPixel(25, 25).R);
        Assert.Equal(0, raster.GetPixel(45, 45).R);
    }

    [Fact]
    public void APictureThatCannotBeWrittenLeavesThePagesDrawingInPlace()
    {
        PictureRecorder recorder = new(new RectF(0, 0, 100, 100));
        recorder.FillRect(new RectF(0, 0, 50, 50), new SolidPaint(new RgbaF32(0, 0, 0, 1)) { Blur = new MaskBlur(3) });
        Picture picture = recorder.Finish();
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page, new PdfCanvasOptions { Strict = true }))
        {
            canvas.FillRect(new RectF(60, 60, 10, 10), Black);
            Assert.Throws<NotSupportedException>(() => canvas.DrawPicture(picture));
            canvas.FillRect(new RectF(80, 80, 10, 10), Black);
        }

        using Raster<Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 72 });
        Assert.Equal(0, raster.GetPixel(65, 65).R);
        Assert.Equal(0, raster.GetPixel(85, 85).R);
    }

    [Theory]
    [InlineData(TileMode.Clamp)]
    [InlineData(TileMode.Repeat)]
    public void ASweepsHardStopIsSharp(TileMode tile)
    {
        RgbaF32 red = new(1, 0, 0, 1), blue = new(0, 0, 1, 1);
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page))
        {
            SweepGradient sweep = new(new Vector2(50, 50), new GradientStop(0, red), new GradientStop(0.5f, red), new GradientStop(0.5f, blue), new GradientStop(1, blue)) { Tile = tile };
            canvas.FillRect(new RectF(0, 0, 100, 100), sweep);
        }

        using Raster<Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 72 });

        // Angles run clockwise from the right: 172 degrees is just before the edge, 188 just after it.
        Rgba8 before = At(raster, 172), after = At(raster, 188);
        Assert.True(before.R > 250 && before.B < 5, before.ToString());
        Assert.True(after.B > 250 && after.R < 5, after.ToString());

        static Rgba8 At(Raster<Rgba8> raster, double degrees)
        {
            (double sin, double cos) = Math.SinCos(degrees * Math.PI / 180);
            return raster.GetPixel((int)(50 + (40 * cos)), (int)(50 + (40 * sin)));
        }
    }

    [Fact]
    public void ATagInsideALayerLeadsToTheLayersContent()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 200, 200));
        PdfStructureElement document = pdf.Structure.Add(PdfStructureType.Document);
        PdfStructureElement heading = document.Add(PdfStructureType.H1);
        using (PdfCanvas canvas = new(page))
        {
            canvas.SaveLayer(0.5f);
            canvas.BeginTag(heading);
            canvas.DrawText("Heading", new Vector2(10, 20), new Font(Noto, 12), Black);
            canvas.EndTag();
            canvas.Restore();
        }

        using MemoryStream saved = new();
        pdf.Save(saved);
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());
        PdfMarkedContentReference marked = Assert.IsType<PdfMarkedContentReference>(Assert.Single(reopened.Structure.Root!.Elements.First().Children));
        PdfStream form = Assert.IsType<PdfStream>(marked.Stream);
        Assert.Contains($"/MCID {marked.Mcid}", Encoding.Latin1.GetString(form.GetDecodedBytes()), StringComparison.Ordinal);
        Assert.NotNull(form.Dictionary.GetInt("StructParents"));
    }

    [Fact]
    public void ATagInsideAFilteredLayerMarksTheImageTheLayerBecomes()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 200, 200));
        PdfStructureElement figure = pdf.Structure.Add(PdfStructureType.Document).Add(PdfStructureType.Figure);
        using (PdfCanvas canvas = new(page))
        {
            canvas.SaveLayer(new LayerOptions { Filter = o => o.Blur(2) });
            canvas.BeginTag(figure);
            canvas.FillRect(new RectF(20, 20, 40, 40), Black);
            canvas.EndTag();
            canvas.Restore();
        }

        PdfMarkedContentReference marked = Assert.IsType<PdfMarkedContentReference>(Assert.Single(figure.Children));
        string content = string.Concat(page.GetContent().Select(o => o.Operator + " "));
        Assert.Null(marked.Stream);
        Assert.Matches("BDC .*Do .*EMC", content);
    }

    [Fact]
    public void SyntheticBoldWithAPictureTileStrokesWithTheSameTile()
    {
        PictureRecorder recorder = new(new RectF(0, 0, 4, 4));
        recorder.FillRect(new RectF(0, 0, 4, 4), Red);
        PicturePaint paint = new(recorder.Finish(), TileMode.Repeat, TileMode.Repeat);
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawText("H", new Vector2(10, 80), new Font(Noto, 60) { Synthesis = FontSynthesis.Bold }, paint);
        }

        string content = string.Join(' ', page.GetContent().Select(o => o.Operator));
        Assert.Contains("CS SCN", content, StringComparison.Ordinal);
    }

    [Fact]
    public void LayersAndPaintsReachACropBoxLeftOfAndBelowTheOrigin()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(-300, -400, 300, 400));
        using (PdfCanvas canvas = new(page, new PdfCanvasOptions { Coordinates = PdfCanvasCoordinates.Pdf }))
        {
            canvas.SaveLayer(0.5f);
            canvas.FillRect(new RectF(-200, -300, 100, 100), Black);
            canvas.Restore();
            canvas.Save();
            canvas.ClipRect(new RectF(-280, 100, 50, 50), ClipOp.Difference);
            canvas.FillRect(new RectF(-290, 90, 100, 100), Black);
            canvas.Restore();
            canvas.FillRect(new RectF(-100, -100, 40, 40), new SolidPaint(new RgbaF32(0, 0, 0, 1)) { Blur = new MaskBlur(2) });
        }

        using Raster<Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 72 });

        // The page's left is x = -300 and its top y = 400.
        Assert.InRange(raster.GetPixel(150, 650).R, 100, 160);
        Assert.Equal(0, raster.GetPixel(15, 225).R);
        Assert.Equal(255, raster.GetPixel(45, 275).R);
        Assert.InRange(raster.GetPixel(220, 480).R, 0, 60);
    }

    [Fact]
    public void FallbackImagesUseTheResolutionAskedForWhateverAPageWritersUnits()
    {
        using MemoryStream output = new();
        using (PdfPageWriter writer = new(output))
        {
            Egami.Drawing.Canvas canvas = writer.BeginPage(595, 842, 300);
            canvas.FillRect(new RectF(100, 100, 300, 300), new SolidPaint(new RgbaF32(0, 0, 0, 1)) { Blur = new MaskBlur(2) });
            writer.EndPage();
        }

        using PdfDocument pdf = PdfDocument.Open(output.ToArray());
        PdfImage image = Assert.Single(pdf.Pages[0].GetImages()).Image;

        // 300 units at 300 units an inch are one inch: 300 pixels at 300 dpi, and the blur around them.
        Assert.InRange(image.Width, 300, 340);
    }
    [Fact]
    public void ARasterChangedBetweenTwoDrawsIsWrittenAgain()
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(8, 8, new Rgba8(255, 0, 0, 255));
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawImage(image, new RectF(0, 0, 20, 20));
            canvas.DrawImage(image, new RectF(20, 0, 20, 20));
            image.Row(3)[5] = new Rgba8(254, 0, 0, 255);
            canvas.DrawImage(image, new RectF(40, 0, 20, 20));
            image.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
            canvas.DrawImage(image, new RectF(60, 0, 20, 20));
            image.Metadata.IccProfile = default;
            image.Row(3)[5] = new Rgba8(255, 0, 0, 255);
            canvas.DrawImage(image, new RectF(80, 0, 20, 20));
        }

        // Unchanged, or changed back, it is the image already written.
        Assert.Equal(3, page.Resources!.Get<PdfDictionary>("XObject")!.Entries.Select(e => e.Value).Distinct().Count());
        using Raster<Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 72 });
        Assert.Equal((255, 0), (raster.GetPixel(10, 10).R, raster.GetPixel(10, 10).G));
        Assert.Equal(raster.GetPixel(10, 10), raster.GetPixel(90, 10));
        Assert.Equal(raster.GetPixel(10, 10), raster.GetPixel(30, 10));
    }

    [Fact]
    public void APaddedRasterChangedBetweenTwoDrawsIsWrittenAgain()
    {
        Rgba8[] pixels = new Rgba8[12 * 8];
        using Raster<Rgba8> image = Raster.Wrap<Rgba8>(pixels, 8, 8, 12);
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawImage(image, new RectF(0, 0, 20, 20));
            pixels[10] = new Rgba8(1, 2, 3, 255);
            canvas.DrawImage(image, new RectF(20, 0, 20, 20));
            pixels[13] = new Rgba8(1, 2, 3, 255);
            canvas.DrawImage(image, new RectF(40, 0, 20, 20));
        }

        // A byte in a row's padding is no part of the picture; one in its second row is.
        Assert.Equal(2, page.Resources!.Get<PdfDictionary>("XObject")!.Entries.Select(e => e.Value).Distinct().Count());
    }

    [Fact]
    public void ASmallPatternTileChangedBetweenTwoFillsIsWrittenAgain()
    {
        using Raster<Rgba8> tile = Raster.Create<Rgba8>(4, 4, new Rgba8(255, 0, 0, 255));
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        ImagePaint paint = new(tile, TileMode.Repeat, TileMode.Repeat, new SamplingOptions { Filter = ResampleFilter.Nearest });
        using (PdfCanvas canvas = new(page))
        {
            canvas.FillRect(new RectF(0, 0, 40, 40), paint);
            for (int y = 0; y < 4; y++)
            {
                tile.Row(y).Fill(new Rgba8(0, 0, 255, 255));
            }

            canvas.FillRect(new RectF(50, 0, 40, 40), paint);
        }

        using Raster<Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 72 });
        Assert.Equal((255, 0), (raster.GetPixel(20, 20).R, raster.GetPixel(20, 20).B));
        Assert.Equal((0, 255), (raster.GetPixel(70, 20).R, raster.GetPixel(70, 20).B));
    }

}
