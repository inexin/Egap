using Egami;
using Egami.Formats.Ccitt;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Images;

/// <summary>Image sizes, filter parameters and replacement.</summary>
public sealed class ImageLimitTests
{
    [Fact]
    public void AFinerMaskIsNotStretchedPastTheLimitInBothDirections()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream mask = Image(1, 40000, "DeviceGray", new byte[40000]);
        PdfStream image = Image(40000, 1, "DeviceRGB", new byte[120000]);
        image.Dictionary["SMask"] = pdf.Objects.Add(mask);
        PdfImage read = new(pdf.Objects.Add(image).Resolve() as PdfStream ?? image, null);

        using Raster<Rgba8> raster = read.ToRaster<Rgba8>(new PdfImageOptions { KeepFinerMasks = true });

        Assert.Equal((40000, 1), (raster.Width, raster.Height));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecodeParmsGivenAsAnArrayAreRead(bool afterFlate)
    {
        const int Width = 64, Height = 16;
        using Raster<Gray8> picture = Raster.Create<Gray8>(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                picture.Row(y)[x] = new Gray8((x / 8 + y / 4) % 2 == 0 ? (byte)0 : (byte)255);
            }
        }

        PdfStream image = Encoded(picture, afterFlate);
        PdfImage read = new(image, null);

        using Raster<Gray8> decoded = read.ToRaster<Gray8>();

        for (int y = 0; y < Height; y++)
        {
            Assert.Equal(picture.Row(y).ToArray(), decoded.Row(y).ToArray());
        }
    }

    [Fact]
    public void ARenderAfterAReplaceShowsTheNewImage()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        PdfStream image = Image(1, 1, "DeviceRGB", [255, 0, 0]);
        page.Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) } };
        page.SetContent(PdfContent.Parse("q 612 0 0 792 0 0 cm /Im Do Q"u8));
        using Raster<Rgba8> first = page.Render(new PdfRenderOptions { Dpi = 9 }, TestContext.Current.CancellationToken);
        using Raster<Rgb8> blue = Raster.Create<Rgb8>(1, 1, new Rgb8(0, 0, 255));

        page.GetImages()[0].Image.Replace(blue);
        using Raster<Rgba8> second = page.Render(new PdfRenderOptions { Dpi = 9 }, TestContext.Current.CancellationToken);

        Assert.Equal(new Rgba8(0, 0, 255, 255), second.GetPixel(second.Width / 2, second.Height / 2));
    }

    private static PdfStream Image(int width, int height, string space, byte[] data)
    {
        PdfStream stream = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(width),
            ["Height"] = new PdfInteger(height),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["ColorSpace"] = PdfName.Get(space),
        });
        stream.SetDecodedBytes(data);
        return stream;
    }

    /// <summary>A one-bit image as Group 4 data whose parameters are given as an array, alone or after Flate.</summary>
    private static PdfStream Encoded(Raster<Gray8> picture, bool afterFlate)
    {
        int stride = (picture.Width + 7) / 8;
        byte[] packed = new byte[stride * picture.Height];
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                if (picture.Row(y)[x].L != 0)
                {
                    packed[(y * stride) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        byte[] fax = CcittFax.Encode(packed, new CcittFaxParameters { K = -1, Columns = picture.Width, Rows = picture.Height });
        PdfDictionary parameters = new() { ["K"] = new PdfInteger(-1), ["Columns"] = new PdfInteger(picture.Width), ["Rows"] = new PdfInteger(picture.Height) };
        PdfStream stream = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(picture.Width),
            ["Height"] = new PdfInteger(picture.Height),
            ["BitsPerComponent"] = new PdfInteger(1),
            ["ColorSpace"] = PdfName.Get("DeviceGray"),
        });
        if (afterFlate)
        {
            using MemoryStream compressed = new();
            using (System.IO.Compression.ZLibStream zlib = new(compressed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(fax);
            }

            stream.SetEncodedBytes(compressed.ToArray());
            stream.Dictionary["Filter"] = new PdfArray { PdfName.Get("FlateDecode"), PdfName.Get("CCITTFaxDecode") };
            stream.Dictionary["DecodeParms"] = new PdfArray { PdfNull.Instance, parameters };
        }
        else
        {
            stream.SetEncodedBytes(fax);
            stream.Dictionary["Filter"] = new PdfArray { PdfName.Get("CCITTFaxDecode") };
            stream.Dictionary["DecodeParms"] = new PdfArray { parameters };
        }

        return stream;
    }
}
