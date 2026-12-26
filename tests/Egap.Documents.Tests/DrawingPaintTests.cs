using System.Numerics;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Formats.Png;
using Egami.Pixels;

using Egap.Documents.DrawingML;

namespace Egap.Documents.Tests;

/// <summary>How DrawingML pictures, gradients, patterns, groups, line ends and shape text are painted.</summary>
public sealed class DrawingPaintTests
{
    private const string Ns = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:wps=\"urn:wps\"";
    private static readonly Rgba8 White = new(255, 255, 255, 255);
    private static readonly Rgba8 Red = new(255, 0, 0, 255);
    private static readonly Rgba8 Blue = new(0, 0, 255, 255);

    private static XElement Xml(string xml) => XElement.Parse($"<x {Ns}>{xml}</x>").Elements().Single();

    private static byte[] Png(int width, int height, Func<int, int, Rgba8> pixel)
    {
        using Raster<Rgba8> source = Raster.Create(width, height, White);
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = source.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = pixel(x, y);
            }
        }

        using MemoryStream stream = new();
        source.Save(stream, PngFormat.Info);
        return stream.ToArray();
    }

    private static Raster<Rgba8> Paint(int width, int height, Action<RasterCanvas<Rgba8>> draw)
    {
        Raster<Rgba8> raster = Raster.Create(width, height, White);
        using RasterCanvas<Rgba8> canvas = new(raster);
        draw(canvas);
        return raster;
    }

    [Theory]
    [InlineData("none", 255, 0)]
    [InlineData("x", 0, 255)]
    public void ATiledFillOfVeryManyTilesIsDrawn(string flip, byte secondTileRed, byte secondTileBlue)
    {
        BlipImage picture = new("image/png", Png(4, 4, (x, _) => x < 2 ? Red : Blue));
        XElement fill = Xml($"<a:blipFill><a:blip r:embed=\"p\"/><a:tile sx=\"25000\" sy=\"25000\" flip=\"{flip}\"/></a:blipFill>");

        // Tiles 0.75 points wide, 40 000 of them; 16 pixels a point makes each 12 pixels.
        using Raster<Rgba8> raster = Paint(48, 48, canvas =>
        {
            canvas.Scale(16, 16);
            BlipFill.Draw(canvas, new RectF(0, 0, 150, 150), fill, _ => picture, new Document().Theme);
        });

        Assert.Equal(Red, raster.Row(6)[2]);
        Assert.Equal(Blue, raster.Row(6)[9]);
        Assert.Equal(new Rgba8(secondTileRed, 0, secondTileBlue, 255), raster.Row(6)[14]);
    }

    [Fact]
    public void AChangedPictureFollowsEachTheme()
    {
        BlipImage picture = new("image/png", Png(2, 2, (_, _) => new Rgba8(128, 128, 128, 255)));
        XElement blip = Xml("<a:blip><a:duotone><a:schemeClr val=\"accent1\"/><a:schemeClr val=\"accent1\"/></a:duotone></a:blip>");
        Document first = new();
        Document second = new();
        first.Theme.Colors[ThemeColor.Accent1] = Red;
        second.Theme.Colors[ThemeColor.Accent1] = Blue;

        using Raster<Rgba8> one = Paint(4, 4, canvas => picture.Draw(canvas, new RectF(0, 0, 4, 4), blip, first.Theme));
        using Raster<Rgba8> two = Paint(4, 4, canvas => picture.Draw(canvas, new RectF(0, 0, 4, 4), blip, second.Theme));

        Assert.Equal(Red, one.Row(1)[1]);
        Assert.Equal(Blue, two.Row(1)[1]);
    }

    [Fact]
    public void APictureDrawnByManyThreadsAtOnceIsOnEveryPage()
    {
        byte[] png = Png(1200, 1200, (_, _) => Red);
        XElement blip = Xml("<a:blip><a:lum bright=\"0\"/></a:blip>");
        Theme theme = new Document().Theme;
        for (int round = 0; round < 3; round++)
        {
            BlipImage picture = new("image/png", png);
            using Barrier start = new(4);
            Rgba8[] seen = new Rgba8[4];
            Thread[] threads = [.. Enumerable.Range(0, seen.Length).Select(n => new Thread(() =>
            {
                start.SignalAndWait();
                using Raster<Rgba8> page = Paint(4, 4, canvas => picture.Draw(canvas, new RectF(0, 0, 4, 4), n < 2 ? null : blip, theme));
                seen[n] = page.Row(1)[1];
            }))];
            foreach (Thread thread in threads)
            {
                thread.Start();
            }

            foreach (Thread thread in threads)
            {
                thread.Join();
            }

            Assert.All(seen, pixel => Assert.Equal(Red, pixel));
        }
    }

    [Fact]
    public void ATiledPathGradientOfSmallTilesTakesABoundedNumberOfBands()
    {
        XElement properties = Xml("""
            <a:spPr><a:prstGeom prst="rect"/><a:gradFill><a:gsLst><a:gs pos="0"><a:srgbClr val="FF0000"/></a:gs><a:gs pos="100000"><a:srgbClr val="0000FF"/></a:gs></a:gsLst>
              <a:path path="rect"><a:fillToRect l="50000" t="50000" r="50000" b="50000"/></a:path><a:tileRect r="98000" b="98000"/></a:gradFill></a:spPr>
            """);
        ShapePaintContext context = new(new Document().Theme);
        using Raster<Rgba8> raster = Raster.Create(200, 200, White);
        using RasterCanvas<Rgba8> canvas = new(raster);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ShapePainter.Draw(canvas, new RectF(0, 0, 200, 200), properties, null, context);
        long taken = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.NotEqual(White, raster.Row(100)[100]);
        Assert.InRange(taken, 0, 100_000_000);
    }

    [Fact]
    public void OnlySoManyPatternTilesAreKept()
    {
        for (int i = 0; i < 1500; i++)
        {
            DrawingPatterns.Paint("cross", new Rgba8((byte)i, (byte)(i >> 8), 7, 255), White, Matrix3x2.Identity);
        }

        Assert.InRange(DrawingPatterns.KeptTiles, 1, DrawingPatterns.MostTiles + 64);
    }

    [Theory]
    [InlineData(1016000, 0)]
    [InlineData(0, 1016000)]
    public void AGroupOfLevelOrUprightLinesIsDrawn(long cx, long cy)
    {
        XElement group = Xml($"""
            <a:grpSp><a:grpSpPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/><a:chOff x="0" y="0"/><a:chExt cx="{cx}" cy="{cy}"/></a:xfrm></a:grpSpPr>
              <a:cxnSp><a:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{cx}" cy="{cy}"/></a:xfrm><a:prstGeom prst="line"/><a:ln w="50800"><a:solidFill><a:srgbClr val="FF0000"/></a:solidFill></a:ln></a:spPr></a:cxnSp>
            </a:grpSp>
            """);
        RectF box = new(10, 10, cx / 12700f, cy / 12700f);

        using Raster<Rgba8> raster = Paint(100, 100, canvas => GroupPainter.Draw(canvas, box, group, new ShapePaintContext(new Document().Theme)));

        Assert.Equal(Red, cy == 0 ? raster.Row(10)[50] : raster.Row(50)[10]);
    }

    [Fact]
    public void AGroupedPictureOfAShapeWithSeveralPartsShows()
    {
        XElement group = Xml("""
            <a:grpSp><a:grpSpPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="1270000" cy="1270000"/><a:chOff x="0" y="0"/><a:chExt cx="1270000" cy="1270000"/></a:xfrm></a:grpSpPr>
              <a:pic><a:blipFill><a:blip r:embed="p"/></a:blipFill><a:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="1270000" cy="1270000"/></a:xfrm><a:prstGeom prst="foldedCorner"/></a:spPr></a:pic>
            </a:grpSp>
            """);
        ShapePaintContext context = new(new Document().Theme, Picture: (canvas, _, rect) => canvas.FillRect(rect, new SolidPaint(Red)));

        using Raster<Rgba8> raster = Paint(100, 100, canvas => GroupPainter.Draw(canvas, new RectF(0, 0, 100, 100), group, context));

        Assert.Equal(Red, raster.Row(20)[20]);
        Assert.Equal(Red, raster.Row(50)[50]);
    }

    [Fact]
    public void ADiamondLineEndIsCentredOnTheEnd()
    {
        XElement properties = Xml("""<a:spPr><a:prstGeom prst="line"/><a:ln w="50800"><a:solidFill><a:srgbClr val="FF0000"/></a:solidFill><a:tailEnd type="diamond" w="lg" len="lg"/></a:ln></a:spPr>""");

        using Raster<Rgba8> raster = Paint(100, 100, canvas => ShapePainter.Draw(canvas, new RectF(20, 50, 60, 0), properties, null, new ShapePaintContext(new Document().Theme)));

        // Four points wide, so the head is 20 long and 20 across, half of it past the end.
        Assert.Equal(Red, raster.Row(42)[79]);
        Assert.Equal(Red, raster.Row(57)[79]);
        Assert.Equal(Red, raster.Row(50)[87]);
    }

    [Fact]
    public void LinesOfAParagraphTakeTheirOwnRunsHeight()
    {
        XElement body = Xml("""
            <wps:txBody><a:bodyPr lIns="0" tIns="0" rIns="0" bIns="0" anchor="t"/>
              <a:p><a:r><a:rPr sz="800"/><a:t>x</a:t></a:r><a:br/><a:r><a:rPr sz="4000"/><a:t>HH</a:t></a:r><a:br/><a:r><a:rPr sz="4000"/><a:t>HH</a:t></a:r></a:p></wps:txBody>
            """);

        using Raster<Rgba8> raster = Paint(200, 200, canvas => TextBodyPainter.Draw(canvas, new RectF(0, 0, 200, 200), 0, body, null, new ShapePaintContext(new Document().Theme)));

        int lowest = Enumerable.Range(0, 200).Last(y => raster.Row(y).ToArray().Any(p => p.R < 128));
        Assert.InRange(lowest, 75, 160);
    }
}
