using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;

namespace Egap.Presentations.Tests;

/// <summary>
/// The ODP reader against hostile geometry (formulas, arcs), the chart schema of 3-D plots, and the text it gives against the
/// same deck as PPTX: bubble values, mathematical italic letters, automatic chart titles and the reading order.
/// </summary>
public sealed class OdpReviewTests
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    private static Presentation Load(string pages, params (string Name, string Content)[] objects) =>
        Presentation.Load(new MemoryStream(Package(pages, objects)));

    private static string Shape(string geometry) =>
        "<draw:page draw:master-page-name=\"Default\"><draw:custom-shape svg:x=\"1in\" svg:y=\"1in\" svg:width=\"2in\" svg:height=\"1in\">"
        + $"<text:p>Text</text:p>{geometry}</draw:custom-shape></draw:page>";

    [Theory]
    [InlineData("draw:text-areas=\"foo ?bad 0 0\"")]
    [InlineData("draw:text-areas=\"?f0 0 21600 21600\"")]
    [InlineData("draw:text-areas=\"?f1 0 21600 21600\"")]
    public void ATextAreaWhoseFormulasFailIsLeftOut(string areas)
    {
        // f0 does not parse, f1 names nothing: the shape keeps its path and its text takes the whole shape.
        Presentation deck = Load(Shape(
            $"<draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:enhanced-path=\"M 0 0 L 21600 0 21600 21600 0 21600 Z N\" {areas}>"
            + "<draw:equation draw:name=\"f0\" draw:formula=\"1+\"/><draw:equation draw:name=\"f1\" draw:formula=\"nothing\"/></draw:enhanced-geometry>"));

        AutoShape shape = Assert.IsType<AutoShape>(deck.Slides[0].Shapes[0]);
        Assert.Equal("Text", shape.TextBody!.Text);
    }

    [Fact]
    public void TooManyEquationsFallBackToThePreset()
    {
        StringBuilder equations = new();
        for (int i = 0; i < 10_002; i++)
        {
            equations.Append(CultureInfo.InvariantCulture, $"<draw:equation draw:name=\"f{i}\" draw:formula=\"1\"/>");
        }

        Presentation deck = Load(Shape(
            "<draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:type=\"rectangle\" draw:enhanced-path=\"M 0 0 L 21600 21600 N\" draw:text-areas=\"?f0 0 21600 21600\">"
            + equations + "</draw:enhanced-geometry>"));

        Assert.Equal("rect", Assert.IsType<AutoShape>(deck.Slides[0].Shapes[0]).PresetGeometry);
    }

    [Fact]
    public void AMillionSignsDoNotOverflowTheStack()
    {
        string signs = new('-', 1_000_000);
        Presentation deck = Load(Shape(
            "<draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:enhanced-path=\"M ?f0 0 L 21600 21600 N\">"
            + $"<draw:equation draw:name=\"f0\" draw:formula=\"{signs}1\"/><draw:equation draw:name=\"f1\" draw:formula=\"{signs}+-+-2\"/></draw:enhanced-geometry>"));

        Assert.Single(deck.Slides[0].Shapes);
    }

    [Fact]
    public void ChainedEquationsShareOneDepthBudget()
    {
        // 999 equations, each calling the next inside 60 parentheses: deep for a parser each, far deeper chained.
        StringBuilder equations = new();
        string open = new('(', 60), close = new(')', 60);
        for (int i = 0; i < 999; i++)
        {
            equations.Append(CultureInfo.InvariantCulture, $"<draw:equation draw:name=\"f{i}\" draw:formula=\"{open}?f{i + 1}+1{close}\"/>");
        }

        equations.Append("<draw:equation draw:name=\"f999\" draw:formula=\"1\"/>");
        Presentation deck = Load(Shape(
            "<draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:enhanced-path=\"M ?f0 0 L 21600 21600 N\">" + equations + "</draw:enhanced-geometry>"));

        Assert.Single(deck.Slides[0].Shapes);
    }

    [Theory]
    [InlineData("1e300")]
    [InlineData("1e15")]
    [InlineData("-1e300")]
    [InlineData("1e309")]
    public void AnArcOfAnyAngleEndsAtOnce(string angle)
    {
        Presentation deck = Load(Shape(
            $"<draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:enhanced-path=\"T 10800 10800 10800 10800 {angle} 0 Z N\"/>"));

        AutoShape shape = Assert.IsType<AutoShape>(deck.Slides[0].Shapes[0]);
        Assert.Null(shape.PresetGeometry);
    }

    [Theory]
    [InlineData("chart:bar", false, false)]
    [InlineData("chart:bar", true, false)]
    [InlineData("chart:bar", false, true)]
    [InlineData("chart:line", false, false)]
    [InlineData("chart:circle", false, false)]
    public void ThreeDPlotsHoldOnlyWhatTheSchemaAllows(string chartClass, bool stacked, bool percent)
    {
        string properties = $"chart:three-dimensional=\"true\" chart:stacked=\"{(stacked ? "true" : "false")}\" chart:percentage=\"{(percent ? "true" : "false")}\" chart:overlap=\"-20\"";
        string content = "<office:automatic-styles><style:style style:name=\"pa\" style:family=\"chart\">"
            + $"<style:chart-properties {properties} chart:angle-offset=\"45\"/></style:style></office:automatic-styles>"
            + $"<office:body><office:chart><chart:chart chart:class=\"{chartClass}\"><chart:plot-area chart:style-name=\"pa\" chart:data-source-has-labels=\"both\">"
            + "<chart:axis chart:dimension=\"x\" chart:name=\"primary-x\"><chart:categories table:cell-range-address=\"local-table.$A$2:.$A$3\"/></chart:axis>"
            + "<chart:axis chart:dimension=\"y\" chart:name=\"primary-y\"/>"
            + "<chart:series chart:values-cell-range-address=\"local-table.$B$2:.$B$3\" chart:label-cell-address=\"local-table.$B$1\"/>"
            + "<chart:series chart:values-cell-range-address=\"local-table.$C$2:.$C$3\" chart:label-cell-address=\"local-table.$C$1\"/></chart:plot-area>"
            + Table("<table:table-cell office:value-type=\"string\"><text:p>A</text:p></table:table-cell><table:table-cell office:value-type=\"float\" office:value=\"1\"/><table:table-cell office:value-type=\"float\" office:value=\"2\"/>",
                "<table:table-cell office:value-type=\"string\"><text:p>B</text:p></table:table-cell><table:table-cell office:value-type=\"float\" office:value=\"3\"/><table:table-cell office:value-type=\"float\" office:value=\"4\"/>")
            + "</chart:chart></office:chart></office:body>";
        Presentation deck = Load(ChartPage(), ("Object 1", content));

        XElement plot = Assert.Single(ChartParts(deck)).Root!.Element(C + "chart")!.Element(C + "plotArea")!.Elements().First(e => e.Name.LocalName.EndsWith("Chart", StringComparison.Ordinal));
        string[] order = chartClass switch
        {
            "chart:bar" => ["barDir", "grouping", "varyColors", "ser", "dLbls", "gapWidth", "gapDepth", "shape", "axId", "extLst"],
            "chart:line" => ["grouping", "varyColors", "ser", "dLbls", "dropLines", "gapDepth", "axId", "extLst"],
            _ => ["varyColors", "ser", "dLbls", "extLst"],
        };
        Assert.Equal(chartClass switch { "chart:bar" => "bar3DChart", "chart:line" => "line3DChart", _ => "pie3DChart" }, plot.Name.LocalName);

        // Each child is one the schema allows, in the schema's order.
        int last = -1;
        foreach (XElement child in plot.Elements())
        {
            int at = Array.IndexOf(order, child.Name.LocalName);
            Assert.True(at >= 0, $"{plot.Name.LocalName} may not hold c:{child.Name.LocalName}");
            Assert.True(at >= last, $"c:{child.Name.LocalName} is out of order in {plot.Name.LocalName}");
            last = at;
        }
    }

    [Fact]
    public void ABubbleSeriesTakesXFromItsFirstDomainAndYFromItsSecond()
    {
        string content = "<office:body><office:chart><chart:chart chart:class=\"chart:bubble\"><chart:plot-area>"
            + "<chart:axis chart:dimension=\"x\" chart:name=\"primary-x\"/><chart:axis chart:dimension=\"y\" chart:name=\"primary-y\"/>"
            + "<chart:series chart:values-cell-range-address=\"local-table.$D$2:.$D$3\" chart:label-cell-address=\"local-table.$D$1\">"
            + "<chart:domain table:cell-range-address=\"local-table.$B$2:.$B$3\"/><chart:domain table:cell-range-address=\"local-table.$C$2:.$C$3\"/></chart:series></chart:plot-area>"
            + Table("<table:table-cell/><table:table-cell office:value-type=\"float\" office:value=\"0.7\"/><table:table-cell office:value-type=\"float\" office:value=\"2.7\"/><table:table-cell office:value-type=\"float\" office:value=\"10\"/>",
                "<table:table-cell/><table:table-cell office:value-type=\"float\" office:value=\"1.8\"/><table:table-cell office:value-type=\"float\" office:value=\"3.2\"/><table:table-cell office:value-type=\"float\" office:value=\"4\"/>")
            + "</chart:chart></office:chart></office:body>";
        Presentation deck = Load(ChartPage(), ("Object 1", content));

        Chart chart = ((GraphicFrame)deck.Slides[0].Shapes[0]).Chart!;
        ChartSeries series = Assert.Single(chart.Series);
        Assert.Equal([0.7, 1.8], series.Categories.Numbers.Select(n => n ?? double.NaN));
        Assert.Equal([2.7, 3.2], series.Values.Numbers.Select(n => n ?? double.NaN));
    }

    [Fact]
    public void AMathematicalItalicLetterBecomesThePlainLetter()
    {
        // PowerPoint writes pi in its MathML as U+1D70B, mathematical italic small pi; its own equations hold plain pi.
        string pages = "<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"1in\"><draw:text-box><text:p>"
            + "<draw:frame text:anchor-type=\"as-char\" svg:width=\"1in\" svg:height=\"0.5in\"><draw:object><math:math><math:mi>\U0001D70B</math:mi><math:mi>r</math:mi><math:mi>\U0001D465</math:mi></math:math></draw:object></draw:frame>"
            + "</text:p></draw:text-box></draw:frame></draw:page>";
        Presentation deck = Load(pages);

        string text = deck.ToDocument().GetText();
        Assert.Contains("πrx", text, StringComparison.Ordinal);
        Assert.Equal(0x3C0, Odp.OdpReader.PlainOfItalic(0x1D70B));
        Assert.Equal('A', Odp.OdpReader.PlainOfItalic(0x1D434));
        Assert.Null(Odp.OdpReader.PlainOfItalic(0x1D455));
    }

    [Fact]
    public void AChartWithAnEmptyTitleShowsItsAutomaticTitleAsADocument()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add([1, 2], ["A", "B"], "North");
        chart.Plots[0].Series.Add([3, 4], ["A", "B"], "South");
        chart.HasTitle = true;
        slide.Shapes.AddChart(chart, ShapeTransform.FromPoints(10, 10, 300, 200));
        Assert.Contains("Chart Title", deck.ToDocument().GetText(), StringComparison.Ordinal);

        Chart single = Chart.Create(ChartType.Column);
        single.Plots[0].Series.Add([1, 2], ["A", "B"], "Only");
        single.HasTitle = true;
        Assert.Equal("Only", single.ShownTitle());
    }

    [Fact]
    public void ShapesAHairApartReadAsOneRow()
    {
        // As PowerPoint writes inches to five places, two shapes of one row can be a few EMUs apart in height.
        string pages = "<draw:page draw:master-page-name=\"Default\">"
            + "<draw:custom-shape svg:x=\"5in\" svg:y=\"3.05555in\" svg:width=\"2in\" svg:height=\"1in\"><text:p>Second</text:p><draw:enhanced-geometry draw:type=\"rectangle\"/></draw:custom-shape>"
            + "<draw:custom-shape svg:x=\"1in\" svg:y=\"3.05556in\" svg:width=\"2in\" svg:height=\"1in\"><text:p>First</text:p><draw:enhanced-geometry draw:type=\"rectangle\"/></draw:custom-shape>"
            + "</draw:page>";
        string text = Load(pages).ToDocument().GetText();
        Assert.True(text.IndexOf("First", StringComparison.Ordinal) < text.IndexOf("Second", StringComparison.Ordinal), text);
    }

    [Theory]
    [InlineData("scale(-1 1)", "", true, 0)]
    [InlineData("scale(1 -1)", "", true, 180)]
    [InlineData("scale(-1 -1)", "", false, 180)]
    [InlineData("rotate(0.5235987756)", "", false, 330)]
    [InlineData("scale(-1 1) rotate(0.5235987756)", "", true, 330)]
    [InlineData("rotate(0.5235987756) scale(-1 1)", "", true, 30)]
    [InlineData("scale(1 -1) rotate(1.5707963268)", "", true, 90)]
    [InlineData("scale(-1 1)", " draw:mirror-horizontal=\"true\"", false, 0)]
    [InlineData("scale(1 -1)", " draw:mirror-horizontal=\"true\"", false, 180)]
    public void AMirroringTransformRotatesAfterItsFlip(string transform, string mirror, bool flipH, double rotation)
    {
        // DrawingML flips a shape first and then turns it, so a mirror in draw:transform is a flipH and the rest a rotation.
        string pages = "<draw:page draw:master-page-name=\"Default\">"
            + $"<draw:custom-shape svg:x=\"1in\" svg:y=\"1in\" svg:width=\"2in\" svg:height=\"1in\" draw:transform=\"{transform} translate(4in 3in)\">"
            + $"<text:p>Text</text:p><draw:enhanced-geometry draw:type=\"rectangle\"{mirror}/></draw:custom-shape></draw:page>";
        ShapeTransform shape = Load(pages).Slides[0].Shapes[0].Transform!.Value;
        Assert.Equal(flipH, shape.FlipHorizontal);
        Assert.False(shape.FlipVertical);
        Assert.Equal(rotation, shape.Rotation, 3);
    }

    [Fact]
    public void AWideRowOverManyEmptyRowsIsPastTheLimit()
    {
        // 2,000 cells in one row and 2,000 empty rows pad to four million cells from four thousand elements.
        StringBuilder table = new("<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"1in\"><table:table><table:table-row>");
        table.Insert(table.Length, "<table:table-cell/>", 2000).Append("</table:table-row>").Insert(table.Length, "<table:table-row/>", 2000);
        table.Append("</table:table></draw:frame></draw:page>");
        Assert.Throws<DocumentLimitException>(() => Load(table.ToString()));
    }

    [Fact]
    public void OverlappingSpansCoverEachCellOnce()
    {
        // Every cell of a 40 by 40 table spans to the far corner; only the first span counts, so the table loads at once.
        string row = string.Concat(Enumerable.Repeat("<table:table-cell table:number-columns-spanned=\"40\" table:number-rows-spanned=\"40\"><text:p>x</text:p></table:table-cell>", 40));
        string pages = "<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"1in\"><table:table>"
            + string.Concat(Enumerable.Repeat($"<table:table-row>{row}</table:table-row>", 40)) + "</table:table></draw:frame></draw:page>";
        GraphicFrame frame = Assert.IsType<GraphicFrame>(Load(pages).Slides[0].Shapes[0]);
        Assert.Equal(GraphicFrameKind.Table, frame.Kind);
    }

    private static string ChartPage() =>
        "<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"6in\" svg:height=\"4in\"><draw:object xlink:href=\"./Object 1\"/></draw:frame></draw:page>";

    private static string Table(params string[] rows) =>
        "<table:table table:name=\"local-table\"><table:table-header-rows><table:table-row><table:table-cell/>"
        + "<table:table-cell office:value-type=\"string\"><text:p>S1</text:p></table:table-cell><table:table-cell office:value-type=\"string\"><text:p>S2</text:p></table:table-cell>"
        + "<table:table-cell office:value-type=\"string\"><text:p>S3</text:p></table:table-cell></table:table-row></table:table-header-rows>"
        + string.Concat(rows.Select(r => $"<table:table-row>{r}</table:table-row>")) + "</table:table>";

    private static List<XDocument> ChartParts(Presentation deck)
    {
        using MemoryStream saved = new();
        deck.Save(saved, new PresentationSaveOptions { Format = PresentationFormat.Pptx });
        using ZipArchive zip = new(new MemoryStream(saved.ToArray()));
        return [.. zip.Entries.Where(e => e.FullName.StartsWith("ppt/charts/chart", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal))
            .Select(e =>
            {
                using Stream stream = e.Open();
                return XDocument.Load(stream);
            })];
    }

    [Fact]
    public void AConnectorWhosePathClosesFirstStillLoads()
    {
        Presentation deck = Load("<draw:page draw:master-page-name=\"Default\"><draw:connector svg:d=\"Z M 0 0 L 100 100\"/></draw:page>");

        Assert.Single(deck.Slides[0].Shapes);
    }

    [Theory]
    [InlineData("M0 0a5 5 0 01.5.5")]
    [InlineData("M0 0a5 5 0 00.5.5")]
    public void AnArcsFlagsRunTogetherWithADecimalAreRead(string data)
    {
        (double Left, double Top, double Right, double Bottom, double StartX, double StartY)? bounds = Egap.Presentations.Odp.OdpGeometry.PathBounds(data);

        Assert.NotNull(bounds);
        Assert.True(bounds.Value.Right > 0.499 && bounds.Value.Bottom > 0.499, $"{bounds}");
    }

    [Fact]
    public void ATableOfManyRepeatedRowsIsStoppedAsItIsRead()
    {
        string rows = string.Concat(Enumerable.Repeat("<table:table-row table:number-rows-repeated=\"1000\"/>", 5000));
        byte[] package = Package($"<draw:page draw:master-page-name=\"Default\"><draw:frame svg:width=\"4in\" svg:height=\"1in\"><table:table>{rows}</table:table></draw:frame></draw:page>", []);
        PresentationLoadOptions options = new() { Limits = new Egap.Documents.DocumentLimits { MaxEntries = 100 } };
        long before = GC.GetAllocatedBytesForCurrentThread();

        Assert.Throws<Egap.Documents.DocumentLimitException>(() => Presentation.Load(new MemoryStream(package), options));

        // The repeats listed first would take some 80 MB.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20_000_000);
    }

    private static byte[] Package(string pages, (string Name, string Content)[] objects)
    {
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text, CompressionLevel level = CompressionLevel.Optimal)
            {
                using Stream entry = zip.CreateEntry(name, level).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }

            Add("mimetype", OdpTests.MediaType, CompressionLevel.NoCompression);
            Add("content.xml", $"<office:document-content {OdpTests.Ns}><office:body><office:presentation>{pages}</office:presentation></office:body></office:document-content>");
            Add("styles.xml", $"<office:document-styles {OdpTests.Ns}>{OdpTests.Styles}</office:document-styles>");
            StringBuilder manifest = new("<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" manifest:version=\"1.3\">"
                + $"<manifest:file-entry manifest:full-path=\"/\" manifest:media-type=\"{OdpTests.MediaType}\"/>");
            foreach ((string name, string content) in objects)
            {
                Add(name + "/content.xml", $"<office:document-content {OdpTests.Ns}>{content}</office:document-content>");
                manifest.Append(CultureInfo.InvariantCulture, $"<manifest:file-entry manifest:full-path=\"{name}/\" manifest:media-type=\"application/vnd.oasis.opendocument.chart\"/>");
            }

            Add("META-INF/manifest.xml", manifest + "</manifest:manifest>");
        }

        return stream.ToArray();
    }
}
