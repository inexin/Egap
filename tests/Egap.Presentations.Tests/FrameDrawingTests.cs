using System.Globalization;
using System.Text;

using Egami;
using Egami.Fonts;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Layout;

namespace Egap.Presentations.Tests;

/// <summary>
/// Drawing what B3 added: tables in their styles, charts, SmartArt, equations, WordArt, ink and embedded fonts, checked on the
/// pixels of generated decks.
/// </summary>
public sealed class FrameDrawingTests
{
    internal const long Inch = 914400;
    internal const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    private static readonly SlideRenderOptions Options = new() { Fonts = FontSettings.Portable };

    [Fact]
    public void ABuiltInTableStyleFillsTheHeaderAndBandsTheRows()
    {
        // Medium Style 2 - Accent 1, named but not defined in the deck: the header in accent 1 (C00000 in the test theme),
        // the odd body rows tinted, the even ones lighter.
        using Raster<Rgba8> raster = Render(Table("<a:tblPr firstRow=\"1\" bandRow=\"1\"><a:tableStyleId>{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}</a:tableStyleId></a:tblPr>", ""));
        Rgba8 header = At(raster, 110, 100), first = At(raster, 110, 148), second = At(raster, 110, 196);
        Assert.InRange(header.R, 0xB8, 0xC8);
        Assert.InRange(header.G, 0, 8);
        Assert.NotEqual(first, second);
        Assert.True(first.G < second.G, $"{first} should be darker than {second}");
    }

    [Fact]
    public void ACellsOwnFillWinsOverTheStyle()
    {
        using Raster<Rgba8> raster = Render(Table("<a:tblPr firstRow=\"1\"><a:tableStyleId>{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}</a:tableStyleId></a:tblPr>", "<a:solidFill><a:srgbClr val=\"00B050\"/></a:solidFill>"));
        Assert.Equal(new Rgba8(0x00, 0xB0, 0x50, 255), At(raster, 110, 100));
    }

    [Fact]
    public void AChartDrawsItsSeries()
    {
        string chart = "<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><c:chart><c:autoTitleDeleted val=\"1\"/><c:plotArea><c:layout/>"
            + "<c:barChart><c:barDir val=\"col\"/><c:grouping val=\"clustered\"/><c:varyColors val=\"0\"/><c:ser><c:idx val=\"0\"/><c:order val=\"0\"/><c:spPr><a:solidFill><a:srgbClr val=\"00B050\"/></a:solidFill></c:spPr>"
            + "<c:cat><c:strLit><c:ptCount val=\"2\"/><c:pt idx=\"0\"><c:v>A</c:v></c:pt><c:pt idx=\"1\"><c:v>B</c:v></c:pt></c:strLit></c:cat><c:val><c:numLit><c:ptCount val=\"2\"/><c:pt idx=\"0\"><c:v>3</c:v></c:pt><c:pt idx=\"1\"><c:v>5</c:v></c:pt></c:numLit></c:val></c:ser>"
            + "<c:axId val=\"1\"/><c:axId val=\"2\"/></c:barChart><c:catAx><c:axId val=\"1\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"b\"/><c:crossAx val=\"2\"/></c:catAx>"
            + "<c:valAx><c:axId val=\"2\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"l\"/><c:crossAx val=\"1\"/></c:valAx></c:plotArea><c:plotVisOnly val=\"1\"/></c:chart></c:chartSpace>";
        string frame = Frame("http://schemas.openxmlformats.org/drawingml/2006/chart", "<c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" r:id=\"rId9\"/>");
        byte[] package = Package(frame, [("/ppt/charts/chart1.xml", "application/vnd.openxmlformats-officedocument.drawingml.chart+xml", chart)], [("rId9", Rel + "chart", "../charts/chart1.xml")]);
        using Raster<Rgba8> raster = Presentation.Load(new MemoryStream(package)).Slides[0].Render(Options);
        Assert.True(Count(raster, p => p.R < 20 && p.G is > 160 and < 190 && p.B is > 70 and < 100) > 500);
    }

    [Fact]
    public void SmartArtDrawsItsDrawingPart()
    {
        string drawing = "<dsp:drawing xmlns:dsp=\"http://schemas.microsoft.com/office/drawing/2008/diagram\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><dsp:spTree><dsp:nvGrpSpPr><dsp:cNvPr id=\"0\" name=\"\"/><dsp:cNvGrpSpPr/></dsp:nvGrpSpPr><dsp:grpSpPr/>"
            + $"<dsp:sp modelId=\"{{00000000-0000-4000-8000-000000000001}}\"><dsp:nvSpPr><dsp:cNvPr id=\"0\" name=\"\"/><dsp:cNvSpPr/></dsp:nvSpPr><dsp:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{Inch}\" cy=\"{Inch}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val=\"0070C0\"/></a:solidFill></dsp:spPr></dsp:sp></dsp:spTree></dsp:drawing>";
        string data = "<dgm:dataModel xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\"><dgm:ptLst/><dgm:cxnLst/></dgm:dataModel>";
        string frame = Frame("http://schemas.openxmlformats.org/drawingml/2006/diagram", "<dgm:relIds xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\" r:dm=\"rId9\" r:lo=\"\" r:qs=\"\" r:cs=\"\"/>");
        byte[] package = Package(frame,
            [
                ("/ppt/diagrams/data1.xml", "application/vnd.openxmlformats-officedocument.drawingml.diagramData+xml", data),
                ("/ppt/diagrams/drawing1.xml", "application/vnd.ms-office.drawingml.diagramDrawing+xml", drawing),
                ("/ppt/diagrams/_rels/data1.xml.rels", "application/vnd.openxmlformats-package.relationships+xml", Rels(("rId1", "http://schemas.microsoft.com/office/2007/relationships/diagramDrawing", "drawing1.xml"))),
            ],
            [("rId9", Rel + "diagramData", "../diagrams/data1.xml")]);
        using Raster<Rgba8> raster = Presentation.Load(new MemoryStream(package)).Slides[0].Render(Options);

        // The frame is two inches square at one inch; the drawing's shape fills its top-left inch.
        Assert.Equal(new Rgba8(0x00, 0x70, 0xC0, 255), At(raster, 140, 140));
        Assert.Equal(new Rgba8(255, 255, 255, 255), At(raster, 250, 250));
    }

    [Fact]
    public void AnEquationIsSetInItsLine()
    {
        string fraction = "<m:f><m:num><m:r><m:t>a</m:t></m:r></m:num><m:den><m:r><m:t>b</m:t></m:r></m:den></m:f>";
        string math = $"<a:p><a14:m xmlns:a14=\"http://schemas.microsoft.com/office/drawing/2010/main\"><m:oMathPara xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"><m:oMath>{fraction}</m:oMath></m:oMathPara></a14:m></a:p>";
        string plain = "<a:p><a:r><a:rPr lang=\"en-US\"/><a:t>a</a:t></a:r></a:p>";
        (int Left, int Top, int Right, int Bottom) equation = InkOf(Box(math)), letter = InkOf(Box(plain));

        // The fraction stacks a over b: it stands taller than the letter alone.
        Assert.True(equation.Bottom - equation.Top > (letter.Bottom - letter.Top) * 1.5, $"{equation} against {letter}");
    }

    [Theory]
    [InlineData("textPlain")]
    [InlineData("textArchUp")]
    [InlineData("textWave1")]
    [InlineData("textDeflateInflate")]
    public void WordArtBendsTheText(string warp)
    {
        string runs = "<a:p><a:r><a:rPr lang=\"en-US\" sz=\"3600\"/><a:t>WordArt</a:t></a:r></a:p><a:p><a:r><a:rPr lang=\"en-US\" sz=\"3600\"/><a:t>Egap</a:t></a:r></a:p>";
        (int Left, int Top, int Right, int Bottom) plain = InkOf(Box(runs, "<a:noAutofit/>"));
        (int Left, int Top, int Right, int Bottom) warped = InkOf(Box(runs, $"<a:prstTxWarp prst=\"{warp}\"><a:avLst/></a:prstTxWarp><a:noAutofit/>"));
        Assert.NotEqual(plain, warped);

        // The box is four inches by two at one inch: 96 to 480 across, 96 to 288 down. Fitted between two paths, the text
        // stretches across the box.
        if (warp != "textArchUp")
        {
            Assert.InRange(warped.Left, 94, 110);
            Assert.InRange(warped.Right, 466, 482);
        }
    }

    [Fact]
    public void AnUnknownWarpDrawsTheTextPlain()
    {
        string runs = "<a:p><a:r><a:rPr lang=\"en-US\"/><a:t>Plain</a:t></a:r></a:p>";
        Assert.Equal(InkOf(Box(runs)), InkOf(Box(runs, "<a:prstTxWarp prst=\"textNoShape\"><a:avLst/></a:prstTxWarp>")));
        Assert.Equal(InkOf(Box(runs)), InkOf(Box(runs, "<a:prstTxWarp prst=\"textNoSuchWarp\"><a:avLst/></a:prstTxWarp>")));
    }

    [Fact]
    public void InkDrawsItsStrokesInItsFrame()
    {
        string plain = "1000 1000, 2000 3000, 3000 1000, 4000 3000";
        using Raster<Rgba8> raster = Ink(plain, "#FF0000", "");
        (int Left, int Top, int Right, int Bottom) bounds = Bounds(raster, p => p.R > 200 && p.G < 80 && p.B < 80) ?? throw new InvalidOperationException("No ink.");

        // The frame is at one inch, three centimetres by two; the stroke's bounds are fitted to it, its pen width past them.
        Assert.InRange(bounds.Left, 90, 98);
        Assert.InRange(bounds.Top, 90, 98);
        Assert.InRange(bounds.Right, 96 + 113 - 2, 96 + 113 + 6);
        Assert.InRange(bounds.Bottom, 96 + 76 - 2, 96 + 76 + 6);
    }

    [Fact]
    public void InkReadsDifferencesAsInkMlWritesThem()
    {
        // The same zigzag: explicit points, then first differences (') and second differences ("), each channel keeping its
        // own until changed.
        using Raster<Rgba8> plain = Ink("1000 1000, 2000 3000, 3000 1000, 4000 3000", "#0000FF", "");
        using Raster<Rgba8> differences = Ink("1000 1000,'1000'2000,\"0\"-4000,0 4000", "#0000FF", "");
        Assert.Equal(0, Differences(plain, differences));
    }

    [Fact]
    public void AHighlighterLetsWhatIsUnderItShowThrough()
    {
        using Raster<Rgba8> raster = Ink("1000 2000, 4000 2000", "#FFFF00", "<inkml:brushProperty name=\"tip\" value=\"rectangle\"/><inkml:brushProperty name=\"rasterOp\" value=\"maskPen\"/>", 0.5);
        Rgba8 middle = At(raster, 150, 133);
        Assert.Equal(255, middle.R);
        Assert.InRange(middle.B, 110, 145);
    }

    [Fact]
    public void InkIsAnInkShapeWithItsFrame()
    {
        byte[] package = Package(InkPart(), [], [("rId9", Rel + "customXml", "../ink/ink1.xml")]);
        InkShape ink = Assert.IsType<InkShape>(Assert.Single(Presentation.Load(new MemoryStream(package)).Slides[0].Shapes));
        Assert.Equal("Ink 4", ink.Name);
        Assert.Equal(5u, ink.Id);
        Assert.Equal(new ShapeTransform(Inch, Inch, 3 * 360000, 2 * 360000), ink.Transform);
    }

    [Fact]
    public void ALinearGradientMirrorsPastItsTileWhateverTheFlip()
    {
        // The tile is the box's left half: the gradient runs red to blue across it, then back to red across the right half.
        string fill = "<a:gradFill flip=\"none\" rotWithShape=\"1\"><a:gsLst><a:gs pos=\"0\"><a:srgbClr val=\"FF0000\"/></a:gs><a:gs pos=\"100000\"><a:srgbClr val=\"0000FF\"/></a:gs></a:gsLst><a:lin ang=\"0\" scaled=\"0\"/><a:tileRect r=\"50000\"/></a:gradFill>";
        using Raster<Rgba8> raster = Render($"<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Box\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"{Inch}\" y=\"{Inch}\"/><a:ext cx=\"{4 * Inch}\" cy=\"{Inch}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>{fill}<a:ln><a:noFill/></a:ln></p:spPr></p:sp>");
        Rgba8 left = At(raster, 97, 140), middle = At(raster, 287, 140), right = At(raster, 478, 140);
        Assert.True(left.R > 240 && right.R > 240, $"{left} {right}");
        Assert.True(middle.B > 240, $"{middle}");
    }

    [Fact]
    public void EmbeddedFontsJoinTheFontChain()
    {
        // A face written as Embedded OpenType, as PowerPoint writes ppt/fonts/*.fntdata, found without installed fonts or
        // standard substitutes.
        Typeface face = new FontProvider(new Document(), FontSettings.Portable).Resolve("Arial", FontStyle.Normal).Typeface;
        byte[] eot = WebFontWriter.Write(face, new WebFontOptions { Format = WebFontFormat.Eot });
        PptxBuilder builder = new() { PresentationTail = "" };
        builder.Slides.Add(Box($"<a:p><a:r><a:rPr lang=\"en-US\"><a:latin typeface=\"{face.FamilyName}\"/></a:rPr><a:t>Embedded</a:t></a:r></a:p>"));
        byte[] package = builder.Build();
        string main = PptxBuilder.Entry(package, "ppt/presentation.xml").Replace("<p:defaultTextStyle>",
            $"<p:embeddedFontLst><p:embeddedFont><p:font typeface=\"{face.FamilyName}\"/><p:regular r:id=\"rId99\"/></p:embeddedFont></p:embeddedFontLst><p:defaultTextStyle>", StringComparison.Ordinal);
        package = PptxBuilder.WithEntry(package, "ppt/presentation.xml", Encoding.UTF8.GetBytes(main));
        package = AddRelationship(package, "ppt/_rels/presentation.xml.rels", "rId99", Rel + "font", "fonts/font1.fntdata");
        package = PptxBuilder.WithEntry(package, "ppt/fonts/font1.fntdata", eot);
        package = AddContentType(package, "/ppt/fonts/font1.fntdata", "application/x-fontdata");

        Presentation presentation = Presentation.Load(new MemoryStream(package));
        FontProvider provider = presentation.RenderCache.Fonts(new FontSettings { UseSystemFonts = false, UseStandardSubstitutes = false }).Provider;
        Assert.Equal(face.FamilyName, provider.Resolve(face.FamilyName, FontStyle.Normal).Typeface.FamilyName);
        Assert.Empty(provider.LastResortFamilies);
    }

    [Fact]
    public void ATableThatNamesNoStyleHasAGridAndNoFill()
    {
        using Raster<Rgba8> raster = Render(Table("<a:tblPr firstRow=\"1\" bandRow=\"1\"/>", ""));
        Assert.Equal(new Rgba8(255, 255, 255, 255), At(raster, 110, 100));
        Assert.Contains(Enumerable.Range(141, 7), y => At(raster, 110, y).R < 128);
    }

    [Fact]
    public void TurnedTextDoesNotGrowItsRowByItsWidth()
    {
        using Raster<Rgba8> raster = Render(OneCell("<a:r><a:rPr lang=\"en-US\"/><a:t>several words that run well past the row</a:t></a:r>", " vert=\"vert270\"", Inch / 2));
        Assert.Equal(new Rgba8(0x00, 0xB0, 0x50, 255), At(raster, 100, 100));
        Assert.Equal(new Rgba8(255, 255, 255, 255), At(raster, 100, 170));
    }

    [Fact]
    public void APictureBulletIsDrawnInATableCell()
    {
        using Raster<Rgba8> plain = Bulleted("<a:buNone/>");
        using Raster<Rgba8> picture = Bulleted("<a:buBlip><a:blip r:embed=\"rId2\"/></a:buBlip>");
        Assert.True(Differences(plain, picture) > 20);

        static Raster<Rgba8> Bulleted(string bullet)
        {
            PptxBuilder builder = new() { Image = true };
            builder.Slides.Add(OneCell($"<a:pPr marL=\"342900\" indent=\"-342900\">{bullet}</a:pPr><a:r><a:rPr lang=\"en-US\"/><a:t>x</a:t></a:r>", "", Inch));
            return PresentationTests.Load(builder).Slides[0].Render(Options);
        }
    }

    [Theory]
    [InlineData("flipH=\"1\"", 0)]
    [InlineData("flipV=\"1\"", 180)]
    [InlineData("flipH=\"1\" flipV=\"1\"", 180)]
    public void TextInAFlippedGroupIsNotMirrored(string flip, int turned)
    {
        const string Text = "<a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr lang=\"en-US\" sz=\"4000\"/><a:t>Forward 7</a:t></a:r></a:p>";
        string box = Box(Text, "");
        string bounds = $"<a:off x=\"{Inch}\" y=\"{Inch}\"/><a:ext cx=\"{4 * Inch}\" cy=\"{2 * Inch}\"/>";
        string group = $"<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"9\" name=\"Group\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm {flip}>{bounds}"
            + bounds.Replace("a:off", "a:chOff", StringComparison.Ordinal).Replace("a:ext", "a:chExt", StringComparison.Ordinal) + $"</a:xfrm></p:grpSpPr>{box}</p:grpSp>";
        using Raster<Rgba8> flipped = Render(group);
        using Raster<Rgba8> expected = Render(box.Replace("<a:xfrm>", $"<a:xfrm rot=\"{turned * 60000}\">", StringComparison.Ordinal));
        int ink = Count(expected, p => p.R < 128);
        Assert.True(ink > 200);
        Assert.InRange(Differences(flipped, expected), 0, ink / 4);
    }

    [Fact]
    public void AnEmptyPlaceholderDoesNotDrawTheTextItInherits()
    {
        PptxBuilder builder = new();
        builder.SlideLayouts.Add(1);
        builder.Slides.Add(PptxBuilder.Placeholder(2, "Title 1", "title", null, null, null, null, null));
        Presentation deck = PresentationTests.Load(builder);
        using Raster<Rgba8> raster = deck.Slides[0].Render(Options);
        Assert.Equal(0, Count(raster, p => p.R + p.G + p.B < 600));
        Assert.DoesNotContain(deck.ToDocument().Sections.SelectMany(s => s.Body.Blocks).OfType<Paragraph>(), p => p.ToString()!.Contains("Click to edit", StringComparison.Ordinal));
    }

    /// <summary>A table of one cell, filled green, one row half an inch high.</summary>
    internal static string OneCell(string paragraph, string cellAttributes, long width) =>
        Frame("http://schemas.openxmlformats.org/drawingml/2006/table", $"<a:tbl><a:tblPr/><a:tblGrid><a:gridCol w=\"{width}\"/></a:tblGrid><a:tr h=\"457200\">"
            + $"<a:tc><a:txBody><a:bodyPr/><a:lstStyle/><a:p>{paragraph}</a:p></a:txBody><a:tcPr{cellAttributes}><a:solidFill><a:srgbClr val=\"00B050\"/></a:solidFill></a:tcPr></a:tc></a:tr></a:tbl>");

    private static string Table(string tblPr, string firstCellFill)
    {
        StringBuilder rows = new();
        for (int r = 0; r < 4; r++)
        {
            rows.Append("<a:tr h=\"457200\">");
            for (int c = 0; c < 3; c++)
            {
                string fill = r == 0 && c == 0 ? firstCellFill : "";
                rows.Append(CultureInfo.InvariantCulture, $"<a:tc><a:txBody><a:bodyPr/><a:lstStyle/><a:p><a:endParaRPr lang=\"en-US\"/></a:p></a:txBody><a:tcPr>{fill}</a:tcPr></a:tc>");
            }

            rows.Append("</a:tr>");
        }

        return Frame("http://schemas.openxmlformats.org/drawingml/2006/table", $"<a:tbl>{tblPr}<a:tblGrid><a:gridCol w=\"{Inch}\"/><a:gridCol w=\"{Inch}\"/><a:gridCol w=\"{Inch}\"/></a:tblGrid>{rows}</a:tbl>");
    }

    internal static string Frame(string uri, string content) =>
        $"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"4\" name=\"Frame 3\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x=\"{Inch}\" y=\"{Inch}\"/><a:ext cx=\"{2 * Inch}\" cy=\"{2 * Inch}\"/></p:xfrm>"
        + $"<a:graphic><a:graphicData uri=\"{uri}\">{content}</a:graphicData></a:graphic></p:graphicFrame>";

    private static string Box(string paragraphs, string bodyContent = "") =>
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Box\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"{Inch}\" y=\"{Inch}\"/><a:ext cx=\"{4 * Inch}\" cy=\"{2 * Inch}\"/></a:xfrm>"
        + $"<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr><p:txBody><a:bodyPr wrap=\"none\">{bodyContent}</a:bodyPr><a:lstStyle/>{paragraphs}</p:txBody></p:sp>";

    private static Raster<Rgba8> Render(string shapes)
    {
        PptxBuilder builder = new();
        builder.Slides.Add(shapes);
        return PresentationTests.Load(builder).Slides[0].Render(Options);
    }

    /// <summary>A deck with an ink frame at one inch, three centimetres by two, whose part holds one trace.</summary>
    private static Raster<Rgba8> Ink(string trace, string color, string brushExtra, double width = 0.1)
    {
        string ink = "<inkml:ink xmlns:inkml=\"http://www.w3.org/2003/InkML\"><inkml:definitions><inkml:context xml:id=\"ctx0\"><inkml:inkSource xml:id=\"src0\"><inkml:traceFormat><inkml:channel name=\"X\" type=\"integer\"/><inkml:channel name=\"Y\" type=\"integer\"/></inkml:traceFormat>"
            + "<inkml:channelProperties><inkml:channelProperty channel=\"X\" name=\"resolution\" value=\"1000\" units=\"1/cm\"/><inkml:channelProperty channel=\"Y\" name=\"resolution\" value=\"1000\" units=\"1/cm\"/></inkml:channelProperties></inkml:inkSource></inkml:context>"
            + $"<inkml:brush xml:id=\"br0\"><inkml:brushProperty name=\"width\" value=\"{width.ToString(CultureInfo.InvariantCulture)}\" units=\"cm\"/><inkml:brushProperty name=\"color\" value=\"{color}\"/>{brushExtra}</inkml:brush></inkml:definitions>"
            + $"<inkml:trace contextRef=\"#ctx0\" brushRef=\"#br0\">{trace}</inkml:trace></inkml:ink>";
        byte[] package = Package(InkPart(), [("/ppt/ink/ink1.xml", "application/inkml+xml", ink)], [("rId9", Rel + "customXml", "../ink/ink1.xml")]);
        return Presentation.Load(new MemoryStream(package)).Slides[0].Render(Options);
    }

    /// <summary>A content part with ink at one inch, three centimetres by two.</summary>
    internal static string InkPart()
    {
        const long Cm = 360000;
        return "<mc:AlternateContent xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"><mc:Choice xmlns:p14=\"http://schemas.microsoft.com/office/powerpoint/2010/main\" Requires=\"p14\">"
            + "<p:contentPart p14:bwMode=\"auto\" r:id=\"rId9\"><p14:nvContentPartPr><p14:cNvPr id=\"5\" name=\"Ink 4\"/><p14:cNvContentPartPr/><p14:nvPr/></p14:nvContentPartPr>"
            + $"<p14:xfrm><a:off x=\"{Inch}\" y=\"{Inch}\"/><a:ext cx=\"{3 * Cm}\" cy=\"{2 * Cm}\"/></p14:xfrm></p:contentPart></mc:Choice></mc:AlternateContent>";
    }

    /// <summary>A one-slide deck with <paramref name="shapes"/>, extra parts, and extra relationships from the slide.</summary>
    internal static byte[] Package(string shapes, (string Name, string ContentType, string Xml)[] parts, (string Id, string Type, string Target)[] slideRels)
    {
        PptxBuilder builder = new();
        builder.Slides.Add(shapes);
        byte[] package = builder.Build();
        foreach ((string name, string contentType, string xml) in parts)
        {
            package = PptxBuilder.WithEntry(package, name.TrimStart('/'), Encoding.UTF8.GetBytes(xml));
            if (!name.EndsWith(".rels", StringComparison.Ordinal))
            {
                package = AddContentType(package, name, contentType);
            }
        }

        foreach ((string id, string type, string target) in slideRels)
        {
            package = AddRelationship(package, "ppt/slides/_rels/slide1.xml.rels", id, type, target);
        }

        return package;
    }

    internal static string Rels(params (string Id, string Type, string Target)[] list) =>
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
        + string.Concat(list.Select(r => $"<Relationship Id=\"{r.Id}\" Type=\"{r.Type}\" Target=\"{r.Target}\"/>")) + "</Relationships>";

    private static byte[] AddRelationship(byte[] package, string rels, string id, string type, string target)
    {
        string xml = PptxBuilder.Entry(package, rels).Replace("</Relationships>", $"<Relationship Id=\"{id}\" Type=\"{type}\" Target=\"{target}\"/></Relationships>", StringComparison.Ordinal);
        return PptxBuilder.WithEntry(package, rels, Encoding.UTF8.GetBytes(xml));
    }

    private static byte[] AddContentType(byte[] package, string name, string contentType)
    {
        string xml = PptxBuilder.Entry(package, "[Content_Types].xml").Replace("</Types>", $"<Override PartName=\"{name}\" ContentType=\"{contentType}\"/></Types>", StringComparison.Ordinal);
        return PptxBuilder.WithEntry(package, "[Content_Types].xml", Encoding.UTF8.GetBytes(xml));
    }

    private static (int Left, int Top, int Right, int Bottom) InkOf(string shapes)
    {
        using Raster<Rgba8> raster = Render(shapes);
        return Bounds(raster, p => p.R + p.G + p.B < 600) ?? throw new InvalidOperationException("Nothing was drawn.");
    }

    private static (int Left, int Top, int Right, int Bottom)? Bounds(Raster<Rgba8> raster, Func<Rgba8, bool> ink)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        for (int y = 0; y < raster.Height; y++)
        {
            ReadOnlySpan<Rgba8> row = raster.Row(y);
            for (int x = 0; x < raster.Width; x++)
            {
                if (ink(row[x]))
                {
                    (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
                }
            }
        }

        return x1 < 0 ? null : (x0, y0, x1, y1);
    }

    private static int Count(Raster<Rgba8> raster, Func<Rgba8, bool> match)
    {
        int count = 0;
        for (int y = 0; y < raster.Height; y++)
        {
            foreach (Rgba8 p in raster.Row(y))
            {
                count += match(p) ? 1 : 0;
            }
        }

        return count;
    }

    private static Rgba8 At(Raster<Rgba8> raster, int x, int y) => raster.Row(y)[x];

    private static int Differences(Raster<Rgba8> a, Raster<Rgba8> b)
    {
        int count = 0;
        for (int y = 0; y < a.Height; y++)
        {
            ReadOnlySpan<Rgba8> ra = a.Row(y), rb = b.Row(y);
            for (int x = 0; x < a.Width; x++)
            {
                count += ra[x] == rb[x] ? 0 : 1;
            }
        }

        return count;
    }
}
