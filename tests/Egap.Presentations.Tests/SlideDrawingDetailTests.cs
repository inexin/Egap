using System.Globalization;
using System.Text;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Pdf;
using Egap.Presentations.Drawing;

namespace Egap.Presentations.Tests;

/// <summary>Drawing details of slides: tables, groups, inherited and warped picture fills, vertical text, numbering and ink.</summary>
public sealed class SlideDrawingDetailTests
{
    private const int Inch = 914400;
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string Grid = "{5940675A-B579-460E-94D1-54222C63F5DA}";
    private static readonly SlideRenderOptions Options = new() { Fonts = FontSettings.Portable, Date = new DateTime(2026, 11, 28, 9, 30, 0) };

    [Fact]
    public void ColumnWidthsKeepTheirFractionsOfAPoint()
    {
        // Ten columns of 64.96 points: 866 pixels, not the 853 of ten whole columns of 64.
        string cells = string.Concat(Enumerable.Repeat(Cell(), 10));
        using Raster<Rgba8> raster = Render(Table($"<a:tblPr><a:tableStyleId>{Grid}</a:tableStyleId></a:tblPr>", string.Concat(Enumerable.Repeat("<a:gridCol w=\"825000\"/>", 10)), $"<a:tr h=\"457200\">{cells}</a:tr>"));
        Assert.InRange(Bounds(raster, Dark).Right, 960, 964);
    }

    [Fact]
    public void BordersFollowTheGridWhereCellsSpanIt()
    {
        string tr = $"<a:tr h=\"457200\">{Cell(" gridSpan=\"2\"")}{Cell(" hMerge=\"1\"")}</a:tr>";
        using Raster<Rgba8> raster = Render(Table($"<a:tblPr><a:tableStyleId>{Grid}</a:tableStyleId></a:tblPr>", $"<a:gridCol w=\"{Inch}\"/><a:gridCol w=\"{Inch}\"/>", tr));
        (int left, int top, int right, int bottom) = Bounds(raster, Dark);
        Assert.InRange(left, 94, 98);
        Assert.InRange(top, 94, 98);
        Assert.InRange(right, 286, 290);
        Assert.InRange(bottom, 142, 146);
    }

    [Fact]
    public void AStylePartWithNoFillClearsTheFillBeneath()
    {
        // Light Style 1 - Accent 1: the banded column's fill, which the first row's no fill takes away.
        string cells = Cell() + Cell();
        string rows = $"<a:tr h=\"457200\">{cells}</a:tr><a:tr h=\"457200\">{cells}</a:tr>";
        using Raster<Rgba8> raster = Render(Table("<a:tblPr firstRow=\"1\" bandCol=\"1\"><a:tableStyleId>{3B4B98B0-60AC-42C2-AFA5-B58CD77FA1E5}</a:tableStyleId></a:tblPr>", $"<a:gridCol w=\"{Inch}\"/><a:gridCol w=\"{Inch}\"/>", rows));
        Assert.Equal(new Rgba8(255, 255, 255, 255), raster.Row(120)[120]);
        Assert.NotEqual(new Rgba8(255, 255, 255, 255), raster.Row(168)[120]);
    }

    [Theory]
    [InlineData("{21E4AEA4-8DFA-4A89-87EB-49C32662AFE0}")]
    [InlineData("{9D7B26C5-4107-4FEC-AEDC-1716B250A1EF}")]
    [InlineData("{5A111915-BE36-4E01-A7E5-04B1672EAD32}")]
    [InlineData("{5DA37D80-6434-44D0-A028-1B22A696006F}")]
    public void ABuiltInTableStyleIsKnownByItsId(string id) => Assert.NotNull(TableStyles.Find(Presentation.Create(), id));

    [Fact]
    [Trait("Category", "Timing")]
    public void OverlappingSpansAreDrawnQuickly()
    {
        const int Columns = 20_000;
        string grid = string.Concat(Enumerable.Repeat("<a:gridCol w=\"100\"/>", Columns));
        string cells = string.Concat(Enumerable.Repeat(Cell($" gridSpan=\"{Columns}\""), Columns));
        Presentation deck = Load(Table($"<a:tblPr><a:tableStyleId>{Grid}</a:tableStyleId></a:tblPr>", grid, $"<a:tr h=\"457200\">{cells}</a:tr>"));
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        using Raster<Rgba8> raster = deck.Slides[0].Render(Options);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
    }

    [Theory]
    [InlineData("<p:grpSpPr/>")]
    [InlineData("<p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"0\" cy=\"0\"/></a:xfrm></p:grpSpPr>")]
    public void AGroupWithoutATransformDrawsItsShapesWhereTheyAre(string properties)
    {
        using Raster<Rgba8> raster = Render("<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"3\" name=\"G\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>" + properties + Box(extra: Solid("000000")) + "</p:grpSp>");
        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.Row(100)[100]);
    }

    [Fact]
    public void APictureFillOfALayoutPlaceholderIsTheLayoutsPicture()
    {
        PptxBuilder builder = new();
        builder.Layouts[0] = ("title", "Title Slide", "<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Title\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"ctrTitle\"/></p:nvPr></p:nvSpPr><p:spPr>"
            + $"<a:xfrm><a:off x=\"{Inch}\" y=\"{Inch}\"/><a:ext cx=\"{Inch}\" cy=\"{Inch}\"/></a:xfrm><a:blipFill><a:blip r:embed=\"rId5\"/><a:stretch><a:fillRect/></a:stretch></a:blipFill></p:spPr></p:sp>");
        builder.Slides.Add("<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Title\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"ctrTitle\"/></p:nvPr></p:nvSpPr><p:spPr/></p:sp>");
        byte[] package = AddRelationship(builder.Build(), "ppt/slideLayouts/_rels/slideLayout1.xml.rels", "rId5", Rel + "image", "../media/red.bmp");
        AssertRed(AddRed(package));
    }

    [Fact]
    public void APictureAmongTheThemesFillsIsTheThemesPicture()
    {
        PptxBuilder builder = new();
        string style = "<p:style><a:lnRef idx=\"0\"><a:schemeClr val=\"accent1\"/></a:lnRef><a:fillRef idx=\"3\"><a:schemeClr val=\"accent1\"/></a:fillRef><a:effectRef idx=\"0\"><a:schemeClr val=\"accent1\"/></a:effectRef><a:fontRef idx=\"minor\"/></p:style>";
        builder.Slides.Add($"<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Box\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"{Inch}\" y=\"{Inch}\"/><a:ext cx=\"{Inch}\" cy=\"{Inch}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr>{style}</p:sp>");
        byte[] package = builder.Build();
        const string Third = "<a:solidFill><a:schemeClr val=\"phClr\"/></a:solidFill></a:fillStyleLst>";
        string theme = PptxBuilder.Entry(package, "ppt/theme/theme1.xml").Replace(Third,
            $"<a:blipFill><a:blip xmlns:r=\"{Rel.TrimEnd('/')}\" r:embed=\"rId5\"/><a:stretch><a:fillRect/></a:stretch></a:blipFill></a:fillStyleLst>", StringComparison.Ordinal);
        package = PptxBuilder.WithEntry(package, "ppt/theme/theme1.xml", Encoding.UTF8.GetBytes(theme));
        package = PptxBuilder.WithEntry(package, "ppt/theme/_rels/theme1.xml.rels", Encoding.UTF8.GetBytes(
            $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId5\" Type=\"{Rel}image\" Target=\"../media/red.bmp\"/></Relationships>"));
        AssertRed(AddRed(package));
    }

    [Fact]
    public void APictureFillsWarpedLetters()
    {
        PptxBuilder builder = new();
        builder.Slides.Add(Box(body: "<a:prstTxWarp prst=\"textWave1\"/>", paragraphs: "<a:p><a:r><a:rPr lang=\"en-US\" sz=\"6000\"><a:blipFill><a:blip r:embed=\"rId5\"/><a:stretch><a:fillRect/></a:stretch></a:blipFill></a:rPr><a:t>WAVE</a:t></a:r></a:p>"));
        byte[] package = AddRelationship(builder.Build(), "ppt/slides/_rels/slide1.xml.rels", "rId5", Rel + "image", "../media/red.bmp");
        AssertRed(AddRed(package));
    }

    [Theory]
    [InlineData("<a:pPr/><a:r><a:rPr lang=\"en-US\" sz=\"4000\"><a:ln w=\"38100\"><a:solidFill><a:srgbClr val=\"00FF00\"/></a:solidFill></a:ln></a:rPr><a:t>Line</a:t></a:r>", "<a:pPr/><a:r><a:rPr lang=\"en-US\" sz=\"4000\"/><a:t>Line</a:t></a:r>")]
    [InlineData("<a:pPr marL=\"457200\" indent=\"-457200\"><a:buBlip><a:blip r:embed=\"rId2\"/></a:buBlip></a:pPr><a:r><a:rPr lang=\"en-US\" sz=\"4000\"/><a:t>Line</a:t></a:r>", "<a:pPr marL=\"457200\" indent=\"-457200\"><a:buNone/></a:pPr><a:r><a:rPr lang=\"en-US\" sz=\"4000\"/><a:t>Line</a:t></a:r>")]
    [InlineData("<a14:m xmlns:a14=\"http://schemas.microsoft.com/office/drawing/2010/main\"><m:oMathPara xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"><m:oMath><m:r><m:t>x=2</m:t></m:r></m:oMath></m:oMathPara></a14:m>", "<a:endParaRPr lang=\"en-US\"/>")]
    public void VerticalTextDrawsWhatHorizontalTextDoes(string with, string without)
    {
        using Raster<Rgba8> drawn = Vertical(with);
        using Raster<Rgba8> plain = Vertical(without);
        bool differ = false;
        for (int y = 0; y < drawn.Height && !differ; y++)
        {
            differ = !drawn.Row(y).SequenceEqual(plain.Row(y));
        }

        Assert.True(differ);

        static Raster<Rgba8> Vertical(string paragraph)
        {
            PptxBuilder builder = new() { Image = true };
            builder.Slides.Add(Box(bodyAttributes: "vert=\"eaVert\"", paragraphs: $"<a:p>{paragraph}</a:p>"));
            byte[] package = PptxBuilder.WithEntry(builder.Build(), "ppt/media/image1.png", ContentEditingTests.Bmp());
            return Presentation.Load(new MemoryStream(package)).Slides[0].Render(Options);
        }
    }

    [Fact]
    public void LinksInVerticalTextAreLinksInPdf()
    {
        PptxBuilder builder = new();
        builder.Slides.Add(Box(bodyAttributes: "vert=\"eaVert\"", paragraphs: "<a:p><a:r><a:rPr lang=\"en-US\"><a:hlinkClick r:id=\"\" action=\"ppaction://hlinkshowjump?jump=firstslide\"/></a:rPr><a:t>Home</a:t></a:r></a:p>"));
        using PdfDocument pdf = Pdf(PresentationTests.Load(builder));
        Assert.Single(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>());
    }

    [Fact]
    public void ANumberWithItsOwnStartBeginsAgain()
    {
        static string Numbered(string start) => $"<a:p><a:pPr marL=\"457200\" indent=\"-457200\"><a:buAutoNum type=\"arabicPeriod\"{start}/></a:pPr><a:r><a:rPr lang=\"en-US\"/><a:t>item</a:t></a:r></a:p>";
        PptxBuilder builder = new();
        builder.Slides.Add(Box(paragraphs: Numbered("") + Numbered("") + Numbered(" startAt=\"5\"") + Numbered(" startAt=\"5\"")));
        using PdfDocument pdf = Pdf(PresentationTests.Load(builder));
        string text = pdf.Pages[0].ExtractText();
        Assert.Contains("5.", text, StringComparison.Ordinal);
        Assert.Contains("6.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("3.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ALinkThatKeepsItsTextColourIsDrawnInIt()
    {
        string link = "<a:hlinkClick r:id=\"\" action=\"ppaction://hlinkshowjump?jump=nextslide\"><a:extLst><a:ext uri=\"{A12FA001-AC4F-418D-AE19-62706E023703}\"><ahyp:hlinkClr xmlns:ahyp=\"http://schemas.microsoft.com/office/drawing/2018/hyperlinkcolor\" val=\"tx\"/></a:ext></a:extLst></a:hlinkClick>";
        using Raster<Rgba8> raster = Render(Box(paragraphs: $"<a:p><a:r><a:rPr lang=\"en-US\" sz=\"6000\">{Solid("FF0000")}{link}</a:rPr><a:t>MMMM</a:t></a:r></a:p>"));
        Bounds(raster, p => p is { R: > 200, G: < 60, B: < 60 });
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void AnInsetOrMarginThatIsNotANumberIsAsNoneGiven(string value)
    {
        using Raster<Rgba8> odd = Render(Box(bodyAttributes: $"lIns=\"{value}\"", paragraphs: $"<a:p><a:pPr marL=\"{value}\"/><a:r><a:rPr lang=\"en-US\"/><a:t>Margins</a:t></a:r></a:p>"));
        using Raster<Rgba8> plain = Render(Box(paragraphs: "<a:p><a:pPr/><a:r><a:rPr lang=\"en-US\"/><a:t>Margins</a:t></a:r></a:p>"));
        AssertSame(plain, odd);
    }

    [Fact]
    public void HalfASurrogatePairDoesNotStopDrawing()
    {
        Presentation deck = Load(Box());
        ((AutoShape)deck.Slides[0].Shapes[0]).TextBody!.Text = "cut \uD83D... short";
        using Raster<Rgba8> raster = deck.Slides[0].Render(Options);
        Assert.Equal(1280, raster.Width);
    }

    [Theory]
    [InlineData("<a:lnSpc><a:spcPct val=\"200%\"/></a:lnSpc>", "<a:lnSpc><a:spcPct val=\"200000\"/></a:lnSpc>")]
    public void LineSpacingWrittenWithAPercentSignIsRead(string percent, string number)
    {
        using Raster<Rgba8> one = Lines(percent);
        using Raster<Rgba8> other = Lines(number);
        AssertSame(other, one);

        static Raster<Rgba8> Lines(string spacing) => Render(Box(paragraphs: string.Concat(Enumerable.Repeat($"<a:p><a:pPr>{spacing}</a:pPr><a:r><a:rPr lang=\"en-US\"/><a:t>line</a:t></a:r></a:p>", 3))));
    }

    [Fact]
    public void ColourChangesWrittenWithAPercentSignAreRead()
    {
        using Raster<Rgba8> percent = Render(Box(extra: "<a:solidFill><a:schemeClr val=\"accent1\"><a:lumMod val=\"50%\"/></a:schemeClr></a:solidFill>"));
        using Raster<Rgba8> number = Render(Box(extra: "<a:solidFill><a:schemeClr val=\"accent1\"><a:lumMod val=\"50000\"/></a:schemeClr></a:solidFill>"));
        AssertSame(number, percent);
    }

    [Fact]
    public void AutofitScalesWrittenWithAPercentSignAreRead()
    {
        Presentation deck = Load(Box(body: "<a:normAutofit fontScale=\"62.5%\" lnSpcReduction=\"20%\"/>"));
        TextBody body = ((AutoShape)deck.Slides[0].Shapes[0]).TextBody!;
        Assert.Equal(0.625, body.FontScale);
        Assert.Equal(0.2, body.LineSpacingReduction);
    }

    [Fact]
    public void InkWithVeryManyChannelsCostsNoMoreForEachPoint()
    {
        StringBuilder channels = new("<inkml:channel name=\"X\"/><inkml:channel name=\"Y\"/>");
        for (int i = 0; i < 20_000; i++)
        {
            channels.Append(CultureInfo.InvariantCulture, $"<inkml:channel name=\"c{i}\"/>");
        }

        string trace = string.Join(',', Enumerable.Range(0, 2_000).Select(i => $"{i} {i}"));
        string ink = "<inkml:ink xmlns:inkml=\"http://www.w3.org/2003/InkML\"><inkml:definitions><inkml:context xml:id=\"ctx0\"><inkml:inkSource xml:id=\"s\"><inkml:traceFormat>"
            + $"{channels}</inkml:traceFormat></inkml:inkSource></inkml:context></inkml:definitions><inkml:trace contextRef=\"#ctx0\">{trace}</inkml:trace></inkml:ink>";
        Presentation deck = Presentation.Load(new MemoryStream(FrameDrawingTests.Package(FrameDrawingTests.InkPart(), [("/ppt/ink/ink1.xml", "application/inkml+xml", ink)], [("rId9", Rel + "customXml", "../ink/ink1.xml")])));
        long before = GC.GetAllocatedBytesForCurrentThread();
        using Raster<Rgba8> raster = deck.Slides[0].Render(Options);

        // A copy of every channel for every point would be 320 MB.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000_000);
    }

    [Fact]
    public void TextInAScaledGroupIsFittedToTheBoxAsDrawn()
    {
        // The group draws its text box at twice the size: 144 by 72 points, which holds the text.
        Presentation deck = Load("<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"3\" name=\"G\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1828800\" cy=\"914400\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"914400\" cy=\"457200\"/></a:xfrm></p:grpSpPr>"
            + "<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Box\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"914400\" cy=\"457200\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr>"
            + "<p:txBody><a:bodyPr wrap=\"square\"><a:normAutofit/></a:bodyPr><a:lstStyle/><a:p><a:endParaRPr lang=\"en-US\"/></a:p></p:txBody></p:sp></p:grpSp>");
        TextBody body = ((AutoShape)((GroupShape)deck.Slides[0].Shapes[0]).Shapes[0]).TextBody!;
        body.Text = "Hello world again";
        body.Fit();
        Assert.Equal(1, body.FontScale);
    }

    private static bool Dark(Rgba8 p) => p.R + p.G + p.B < 600;

    private static (int Left, int Top, int Right, int Bottom) Bounds(Raster<Rgba8> raster, Func<Rgba8, bool> match)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        for (int y = 0; y < raster.Height; y++)
        {
            ReadOnlySpan<Rgba8> row = raster.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                if (match(row[x]))
                {
                    (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
                }
            }
        }

        Assert.True(x1 >= 0, "Nothing of that colour was drawn.");
        return (x0, y0, x1, y1);
    }

    private static void AssertSame(Raster<Rgba8> expected, Raster<Rgba8> actual)
    {
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"Row {y} differs.");
        }
    }

    private static void AssertRed(byte[] package)
    {
        using Raster<Rgba8> raster = Presentation.Load(new MemoryStream(package)).Slides[0].Render(Options);
        Bounds(raster, p => p is { R: > 200, G: < 60, B: < 60 });
    }

    private static byte[] AddRed(byte[] package)
    {
        package = PptxBuilder.WithEntry(package, "ppt/media/red.bmp", ContentEditingTests.Bmp());
        string types = PptxBuilder.Entry(package, "[Content_Types].xml").Replace("</Types>", "<Default Extension=\"bmp\" ContentType=\"image/bmp\"/></Types>", StringComparison.Ordinal);
        return PptxBuilder.WithEntry(package, "[Content_Types].xml", Encoding.UTF8.GetBytes(types));
    }

    private static byte[] AddRelationship(byte[] package, string rels, string id, string type, string target) => PptxBuilder.WithEntry(package, rels, Encoding.UTF8.GetBytes(
        PptxBuilder.Entry(package, rels).Replace("</Relationships>", $"<Relationship Id=\"{id}\" Type=\"{type}\" Target=\"{target}\"/></Relationships>", StringComparison.Ordinal)));

    private static string Solid(string color) => $"<a:solidFill><a:srgbClr val=\"{color}\"/></a:solidFill>";

    private static string Box(string paragraphs = "<a:p><a:endParaRPr lang=\"en-US\"/></a:p>", string extra = "", string body = "", string bodyAttributes = "") =>
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Box\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"{Inch}\" y=\"{Inch}\"/><a:ext cx=\"{4 * Inch}\" cy=\"{2 * Inch}\"/></a:xfrm>"
        + $"<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom>{extra}</p:spPr><p:txBody><a:bodyPr {bodyAttributes}>{body}</a:bodyPr><a:lstStyle/>{paragraphs}</p:txBody></p:sp>";

    private static string Cell(string attributes = "") =>
        $"<a:tc{attributes}><a:txBody><a:bodyPr/><a:lstStyle/><a:p><a:endParaRPr lang=\"en-US\"/></a:p></a:txBody><a:tcPr/></a:tc>";

    private static string Table(string tblPr, string grid, string rows) =>
        $"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"4\" name=\"Table\"/><p:cNvGraphicFramePr/><p:nvPr/></p:nvGraphicFramePr><p:xfrm><a:off x=\"{Inch}\" y=\"{Inch}\"/><a:ext cx=\"{2 * Inch}\" cy=\"{Inch}\"/></p:xfrm>"
        + $"<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/table\"><a:tbl>{tblPr}<a:tblGrid>{grid}</a:tblGrid>{rows}</a:tbl></a:graphicData></a:graphic></p:graphicFrame>";

    private static Presentation Load(string shapes)
    {
        PptxBuilder builder = new();
        builder.Slides.Add(shapes);
        return PresentationTests.Load(builder);
    }

    private static Raster<Rgba8> Render(string shapes) => Load(shapes).Slides[0].Render(Options);

    private static PdfDocument Pdf(Presentation deck)
    {
        using MemoryStream stream = new();
        deck.SaveAsPdf(stream, new PresentationPdfOptions { Render = Options });
        return PdfDocument.Open(stream.ToArray());
    }
}
