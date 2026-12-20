using Egami;
using Egami.Drawing;
using Egami.Formats;
using Egami.Pixels;
using Egami.Quantization;

using Egap.Pdf.Images;

namespace Egap.Pdf.Tests.Canvas;

/// <summary>Pictures stored as palette indices go into the PDF as palette indices, over /Indexed or as gray samples.</summary>
public sealed class PdfCanvasIndexedImageTests
{
    private static readonly Rgba8 Red = new(220, 20, 20, 255), Green = new(20, 200, 40, 255), Blue = new(30, 40, 230, 255), Yellow = new(240, 230, 30, 255);

    [Theory]
    [InlineData("png")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("tiff")]
    public void AFourColourPictureKeepsItsIndices(string format)
    {
        byte[] file = Indexed(16, 9, [Red, Green, Blue, Yellow], (x, y) => (x + (y * 2)) % 4, format);
        EncodedImage image = EncodedImage.Load(file);

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 16, 9)));

        PdfArray space = stream.Dictionary.Get<PdfArray>("ColorSpace")!;
        Assert.Equal("Indexed", space.GetName(0)!.Value);
        Assert.Equal("DeviceRGB", space.GetName(1)!.Value);
        Assert.Equal(3, space.GetInt(2));
        Assert.Equal(2, stream.Dictionary.GetInt("BitsPerComponent"));
        Assert.Equal(4 * 9, stream.GetDecodedBytes().Length);
        Assert.Null(stream.Dictionary.Get("Mask"));
        Assert.Null(stream.Dictionary.Get("SMask"));
        SamePixels(image, stream);
    }

    [Fact]
    public void ALargePaletteKeepsEightBits()
    {
        Rgba8[] colors = [.. Enumerable.Range(0, 200).Select(i => new Rgba8((byte)i, (byte)(i * 3), (byte)(255 - i), 255))];
        EncodedImage image = EncodedImage.Load(Indexed(100, 80, colors, (x, y) => ((x * 7) + y) % 200, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 100, 80)));

        Assert.Equal(8, stream.Dictionary.GetInt("BitsPerComponent"));
        Assert.Equal("Indexed", stream.Dictionary.Get<PdfArray>("ColorSpace")!.GetName(0)!.Value);
        SamePixels(image, stream);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BlackAndWhiteIsOneBitGray(bool whiteFirst)
    {
        Rgba8 black = new(0, 0, 0, 255), white = new(255, 255, 255, 255);
        EncodedImage image = EncodedImage.Load(Indexed(21, 10, whiteFirst ? [white, black] : [black, white], (x, y) => (x + y) % 3 == 0 ? 1 : 0, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 21, 10)));

        Assert.Equal("DeviceGray", stream.Dictionary.GetName("ColorSpace")!.Value);
        Assert.Equal(1, stream.Dictionary.GetInt("BitsPerComponent"));
        Assert.Equal(3 * 10, stream.GetDecodedBytes().Length);
        SamePixels(image, stream);
    }

    [Fact]
    public void AGrayRampIsGrayAtItsBitDepth()
    {
        EncodedImage image = EncodedImage.Load(Indexed(8, 8, [new(0, 0, 0, 255), new(85, 85, 85, 255), new(170, 170, 170, 255), new(255, 255, 255, 255)], (x, y) => (x + y) % 4, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 8, 8)));

        Assert.Equal("DeviceGray", stream.Dictionary.GetName("ColorSpace")!.Value);
        Assert.Equal(2, stream.Dictionary.GetInt("BitsPerComponent"));
        SamePixels(image, stream);
    }

    [Fact]
    public void OneTransparentEntryIsAOneBitSoftMask()
    {
        EncodedImage image = EncodedImage.Load(Indexed(10, 6, [Red, new(0, 0, 0, 0), Blue], (x, y) => (x + y) % 3, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 10, 6)));

        PdfStream soft = stream.Dictionary.Get<PdfStream>("SMask")!;
        Assert.Equal(1, soft.Dictionary.GetInt("BitsPerComponent"));
        Assert.Null(stream.Dictionary.Get("Mask"));
        SamePixels(image, stream);
    }

    [Fact]
    public void SeveralTransparentEntriesAreOneOneBitSoftMask()
    {
        EncodedImage image = EncodedImage.Load(Indexed(10, 6, [Red, new(0, 0, 0, 0), Blue, new(9, 9, 9, 0)], (x, y) => (x + y) % 4, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 10, 6)));

        PdfStream soft = stream.Dictionary.Get<PdfStream>("SMask")!;
        Assert.Equal(1, soft.Dictionary.GetInt("BitsPerComponent"));
        Assert.Null(stream.Dictionary.Get("Mask"));
        SamePixels(image, stream);
    }

    [Fact]
    public void EntriesThatDifferOnlyInAlphaShareOneColour()
    {
        // A black bullet with eight levels of transparency: one colour in the picture, the levels in the soft mask.
        Rgba8[] levels = [.. Enumerable.Range(0, 8).Select(i => new Rgba8(0, 0, 0, (byte)(i * 36)))];
        EncodedImage image = EncodedImage.Load(Indexed(20, 12, levels, (x, y) => (x + (y * 3)) % 8, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 20, 12)));

        Assert.Equal("DeviceGray", stream.Dictionary.GetName("ColorSpace")!.Value);
        Assert.Equal(1, stream.Dictionary.GetInt("BitsPerComponent"));
        Assert.Equal(8, stream.Dictionary.Get<PdfStream>("SMask")!.Dictionary.GetInt("BitsPerComponent"));
        SamePixels(image, stream);
    }

    [Fact]
    public void AClearEntryKeepsItsColourBeneathTheMask()
    {
        // A viewer that smooths the picture blends the colour under clear pixels into the edges, so it stays as the file has it.
        Rgba8 white = new(255, 255, 255, 0);
        Rgba8[] entries = [Red, white, new(Red.R, Red.G, Red.B, 100), Blue];
        EncodedImage image = EncodedImage.Load(Indexed(20, 12, entries, (x, y) => (x + y) % 4, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 20, 12)));

        byte[] table = stream.Dictionary.Get<PdfArray>("ColorSpace")!.Get<PdfString>(3)!.Bytes.ToArray();
        Assert.Equal(9, table.Length);
        Assert.Equal(new byte[] { Red.R, Red.G, Red.B, 255, 255, 255, Blue.R, Blue.G, Blue.B }, table);
        SamePixels(image, stream);
    }

    [Fact]
    public void GraysWithAlphaLevelsKeepOneEntryPerGray()
    {
        Rgba8[] entries = [.. Enumerable.Range(0, 12).Select(i => new Rgba8((byte)((i % 3) * 100), (byte)((i % 3) * 100), (byte)((i % 3) * 100), (byte)(i * 20)))];
        EncodedImage image = EncodedImage.Load(Indexed(24, 10, entries, (x, y) => (x + y) % 12, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 24, 10)));

        Assert.Equal(2, stream.Dictionary.GetInt("BitsPerComponent"));
        Assert.Equal(2, stream.Dictionary.Get<PdfArray>("ColorSpace")!.GetInt(2));
        SamePixels(image, stream);
    }

    [Fact]
    public void PartialAlphaIsASoftMask()
    {
        EncodedImage image = EncodedImage.Load(Indexed(10, 6, [Red, new(0, 0, 255, 128), Blue], (x, y) => (x + y) % 3, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 10, 6)));

        PdfStream soft = stream.Dictionary.Get<PdfStream>("SMask")!;
        Assert.Equal(8, soft.Dictionary.GetInt("BitsPerComponent"));
        SamePixels(image, stream);
    }

    [Fact]
    public void OnlyTheEntriesTheSamplesUseAreWritten()
    {
        // A 256-entry palette of which three entries are used is a 2-bit picture over a three-entry table.
        Rgba8[] colors = [.. Enumerable.Range(0, 256).Select(i => new Rgba8((byte)i, (byte)(255 - i), (byte)(i / 2), 255))];
        EncodedImage image = EncodedImage.Load(Indexed(40, 30, colors, (x, y) => ((x / 5) + y) % 3 * 90, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 40, 30)));

        PdfArray space = stream.Dictionary.Get<PdfArray>("ColorSpace")!;
        Assert.Equal(2, space.GetInt(2));
        Assert.Equal(2, stream.Dictionary.GetInt("BitsPerComponent"));
        SamePixels(image, stream);
    }

    [Fact]
    public void AnIndexedPictureIsSmallerThanItsExpandedPixels()
    {
        EncodedImage image = EncodedImage.Load(Indexed(256, 128, [.. Enumerable.Range(0, 40).Select(i => new Rgba8((byte)(i * 6), (byte)(255 - (i * 5)), (byte)(i * 3), 255))], (x, y) => ((x * 7) + (y * 13)) % 40, "gif"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(0, 0, 256, 128)));

        PdfStream expanded = ImageEncoder.Encode(PdfDocument.Create(), image.Decode());
        Assert.True(stream.GetEncodedBytes().Length < expanded.GetEncodedBytes().Length, $"{stream.GetEncodedBytes().Length} against {expanded.GetEncodedBytes().Length}");
    }

    [Fact]
    public void ADrawnPartKeepsTheWholePictureAndClips()
    {
        EncodedImage image = EncodedImage.Load(Indexed(16, 16, [Red, Green, Blue, Yellow], (x, y) => (x / 4) % 4, "png"));

        PdfStream stream = Single(c => c.DrawImage(image, new RectF(4, 4, 8, 8), new RectF(10, 10, 40, 40)));

        Assert.Equal((16, 16), (stream.Dictionary.GetInt("Width"), stream.Dictionary.GetInt("Height")));
        Assert.Equal("Indexed", stream.Dictionary.Get<PdfArray>("ColorSpace")!.GetName(0)!.Value);
    }

    [Fact]
    public void APictureNotStoredAsIndicesStaysAsItWas()
    {
        // Thirty-six colours: a plain RGB PNG, stored as such, is not palette-based and has too many colours for /Indexed.
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(6, 6, new Rgba8(10, 200, 30, 255));
        for (int i = 0; i < 36; i++)
        {
            raster.Row(i / 6)[i % 6] = new Rgba8((byte)(i * 7), (byte)(200 - i), (byte)(30 + i), 255);
        }

        using MemoryStream png = new();
        raster.Save(png, "png");

        PdfStream stream = Single(c => c.DrawImage(EncodedImage.Load(png.ToArray()), new RectF(0, 0, 6, 6)));

        Assert.Equal("DeviceRGB", stream.Dictionary.GetName("ColorSpace")!.Value);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(4, 2)]
    [InlineData(5, 4)]
    [InlineData(16, 4)]
    public void AnRgbPictureOfFewColoursIsIndexedAtTheBitsItNeeds(int colours, int bits)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(40, 30);
        for (int y = 0; y < 30; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                int c = ((x / 3) + y) % colours;
                raster.Row(y)[x] = new Rgba8((byte)(30 + (c * 11)), (byte)(220 - (c * 9)), (byte)(c * 14), 255);
            }
        }

        PdfStream stream = Single(c => c.DrawImage(raster, new RectF(0, 0, 40, 30)));

        PdfArray space = stream.Dictionary.Get<PdfArray>("ColorSpace")!;
        Assert.Equal("Indexed", space.GetName(0)!.Value);
        Assert.Equal(colours - 1, space.GetInt(2));
        Assert.Equal(bits, stream.Dictionary.GetInt("BitsPerComponent"));
        using Raster<Rgba8> shown = new PdfImage(stream, null).ToRaster<Rgba8>();
        for (int y = 0; y < 30; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                Assert.Equal(raster.GetPixel(x, y), shown.GetPixel(x, y));
            }
        }
    }

    [Fact]
    public void AFewPixelsOfFewColoursAreLeftAsRgb()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(10, 10, new Rgba8(0, 0, 0, 255));

        PdfStream stream = Single(c => c.DrawImage(raster, new RectF(0, 0, 10, 10)));

        Assert.Equal("DeviceGray", stream.Dictionary.GetName("ColorSpace")!.Value);
        Assert.Equal(8, stream.Dictionary.GetInt("BitsPerComponent"));
    }

    [Fact]
    public void SeventeenColoursAreWrittenAsRgb()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(34, 4);
        for (int x = 0; x < 34; x++)
        {
            raster.Row(0)[x] = new Rgba8((byte)((x % 17) * 14), 10, 20, 255);
        }

        PdfStream stream = Single(c => c.DrawImage(raster, new RectF(0, 0, 34, 4)));

        Assert.Equal("DeviceRGB", stream.Dictionary.GetName("ColorSpace")!.Value);
    }

    [Fact]
    public void AnRgbaPictureOfFewColoursKeepsItsTransparency()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(40, 40, new Rgba8(0, 0, 0, 0));
        for (int y = 3; y < 30; y++)
        {
            for (int x = 3; x < 30; x++)
            {
                raster.Row(y)[x] = (x + y) % 2 == 0 ? Red : Blue;
            }
        }

        raster.Row(0)[0] = new Rgba8(10, 20, 30, 128);
        PdfStream stream = Single(c => c.DrawImage(raster, new RectF(0, 0, 40, 40)));

        Assert.Equal("Indexed", stream.Dictionary.Get<PdfArray>("ColorSpace")!.GetName(0)!.Value);
        Assert.NotNull(stream.Dictionary.Get("SMask"));
        using Raster<Rgba8> shown = new PdfImage(stream, null).ToRaster<Rgba8>();
        for (int y = 0; y < 40; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                Rgba8 want = raster.GetPixel(x, y), got = shown.GetPixel(x, y);
                Assert.True(want.A == got.A && (want.A == 0 || (want.R == got.R && want.G == got.G && want.B == got.B)), $"({x},{y}) {want} against {got}");
            }
        }
    }

    /// <summary>The same picture drawn twice is written once.</summary>
    [Fact]
    public void ThePictureIsWrittenOnce()
    {
        EncodedImage image = EncodedImage.Load(Indexed(8, 8, [Red, Green], (x, y) => (x + y) % 2, "png"));
        PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawImage(image, new RectF(0, 0, 8, 8));
            canvas.DrawImage(image, new RectF(0, 0, 8, 8), new RectF(30, 30, 20, 20));
        }

        Assert.Single(page.Resources!.Get<PdfDictionary>("XObject")!.Entries);
    }

    /// <summary>The picture as an image file: palette indices from <paramref name="index"/> and the palette, saved in <paramref name="format"/>.</summary>
    private static byte[] Indexed(int width, int height, Rgba8[] colors, Func<int, int, int> index, string format)
    {
        byte[] indices = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                indices[(y * width) + x] = (byte)index(x, y);
            }
        }

        using IndexedImage indexed = IndexedImage.Create(width, height, Palette.FromColors(colors), indices, EgamiContext.Default);
        using MemoryStream file = new();
        indexed.Save(file, EgamiContext.Default.Formats.First(f => f.Extensions.Contains(format)));
        return file.ToArray();
    }

    /// <summary>The picture read back from the PDF, masks applied, is the picture the file decodes to.</summary>
    private static void SamePixels(EncodedImage image, PdfStream stream)
    {
        using Raster<Rgba8> want = image.Decode().As<Rgba8>();
        using Raster<Rgba8> got = new PdfImage(stream, null).ToRaster<Rgba8>();
        Assert.Equal((want.Width, want.Height), (got.Width, got.Height));
        for (int y = 0; y < want.Height; y++)
        {
            for (int x = 0; x < want.Width; x++)
            {
                Rgba8 a = want.GetPixel(x, y), b = got.GetPixel(x, y);
                Assert.True(a.A == b.A && (a.A == 0 || (a.R == b.R && a.G == b.G && a.B == b.B)), $"({x},{y}) {a} against {b}");
            }
        }
    }

    /// <summary>Draws on a new page and returns the one image XObject the page uses.</summary>
    private static PdfStream Single(Action<Egami.Drawing.Canvas> draw)
    {
        PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page))
        {
            draw(canvas);
            Assert.Empty(canvas.Warnings);
        }

        return (PdfStream)Assert.Single(page.Resources!.Get<PdfDictionary>("XObject")!.Entries).Value.Resolve();
    }
}
