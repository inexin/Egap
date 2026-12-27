using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Formats.Png;
using Egami.Pixels;

using Egap.Documents.Docx;
using Egap.Documents.DrawingML;
using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>The limits on the work a DrawingML value can ask for, and Word group text.</summary>
public sealed class DrawingLimitsTests
{
    private const string Ns = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"";
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    private static Raster<Rgba8> Draw(string spPr, int width, int height, RectF box)
    {
        Raster<Rgba8> raster = Raster.Create(width, height, White);
        using RasterCanvas<Rgba8> canvas = new(raster);
        ShapePainter.Draw(canvas, box, XElement.Parse($"<a:spPr {Ns}>{spPr}</a:spPr>"), null, new ShapePaintContext(new Document().Theme));
        return raster;
    }

    [Fact]
    public void AnArcSweepsAtMostOneExtraTurn()
    {
        XElement properties = XElement.Parse($"""
            <a:spPr {Ns}><a:custGeom><a:pathLst><a:path w="200" h="200">
              <a:moveTo><a:pt x="200" y="100"/></a:moveTo><a:arcTo wR="100" hR="100" stAng="0" swAng="{(21600000L * 1000) + 5400000}"/>
            </a:path></a:pathLst></a:custGeom></a:spPr>
            """);

        Egami.Drawing.Path path = ShapeGeometry.Read(properties)!.Layout(200, 200).Paths[0].Path;

        // One whole turn and the quarter left over, however many turns the file asks for; it ends a quarter turn round.
        Assert.InRange(path.Verbs.Length, 2, 9);
        Assert.InRange(path.Points[^1].X, 99f, 101f);
        Assert.InRange(path.Points[^1].Y, 199f, 201f);
    }

    [Fact]
    public void ALineOfTooManyDashesDrawsSolid()
    {
        // A line 400 000 points long with a dash every 3 points: more than 100 000 dashes.
        using Raster<Rgba8> raster = Draw(
            """<a:prstGeom prst="line"/><a:ln w="12700" cap="flat"><a:solidFill><a:srgbClr val="000000"/></a:solidFill><a:custDash><a:ds d="0" sp="300000"/></a:custDash></a:ln>""",
            100, 20, new RectF(0, 10, 400_000, 0));

        Assert.All(Enumerable.Range(1, 98), x => Assert.True(raster.Row(9)[x].R < 255 || raster.Row(10)[x].R < 255, $"gap at {x}"));
    }

    [Fact]
    public void AnEnormousGlowRadiusIsLimited()
    {
        using Raster<Rgba8> raster = Draw(
            """<a:prstGeom prst="rect"/><a:solidFill><a:srgbClr val="0000FF"/></a:solidFill><a:ln><a:noFill/></a:ln><a:effectLst><a:glow rad="2147483647"><a:srgbClr val="FF0000"/></a:glow></a:effectLst>""",
            100, 60, new RectF(40, 20, 20, 20));

        Assert.Equal(new Rgba8(0, 0, 255, 255), raster.Row(30)[50]);
        Assert.NotEqual(White, raster.Row(2)[2]);
    }

    [Fact]
    public void OnlyTheFirstColourChangesOfABlipApply()
    {
        // Sixteen changes that keep a grey grey, then one that would turn it black.
        XElement blip = XElement.Parse($"<a:blip {Ns}>{string.Concat(Enumerable.Repeat("<a:grayscl/>", 16))}<a:biLevel thresh=\"100000\"/></a:blip>");
        using Raster<Rgba8> source = Raster.Create(2, 2, new Rgba8(128, 128, 128, 255));

        using Raster<Rgba8> changed = BlipAdjustments.Apply(source, blip, new Document().Theme);

        Assert.Equal(new Rgba8(128, 128, 128, 255), changed.Row(0)[0]);
    }

    [Fact]
    public void ChangedPictureCopiesAreKeptWithinAPixelBudget()
    {
        using Raster<Rgba8> source = Raster.Create(100, 100, new Rgba8(10, 20, 30, 255));
        using MemoryStream png = new();
        source.Save(png, PngFormat.Info);
        BlipImage picture = new("image/png", png.ToArray(), keptPixels: 30_000);
        Theme theme = new Document().Theme;
        using Raster<Rgba8> page = Raster.Create(100, 100, White);
        using RasterCanvas<Rgba8> canvas = new(page);

        for (int bright = 1; bright <= 8; bright++)
        {
            XElement blip = XElement.Parse($"<a:blip {Ns}><a:lum bright=\"{bright * 10000}\"/></a:blip>");
            picture.Draw(canvas, new RectF(0, 0, 100, 100), blip, theme);
        }

        Assert.InRange(picture.KeptPixels, 10_000, 30_000);
        // The last look drawn is the one asked for.
        Assert.Equal(new Rgba8(214, 224, 234, 255), page.Row(50)[50]);
    }

    [Fact]
    public void TextInAWordShapeGroupIsDrawn()
    {
        const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\""
            + " xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\""
            + " xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\" xmlns:wpg=\"http://schemas.microsoft.com/office/word/2010/wordprocessingGroup\"";
        const string Shape = """
            <wps:wsp><wps:cNvSpPr/><wps:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="2540000" cy="1270000"/></a:xfrm><a:prstGeom prst="rect"/><a:noFill/><a:ln><a:noFill/></a:ln></wps:spPr>
              <wps:txbx><w:txbxContent><w:p><w:pPr><w:jc w:val="center"/></w:pPr><w:r><w:rPr><w:b/><w:color w:val="FF0000"/><w:sz w:val="56"/></w:rPr><w:t>MMMM</w:t></w:r></w:p></w:txbxContent></wps:txbx>
              <wps:bodyPr anchor="ctr"/></wps:wsp>
            """;
        string xml = $"""
            <w:document {Namespaces}><w:body><w:p><w:r><w:drawing><wp:inline><wp:extent cx="2540000" cy="1270000"/><wp:docPr id="1" name="g"/><a:graphic>
              <a:graphicData uri="http://schemas.microsoft.com/office/word/2010/wordprocessingGroup"><wpg:wgp><wpg:grpSpPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="2540000" cy="1270000"/><a:chOff x="0" y="0"/><a:chExt cx="2540000" cy="1270000"/></a:xfrm></wpg:grpSpPr>{Shape}</wpg:wgp></a:graphicData>
            </a:graphic></wp:inline></w:drawing></w:r></w:p></w:body></w:document>
            """;
        OpcPackageWriter writer = new();
        writer.AddXmlPart("/word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", XDocument.Parse(xml));
        writer.AddRelationship("/", "rId1", OpcRelationshipTypes.OfficeDocument, "word/document.xml");
        using MemoryStream stream = new();
        writer.Save(stream);
        stream.Position = 0;
        Document document = DocxFormat.Load(stream);

        long version = document.Version;
        int changes = 0;
        document.Changed += (_, _) => changes++;

        using Raster<Rgba8> page = document.Layout(new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } }).Pages[0].Render(72);

        // Drawing the text changes nothing in the document.
        Assert.Equal(0, changes);
        Assert.Equal(version, document.Version);

        int red = 0;
        for (int y = 0; y < page.Height; y++)
        {
            foreach (Rgba8 pixel in page.Row(y))
            {
                red += pixel.R > 200 && pixel.G < 80 ? 1 : 0;
            }
        }

        Assert.True(red > 200, $"{red} red pixels of text");
    }
}
