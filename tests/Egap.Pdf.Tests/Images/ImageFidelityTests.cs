using System.Globalization;
using System.IO.Compression;
using System.Text;

using Egami;
using Egami.Colors;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Pdf.Images;
using Egap.Pdf.Tests.Cleanup;
using Egap.Pdf.Tests.Redaction;

namespace Egap.Pdf.Tests.Images;

/// <summary>Image colour, masks, codec parameters and limits.</summary>
public sealed class ImageFidelityTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(1)]
    public void AnOutputProfileWhoseStreamContradictsItIsNotUsed(int components)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream profile = new(new PdfDictionary { ["N"] = new PdfInteger(components) });
        profile.SetDecodedBytes(ColorProfile.AdobeRgb.ToIcc());
        pdf.Catalog["OutputIntents"] = new PdfArray
        {
            new PdfDictionary { ["S"] = PdfName.Get("GTS_PDFX"), ["DestOutputProfile"] = pdf.Objects.Add(profile) },
        };

        ColorContext context = ColorContext.ForDocument(pdf, useOutputIntent: true);

        Assert.Null(context.Cmyk);
        Assert.Null(context.Gray);
        Assert.Null(context.Rgb);
    }

    [Fact]
    public void AnIccSpaceTakesItsRange()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream profile = new(new PdfDictionary
        {
            ["N"] = new PdfInteger(3),
            ["Alternate"] = new PdfArray { PdfName.Get("Lab"), new PdfDictionary { ["WhitePoint"] = Numbers(0.95, 1, 1.09), ["Range"] = Numbers(-128, 127, -128, 127) } },
            ["Range"] = Numbers(0, 100, -128, 127, -128, 127),
        });
        profile.SetDecodedBytes("not a profile"u8);
        PdfImage image = Image(pdf, new PdfArray { PdfName.Get("ICCBased"), pdf.Objects.Add(profile) }, [255, 128, 128]);

        using Raster<Rgba8> raster = image.ToRaster<Rgba8>();

        Rgba8 pixel = raster.Row(0)[0];
        Assert.True(pixel is { R: > 240, G: > 240, B: > 240 }, pixel.ToString());
    }

    [Fact]
    public void ASoftMaskIsNotColourManaged()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream mask = ImageStream(1, 1, PdfName.Get("DeviceGray"), [128]);
        PdfStream image = ImageStream(1, 1, PdfName.Get("DeviceRGB"), [255, 0, 0]);
        image.Dictionary["SMask"] = pdf.Objects.Add(mask);
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary
        {
            ["ColorSpace"] = new PdfDictionary { ["DefaultGray"] = new PdfArray { PdfName.Get("CalGray"), new PdfDictionary { ["WhitePoint"] = Numbers(0.95, 1, 1.09), ["Gamma"] = new PdfInteger(1) } } },
            ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) },
        };
        page.SetContent(PdfContent.Parse("q 10 0 0 10 0 0 cm /Im Do Q"u8));

        using Raster<Rgba8> raster = Assert.Single(page.GetImages()).Image.ToRaster<Rgba8>();

        Assert.Equal(128, raster.Row(0)[0].A);
    }

    [Fact]
    public void TheColorTransformParameterIsUsedForAJpegWithoutAnAdobeMarker()
    {
        PdfImage image = JpegImage(Solid(8), transform: 0);

        using Raster<Rgba8> raster = image.ToRaster<Rgba8>();

        // The components as stored: the luma and chroma of red, not red.
        Rgba8 pixel = raster.Row(0)[0];
        Assert.InRange(pixel.R, 70, 82);
        Assert.InRange(pixel.G, 78, 92);
        Assert.True(pixel.B > 245);
    }

    [Fact]
    public void OptimizingAJpegKeepsItsColorTransform()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfImage image = JpegImage(Solid(256), transform: 0);
        PdfStream stream = image.Stream!;
        long before = stream.EncodedLength;
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(stream) } };
        page.SetContent(PdfContent.Parse("q 256 0 0 256 0 0 cm /Im Do Q"u8));

        pdf.Optimize(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(stream.EncodedLength < before);
        Assert.Equal(0, stream.Dictionary.Get<PdfDictionary>("DecodeParms")?.GetInt("ColorTransform"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AJpeg2000ImagesOwnOpacityAppliesWithItsColourSpaceNamed(int smaskInData)
    {
        byte[] jpx = Convert.FromBase64String(ColorConversionLimitTests.JpxWithAlpha);
        using Raster<Rgba8> expected = Raster.Load<Rgba8>(jpx);
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream stream = ImageStream(expected.Width, expected.Height, PdfName.Get("DeviceRGB"), []);
        stream.Dictionary["Filter"] = PdfName.Get("JPXDecode");
        stream.Dictionary["SMaskInData"] = new PdfInteger(smaskInData);
        stream.SetEncodedBytes(jpx);
        pdf.Objects.Add(stream);

        using Raster<Rgba8> raster = new PdfImage(stream, null).ToRaster<Rgba8>();

        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                Assert.Equal(expected.Row(y)[x].A, raster.Row(y)[x].A);
            }
        }
    }

    [Fact]
    public void ACalculatorFunctionPastTheLimitIsRefusedWhileItIsRead()
    {
        PdfStream program = new(new PdfDictionary { ["FunctionType"] = new PdfInteger(4), ["Domain"] = Numbers(0, 1), ["Range"] = Numbers(0, 1) });
        program.SetDecodedBytes(Encoding.ASCII.GetBytes("{" + string.Concat(Enumerable.Repeat("0 ", 3_000_000)) + "}"));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => PdfFunction.Read(program));

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 40_000_000);
    }

    [Fact]
    public void ReplacingAnImageAsJpegKeepsItsProfile()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream stream = ImageStream(1, 1, PdfName.Get("DeviceRGB"), [0, 0, 0]);
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(stream) } };
        page.SetContent(PdfContent.Parse("q 10 0 0 10 0 0 cm /Im Do Q"u8));
        using Raster<Rgb8> raster = Solid(8);
        raster.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();

        Assert.Single(page.GetImages()).Image.Replace(raster, PdfImageEncoding.Jpeg(90));

        Assert.Equal("ICCBased", stream.Dictionary.Get<PdfArray>("ColorSpace")?.GetName(0)?.Value);
    }

    [Fact]
    public void AnInlineImageIsDecodedUnderTheDocumentsLimits()
    {
        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(new byte[200 * 200]);
        }

        string content = string.Create(CultureInfo.InvariantCulture, $"q 10 0 0 10 0 0 cm BI /W 200 /H 200 /CS /G /BPC 8 /F [/AHx /Fl] ID {Convert.ToHexString(compressed.ToArray())}> EI Q");
        using PdfDocument built = RedactionRemovalTests.Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Contents 4 0 R >>",
            RedactionRemovalTests.Stream(content));
        using MemoryStream saved = new();
        built.Save(saved);

        using PdfDocument pdf = PdfDocument.Open(saved.ToArray(), new PdfReadOptions { MaxDecodedStreamBytes = 10_000 });
        PdfImage image = Assert.Single(pdf.Pages[0].GetImages()).Image;

        Assert.Throws<PdfLimitException>(() => image.ToRaster<Rgba8>().Dispose());
    }

    private static Raster<Rgb8> Solid(int size)
    {
        Raster<Rgb8> raster = Raster.Create<Rgb8>(size, size);
        for (int y = 0; y < size; y++)
        {
            raster.Row(y).Fill(new Rgb8(255, 0, 0));
        }

        return raster;
    }

    private static PdfImage JpegImage(Raster<Rgb8> raster, int transform)
    {
        using MemoryStream jpeg = new();
        using (raster)
        {
            raster.Save(jpeg, JpegFormat.Info, new JpegWriterOptions { Quality = 95 });
        }

        PdfStream stream = ImageStream(raster.Width, raster.Height, PdfName.Get("DeviceRGB"), []);
        stream.Dictionary["Filter"] = PdfName.Get("DCTDecode");
        stream.Dictionary["DecodeParms"] = new PdfDictionary { ["ColorTransform"] = new PdfInteger(transform) };
        stream.SetEncodedBytes(jpeg.ToArray());
        return new PdfImage(stream, null);
    }

    private static PdfImage Image(PdfDocument pdf, PdfObject space, byte[] data)
    {
        PdfStream stream = ImageStream(1, 1, space, data);
        pdf.Objects.Add(stream);
        return new PdfImage(stream, null);
    }

    private static PdfStream ImageStream(int width, int height, PdfObject space, byte[] data)
    {
        PdfStream stream = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(width),
            ["Height"] = new PdfInteger(height),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["ColorSpace"] = space,
        });
        stream.SetDecodedBytes(data);
        return stream;
    }

    private static PdfArray Numbers(params double[] values)
    {
        return new PdfArray(values.Select(v => (PdfObject)new PdfReal(v)));
    }
}
