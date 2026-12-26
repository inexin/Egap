using System.Numerics;
using System.Text;

using Egami;
using Egami.Colors;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Pdf.Rendering;
using Egap.Pdf.Tests.Rendering;

namespace Egap.Pdf.Tests.Print;

/// <summary>Patterns, shadings and images on ink plates.</summary>
public sealed class SeparationPaintTests
{
    private static PdfSeparations Plates(PdfPage page) => page.RenderSeparations(cancellationToken: TestContext.Current.CancellationToken);

    private static byte At(PdfSeparations plates, string ink, int x, int y) => plates.Plates.Single(p => p.Name == ink).Raster.GetPixel(x, y).L;

    [Fact]
    public void UncolouredPatternsInRgbPaintTheirColourOnPlates()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream pattern = Pattern("0 0 20 20 re f", paintType: 2, step: 20);
        PdfPage page = Page(pdf, "/U cs 1 0 0 /P scn 0 0 20 20 re f", new PdfDictionary
        {
            ["ColorSpace"] = new PdfDictionary { ["U"] = new PdfArray { PdfName.Get("Pattern"), PdfName.Get("DeviceRGB") } },
            ["Pattern"] = new PdfDictionary { ["P"] = pdf.Objects.Add(pattern) },
        });

        using PdfSeparations plates = Plates(page);

        Assert.True(At(plates, "Magenta", 10, 10) > 200);
        Assert.True(At(plates, "Black", 10, 10) < 64);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    public void OverprintingSpotImagesReplaceTheirPlates(double alpha)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(2),
            ["Height"] = new PdfInteger(1),
            ["ColorSpace"] = Separation(pdf),
            ["BitsPerComponent"] = new PdfInteger(8),
        });
        image.SetDecodedBytes([0, 128]);
        PdfPage page = Page(pdf, "1 0 0 0 k 0 0 20 20 re f /S cs 1 sc 0 0 20 20 re f /A gs 20 0 0 20 0 0 cm /Im Do", new PdfDictionary
        {
            ["ColorSpace"] = new PdfDictionary { ["S"] = Separation(pdf) },
            ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) },
            ["ExtGState"] = new PdfDictionary { ["A"] = new PdfDictionary { ["op"] = PdfBoolean.True, ["ca"] = new PdfReal(alpha) } },
        });

        using PdfSeparations plates = Plates(page);

        // The spot plate takes the image's tint, mixed with the full tint below at the alpha; cyan under the spot stays out.
        int below = (int)Math.Round(255 * (1 - alpha));
        Assert.InRange(At(plates, "Spot1", 5, 10), below - 2, below + 2);
        Assert.InRange(At(plates, "Spot1", 15, 10), below + (int)(128 * alpha) - 2, below + (int)(128 * alpha) + 2);
        Assert.Equal(0, At(plates, "Cyan", 5, 10));
    }

    [Theory]
    [InlineData("1 0 0 0")]
    [InlineData("0 1 0 0")]
    public void ShadingBackgroundsGoStraightOntoTheirPlates(string gradient)
    {
        using PdfDocument pdf = PdfDocument.Create();
        double[] values = [.. gradient.Split(' ').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))];
        PdfDictionary shading = new()
        {
            ["ShadingType"] = new PdfInteger(2),
            ["ColorSpace"] = PdfName.Get("DeviceCMYK"),
            ["Coords"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(1), new PdfInteger(0) },
            ["Background"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(0), new PdfInteger(1) },
            ["Function"] = new PdfDictionary
            {
                ["FunctionType"] = new PdfInteger(2),
                ["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
                ["C0"] = Numbers(values),
                ["C1"] = Numbers(values),
                ["N"] = new PdfInteger(1),
            },
        };
        PdfPage page = Page(pdf, "/Pattern cs /P scn 0 0 20 20 re f", new PdfDictionary
        {
            ["Pattern"] = new PdfDictionary { ["P"] = new PdfDictionary { ["PatternType"] = new PdfInteger(2), ["Shading"] = shading } },
        });

        using PdfSeparations plates = Plates(page);

        // Right of the gradient only the background shows: pure black, not a four-ink mix.
        Assert.Equal(255, At(plates, "Black", 10, 10));
        Assert.Equal(0, At(plates, "Cyan", 10, 10));
        Assert.Equal(0, At(plates, "Magenta", 10, 10));
    }

    // ISO 32000 8.7.4.3 and 11.4: the background and the shading are one object, which the blend mode takes once.
    [Theory]
    [InlineData(false, 1.0)]
    [InlineData(false, 0.5)]
    [InlineData(true, 1.0)]
    [InlineData(true, 0.5)]
    public void AShadingCoversItsBackgroundUnderABlendMode(bool mesh, double alpha)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfDictionary shading = new()
        {
            ["ColorSpace"] = PdfName.Get("DeviceCMYK"),
            ["Background"] = new PdfArray { new PdfInteger(1), new PdfInteger(0), new PdfInteger(0), new PdfInteger(0) },
        };
        PdfObject painted = shading;
        if (mesh)
        {
            // One magenta triangle (0,0) (30,0) (0,30).
            shading["ShadingType"] = new PdfInteger(4);
            shading["BitsPerFlag"] = new PdfInteger(8);
            shading["BitsPerCoordinate"] = new PdfInteger(8);
            shading["BitsPerComponent"] = new PdfInteger(8);
            shading["Decode"] = Numbers([0, 30, 0, 30, 0, 1, 0, 1, 0, 1, 0, 1]);
            PdfStream stream = new(shading);
            stream.SetDecodedBytes([0, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 255, 0, 0, 0, 0, 255, 0, 255, 0, 0]);
            painted = pdf.Objects.Add(stream);
        }
        else
        {
            shading["ShadingType"] = new PdfInteger(2);
            shading["Coords"] = Numbers([0, 0, 20, 0]);
            shading["Function"] = new PdfDictionary
            {
                ["FunctionType"] = new PdfInteger(2),
                ["Domain"] = Numbers([0, 1]),
                ["C0"] = Numbers([0, 1, 0, 0]),
                ["C1"] = Numbers([0, 1, 0, 0]),
                ["N"] = new PdfInteger(1),
            };
        }

        PdfPage page = Page(pdf, "/M gs /Pattern cs /P scn 0 0 20 20 re f", new PdfDictionary
        {
            ["Pattern"] = new PdfDictionary { ["P"] = new PdfDictionary { ["PatternType"] = new PdfInteger(2), ["Shading"] = painted } },
            ["ExtGState"] = new PdfDictionary { ["M"] = new PdfDictionary { ["BM"] = PdfName.Get("Multiply"), ["ca"] = new PdfReal(alpha) } },
        });

        using PdfSeparations plates = Plates(page);

        // Under the triangle or gradient the background's cyan is covered; beyond the triangle it shows.
        Assert.Equal(0, At(plates, "Cyan", 10, 10));
        Assert.InRange(At(plates, "Magenta", 10, 10), (255 * alpha) - 2, (255 * alpha) + 2);
        if (mesh)
        {
            Assert.InRange(At(plates, "Cyan", 19, 0), (255 * alpha) - 2, (255 * alpha) + 2);
        }
    }

    [Theory]
    [InlineData("0 0 200 200 re f")]
    [InlineData("q 0 0 200 200 re W n -50000 -50000 100000 100000 re f Q")]
    public void FineHatchesKeepTheirSpotPlate(string shape)
    {
        using PdfDocument pdf = PdfDocument.Create();
        // Forty thousand tiles over the page, or ten billion before the clip is taken into account.
        PdfStream pattern = Pattern("/S cs 1 sc 0 0 1 1 re f", paintType: 1, step: 1);
        pattern.Dictionary["Resources"] = new PdfDictionary { ["ColorSpace"] = new PdfDictionary { ["S"] = Separation(pdf) } };
        PdfPage page = Page(pdf, "/Pattern cs /P scn " + shape, new PdfDictionary
        {
            ["Pattern"] = new PdfDictionary { ["P"] = pdf.Objects.Add(pattern) },
        }, size: 200);

        using PdfSeparations plates = Plates(page);

        Assert.True(At(plates, "Spot1", 10, 10) > 200);
        Assert.True(At(plates, "Magenta", 10, 10) < 40);
    }

    [Fact]
    public void ThePlatesOfImagesStayWithinTheImageCacheLimit()
    {
        using PdfDocument pdf = PdfDocument.Create();
        StringBuilder content = new();
        PdfDictionary images = [];
        for (int i = 0; i < 8; i++)
        {
            PdfStream image = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Image"),
                ["Width"] = new PdfInteger(100),
                ["Height"] = new PdfInteger(100),
                ["ColorSpace"] = PdfName.Get("DeviceCMYK"),
                ["BitsPerComponent"] = new PdfInteger(8),
            });
            image.SetDecodedBytes(new byte[100 * 100 * 4]);
            images["Im" + i] = pdf.Objects.Add(image);
            content.Append("q 20 0 0 20 0 0 cm /Im").Append(i).Append(" Do Q ");
        }

        PdfPage page = Page(pdf, content.ToString(), new PdfDictionary { ["XObject"] = images });
        using InkRaster raster = new(InkSet.FromProfile(ColorProfile.Fogra39), 20, 20);
        using InkCanvas canvas = new(raster);
        RenderSettings settings = new() { ImageCacheLimit = 3 * 50_000 };
        PageRenderer renderer = new(canvas, new Matrix3x2(1, 0, 0, -1, 0, 20), settings, new RenderCache(pdf));

        renderer.Render(page.GetContent(), page.Resources, null);

        Assert.InRange(renderer.PeakInkImageBytes, 1, settings.ImageCacheLimit);
    }

    // The profile's tables one way are renamed, so it converts only the other way.
    [Theory]
    [InlineData("B2A")]
    [InlineData("A2B")]
    public void AnOutputIntentThatConvertsOneWayOnlyStillRendersAndMakesPlates(string removed)
    {
        byte[] icc = ColorProfile.Fogra39.ToIcc();
        for (int i = 128; i + 4 <= icc.Length && i < 1024; i++)
        {
            if (icc.AsSpan(i, 3).SequenceEqual(Encoding.ASCII.GetBytes(removed)))
            {
                "zzz"u8.CopyTo(icc.AsSpan(i));
            }
        }

        using PdfDocument pdf = PdfDocument.Create();
        PdfStream profile = new(new PdfDictionary { ["N"] = new PdfInteger(4) });
        profile.SetDecodedBytes(icc);
        pdf.Catalog["OutputIntents"] = new PdfArray
        {
            new PdfDictionary { ["S"] = PdfName.Get("GTS_PDFX"), ["DestOutputProfile"] = pdf.Objects.Add(profile) },
        };
        PdfPage page = Page(pdf, "1 0 0 rg 0 0 10 20 re f 0 0 0 1 k 10 0 10 20 re f", new PdfDictionary());

        using Egami.Raster<Egami.Pixels.Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 72 });
        using PdfSeparations plates = page.RenderSeparations(new PdfRenderOptions { Dpi = 72 });

        Assert.True(raster.Row(10)[15].R < 80);
        Assert.True(plates.MaxCoverage > 0);
    }

    private static PdfArray Numbers(double[] values) => [.. values.Select(v => (PdfObject)new PdfReal(v))];

    private static PdfArray Separation(PdfDocument pdf)
    {
        return
        [
            PdfName.Get("Separation"), PdfName.Get("Spot1"), PdfName.Get("DeviceGray"),
            new PdfDictionary
            {
                ["FunctionType"] = new PdfInteger(2),
                ["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
                ["C0"] = new PdfArray { new PdfInteger(1) },
                ["C1"] = new PdfArray { new PdfInteger(0) },
                ["N"] = new PdfInteger(1),
            },
        ];
    }

    private static PdfStream Pattern(string content, int paintType, double step)
    {
        PdfStream pattern = new(new PdfDictionary
        {
            ["PatternType"] = new PdfInteger(1),
            ["PaintType"] = new PdfInteger(paintType),
            ["TilingType"] = new PdfInteger(1),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfReal(step), new PdfReal(step) },
            ["XStep"] = new PdfReal(step),
            ["YStep"] = new PdfReal(step),
        });
        pattern.SetDecodedBytes(Encoding.ASCII.GetBytes(content), compress: false);
        return pattern;
    }

    private static PdfPage Page(PdfDocument pdf, string content, PdfDictionary resources, int size = 20)
    {
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, size, size));
        page.Resources = resources;
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));
        return page;
    }
}
