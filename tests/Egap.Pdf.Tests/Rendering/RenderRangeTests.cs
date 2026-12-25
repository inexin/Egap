using Egami;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Rendering;

/// <summary>Numbers and colour spaces that cannot be drawn with leave the rest of the page drawn, not an exception.</summary>
public sealed class RenderRangeTests
{
    private const string Huge = "1000000000000000000000000000000000000000";

    [Theory]
    [InlineData(Huge + " M 0 0 m 10 10 l S")]
    [InlineData("[3] " + Huge + " d 0 0 m 10 10 l S")]
    [InlineData("/ML gs 0 0 m 10 10 l S")]
    public void StrokeNumbersTooLargeForAFloatStillDraw(string stroke)
    {
        PdfDictionary resources = new() { ["ExtGState"] = new PdfDictionary { ["ML"] = new PdfDictionary { ["ML"] = new PdfReal(1e39) } } };

        using Raster<Rgba8> raster = RenderCoreTests.Render(stroke + " 1 0 0 rg 15 15 5 5 re f", resources: resources);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(17, 2));
    }

    [Theory]
    [InlineData("Lab", 0)]
    [InlineData("Coords", 2)]
    [InlineData("Coords", 3)]
    [InlineData("BBox", 2)]
    public void ShadingsWithUnusableNumbersAreLeftOut(string what, int type)
    {
        PdfObject space = what == "Lab"
            ? new PdfArray { PdfName.Get("Lab"), new PdfDictionary { ["WhitePoint"] = Numbers(0.95, 1, 1.09), ["Range"] = Numbers(100, -100, -100, 100) } }
            : PdfName.Get("DeviceGray");
        PdfDictionary shading = new()
        {
            ["ShadingType"] = new PdfInteger(type == 3 ? 3 : 2),
            ["ColorSpace"] = space,
            ["Coords"] = what == "Coords" ? (type == 3 ? Numbers(0, 0, 1, 1e39, 0, 5) : Numbers(0, 0, 1e39, 0)) : Numbers(0, 0, 10, 0),
            ["Function"] = new PdfDictionary { ["FunctionType"] = new PdfInteger(2), ["Domain"] = Numbers(0, 1), ["N"] = new PdfInteger(1) },
        };
        if (what == "BBox")
        {
            shading["BBox"] = Numbers(0, 0, 1e39, 10);
        }

        PdfDictionary resources = new()
        {
            ["Shading"] = new PdfDictionary { ["S"] = shading },
            ["Pattern"] = new PdfDictionary { ["P"] = new PdfDictionary { ["PatternType"] = new PdfInteger(2), ["Shading"] = shading.Clone() } },
        };

        using Raster<Rgba8> raster = RenderCoreTests.Render("/S sh /Pattern cs /P scn 0 0 5 5 re f 1 0 0 rg 15 15 5 5 re f", resources: resources);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(17, 2));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public void PatternMatricesTooLargeForAFloatAreLeftOut(int patternType)
    {
        PdfDictionary shading = new()
        {
            ["ShadingType"] = new PdfInteger(2),
            ["ColorSpace"] = PdfName.Get("DeviceGray"),
            ["Coords"] = Numbers(0, 0, 10, 0),
            ["Function"] = new PdfDictionary { ["FunctionType"] = new PdfInteger(2), ["Domain"] = Numbers(0, 1), ["N"] = new PdfInteger(1) },
        };
        PdfStream tiling = new(new PdfDictionary { ["PatternType"] = new PdfInteger(1), ["PaintType"] = new PdfInteger(1), ["BBox"] = Numbers(0, 0, 1, 1), ["XStep"] = new PdfInteger(1), ["YStep"] = new PdfInteger(1) });
        tiling.SetDecodedBytes("0 0 1 1 re f"u8.ToArray());
        PdfDictionary dictionary = patternType == 2 ? new() { ["PatternType"] = new PdfInteger(2), ["Shading"] = shading } : tiling.Dictionary;
        dictionary["Matrix"] = Numbers(1e39, 0, 0, 1, 0, 0);
        PdfDictionary resources = new() { ["Pattern"] = new PdfDictionary { ["P"] = patternType == 2 ? dictionary : RenderCoreTests.Add(tiling) } };

        using Raster<Rgba8> raster = RenderCoreTests.Render("/Pattern cs /P scn 0 0 5 5 re f 1 0 0 rg 15 15 5 5 re f", resources: resources);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(17, 2));
    }

    [Theory]
    [InlineData("Foo")]
    [InlineData("Pattern")]
    public void ASoftMaskGroupWithAnUnreadableColourSpaceStillDraws(string name)
    {
        PdfStream group = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = Numbers(0, 0, 20, 20),
            ["Group"] = new PdfDictionary { ["S"] = PdfName.Get("Transparency"), ["CS"] = PdfName.Get(name) },
        });
        group.SetDecodedBytes("1 g 0 0 20 20 re f"u8.ToArray());
        PdfDictionary resources = new()
        {
            ["ExtGState"] = new PdfDictionary { ["M"] = new PdfDictionary { ["SMask"] = new PdfDictionary { ["S"] = PdfName.Get("Luminosity"), ["G"] = RenderCoreTests.Add(group) } } },
        };

        using Raster<Rgba8> raster = RenderCoreTests.Render("/M gs 1 0 0 rg 0 0 20 20 re f", resources: resources);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(10, 10));
    }

    private static PdfArray Numbers(params double[] values) => [.. values.Select(v => (PdfObject)new PdfReal(v))];
}
