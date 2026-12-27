using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egami.Formats.Png;

using Egap.Documents;
using Egap.Documents.Charts;

namespace Egap.Presentations.Tests;

/// <summary>What the ODP reader keeps of text, links, pictures, tables, fills, geometry, charts and properties.</summary>
public sealed class OdpReadingDetailTests
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    private const string Namespaces =
        "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" "
        + "xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" "
        + "xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" "
        + "xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:meta=\"urn:oasis:names:tc:opendocument:xmlns:meta:1.0\" "
        + "xmlns:number=\"urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0\" xmlns:presentation=\"urn:oasis:names:tc:opendocument:xmlns:presentation:1.0\" "
        + "xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\" xmlns:chart=\"urn:oasis:names:tc:opendocument:xmlns:chart:1.0\" "
        + "xmlns:script=\"urn:oasis:names:tc:opendocument:xmlns:script:1.0\" xmlns:loext=\"urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0\"";

    /// <summary>A flat presentation of the pages given, with its styles.</summary>
    private static Presentation Load(string pages, string automatic = "", string styles = "", string meta = "", string layers = "", PresentationLoadOptions? options = null)
    {
        string xml = $"<office:document {Namespaces} office:version=\"1.3\" office:mimetype=\"application/vnd.oasis.opendocument.presentation\">"
            + $"<office:meta>{meta}</office:meta><office:styles>{styles}</office:styles><office:automatic-styles>{automatic}</office:automatic-styles>"
            + $"<office:master-styles>{layers}<style:master-page style:name=\"Default\"/></office:master-styles>"
            + $"<office:body><office:presentation>{pages}</office:presentation></office:body></office:document>";
        return Presentation.Load(new MemoryStream(Encoding.UTF8.GetBytes(xml)), options ?? new PresentationLoadOptions());
    }

    private static string Page(string shapes, string name = "page1") => $"<draw:page draw:name=\"{name}\" draw:master-page-name=\"Default\">{shapes}</draw:page>";

    private static string Box(string content) =>
        $"<draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"5in\" svg:height=\"2in\"><draw:text-box>{content}</draw:text-box></draw:frame>";

    private static List<XElement> Paragraphs(Presentation deck) => [.. ((AutoShape)deck.Slides[0].Shapes[0]).Element.Descendants(A + "p")];

    private static string TextOf(XElement paragraph) => string.Concat(paragraph.Descendants(A + "t").Select(t => t.Value));

    [Fact]
    public void AVeryLargeEntryLimitStillLoads()
    {
        var limits = new DocumentLimits { MaxEntries = int.MaxValue };
        Presentation deck = Load(Page(Box("<text:p>Text</text:p>")), options: new PresentationLoadOptions { Limits = limits });

        Assert.Single(deck.Slides);
    }

    [Fact]
    public void AListItemsStartValueNumbersIt()
    {
        const string List = "<text:list-style style:name=\"L1\"><text:list-level-style-number text:level=\"1\" style:num-format=\"1\" style:num-suffix=\".\"/></text:list-style>";
        Presentation deck = Load(Page(Box(
            "<text:list text:style-name=\"L1\"><text:list-item text:start-value=\"5\"><text:p>five</text:p></text:list-item>"
            + "<text:list-item><text:p>six</text:p></text:list-item><text:list-item text:start-value=\"10\"><text:p>ten</text:p></text:list-item></text:list>")), List);

        Assert.Equal(["5", "5", "10"], Paragraphs(deck).Select(p => (string?)p.Descendants(A + "buAutoNum").Single().Attribute("startAt")));
    }

    [Theory]
    [InlineData("0.5cm", null)]
    [InlineData("1in", "7200")]
    public void AMinimumLineHeightAppliesOnlyAboveTheTextsOwn(string least, string? points)
    {
        string automatic = $"<style:style style:name=\"P1\" style:family=\"paragraph\"><style:paragraph-properties style:line-height-at-least=\"{least}\"/>"
            + "<style:text-properties fo:font-size=\"40pt\"/></style:style>";
        Presentation deck = Load(Page(Box("<text:p text:style-name=\"P1\">Tall</text:p>")), automatic);

        Assert.Equal(points, (string?)Paragraphs(deck)[0].Descendants(A + "spcPts").SingleOrDefault()?.Attribute("val"));
    }

    [Fact]
    public void NotesAndPicturesInALineAreNotItsText()
    {
        Presentation deck = Load(Page(Box(
            "<text:p>Hi<office:annotation><dc:creator>Ann</dc:creator><dc:date>2024-01-01T00:00:00</dc:date><text:p>note</text:p></office:annotation>"
            + "<draw:frame svg:width=\"1in\" svg:height=\"1in\"><draw:image><office:binary-data>iVBORw0KGgo=</office:binary-data></draw:image><svg:desc>alt</svg:desc></draw:frame>"
            + "<office:annotation-end/>!</text:p>")));

        Assert.Equal("Hi!", TextOf(Paragraphs(deck)[0]));
    }

    [Theory]
    [InlineData("one <text:span> two</text:span> ", "one two")]
    [InlineData("\n  <text:span>a </text:span>\n  <text:span> b</text:span>\n", "a b")]
    [InlineData("<text:span>kept<text:s/></text:span> ", "kept ")]
    [InlineData("a <text:s/> b", "a   b")]
    public void WhiteSpaceCollapsesAcrossTheWholeParagraph(string content, string expected)
    {
        Presentation deck = Load(Page(Box($"<text:p>{content}</text:p>")));

        Assert.Equal(expected, TextOf(Paragraphs(deck)[0]));
    }

    [Fact]
    public void TextOpacityUnderlineColorAndShadowAreRead()
    {
        const string Automatic = "<style:style style:name=\"T1\" style:family=\"text\"><style:text-properties fo:color=\"#000080\" loext:opacity=\"30%\" "
            + "style:text-underline-style=\"solid\" style:text-underline-color=\"#ff0000\" fo:text-shadow=\"2pt 0pt\"/></style:style>";
        Presentation deck = Load(Page(Box("<text:p><text:span text:style-name=\"T1\">x</text:span></text:p>")), Automatic);

        XElement run = Paragraphs(deck)[0].Descendants(A + "rPr").Single();
        Assert.Equal("30000", (string?)run.Element(A + "solidFill")!.Descendants(A + "alpha").Single().Attribute("val"));
        Assert.Equal("FF0000", (string?)run.Element(A + "uFill")?.Descendants(A + "srgbClr").Single().Attribute("val"));
        Assert.Equal("25400", (string?)run.Element(A + "effectLst")?.Element(A + "outerShdw")?.Attribute("dist"));
    }

    [Fact]
    public void TabStopsCountFromTheParagraphsMargin()
    {
        const string Automatic = "<style:style style:name=\"P1\" style:family=\"paragraph\"><style:paragraph-properties fo:margin-left=\"1in\">"
            + "<style:tab-stops><style:tab-stop style:position=\"2in\"/></style:tab-stops></style:paragraph-properties></style:style>";
        Presentation deck = Load(Page(Box("<text:p text:style-name=\"P1\">a<text:tab/>b</text:p>")), Automatic);

        Assert.Equal("2743200", (string?)Paragraphs(deck)[0].Descendants(A + "tab").Single().Attribute("pos"));
    }

    [Theory]
    [InlineData("1cm", "3cm", "9cm", "3cm", "line")]
    [InlineData("1cm", "5cm", "9cm", "1cm", "lineInv")]
    public void TextOnALineIsKept(string x1, string y1, string x2, string y2, string preset)
    {
        Presentation deck = Load(Page($"<draw:line svg:x1=\"{x1}\" svg:y1=\"{y1}\" svg:x2=\"{x2}\" svg:y2=\"{y2}\"><text:p>5 m</text:p></draw:line>"));

        AutoShape line = Assert.IsType<AutoShape>(deck.Slides[0].Shapes[0]);
        Assert.Equal("5 m", line.TextBody?.Text);
        Assert.Equal(preset, line.PresetGeometry);
    }

    [Fact]
    public void LinksToAPageBecomeSlideJumps()
    {
        const string Rect = "<draw:rect svg:x=\"1in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"1in\"/>";
        Presentation deck = Load(
            Page($"<draw:a xlink:href=\"#page2\">{Rect}</draw:a>"
                + Box("<text:p><text:a xlink:href=\"#page2\">go</text:a></text:p>")
                + "<draw:rect svg:x=\"3in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"1in\"><office:event-listeners>"
                + "<presentation:event-listener script:event-name=\"dom:click\" presentation:action=\"show\" xlink:href=\"#page2\"/></office:event-listeners></draw:rect>")
            + Page("", "page2"));

        Slide first = deck.Slides[0];
        List<XElement> links = [.. first.Xml.Root.Descendants(A + "hlinkClick")];
        Assert.Equal(3, links.Count);
        Assert.All(links, link =>
        {
            Assert.Equal("ppaction://hlinksldjump", (string?)link.Attribute("action"));
            var relationship = deck.Package.Relationship(first.PartName, (string)link.Attribute(R + "id")!)!;
            Assert.False(relationship.External);
            Assert.Equal(deck.Slides[1].PartName, deck.Package.Target(first.PartName, relationship.Id)!.Name);
        });
    }

    [Fact]
    public void ACropIsMeasuredAtThePicturesOwnResolution()
    {
        // 300 by 200 pixels at 300 an inch: one inch wide, so half an inch off the left is half the picture.
        string picture = Convert.ToBase64String(Picture(300, 200, perInch: 300));
        const string Automatic = "<style:style style:name=\"G1\" style:family=\"graphic\"><style:graphic-properties fo:clip=\"rect(0in, 0in, 0in, 0.5in)\"/></style:style>";
        Presentation deck = Load(Page(
            $"<draw:frame draw:style-name=\"G1\" svg:x=\"1in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"1in\"><draw:image><office:binary-data>{picture}</office:binary-data></draw:image></draw:frame>"), Automatic);

        XElement crop = deck.Slides[0].Xml.Root.Descendants(A + "srcRect").Single();
        Assert.InRange((int)crop.Attribute("l")!, 49900, 50100);
    }

    [Fact]
    public void ARepeatedTableRowIsReadEachTime()
    {
        Presentation deck = Load(Page(
            "<draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"2in\" svg:height=\"2in\"><table:table><table:table-column/>"
            + "<table:table-row table:number-rows-repeated=\"3\"><table:table-cell><text:p>same</text:p></table:table-cell></table:table-row></table:table></draw:frame>"));

        List<XElement> rows = [.. deck.Slides[0].Xml.Root.Descendants(A + "tr")];
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Equal("same", TextOf(row)));
    }

    [Fact]
    public void ACellsGraphicPropertiesAndParagraphBordersAreRead()
    {
        const string Automatic = "<style:style style:name=\"ce1\" style:family=\"table-cell\"><loext:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#4f81bd\" "
            + "fo:padding-left=\"0.5in\" draw:textarea-vertical-align=\"middle\"/><style:paragraph-properties fo:border=\"1pt solid #ff0000\"/></style:style>";
        Presentation deck = Load(Page(
            "<draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"2in\" svg:height=\"1in\"><table:table><table:table-column/>"
            + "<table:table-row><table:table-cell table:style-name=\"ce1\"><text:p>x</text:p></table:table-cell></table:table-row></table:table></draw:frame>"), Automatic);

        XElement cell = deck.Slides[0].Xml.Root.Descendants(A + "tcPr").Single();
        Assert.Equal("4F81BD", (string?)cell.Element(A + "solidFill")?.Element(A + "srgbClr")?.Attribute("val"));
        Assert.Equal("457200", (string?)cell.Attribute("marL"));
        Assert.Equal("ctr", (string?)cell.Attribute("anchor"));
        Assert.Equal("FF0000", (string?)cell.Element(A + "lnL")?.Descendants(A + "srgbClr").Single().Attribute("val"));
    }

    [Theory]
    [InlineData("solid")]
    [InlineData("gradient")]
    public void AnOpacityGradientFadesTheFill(string fill)
    {
        const string Styles = "<draw:opacity draw:name=\"Fade\" draw:style=\"linear\" draw:start=\"100%\" draw:end=\"20%\" draw:angle=\"0\"/>"
            + "<draw:gradient draw:name=\"Two\" draw:style=\"linear\" draw:start-color=\"#ff0000\" draw:end-color=\"#0000ff\" draw:angle=\"0\"/>";
        string automatic = $"<style:style style:name=\"G1\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"{fill}\" draw:fill-color=\"#00ff00\" "
            + "draw:fill-gradient-name=\"Two\" draw:opacity-name=\"Fade\"/></style:style>";
        Presentation deck = Load(Page("<draw:rect draw:style-name=\"G1\" svg:x=\"1in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"1in\"/>"), automatic, Styles);

        List<XElement> stops = [.. deck.Slides[0].Xml.Root.Descendants(A + "gs")];
        Assert.True(stops.Count >= 2);
        Assert.Null(stops[0].Descendants(A + "alpha").SingleOrDefault());
        Assert.Equal("20000", (string?)stops[^1].Descendants(A + "alpha").Single().Attribute("val"));
    }

    [Fact]
    public void ATileSizeGivenAsALengthSizesTheTile()
    {
        // 96 by 96 pixels, an inch at 96 a pixel: a half inch tile is half the picture's size.
        string picture = Convert.ToBase64String(Picture(96, 96, perInch: null));
        string styles = $"<draw:fill-image draw:name=\"Tile\"><office:binary-data>{picture}</office:binary-data></draw:fill-image>";
        const string Automatic = "<style:style style:name=\"G1\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"bitmap\" draw:fill-image-name=\"Tile\" "
            + "style:repeat=\"repeat\" draw:fill-image-width=\"0.5in\" draw:fill-image-height=\"0.25in\"/></style:style>";
        Presentation deck = Load(Page("<draw:rect draw:style-name=\"G1\" svg:x=\"1in\" svg:y=\"1in\" svg:width=\"2in\" svg:height=\"2in\"/>"), Automatic, styles);

        XElement fill = deck.Slides[0].Xml.Root.Descendants(A + "blipFill").Single();
        XElement tile = fill.Element(A + "tile")!;
        Assert.Equal("96", (string?)fill.Attribute("dpi"));
        Assert.Equal("50000", (string?)tile.Attribute("sx"));
        Assert.Equal("25000", (string?)tile.Attribute("sy"));
    }

    [Theory]
    [InlineData("10cm", "0cm", "0 0 10000 0", "0,0 5000,0 10000,0", "w", "100000")]
    [InlineData("0cm", "10cm", "0 0 0 10000", "0,0 0,5000 0,10000", "h", "100000")]
    public void AFlatPolylineKeepsItsLength(string width, string height, string viewBox, string points, string side, string expected)
    {
        Presentation deck = Load(Page(
            $"<draw:polyline svg:x=\"1in\" svg:y=\"1in\" svg:width=\"{width}\" svg:height=\"{height}\" svg:viewBox=\"{viewBox}\" draw:points=\"{points}\"/>"));

        Assert.Equal(expected, (string?)deck.Slides[0].Xml.Root.Descendants(A + "path").Single().Attribute(side));
    }

    [Theory]
    [InlineData("M0 0 a10 10 0 0110 10z")]
    [InlineData("M0 0a10 10 0 01 10 10z")]
    [InlineData("M0 0 A10 10 0 0,1 10,10 z")]
    public void ArcFlagsNeedNoSeparators(string data)
    {
        Presentation deck = Load(Page(
            $"<draw:path svg:x=\"1in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"1in\" svg:viewBox=\"0 0 10 10\" svg:d=\"{data}\"/>"));

        XElement end = deck.Slides[0].Xml.Root.Descendants(A + "cubicBezTo").Last().Elements(A + "pt").Last();
        Assert.Equal((100000L, 100000L), ((long)end.Attribute("x")!, (long)end.Attribute("y")!));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task APathWithANumberAfterAClosingCommandIsLeftUnread()
    {
        Task<bool> read = Task.Run(() => Egap.Presentations.Odp.OdpGeometry.PathBounds("Z 5") is null, TestContext.Current.CancellationToken);

        // A time limit, so that a path never finished fails the test and does not hang the run.
        Assert.True(await read.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("<number:currency-symbol number:language=\"en\" number:country=\"US\">$</number:currency-symbol>", "$#,##0")]
    [InlineData("<number:currency-symbol>\u20ac</number:currency-symbol>", "\"\u20ac\"#,##0")]
    public void AnAxisKeepsItsCurrencySymbol(string symbol, string expected)
    {
        string styles = $"<number:currency-style style:name=\"N1\">{symbol}<number:number number:decimal-places=\"0\" number:min-integer-digits=\"1\" number:grouping=\"true\"/></number:currency-style>"
            + "<style:style style:name=\"ax\" style:family=\"chart\" style:data-style-name=\"N1\"/>";
        string content = "<chart:plot-area><chart:axis chart:dimension=\"x\"/><chart:axis chart:dimension=\"y\" chart:style-name=\"ax\"/><chart:series/></chart:plot-area>"
            + "<table:table><table:table-rows><table:table-row><table:table-cell office:value-type=\"float\" office:value=\"1000\"/></table:table-row></table:table-rows></table:table>";

        Presentation deck = Load(Page(Chart(content, "chart:bar", styles)));

        Assert.Contains(deck.Charts().Single().Descendants(C + "numFmt"), f => (string?)f.Attribute("formatCode") == expected);
    }

    [Theory]
    [InlineData(false, "s s s")]
    [InlineData(true, "s s s s")]
    [InlineData(false, "s S s")]
    [InlineData(true, "s s S S")]
    [InlineData(false, "S S S")]
    [InlineData(false, "b S S S")]
    [InlineData(false, "s c s s")]
    [InlineData(true, "s s c s s")]
    [InlineData(false, "s l s s")]
    public void AStockChartStaysAStockChart(bool candles, string columns)
    {
        // A series a column: s a stock series and S one on the second axis, b bars (volume), l a line, c a circle.
        string[] kinds = columns.Split(' ');
        XElement stock = Stock(candles, kinds, out XElement chart);

        // CT_StockChart (ECMA-376 Part 1) takes these and no others, with three or four series.
        Assert.Subset(
            new HashSet<string>(["ser", "dLbls", "dropLines", "hiLowLines", "upDownBars", "axId", "extLst"]),
            stock.Elements().Select(e => e.Name.LocalName).ToHashSet());
        Assert.Equal(kinds.Count(k => k is "s" or "S"), stock.Elements(C + "ser").Count());
        Assert.Equal(2, stock.Elements(C + "axId").Count());
        Assert.NotNull(stock.Element(C + "hiLowLines"));
        Assert.Equal(candles, stock.Element(C + "upDownBars") is not null);

        // Each series keeps a place of its own, and high stands before low.
        List<string> order = [.. chart.Descendants(C + "order").Select(o => (string)o.Attribute("val")!)];
        Assert.Equal(order.Count, order.Distinct().Count());
        Assert.Equal(kinds.Length, order.Count);
        List<int> values = [.. stock.Elements(C + "ser").Select(s => int.Parse(s.Element(C + "val")!.Descendants(C + "v").First().Value, CultureInfo.InvariantCulture))];
        int low = values.Count - 3;
        Assert.True(values[low] > values[low + 1]);
    }

    private static XElement Stock(bool candles, string[] kinds, out XElement chart)
    {
        string automatic = "<style:style style:name=\"plot\" style:family=\"chart\"><style:chart-properties "
            + $"chart:japanese-candle-stick=\"{(candles ? "true" : "false")}\"/></style:style>";

        // ODF's order: (open,) low, high, close. The values name the columns: 1 is the first.
        StringBuilder series = new("<chart:axis chart:dimension=\"y\" chart:name=\"primary-y\"/><chart:axis chart:dimension=\"y\" chart:name=\"secondary-y\"/>");
        for (int i = 0; i < kinds.Length; i++)
        {
            char column = (char)('B' + i);
            string own = kinds[i] switch { "b" => " chart:class=\"chart:bar\"", "l" => " chart:class=\"chart:line\"", "c" => " chart:class=\"chart:circle\"", _ => "" };
            string axis = kinds[i] == "S" ? " chart:attached-axis=\"secondary-y\"" : "";
            series.Append(CultureInfo.InvariantCulture, $"<chart:series{own}{axis} chart:values-cell-range-address=\"local-table.${column}$2:.${column}$3\"/>");
        }

        string row = "<table:table-row><table:table-cell/>" + string.Concat(Enumerable.Range(1, kinds.Length).Select(i => $"<table:table-cell office:value-type=\"float\" office:value=\"{i}\"/>")) + "</table:table-row>";
        Presentation deck = Load(Page(Chart($"<chart:plot-area chart:style-name=\"plot\">{series}</chart:plot-area>"
            + $"<table:table table:name=\"local-table\"><table:table-header-rows>{row}</table:table-header-rows><table:table-rows>{row}{row}</table:table-rows></table:table>", "chart:stock", automatic)));

        chart = deck.Charts().Single();
        return chart.Descendants(C + "stockChart").Single();
    }

    [Fact]
    public void ASeriesKeepsItsPointsPastFourThousand()
    {
        StringBuilder rows = new();
        for (int i = 1; i <= 5000; i++)
        {
            rows.Append(CultureInfo.InvariantCulture, $"<table:table-row><table:table-cell/><table:table-cell office:value-type=\"float\" office:value=\"{i}\"/></table:table-row>");
        }

        Presentation deck = Load(Page(Chart(
            "<chart:plot-area><chart:series chart:values-cell-range-address=\"local-table.$B$2:.$B$5001\"/></chart:plot-area>"
            + "<table:table table:name=\"local-table\"><table:table-header-rows><table:table-row><table:table-cell/><table:table-cell/></table:table-row></table:table-header-rows>"
            + $"<table:table-rows>{rows}</table:table-rows></table:table>", "chart:line")));

        XElement values = deck.Charts().Single().Descendants(C + "val").Single();
        Assert.Equal("5000", (string?)values.Descendants(C + "ptCount").Single().Attribute("val"));
        Assert.Equal("5000", values.Descendants(C + "v").Last().Value);
    }

    [Fact]
    public void CustomPropertiesAndTheCategoryAreRead()
    {
        Presentation deck = Load(Page(""), meta:
            "<meta:user-defined meta:name=\"Project\">X</meta:user-defined><meta:user-defined meta:name=\"Count\" meta:value-type=\"float\">4</meta:user-defined>"
            + "<meta:user-defined meta:name=\"Done\" meta:value-type=\"boolean\">true</meta:user-defined><meta:user-defined meta:name=\"Category\">Plans</meta:user-defined>");

        Assert.Equal(["Project", "Count", "Done"], deck.Properties.CustomNames);
        Assert.Equal("X", deck.Properties.GetCustom("Project"));
        Assert.Equal("4", deck.Properties.GetCustom("Count"));
        Assert.Equal("true", deck.Properties.GetCustom("Done"));
        Assert.Equal("Plans", deck.Properties.Category);
    }

    [Fact]
    public void AShapeOnAnUnshownLayerIsHidden()
    {
        Presentation deck = Load(
            Page("<draw:rect draw:layer=\"Invisible\" svg:x=\"1in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"1in\"/>"),
            layers: "<draw:layer-set><draw:layer draw:name=\"Invisible\" draw:display=\"none\"/></draw:layer-set>");

        Assert.True(deck.Slides[0].Shapes[0].Hidden);
    }

    [Fact]
    public void CategoryColumnsAreReadAsLevels()
    {
        const string CellText = "<table:table-cell office:value-type=\"string\"><text:p>{0}</text:p></table:table-cell>";
        static string Row(string outer, string inner, int value) => "<table:table-row>" + string.Format(CultureInfo.InvariantCulture, CellText, outer)
            + string.Format(CultureInfo.InvariantCulture, CellText, inner) + $"<table:table-cell office:value-type=\"float\" office:value=\"{value}\"/></table:table-row>";
        Presentation deck = Load(Page(Chart("<chart:plot-area><chart:axis chart:dimension=\"x\"><chart:categories table:cell-range-address=\"local-table.$A$2:.$B$3\"/></chart:axis>"
            + "<chart:series chart:values-cell-range-address=\"local-table.$C$2:.$C$3\"/></chart:plot-area><table:table table:name=\"local-table\">"
            + $"<table:table-header-rows><table:table-row/></table:table-header-rows><table:table-rows>{Row("2023", "Q1", 1)}{Row("", "Q2", 2)}</table:table-rows></table:table>", "chart:bar")));

        XElement cache = deck.Charts().Single().Descendants(C + "multiLvlStrCache").Single();

        Assert.Equal(["Q1Q2", "2023"], cache.Elements(C + "lvl").Select(l => l.Value));
    }

    private static string Chart(string content, string kind, string styles = "") =>
        "<draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"3in\"><draw:object><office:document office:mimetype=\"application/vnd.oasis.opendocument.chart\">"
        + $"<office:automatic-styles>{styles}</office:automatic-styles><office:body><office:chart><chart:chart chart:class=\"{kind}\">{content}</chart:chart></office:chart></office:body></office:document></draw:object></draw:frame>";

    /// <summary>A white PNG, with a resolution when one is given.</summary>
    internal static byte[] Picture(int width, int height, int? perInch)
    {
        using MemoryStream stream = new();
        using (var raster = Egami.Raster.Create(width, height, new Egami.Pixels.Rgba8(255, 255, 255, 255)))
        {
            Egami.Raster<Egami.Pixels.Rgba8> picture = raster;
            picture.Save(stream, PngFormat.Info);
        }

        byte[] png = stream.ToArray();
        if (perInch is not { } resolution)
        {
            return png;
        }

        // A pHYs chunk (pixels a metre) after the header, which ends 33 bytes in.
        byte[] chunk = new byte[21];
        BinaryPrimitives.WriteInt32BigEndian(chunk, 9);
        "pHYs"u8.CopyTo(chunk.AsSpan(4));
        int perMetre = (int)Math.Round(resolution / 0.0254);
        BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(8), perMetre);
        BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(12), perMetre);
        chunk[16] = 1;
        uint crc = 0xFFFFFFFF;
        foreach (byte b in chunk.AsSpan(4, 13))
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(17), ~crc);
        return [.. png[..33], .. chunk, .. png[33..]];
    }
}

/// <summary>A deck's chart parts, for the tests to read.</summary>
internal static class OdpTestCharts
{
    public static IEnumerable<XElement> Charts(this Presentation deck) =>
        deck.Package.Parts.Where(p => p.Name.StartsWith("/ppt/charts/chart", StringComparison.Ordinal)).Select(p => deck.Package.Xml(p).Root);
}
