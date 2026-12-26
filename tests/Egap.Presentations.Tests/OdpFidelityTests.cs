using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;
using Egap.Presentations.Odp;

namespace Egap.Presentations.Tests;

/// <summary>
/// What opening and saving ODP keep of a deck (masters, backgrounds, text styles, lists, tables, connectors, charts) and what
/// they bound: pages, chart data and the cells a save writes.
/// </summary>
public sealed class OdpFidelityTests
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Number = "urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0";
    private static readonly XNamespace PresentationNs = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    private static readonly byte[] Png = Convert.FromBase64String(PptxBuilder.PngBase64);

    [Theory]
    [InlineData("[$-409]mmm\\-yy;@", "month:|text:-|year:")]
    [InlineData("[Red]d/m", "day:|text:/|month:")]
    [InlineData("[h]:mm", "hours:|text::|minutes:")]
    [InlineData("[$€-407] #,##0", "text:€|text:|number:")]
    [InlineData("[Red]0.00", "number:")]
    public void BracketedPartsOfANumberFormatAreNotText(string code, string expected)
    {
        string parts = string.Join('|', OdpChartWriter.DataStyle(code)!.Elements()
            .Select(e => e.Name.LocalName + ":" + (e.Name.LocalName == "text" ? e.Value.Trim() : "")));
        Assert.Equal(expected.Replace("text:|", "", StringComparison.Ordinal), parts.Replace("text:|", "", StringComparison.Ordinal));
    }

    [Fact]
    public void BlankChartDataIsWrittenAsRepeatsAndKeepsThePointCount()
    {
        double?[] values = new double?[3000];
        values[0] = 1;
        values[1500] = 2;
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add(values, Enumerable.Range(0, 3000).Select(i => i == 0 ? "a" : null), "North");
        chart.Plots[0].Series.Add([3], null, "South");
        byte[] saved = Save(Deck(chart), PresentationFormat.Odp);

        XDocument content = Part(saved, "Object 1/content.xml");
        Assert.InRange(content.Descendants(Table + "table-cell").Count(), 1, 100);
        Presentation back = Presentation.Load(new MemoryStream(saved));
        Chart read = back.Slides[0].Shapes.OfType<GraphicFrame>().Single().Chart!;
        Assert.Equal(3000, read.Plots[0].Series[0].Values.Count);
        Assert.Equal(2, read.Plots[0].Series[0].Values.Numbers[1500]);
    }

    [Fact]
    public void ChartDataCellsAreHeldToALimit()
    {
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add([1, 2, 3], ["a", "b", "c"], "North");
        Presentation deck = Deck(chart);
        Chart shown = deck.Slides[0].Shapes.OfType<GraphicFrame>().Single().Chart!;

        Egap.Documents.Theme theme = new(new Document());
        Assert.Throws<DocumentLimitException>(() => new OdpChartWriter(shown, theme, 400, 300, 5).Write());
        OdpChartWriter writer = new(shown, theme, 400, 300, 6);
        writer.Write();
        Assert.Equal(6, writer.Cells);
    }

    [Fact]
    public void BlankPointsWithStylesOfTheirOwnCountAsCells()
    {
        Chart chart = Chart.Create(ChartType.Doughnut);
        chart.Plots[0].Series.Add([.. Enumerable.Repeat(double.NaN, 100)], name: "None");
        Chart shown = Deck(chart).Slides[0].Shapes.OfType<GraphicFrame>().Single().Chart!;
        Egap.Documents.Theme theme = new(new Document());

        Assert.Throws<DocumentLimitException>(() => new OdpChartWriter(shown, theme, 400, 300, 150).Write());
        new OdpChartWriter(shown, theme, 400, 300, 200).Write();
    }

    [Fact]
    public void LongLabelsJoinedFromLevelsAreCutAndCounted()
    {
        Chart chart = Chart.Create(ChartType.Column);
        ChartSeries series = chart.Plots[0].Series.Add([.. Enumerable.Repeat(1d, 100)], [.. Enumerable.Repeat("x", 100)], "One");
        series.Categories.Reference = "Sheet1!$A$2:$B$101";
        series.Categories.SetTextLevels([[.. Enumerable.Repeat("in", 100)], [new string('o', 100_000), .. Enumerable.Repeat<string?>(null, 99)]]);
        Chart shown = Deck(chart).Slides[0].Shapes.OfType<GraphicFrame>().Single().Chart!;
        Egap.Documents.Theme theme = new(new Document());

        Assert.Throws<DocumentLimitException>(() => new OdpChartWriter(shown, theme, 400, 300, 10_000).Write());
        OdpChartWriter writer = new(shown, theme, 400, 300, 200_000);
        System.Xml.Linq.XElement written = writer.Write().Content;
        Assert.Equal(32_767, written.Descendants().Where(e => e.Name.LocalName == "p").Max(e => e.Value.Length));
        Assert.InRange(writer.Cells, 100 * 1024, 110_000);
    }

    [Fact]
    public void TextCopiedIntoEverySeriesIsHeldToTheChartDataLimit()
    {
        string table = "<table:table-row><table:table-cell/><table:table-cell/></table:table-row>"
            + $"<table:table-row table:number-rows-repeated=\"100\"><table:table-cell office:value-type=\"string\"><text:p>{new string('c', 10_000)}</text:p></table:table-cell>"
            + "<table:table-cell office:value-type=\"float\" office:value=\"1\"/></table:table-row>";
        string series = string.Concat(Enumerable.Repeat("<chart:series chart:values-cell-range-address=\"local-table.$B$2:.$B$101\"/>", 2));
        string chart = "<office:body><office:chart><chart:chart chart:class=\"chart:bar\"><chart:plot-area><chart:axis chart:dimension=\"x\" chart:name=\"primary-x\">"
            + "<chart:categories table:cell-range-address=\"local-table.$A$2:.$A$101\"/></chart:axis><chart:axis chart:dimension=\"y\" chart:name=\"primary-y\"/>"
            + $"{series}</chart:plot-area><table:table table:name=\"local-table\"><table:table-rows>{table}</table:table-rows></table:table></chart:chart></office:chart></office:body>";

        Assert.Throws<DocumentLimitException>(() => Load(ChartPage(), objects: [("Object 1", chart)], limits: new DocumentLimits { MaxEntries = 100 }));
        Load(ChartPage(), objects: [("Object 1", chart)]);
    }

    [Fact]
    public void AScatterChartOfManySeriesKeepsThemAll()
    {
        Chart chart = Chart.Create(ChartType.Scatter);
        for (int i = 0; i < 140; i++)
        {
            ChartSeries series = chart.Plots[0].Series.Add([i, i + 1], name: "S" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            series.Categories.SetNumbers([1, 2]);
        }

        using MemoryStream saved = new();
        Deck(chart).Save(saved, new PresentationSaveOptions { Format = PresentationFormat.Odp });
        Chart back = Presentation.Load(new MemoryStream(saved.ToArray())).Slides[0].Shapes.OfType<GraphicFrame>().Single().Chart!;

        Assert.Equal(140, back.Series.Count);
        Assert.All(back.Series, s => Assert.Equal(2, s.Values.Numbers.Count(v => v is not null)));
    }

    [Fact]
    public void TextInTheWindowsColourIsOpaque()
    {
        string styles = "<style:style style:name=\"Auto\" style:family=\"paragraph\"><style:text-properties xmlns:loext=\"urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0\" style:use-window-font-color=\"true\" loext:opacity=\"0%\"/></style:style>"
            + "<style:style style:name=\"Red\" style:family=\"paragraph\" style:parent-style-name=\"Auto\"><style:text-properties fo:color=\"#ff0000\"/></style:style>";
        Presentation deck = Load(TextPage("<text:p text:style-name=\"Auto\">Window</text:p><text:p text:style-name=\"Red\">Red</text:p>", ""), common: styles);

        XElement[] colours = [.. ((AutoShape)deck.Slides[0].Shapes.Single()).TextBody!.Element.Descendants(A + "r").Select(r => r.Element(A + "rPr")!.Element(A + "solidFill")!)];

        Assert.Equal(["000000", "FF0000"], colours.Select(c => ((string)c.Element(A + "srgbClr")!.Attribute("val")!).ToUpperInvariant()));
        Assert.All(colours, c => Assert.Null(c.Element(A + "srgbClr")!.Element(A + "alpha")));
    }

    [Fact]
    public void ALineSeriesOnASecondAxisKeepsItsPlotAndAxis()
    {
        Presentation deck = Load(ChartPage(), objects: [("Object 1", ChartObject("chart:bar",
            "<chart:series chart:values-cell-range-address=\"local-table.$B$2:.$B$3\" chart:class=\"chart:bar\" chart:attached-axis=\"primary-y\"/>"
            + "<chart:series chart:values-cell-range-address=\"local-table.$C$2:.$C$3\" chart:class=\"chart:line\" chart:attached-axis=\"secondary-y\"/>",
            "<chart:axis chart:dimension=\"y\" chart:name=\"secondary-y\"/>"))]);

        XElement area = ChartParts(deck).Single().Root!.Element(C + "chart")!.Element(C + "plotArea")!;
        Assert.Equal(["layout", "barChart", "lineChart", "catAx", "valAx", "catAx", "valAx"], area.Elements().Select(e => e.Name.LocalName).Take(7));
        string[] barAxes = [.. area.Element(C + "barChart")!.Elements(C + "axId").Select(e => (string)e.Attribute("val")!)];
        string[] lineAxes = [.. area.Element(C + "lineChart")!.Elements(C + "axId").Select(e => (string)e.Attribute("val")!)];
        Assert.Empty(barAxes.Intersect(lineAxes));
        XElement second = area.Elements(C + "valAx").Last();
        Assert.Equal("r", (string?)second.Element(C + "axPos")!.Attribute("val"));
        Assert.Equal("max", (string?)second.Element(C + "crosses")!.Attribute("val"));
    }

    [Fact]
    public void DataPointLooksStopAtTheSeriesValues()
    {
        Presentation deck = Load(ChartPage(), objects: [("Object 1", ChartObject("chart:bar",
            "<chart:series chart:values-cell-range-address=\"local-table.$B$2:.$B$3\"><chart:data-point chart:repeated=\"4000\" chart:style-name=\"a\"/></chart:series>", "",
            "<style:style style:name=\"a\" style:family=\"chart\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#ff0000\"/></style:style>"))]);

        Assert.Equal(2, ChartParts(deck).Single().Descendants(C + "dPt").Count());
    }

    [Fact]
    public void ChartDataIsHeldToALimit()
    {
        string series = string.Concat(Enumerable.Repeat("<chart:series chart:values-cell-range-address=\"local-table.$B$1:.$B$4000\"/>", 3));
        DocumentLimits limits = new() { MaxEntries = 10 };

        Assert.Throws<DocumentLimitException>(() => Load(ChartPage(), objects: [("Object 1", ChartObject("chart:bar", series, ""))], limits: limits));
    }

    [Fact]
    public void ARangeInOtherDigitsIsIgnored()
    {
        Presentation deck = Load(ChartPage(), objects: [("Object 1", ChartObject("chart:bar",
            "<chart:series chart:values-cell-range-address=\"local-table.$B$\u0662:.$B$\u0665\"/>", ""))]);

        Assert.Single(ChartParts(deck));
    }

    [Fact]
    public void ADurationInOtherDigitsIsIgnored()
    {
        string styles = "<style:style style:name=\"d\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:transition-type=\"automatic\" presentation:duration=\"PT\u0665S\"/></style:style>";
        Presentation deck = Load("<draw:page draw:style-name=\"d\" draw:master-page-name=\"Default\"/>", styles);

        Assert.Single(deck.Slides);
    }

    [Fact]
    public void ManyDifferentLinksLoadWithoutReadingTheRelationshipsAgain()
    {
        StringBuilder page = new("<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"1in\"><draw:text-box><text:p>");
        for (int i = 0; i < 4000; i++)
        {
            page.Append(CultureInfo.InvariantCulture, $"<text:a xlink:href=\"http://example.com/{i}\">x</text:a>");
        }

        page.Append("</text:p></draw:text-box></draw:frame></draw:page>");
        byte[] bytes = Package(page.ToString());

        long before = GC.GetAllocatedBytesForCurrentThread();
        Presentation deck = Presentation.Load(new MemoryStream(bytes));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Single(deck.Slides);
        Assert.True(allocated < 150_000_000, $"Loading allocated {allocated:N0} bytes.");
    }

    [Fact]
    public void EachMasterPageBecomesItsOwnSlideMaster()
    {
        Presentation deck = Load("<draw:page draw:master-page-name=\"Blue\"/><draw:page draw:master-page-name=\"Red\"/>",
            masterStyles: "<style:style style:name=\"blue\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"solid\" draw:fill-color=\"#0000ff\"/></style:style>"
                + "<style:style style:name=\"red\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"solid\" draw:fill-color=\"#ff0000\"/></style:style>",
            masters: "<style:master-page style:name=\"Blue\" draw:style-name=\"blue\"/><style:master-page style:name=\"Red\" draw:style-name=\"red\"/>");

        Assert.Equal(2, deck.SlideMasters.Count);
        static string Color(Slide slide) => (string)slide.Layout!.Master.Xml.Root!.Descendants(P + "bg").Single().Descendants(A + "srgbClr").Single().Attribute("val")!;
        Assert.Equal("0000FF", Color(deck.Slides[0]));
        Assert.Equal("FF0000", Color(deck.Slides[1]));
    }

    [Fact]
    public void ManyMasterPagesLoadInProportionToTheirNumber()
    {
        string masters = string.Concat(Enumerable.Range(0, 500).Select(i => $"<style:master-page style:name=\"m{i}\"/>"));
        byte[] bytes = Package("<draw:page draw:master-page-name=\"m0\"/>", masters: masters);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Presentation deck = Presentation.Load(new MemoryStream(bytes));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(500, deck.SlideMasters.Count);
        Assert.True(allocated < 300_000_000, $"Loading allocated {allocated:N0} bytes.");
    }

    [Fact]
    public void MasterPagesAreHeldToTheEntryLimit()
    {
        string masters = string.Concat(Enumerable.Range(0, 11).Select(i => $"<style:master-page style:name=\"m{i}\"/>"));

        Assert.Throws<DocumentLimitException>(() => Load("", masters: masters, limits: new DocumentLimits { MaxEntries = 10 }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APictureBackgroundNamesARelationshipOfItsPart(bool onMaster)
    {
        string fill = "<style:style style:name=\"bg\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"bitmap\" draw:fill-image-name=\"dot\"/></style:style>";
        byte[] bytes = Package($"<draw:page draw:master-page-name=\"Default\"{(onMaster ? "" : " draw:style-name=\"bg\"")}/>", onMaster ? "" : fill, onMaster ? fill : "",
            $"<style:master-page style:name=\"Default\"{(onMaster ? " draw:style-name=\"bg\"" : "")}/>",
            common: "<draw:fill-image draw:name=\"dot\" xlink:href=\"Pictures/dot.png\"/>");

        byte[] pptx = Save(Presentation.Load(new MemoryStream(bytes)), PresentationFormat.Pptx);

        string part = onMaster ? "ppt/slideMasters/slideMaster1.xml" : "ppt/slides/slide1.xml";
        string id = (string)Part(pptx, part).Descendants(P + "bg").Single().Descendants(A + "blip").Single().Attribute(R + "embed")!;
        int slash = part.LastIndexOf('/');
        XDocument relationships = Part(pptx, part[..slash] + "/_rels" + part[slash..] + ".rels");
        XElement relationship = relationships.Root!.Elements().Single(e => (string?)e.Attribute("Id") == id);
        Assert.EndsWith(".png", (string)relationship.Attribute("Target")!, StringComparison.Ordinal);
    }

    [Fact]
    public void HugeColumnWidthsAreClamped()
    {
        string styles = "<style:style style:name=\"w\" style:family=\"table-column\"><style:table-column-properties style:column-width=\"1e300cm\"/></style:style>";
        Presentation deck = Load(TablePage("<table:table-column table:style-name=\"w\"/><table:table-column table:style-name=\"w\"/><table:table-column/><table:table-row><table:table-cell/></table:table-row>"), styles);

        Assert.Equal(3, deck.Slides[0].Shapes.OfType<GraphicFrame>().Single().Table!.Columns.Count);
    }

    [Fact]
    public void ACellWithoutAStyleTakesItsRowsOrColumnsDefault()
    {
        string styles = "<style:style style:name=\"red\" style:family=\"table-cell\"><style:table-cell-properties fo:background-color=\"#ff0000\"/></style:style>"
            + "<style:style style:name=\"blue\" style:family=\"table-cell\"><style:table-cell-properties fo:background-color=\"#0000ff\"/></style:style>";
        Presentation deck = Load(TablePage("<table:table-column table:default-cell-style-name=\"blue\"/><table:table-column table:default-cell-style-name=\"blue\"/>"
            + "<table:table-row table:default-cell-style-name=\"red\"><table:table-cell/><table:table-cell table:style-name=\"blue\"/></table:table-row>"
            + "<table:table-row><table:table-cell/><table:table-cell/></table:table-row>"), styles);

        SlideTable table = deck.Slides[0].Shapes.OfType<GraphicFrame>().Single().Table!;
        string Fill(int row, int column) => (string)table.Rows[row].Cells[column].Element.Element(A + "tcPr")!.Descendants(A + "srgbClr").Last().Attribute("val")!;
        Assert.Equal(["FF0000", "0000FF", "0000FF", "0000FF"], [Fill(0, 0), Fill(0, 1), Fill(1, 0), Fill(1, 1)]);
    }

    [Theory]
    [InlineData("M7000 5000h2500v4000h2501")]
    [InlineData("M0 0h2500v4000h2501")]
    public void AConnectorWithAPathKeepsItsPlace(string path)
    {
        Presentation deck = Load("<draw:page draw:master-page-name=\"Default\"><draw:connector svg:x1=\"7cm\" svg:y1=\"5cm\" svg:x2=\"12cm\" svg:y2=\"9cm\" "
            + $"svg:d=\"{path}\" svg:viewBox=\"0 0 5002 4001\"/></draw:page>");

        ShapeTransform transform = deck.Slides[0].Shapes[0].Transform!.Value;
        Assert.InRange(transform.X, 2519000, 2521000);
        Assert.InRange(transform.Y, 1799000, 1801000);
        Assert.InRange(transform.Width, 1799000, 1801000);
        Assert.InRange(transform.Height, 1439000, 1441000);
        Assert.NotNull(deck.Slides[0].Shapes[0].Element.Element(P + "spPr")!.Element(A + "noFill"));
    }

    [Theory]
    [InlineData("", 432000, -324000)]
    [InlineData("fo:margin-left=\"2cm\" fo:text-indent=\"-1cm\"", 720000, -360000)]
    public void AListLevelIndentIsAddedToTheShapeStylesMargin(string paragraph, long left, long indent)
    {
        string common = "<style:style style:name=\"standard\" style:family=\"graphic\"><style:paragraph-properties fo:margin-left=\"0cm\" fo:text-indent=\"0cm\"/></style:style>";
        string styles = (paragraph.Length == 0 ? "" : $"<style:style style:name=\"p\" style:family=\"paragraph\"><style:paragraph-properties {paragraph}/></style:style>")
            + "<text:list-style style:name=\"l\"><text:list-level-style-bullet text:level=\"1\" text:bullet-char=\"-\">"
            + "<style:list-level-properties text:space-before=\"0.3cm\" text:min-label-width=\"0.9cm\"/></text:list-level-style-bullet></text:list-style>";
        Presentation deck = Load(TextPage("<text:list text:style-name=\"l\"><text:list-item><text:p text:style-name=\"p\">x</text:p></text:list-item></text:list>", "draw:style-name=\"standard\""),
            styles, common: common);

        XElement pPr = TextShape(deck).Element.Descendants(A + "pPr").First();
        Assert.Equal(left, (long)pPr.Attribute("marL")!);
        Assert.Equal(indent, (long)pPr.Attribute("indent")!);
    }

    [Fact]
    public void AColourAndAFontOfARunReplaceTheStylesBelow()
    {
        string common = "<style:default-style style:family=\"graphic\"><style:text-properties style:use-window-font-color=\"true\"/></style:default-style>"
            + "<style:style style:name=\"standard\" style:family=\"graphic\"><style:text-properties style:font-name=\"Below\" fo:font-family=\"Below\" style:font-name-asian=\"Below\" style:font-family-asian=\"Below\"/></style:style>";
        string styles = "<style:style style:name=\"t\" style:family=\"text\"><style:text-properties fo:color=\"#ff0000\" style:font-name=\"Above\" style:font-name-asian=\"Above\"/></style:style>";
        Presentation deck = Load(TextPage("<text:p><text:span text:style-name=\"t\">x</text:span></text:p>", "draw:style-name=\"standard\""), styles, common: common);

        XElement rPr = TextShape(deck).Element.Descendants(A + "rPr").First();
        Assert.Equal("FF0000", (string?)rPr.Descendants(A + "srgbClr").Single().Attribute("val"));
        Assert.Equal("Above", (string?)rPr.Element(A + "latin")!.Attribute("typeface"));
        Assert.Equal("Above", (string?)rPr.Element(A + "ea")!.Attribute("typeface"));
    }

    [Fact]
    public void APlaceholderHoldingOnlyAnEquationIsNotEmpty()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleAndContent)!);
        AutoShape body = slide.Shapes.OfType<AutoShape>().Last();
        XNamespace a14 = "http://schemas.microsoft.com/office/drawing/2010/main", m = "http://schemas.openxmlformats.org/officeDocument/2006/math";
        XElement txBody = body.Element.Element(P + "txBody")!;
        txBody.Elements(A + "p").Remove();
        txBody.Add(new XElement(A + "p", new XElement(a14 + "m", new XElement(m + "oMathPara", new XElement(m + "oMath", new XElement(m + "r", new XElement(m + "t", "x=2"))))), new XElement(A + "endParaRPr")));

        XDocument content = Part(Save(deck, PresentationFormat.Odp), "content.xml");

        XElement frame = content.Descendants(Draw + "frame").Single(f => (string?)f.Attribute(PresentationNs + "class") == "outline");
        Assert.Equal("false", (string?)frame.Attribute(PresentationNs + "placeholder"));
        Assert.Contains("x=2", frame.Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("srcRect")]
    [InlineData("alphaModFix")]
    [InlineData("grayscl")]
    public void ACroppedOrAdjustedPictureInAShapeIsWrittenAsItShows(string change)
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        PictureShape picture = slide.Shapes.AddPicture(Png, new ShapeTransform(914400, 914400, 1828800, 1828800));
        picture.Element.Descendants(A + "prstGeom").Single().SetAttributeValue("prst", "ellipse");
        XElement blip = picture.Element.Descendants(A + "blip").Single();
        if (change == "srcRect")
        {
            blip.AddAfterSelf(new XElement(A + "srcRect", new XAttribute("l", 25000), new XAttribute("r", 25000)));
        }
        else
        {
            blip.Add(change == "grayscl" ? new XElement(A + "grayscl") : new XElement(A + "alphaModFix", new XAttribute("amt", 50000)));
        }

        XDocument content = Part(Save(deck, PresentationFormat.Odp), "content.xml");

        Assert.Empty(content.Descendants(Draw + "custom-shape"));
        Assert.Single(content.Descendants(Draw + "image"));
    }

    [Fact]
    public void TheCellsARowLacksAreWrittenOnce()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        XElement tbl = slide.Shapes.AddTable(1, 1, new ShapeTransform(914400, 914400, 5486400, 914400)).Table!.Element;
        XElement grid = tbl.Element(A + "tblGrid")!;
        grid.ReplaceNodes(Enumerable.Range(0, 200).Select(_ => new XElement(A + "gridCol", new XAttribute("w", 1000))));
        tbl.Elements(A + "tr").Remove();
        tbl.Add(Enumerable.Range(0, 200).Select(_ => new XElement(A + "tr", new XAttribute("h", 0))));
        Presentation reread = Presentation.Load(new MemoryStream(Save(deck, PresentationFormat.Pptx)));

        XDocument content = Part(Save(reread, PresentationFormat.Odp), "content.xml");

        Assert.Equal(200, content.Descendants(Table + "table-cell").Count());
    }

    private static string ChartPage() =>
        "<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"6in\" svg:height=\"4in\"><draw:object xlink:href=\"./Object 1\"/></draw:frame></draw:page>";

    private static string TextPage(string text, string style) =>
        $"<draw:page draw:master-page-name=\"Default\"><draw:frame {style} svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"2in\"><draw:text-box>{text}</draw:text-box></draw:frame></draw:page>";

    private static string TablePage(string table) =>
        $"<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"1in\"><table:table>{table}</table:table></draw:frame></draw:page>";

    private static AutoShape TextShape(Presentation deck) => deck.Slides[0].Shapes.OfType<AutoShape>().Single();

    private static string ChartObject(string chartClass, string series, string axes, string styles = "") =>
        $"<office:automatic-styles>{styles}</office:automatic-styles><office:body><office:chart><chart:chart chart:class=\"{chartClass}\"><chart:plot-area>"
        + "<chart:axis chart:dimension=\"x\" chart:name=\"primary-x\"/><chart:axis chart:dimension=\"y\" chart:name=\"primary-y\"/>" + axes + series
        + "</chart:plot-area><table:table table:name=\"local-table\"><table:table-rows>"
        + string.Concat(Enumerable.Repeat("<table:table-row><table:table-cell/><table:table-cell office:value-type=\"float\" office:value=\"1\"/><table:table-cell office:value-type=\"float\" office:value=\"2\"/></table:table-row>", 3))
        + "</table:table-rows></table:table></chart:chart></office:chart></office:body>";

    private static Presentation Load(string pages, string styles = "", string masterStyles = "", string masters = "<style:master-page style:name=\"Default\"/>",
        string common = "", (string Name, string Content)[]? objects = null, DocumentLimits? limits = null) =>
        Presentation.Load(new MemoryStream(Package(pages, styles, masterStyles, masters, common, objects)),
            limits is null ? null : new PresentationLoadOptions { Limits = limits });

    private static byte[] Package(string pages, string styles = "", string masterStyles = "", string masters = "<style:master-page style:name=\"Default\"/>",
        string common = "", (string Name, string Content)[]? objects = null)
    {
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text, CompressionLevel level = CompressionLevel.Fastest)
            {
                using Stream entry = zip.CreateEntry(name, level).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }

            Add("mimetype", OdpTests.MediaType, CompressionLevel.NoCompression);
            Add("content.xml", $"<office:document-content {OdpTests.Ns}><office:automatic-styles>{styles}</office:automatic-styles><office:body><office:presentation>{pages}</office:presentation></office:body></office:document-content>");
            Add("styles.xml", $"<office:document-styles {OdpTests.Ns}><office:styles>{common}</office:styles><office:automatic-styles>{masterStyles}</office:automatic-styles>"
                + $"<office:master-styles>{masters}</office:master-styles></office:document-styles>");
            using (Stream png = zip.CreateEntry("Pictures/dot.png").Open())
            {
                png.Write(Png);
            }

            foreach ((string name, string content) in objects ?? [])
            {
                Add(name + "/content.xml", $"<office:document-content {OdpTests.Ns}>{content}</office:document-content>");
            }

            Add("META-INF/manifest.xml", "<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" manifest:version=\"1.3\">"
                + $"<manifest:file-entry manifest:full-path=\"/\" manifest:media-type=\"{OdpTests.MediaType}\"/></manifest:manifest>");
        }

        return stream.ToArray();
    }

    private static Presentation Deck(Chart chart)
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        slide.Shapes.AddChart(chart, new ShapeTransform(914400, 914400, 6400800, 4114800));
        return deck;
    }

    private static List<XDocument> ChartParts(Presentation deck)
    {
        using ZipArchive zip = new(new MemoryStream(Save(deck, PresentationFormat.Pptx)));
        return [.. zip.Entries.Where(e => e.FullName.StartsWith("ppt/charts/chart", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal))
            .Select(e =>
            {
                using Stream stream = e.Open();
                return XDocument.Load(stream);
            })];
    }

    private static byte[] Save(Presentation deck, PresentationFormat format)
    {
        using MemoryStream saved = new();
        deck.Save(saved, new PresentationSaveOptions { Format = format });
        return saved.ToArray();
    }

    private static XDocument Part(byte[] package, string name)
    {
        using ZipArchive zip = new(new MemoryStream(package));
        using Stream stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream);
    }
}
