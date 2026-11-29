using System.Xml.Linq;

using Egami;
using Egami.Pixels;

using Egap.Documents.DrawingML;

namespace Egap.Documents.Tests;

/// <summary>DrawingML colour changes and picture adjustments, checked against values measured from PowerPoint.</summary>
public class DrawingAdjustmentTests
{
    private const string Ns = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"";

    private static Rgba8? Color(string inner) => DrawingColors.Resolve(XElement.Parse($"<a:solidFill {Ns}>{inner}</a:solidFill>"), new Document().Theme, null);

    [Theory]
    [InlineData("""<a:srgbClr val="4472C4"><a:inv/></a:srgbClr>""", 0xF8, 0xEB, 0xB3)]
    [InlineData("""<a:srgbClr val="ED7D31"><a:gray/></a:srgbClr>""", 0x8F, 0x8F, 0x8F)]
    [InlineData("""<a:prstClr val="teal"><a:lumMod val="50000"/></a:prstClr>""", 0x00, 0x40, 0x40)]
    [InlineData("""<a:hslClr hue="7200000" sat="80000" lum="50000"/>""", 0x1A, 0xE6, 0x1A)]
    public void ColourChangesMatchPowerPoint(string color, int r, int g, int b)
    {
        Rgba8 resolved = Color(color)!.Value;
        Assert.InRange(resolved.R, r - 2, r + 2);
        Assert.InRange(resolved.G, g - 2, g + 2);
        Assert.InRange(resolved.B, b - 2, b + 2);
    }

    [Fact]
    public void SaturationPastFullReachesThePureHue()
    {
        Rgba8 resolved = Color("""<a:srgbClr val="ED7D31"><a:satMod val="200000"/></a:srgbClr>""")!.Value;
        Assert.Equal(255, resolved.R);
        Assert.InRange((int)resolved.G, 90, 110);
        Assert.Equal(0, resolved.B);
    }

    private static Rgba8 Adjust(Rgba8 pixel, string change)
    {
        using Raster<Rgba8> source = Raster.Create(1, 1, pixel);
        XElement blip = XElement.Parse($"<a:blip {Ns}>{change}</a:blip>");
        using Raster<Rgba8> result = BlipAdjustments.Apply(source, blip, new Document().Theme);
        return result.Row(0)[0];
    }

    [Theory]
    [InlineData("""<a:grayscl/>""", 235, 70, 0, 100, 100, 100)]
    [InlineData("""<a:lum bright="30000" contrast="-20000"/>""", 0, 194, 77, 94, 249, 156)]
    [InlineData("""<a:lum bright="70000" contrast="-70000"/>""", 235, 70, 0, 255, 226, 205)]
    [InlineData("""<a:tint hue="3600000" amt="50000"/>""", 0, 46, 154, 0, 153, 52)]
    [InlineData("""<a:hsl hue="5400000" sat="100000" lum="100000"/>""", 235, 70, 0, 48, 235, 0)]
    [InlineData("""<a:hsl hue="0" sat="0" lum="50000"/>""", 235, 70, 0, 0, 0, 0)]
    [InlineData("""<a:hsl hue="0" sat="-50000" lum="20000"/>""", 120, 200, 240, 0, 0, 0)]
    public void PictureAdjustmentsMatchPowerPoint(string change, int r, int g, int b, int er, int eg, int eb)
    {
        Rgba8 result = Adjust(new Rgba8((byte)r, (byte)g, (byte)b, 255), change);
        Assert.InRange((int)result.R, er - 4, er + 4);
        Assert.InRange((int)result.G, eg - 4, eg + 4);
        Assert.InRange((int)result.B, eb - 4, eb + 4);
    }

    [Fact]
    public void AlphaInverseTurnsClearToBlack()
    {
        Rgba8 result = Adjust(new Rgba8(255, 0, 255, 0), "<a:alphaInv/>");
        Assert.Equal(new Rgba8(0, 0, 0, 255), result);
    }

    [Fact]
    public void ColourChangeMakesTheColourClear()
    {
        Rgba8 result = Adjust(new Rgba8(255, 0, 0, 255), """<a:clrChange><a:clrFrom><a:srgbClr val="FF0000"/></a:clrFrom><a:clrTo><a:srgbClr val="FF0000"><a:alpha val="0"/></a:srgbClr></a:clrTo></a:clrChange>""");
        Assert.Equal(0, result.A);
    }
}
