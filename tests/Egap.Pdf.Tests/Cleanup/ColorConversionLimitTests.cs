using System.Text;

using Egami;
using Egami.Pixels;

using Egap.Pdf.Cleanup;
using Egap.Pdf.Images;

namespace Egap.Pdf.Tests.Cleanup;

/// <summary>Colour conversion of files that nest deeply or say more than the spec allows.</summary>
public sealed class ColorConversionLimitTests
{
    /// <summary>A tiny RGB JPEG 2000 image with an alpha channel (4 by 4, the left half clear, lossless).</summary>
    internal const string JpxWithAlpha = "AAAADGpQICANCocKAAAAFGZ0eXBqcDIgAAAAAGpwMiAAAABPanAyaAAAABZpaGRyAAAABAAAAAQABAcHAAAAAAAPY29scgEAAAAAABAAAAAiY2RlZgAEAAAAAAABAAEAAAACAAIAAAADAAMAAQAAAAAA02pwMmP/T/9RADIAAAAAAAQAAAAEAAAAAAAAAAAAAAAEAAAABAAAAAAAAAAAAAQHAQEHAQEHAQEHAQH/UgAMAAAAAQAABAQAAf9cAARAQP9kACUAAUNyZWF0ZWQgYnkgT3BlbkpQRUcgdmVyc2lvbiAyLjUuNP+QAAoAAAAAAFgAAf+Tz7Q8EU/DK/4iV14MC0fYJrrRz7QwEVBUiELgwLUACoB/z7RAE/9mAABMFiEGBaPsE11cT9+AmBFPhf3f2evU4BqR4NdXCdb62n//2Q==";

    [Fact]
    public void FormsNestedPastTheLimitConvertWithoutNestingAsDeep()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream inner = Form(pdf, "1 0 0 rg 0 0 1 1 re f", new PdfDictionary());
        PdfStream deepest = inner;
        for (int i = 0; i < 300; i++)
        {
            inner = Form(pdf, "", new PdfDictionary { ["XObject"] = new PdfDictionary { ["F"] = pdf.Objects.Add(inner) } });
        }

        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["F"] = pdf.Objects.Add(inner) } };

        ColorRewriter rewriter = ColorRewriter.Run(pdf, GrayTarget.Instance, TestContext.Current.CancellationToken);

        Assert.Empty(rewriter.Warnings);
        Assert.Contains(" g\n", Encoding.Latin1.GetString(deepest.GetDecodedBytes()), StringComparison.Ordinal);
        Assert.InRange(rewriter.DeepestNesting, 1, ColorRewriter.MaxRecursion);
    }

    [Theory]
    [InlineData("BT /F1 12 Tf 0 rg (x) Tj ET")]
    [InlineData("BT /F1 12 Tf 0 0 k (x) Tj ET")]
    [InlineData("0 RG 0.2 w 0 0 m 10 10 l S")]
    public void TextAndRulesAfterAShortColorOperatorConvert(string content)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));

        PdfColorConverter.Convert(pdf, new PdfColorConversionOptions { RetargetCmyk = true }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void AColorOperatorWithTooManyOperandsKeepsOnlyTheSpacesComponents()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes("BT " + string.Concat(Enumerable.Repeat("0 ", 200)) + "rg (x) Tj ET")));
        RecordingTarget target = new();

        ColorRewriter.Run(pdf, target, TestContext.Current.CancellationToken);

        Assert.Equal(3, target.LongestColor);
    }

    [Fact]
    public void WhatIsPaintedInASpaceThatCannotBeReadStaysAsWritten()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["ColorSpace"] = new PdfDictionary { ["S"] = new PdfArray { PdfName.Get("NoSuchFamily") } } };
        page.SetContent(PdfContent.Parse("1 0 0 rg /S cs 0.25 0.5 scn 0 0 9 9 re f"u8));

        pdf.ConvertToGray(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains("0.25 0.5 scn", Encoding.Latin1.GetString(page.GetContent().ToBytes()), StringComparison.Ordinal);
    }

    [Fact]
    public void ALongChainOfColorantsDictionariesStops()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfObject tint = pdf.Objects.Add(new PdfDictionary { ["FunctionType"] = new PdfInteger(2), ["Domain"] = Numbers(0, 1), ["C0"] = Numbers(0, 0, 0), ["C1"] = Numbers(1, 0, 0), ["N"] = new PdfInteger(1) });
        PdfObject chain = new PdfArray { PdfName.Get("DeviceN"), new PdfArray { PdfName.Get("A") }, PdfName.Get("DeviceRGB"), tint };
        for (int i = 0; i < 100; i++)
        {
            chain = new PdfArray
            {
                PdfName.Get("DeviceN"), new PdfArray { PdfName.Get("A") }, PdfName.Get("DeviceRGB"), tint,
                new PdfDictionary { ["Colorants"] = new PdfDictionary { ["A"] = pdf.Objects.Add(chain) } },
            };
        }

        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["ColorSpace"] = new PdfDictionary { ["C0"] = pdf.Objects.Add(chain) } };

        IReadOnlyList<PdfWarning> warnings = PdfColorConverter.Convert(pdf, cancellationToken: TestContext.Current.CancellationToken).Warnings;

        Assert.Contains(warnings, w => w.Message.Contains("nest", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/Mask")]
    [InlineData("/SMaskInData")]
    public void ConvertingAnImageKeepsWhatMasksIt(string kind)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream image;
        if (kind == "/Mask")
        {
            PdfStream mask = Image(2, 1, new PdfDictionary { ["ImageMask"] = PdfBoolean.True, ["BitsPerComponent"] = new PdfInteger(1) }, [0x80]);
            image = Image(2, 1, new PdfDictionary { ["ColorSpace"] = PdfName.Get("DeviceRGB"), ["BitsPerComponent"] = new PdfInteger(8), ["Mask"] = pdf.Objects.Add(mask) }, [255, 0, 0, 0, 0, 255]);
        }
        else
        {
            byte[] jpx = System.Convert.FromBase64String(JpxWithAlpha);
            using Raster<Rgba8> decoded = Raster.Load<Rgba8>(jpx);
            image = new PdfStream(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Image"),
                ["Width"] = new PdfInteger(decoded.Width),
                ["Height"] = new PdfInteger(decoded.Height),
                ["Filter"] = PdfName.Get("JPXDecode"),
                ["SMaskInData"] = new PdfInteger(1),
            });
            image.SetEncodedBytes(jpx);
        }

        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) } };
        page.SetContent(PdfContent.Parse("q 100 0 0 100 0 0 cm /Im Do Q"u8));
        byte[] before = Alpha(page);

        pdf.ConvertToGray(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("DeviceGray", image.Dictionary.GetName("ColorSpace")!.Value);
        Assert.Contains(before, a => a != 255);
        Assert.Equal(before, Alpha(page));
    }

    [Fact]
    public void AnIndexedImageWithAHugeHivalConverts()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream image = Image(1, 1, new PdfDictionary
        {
            ["ColorSpace"] = new PdfArray { PdfName.Get("Indexed"), PdfName.Get("DeviceRGB"), new PdfInteger(int.MaxValue), PdfString.FromBytes([0, 0, 0], hex: true) },
            ["BitsPerComponent"] = new PdfInteger(8),
        }, [0]);
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) } };

        pdf.ConvertToGray(cancellationToken: TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AShadingWithAShortDomainConverts(int type)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfDictionary shading = new()
        {
            ["ShadingType"] = new PdfInteger(type),
            ["ColorSpace"] = PdfName.Get("DeviceRGB"),
            ["Domain"] = type == 1 ? Numbers(0, 1) : Numbers(0),
            ["Coords"] = Numbers(0, 0, 100, 0),
            ["Function"] = new PdfDictionary { ["FunctionType"] = new PdfInteger(2), ["Domain"] = Numbers(0, 1), ["C0"] = Numbers(0, 0, 0), ["C1"] = Numbers(1, 0, 0), ["N"] = new PdfInteger(1) },
        };
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["Shading"] = new PdfDictionary { ["S"] = pdf.Objects.Add(shading) } };

        pdf.ConvertToGray(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("DeviceGray", shading.GetName("ColorSpace")!.Value);
    }

    private static byte[] Alpha(PdfPage page)
    {
        using Raster<Rgba8> raster = page.GetImages()[0].Image.ToRaster<Rgba8>();
        byte[] alpha = new byte[raster.Width * raster.Height];
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                alpha[(y * raster.Width) + x] = raster.GetPixel(x, y).A;
            }
        }

        return alpha;
    }

    private static PdfStream Image(int width, int height, PdfDictionary entries, byte[] data)
    {
        entries["Type"] = PdfName.Get("XObject");
        entries["Subtype"] = PdfName.Get("Image");
        entries["Width"] = new PdfInteger(width);
        entries["Height"] = new PdfInteger(height);
        PdfStream stream = new(entries);
        stream.SetDecodedBytes(data);
        return stream;
    }

    private static PdfStream Form(PdfDocument pdf, string content, PdfDictionary resources)
    {
        _ = pdf;
        PdfStream form = new(new PdfDictionary { ["Type"] = PdfName.Get("XObject"), ["Subtype"] = PdfName.Get("Form"), ["BBox"] = Numbers(0, 0, 10, 10), ["Resources"] = resources });
        form.SetDecodedBytes(Encoding.ASCII.GetBytes(content));
        return form;
    }

    private static PdfArray Numbers(params double[] values)
    {
        return [.. values.Select(v => (PdfObject)new PdfReal(v))];
    }

    /// <summary>A gray target that asks for black text, and notes the longest colour it is asked about.</summary>
    private sealed class RecordingTarget : ColorTarget
    {
        public int LongestColor { get; private set; }

        public override int Components => 1;

        public override bool Converts(ImageColorSpace space) => true;

        public override void Convert(ImageColorSpace space, ReadOnlySpan<double> components, Span<double> target) => target[0] = 0;

        public override byte[]? ConvertImage(PdfImage image, ImageColorSpace space, PdfImageOptions options, out int width, out int height)
        {
            (width, height) = (0, 0);
            return null;
        }

        public override double[]? PureBlack(ImageColorSpace space, ReadOnlySpan<double> components)
        {
            LongestColor = Math.Max(LongestColor, components.Length);
            return null;
        }
    }
}
