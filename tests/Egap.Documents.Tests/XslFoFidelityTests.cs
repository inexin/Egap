using System.Diagnostics;

using Egami.Pixels;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>What XSL-FO asks for, kept in the document read from it.</summary>
public sealed class XslFoFidelityTests
{
    private const string Page = """<fo:simple-page-master master-name="p" page-width="400pt" page-height="400pt" margin="20pt"><fo:region-body/></fo:simple-page-master>""";

    private const string Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhWmk5wAAAABJRU5ErkJggg==";

    private static string Root(string masters, string sequences) => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <fo:layout-master-set>{masters}</fo:layout-master-set>
          {sequences}
        </fo:root>
        """;

    private static string Flow(string body) => Root(Page, $"""<fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">{body}</fo:flow></fo:page-sequence>""");

    private static Document Read(string body) => XslFoFormat.Parse(Flow(body));

    private static List<string> Warnings(string body)
    {
        XslFoFormat.Parse(Flow(body), out IReadOnlyList<ConversionWarning> warnings);
        return [.. warnings.Select(w => w.Message)];
    }

    private static string Text(BlockContainer story) => string.Join("\n", story.Descendants<Paragraph>().Select(p => p.GetText()));

    private static List<Paragraph> Paragraphs(Document document) => [.. document.Sections.SelectMany(s => s.Body.Descendants<Paragraph>())];

    private static void ReadsWithin(int seconds, string body)
    {
        string fo = Flow(body);
        Stopwatch watch = Stopwatch.StartNew();
        XslFoFormat.Parse(fo);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(seconds), $"Read in {watch.Elapsed.TotalSeconds:0.0} s.");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyCitedElementsAreMarkedQuickly()
    {
        string plain = string.Concat(Enumerable.Repeat("<fo:block>a</fo:block>", 60_000));
        string cited = string.Concat(Enumerable.Range(0, 3000).Select(i => $"""<fo:block id="c{i}">c</fo:block>"""));
        string citations = string.Concat(Enumerable.Range(0, 3000).Select(i => $"""<fo:page-number-citation-last ref-id="c{i}"/>"""));
        ReadsWithin(30, $"{plain}{cited}<fo:block>{citations}</fo:block>");
    }

    [Theory]
    [InlineData("background-color=\"silver\"")]
    [InlineData("keep-together.within-page=\"always\"")]
    [Trait("Category", "Timing")]
    public void LargeBoxesAndKeptBlocksAreGroupedQuickly(string property)
    {
        ReadsWithin(30, $"<fo:block {property}>{string.Concat(Enumerable.Repeat("<fo:block>a</fo:block>", 100_000))}</fo:block>");
    }

    [Fact]
    public void AFontFamilyListIsTheHintForAFontThatIsNotThere()
    {
        const string Body = """<fo:block font-family="'Corporate Sans', Helvetica, serif">a</fo:block>""";
        Document document = Read(Body);
        Assert.Equal(("Arial", "roman"), document.FontHints["Corporate Sans"]);
        Assert.DoesNotContain(Warnings(Body), w => w.Contains("Font family", StringComparison.Ordinal));
        Assert.Contains(Warnings("""<fo:block font-family="One, Two, Three">a</fo:block>"""), w => w.Contains("Font family", StringComparison.Ordinal));
    }

    [Fact]
    public void ALeaderOfASetLengthKeepsItOnAJustifiedLastLine()
    {
        Document document = Read("""<fo:block text-align-last="justify">a<fo:leader leader-pattern="dots" leader-length="1in"/>b</fo:block>""");
        Assert.Empty(document.Sections[0].Body.Descendants<Tab>());
        Assert.Contains("...", Text(document.Sections[0].Body), StringComparison.Ordinal);

        document = Read("""<fo:block text-align-last="justify">a<fo:leader leader-pattern="dots"/>b</fo:block>""");
        Assert.Single(document.Sections[0].Body.Descendants<Tab>());
    }

    [Fact]
    public void ASecondFillingLeaderOnALineIsReported()
    {
        const string Leader = """<fo:leader leader-length="100%"/>""";
        Assert.Contains(Warnings($"<fo:block>a{Leader}b{Leader}c</fo:block>"), w => w.Contains("filling leader", StringComparison.Ordinal));
        Assert.DoesNotContain(Warnings($"""<fo:block linefeed-treatment="preserve">a{Leader}b&#10;c{Leader}d</fo:block>"""), w => w.Contains("filling leader", StringComparison.Ordinal));
    }

    [Fact]
    public void AGraphicNamedAgainIsReadOnce()
    {
        byte[] png = Convert.FromBase64String(Png[(Png.IndexOf(',') + 1)..]);
        int asked = 0;
        XslFoLoadOptions options = new()
        {
            BaseUri = new Uri("https://example.test/"),
            ResourceResolver = _ =>
            {
                asked++;
                return [.. png];
            },
        };
        Document document = XslFoFormat.Parse(Flow("""<fo:block><fo:external-graphic src="a.png"/><fo:external-graphic src="url('a.png')"/></fo:block>"""), options);
        List<Picture> pictures = [.. document.Sections[0].Body.Descendants<Picture>()];
        Assert.Equal(1, asked);
        Assert.Same(pictures[0].Image, pictures[1].Image);
    }

    [Fact]
    public void GraphicsComeUnderTheTotalSizeLimit()
    {
        byte[] png = Convert.FromBase64String(Png[(Png.IndexOf(',') + 1)..]);
        XslFoLoadOptions options = new()
        {
            BaseUri = new Uri("https://example.test/"),
            ResourceResolver = _ => [.. png],
            Limits = new DocumentLimits { MaxTotalSize = png.Length + 10 },
        };
        string two = Flow("""<fo:block><fo:external-graphic src="a.png"/><fo:external-graphic src="b.png"/></fo:block>""");
        Assert.Throws<DocumentLimitException>(() => XslFoFormat.Parse(two, options));
    }

    [Theory]
    [InlineData("1", "1996 was the year", "1996 was the year")]
    [InlineData("a", "about that", "about that")]
    [InlineData("1", "1.5 times", "1.5 times")]
    [InlineData("1", "1 The note", "The note")]
    [InlineData("1", "1. The note", "The note")]
    [InlineData("1", "1) The note", "The note")]
    [InlineData("*", "*The note", "The note")]
    [InlineData("1", "<fo:inline baseline-shift=\"super\">1</fo:inline>The note", "The note")]
    [InlineData("1", "<fo:inline font-weight=\"bold\">1</fo:inline>996", "1996")]
    public void OnlyAFootnotesLabelIsLeftOut(string mark, string body, string expected)
    {
        Document document = Read($"<fo:block>x<fo:footnote><fo:inline>{mark}</fo:inline><fo:footnote-body><fo:block>{body}</fo:block></fo:footnote-body></fo:footnote></fo:block>");
        Footnote note = Assert.Single(document.Sections[0].Body.Descendants<Footnote>());
        Assert.Equal(expected, Text(note.Story).Trim());
    }

    [Fact]
    public void IdsOfFloatsAndFootnoteCitationsBecomeBookmarks()
    {
        Document document = Read($"""
            <fo:block>a<fo:float float="start" id="float"><fo:block id="holder"><fo:external-graphic id="graphic" src="{Png}"/></fo:block></fo:float>
            <fo:footnote><fo:inline id="citation">1</fo:inline><fo:footnote-body><fo:block>n</fo:block></fo:footnote-body></fo:footnote></fo:block>
            """);
        List<string> names = [.. document.Sections[0].Body.Descendants<BookmarkStart>().Select(b => b.Name)];
        Assert.Contains("float", names);
        Assert.Contains("holder", names);
        Assert.Contains("graphic", names);
        Assert.Contains("citation", names);
    }

    [Fact]
    public void MathAloneInASideFloatIsKept()
    {
        Document document = Read("""<fo:block><fo:float float="start"><fo:block><fo:instream-foreign-object><math xmlns="http://www.w3.org/1998/Math/MathML"><mi>x</mi></math></fo:instream-foreign-object></fo:block></fo:float>text</fo:block>""");
        Assert.Single(document.Sections[0].Body.Descendants<Island>());
    }

    [Theory]
    [InlineData("<fo:table><fo:table-body><fo:table-row><fo:table-cell><fo:block>Head</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>")]
    [InlineData("<fo:block background-color=\"silver\"><fo:block>Head</fo:block></fo:block>")]
    public void AMarkerStartingWithATableOrABoxShowsOnce(string marker)
    {
        string fo = Root(
            """<fo:simple-page-master master-name="p" page-width="400pt" page-height="400pt" margin="20pt"><fo:region-body margin-top="60pt"/><fo:region-before extent="50pt"/></fo:simple-page-master>""",
            $"""
            <fo:page-sequence master-reference="p">
              <fo:static-content flow-name="xsl-region-before"><fo:retrieve-marker retrieve-class-name="h"/></fo:static-content>
              <fo:flow flow-name="xsl-region-body"><fo:block><fo:marker marker-class-name="h">{marker}</fo:marker>body</fo:block></fo:flow>
            </fo:page-sequence>
            """);
        Document document = XslFoFormat.Parse(fo, out IReadOnlyList<ConversionWarning> warnings);
        HeaderFooter header = document.Sections[0].HeadersFooters[HeaderFooterKind.HeaderPrimary]!;
        Assert.Equal(1, Text(header).Split("Head").Length - 1);
        Assert.Contains(warnings, w => w.Message.Contains("Markers that start with", StringComparison.Ordinal));
    }

    private static string Master(string name, int width, string extra = "", string regions = "<fo:region-body/>") =>
        $"""<fo:simple-page-master master-name="{name}" page-width="{width}pt" page-height="400pt" margin="20pt" {extra}>{regions}</fo:simple-page-master>""";

    private static string Sequence(string master, string content = "<fo:block>a</fo:block>", string statics = "") =>
        $"""<fo:page-sequence master-reference="{master}">{statics}<fo:flow flow-name="xsl-region-body">{content}</fo:flow></fo:page-sequence>""";

    private static string Static(string region, string text) => $"""<fo:static-content flow-name="{region}"><fo:block>{text}</fo:block></fo:static-content>""";

    private static string Named(string regions, string name) => regions.Replace("{0}", name, StringComparison.Ordinal);

    [Fact]
    public void TheLastRepeatingPageMasterTakesTheLaterPages()
    {
        string masters = Master("a", 300) + Master("b", 350) + Master("c", 500) + """
            <fo:page-sequence-master master-name="s">
              <fo:single-page-master-reference master-reference="a"/>
              <fo:single-page-master-reference master-reference="b"/>
              <fo:repeatable-page-master-reference master-reference="c"/>
            </fo:page-sequence-master>
            """;
        Document document = XslFoFormat.Parse(Root(masters, Sequence("s")), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Equal(500, document.Sections[0].PageSetup.PageWidth);
        Assert.Contains(warnings, w => w.Message.Contains("first and repeating", StringComparison.Ordinal));
    }

    [Fact]
    public void TheMasterForTheLastPageWinsOverTheOneForAnOnlyPage()
    {
        const string Regions = "<fo:region-body margin-top=\"40pt\"/><fo:region-before extent=\"30pt\" region-name=\"{0}\"/>";
        string masters = Master("only", 400, regions: Named(Regions, "o")) + Master("last", 400, regions: Named(Regions, "l"))
            + Master("any", 400, regions: Named(Regions, "n")) + """
            <fo:page-sequence-master master-name="s"><fo:repeatable-page-master-alternatives>
              <fo:conditional-page-master-reference master-reference="only" page-position="only"/>
              <fo:conditional-page-master-reference master-reference="last" page-position="last"/>
              <fo:conditional-page-master-reference master-reference="any"/>
            </fo:repeatable-page-master-alternatives></fo:page-sequence-master>
            """;
        Document document = XslFoFormat.Parse(Root(masters, Sequence("s", statics: Static("o", "Only") + Static("l", "Last") + Static("n", "Any"))));
        Assert.Equal("Last", Text(document.Sections[0].HeadersFooters[HeaderFooterKind.HeaderLast]!));
    }

    [Fact]
    public void PagesAfterAFirstPageOfOtherColumnsTakeTheirOwnMaster()
    {
        string masters = Master("first", 300) + Master("rest", 500, regions: "<fo:region-body column-count=\"2\" column-gap=\"20pt\"/>") + """
            <fo:page-sequence-master master-name="s">
              <fo:single-page-master-reference master-reference="first"/>
              <fo:repeatable-page-master-reference master-reference="rest"/>
            </fo:page-sequence-master>
            """;
        string content = """<fo:block>a</fo:block><fo:block break-before="page">b<fo:leader leader-length="100%"/></fo:block>""";
        Document document = XslFoFormat.Parse(Root(masters, Sequence("s", content)));
        Assert.Equal(300, document.Sections[0].PageSetup.PageWidth);
        Assert.Equal(500, document.Sections[1].PageSetup.PageWidth);
        Assert.Equal(2, document.Sections[1].PageSetup.ColumnCount);
        Paragraph second = document.Sections[1].Body.Descendants<Paragraph>().First();
        Assert.Equal(220, Assert.Single(second.Format.TabStops!).Position, 2);
    }

    [Fact]
    public void EveryFlowOfAPageSequenceIsRead()
    {
        string fo = Root(Page, """
            <fo:page-sequence master-reference="p">
              <fo:flow flow-name="xsl-region-body"><fo:block>one</fo:block></fo:flow>
              <fo:flow flow-name="other"><fo:block>two</fo:block></fo:flow>
            </fo:page-sequence>
            """);
        Assert.Equal("one\ntwo", Text(XslFoFormat.Parse(fo).Sections[0].Body));
    }

    [Fact]
    public void ASequenceWithoutABlankMasterDoesNotShowAnEarlierSequencesBlankPageHeader()
    {
        const string Regions = "<fo:region-body margin-top=\"40pt\"/><fo:region-before extent=\"30pt\" region-name=\"{0}\"/>";
        string masters = Master("n", 400, regions: Named(Regions, "n")) + Master("b", 400, regions: Named(Regions, "b")) + """
            <fo:page-sequence-master master-name="s"><fo:repeatable-page-master-alternatives>
              <fo:conditional-page-master-reference master-reference="b" blank-or-not-blank="blank"/>
              <fo:conditional-page-master-reference master-reference="n"/>
            </fo:repeatable-page-master-alternatives></fo:page-sequence-master>
            """;
        Document document = XslFoFormat.Parse(Root(masters, Sequence("s", statics: Static("n", "First") + Static("b", "Blank")) + Sequence("n", statics: Static("n", "Second"))));
        Assert.Equal("Second", Text(document.Sections[1].HeadersFooters[HeaderFooterKind.HeaderBlank]!));
    }

    [Fact]
    public void HeadersStandAtTheOddPagesDistance()
    {
        string masters =
            """<fo:simple-page-master master-name="first" page-width="400pt" page-height="400pt" margin="20pt" margin-top="50pt"><fo:region-body margin-top="40pt"/><fo:region-before extent="30pt" region-name="f"/></fo:simple-page-master>"""
            + Master("rest", 400, regions: "<fo:region-body margin-top=\"70pt\"/><fo:region-before extent=\"30pt\" region-name=\"r\"/>") + """
            <fo:page-sequence-master master-name="s">
              <fo:single-page-master-reference master-reference="first"/>
              <fo:repeatable-page-master-reference master-reference="rest"/>
            </fo:page-sequence-master>
            """;
        Document document = XslFoFormat.Parse(Root(masters, Sequence("s", statics: Static("r", "Rest") + Static("f", "Title"))));
        Section section = document.Sections[0];
        Assert.Equal(20, section.PageSetup.HeaderDistance);
        Assert.Equal(30, section.HeadersFooters[HeaderFooterKind.HeaderFirst]!.Descendants<Paragraph>().First().Format.SpaceBefore!.Value, 2);
    }

    private static string Table(string rows, string columns = "<fo:table-column column-width=\"100pt\"/><fo:table-column column-width=\"100pt\"/><fo:table-column column-width=\"100pt\"/>", string extra = "") =>
        $"<fo:table {extra}>{columns}<fo:table-body>{rows}</fo:table-body></fo:table>";

    private static string Row(string cells, string extra = "") => $"<fo:table-row {extra}>{cells}</fo:table-row>";

    private static string Cell(string text, string extra = "") => $"<fo:table-cell {extra}><fo:block>{text}</fo:block></fo:table-cell>";

    private static Table OnlyTable(string body) => Assert.Single(Read(body).Sections[0].Body.Descendants<Table>());

    [Theory]
    [InlineData("<fo:block background-color=\"silver\"><fo:block>a</fo:block></fo:block>")]
    [InlineData("<fo:table><fo:table-column column-width=\"100pt\"/><fo:table-body><fo:table-row><fo:table-cell><fo:block>a</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>")]
    public void SpaceBetweenATableAndWhatIsBeforeItIsKept(string before)
    {
        Document document = Read(before + Table(Row(Cell("b")), extra: "space-before=\"24pt\""));
        NodeCollection<Block> blocks = document.Sections[0].Body.Blocks;
        Paragraph spacer = Assert.IsType<Paragraph>(blocks[1]);
        Assert.Equal(24, spacer.Format.LineSpacing);
        Assert.IsType<Table>(blocks[2]);
    }

    [Fact]
    public void ColumnsThatNoCellTakesStayEmpty()
    {
        Table table = OnlyTable(Table(Row(Cell("c", "column-number=\"3\"")) + Row(Cell("a") + Cell("c", "column-number=\"3\""))));
        Assert.Equal(2, table.Rows[0].Format.GridBefore);
        Assert.Equal(["a", "", "c"], table.Rows[1].Cells.Select(c => Text(c)));
    }

    [Theory]
    [InlineData("table-row")]
    [InlineData("table-body")]
    [InlineData("table-column")]
    public void BordersOfRowsGroupsAndColumnsAreDrawn(string holder)
    {
        const string Border = "border=\"2pt solid red\"";
        string row = Row(Cell("a"), holder == "table-row" ? Border : "");
        string column = $"<fo:table-column column-width=\"100pt\" {(holder == "table-column" ? Border : "")}/>";
        string table = $"<fo:table>{column}<fo:table-body {(holder == "table-body" ? Border : "")}>{row}</fo:table-body></fo:table>";
        CellFormat format = OnlyTable(table).Rows[0].Cells[0].Format;
        Assert.Equal(2, format.BorderTop?.Width);
        Assert.Equal(2, format.BorderBottom?.Width);
        Assert.Equal(2, format.BorderLeft?.Width);
        Assert.Equal(2, format.BorderRight?.Width);
        Assert.Contains(Warnings($"<fo:table border-collapse=\"separate\">{table["<fo:table>".Length..]}"), w => w.Contains("separate border model", StringComparison.Ordinal));
    }

    [Fact]
    public void ACellsHeightIsItsRowsLeast()
    {
        Table table = OnlyTable(Table(Row(Cell("a", "height=\"50pt\"") + Cell("b", "block-progression-dimension=\"80pt\""))));
        Assert.Equal(80, table.Rows[0].Format.Height);
        Assert.Equal(RowHeightRule.AtLeast, table.Rows[0].Format.HeightRule);
    }

    [Theory]
    [InlineData("<fo:table><fo:table-column column-width=\"100pt\"/><fo:table-body><fo:marker marker-class-name=\"m\">Mark</fo:marker><fo:table-row><fo:table-cell><fo:block>a</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>")]
    [InlineData("<fo:list-block><fo:marker marker-class-name=\"m\">Mark</fo:marker><fo:list-item><fo:list-item-label><fo:block/></fo:list-item-label><fo:list-item-body><fo:block>a</fo:block></fo:list-item-body></fo:list-item></fo:list-block>")]
    [InlineData("<fo:list-block><fo:list-item><fo:marker marker-class-name=\"m\">Mark</fo:marker><fo:list-item-label><fo:block/></fo:list-item-label><fo:list-item-body><fo:block>a</fo:block></fo:list-item-body></fo:list-item></fo:list-block>")]
    public void MarkersStraightInTablesAndListsAreKept(string body)
    {
        List<Paragraph> marked = [.. Paragraphs(Read(body)).Where(p => p.PageMarkers is not null)];
        Assert.Equal("Mark", Assert.Single(Assert.Single(marked).PageMarkers!).Text);
    }

    [Fact]
    public void TextOfSizeZeroIsNotShownAtItsParentsSize()
    {
        Document document = Read("""<fo:block font-size="20pt"><fo:inline font-size="0pt">hidden</fo:inline></fo:block>""");
        Assert.Equal(0.5, Assert.Single(document.Sections[0].Body.Descendants<Run>()).Format.Size);
    }

    [Fact]
    public void ATransparentBorderTakesRoomAndIsNotDrawn()
    {
        Table table = OnlyTable(Table(Row(Cell("a", "border=\"4pt solid transparent\""))));
        CellFormat format = table.Rows[0].Cells[0].Format;
        Assert.Null(format.BorderTop);
        Assert.True(format.MarginTop > 0);
        ContentControl box = Assert.Single(Read("""<fo:block background-color="silver" border="4pt solid transparent"><fo:block>a</fo:block></fo:block>""").Sections[0].Body.Descendants<ContentControl>());
        Assert.Null(box.Box!.BorderTop);
        Assert.Equal(4, box.Box.PaddingTop);
    }

    [Fact]
    public void FromTableColumnTakesTheColumnsValue()
    {
        Table table = OnlyTable(Table(Row(Cell("a", "color=\"from-table-column()\"")), "<fo:table-column column-width=\"100pt\" color=\"#ff0000\"/>"));
        Assert.Equal(DocumentColor.FromRgb(new Rgba8(255, 0, 0, 255)), Assert.Single(table.Descendants<Run>()).Format.Color);
    }

    [Fact]
    public void LoadWithOptionsStillReadsImagesFromTheFilesFolder()
    {
        string folder = Directory.CreateTempSubdirectory("egap-fo").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "a.png"), Convert.FromBase64String(Png[(Png.IndexOf(',') + 1)..]));
            string file = Path.Combine(folder, "a.fo");
            File.WriteAllText(file, Flow("""<fo:block><fo:external-graphic src="a.png"/></fo:block>"""));
            Document document = XslFoFormat.Load(file, new XslFoLoadOptions { SourceResolution = 96 });
            Assert.Single(document.Sections[0].Body.Descendants<Picture>());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void OutputXmlCannotHoldIsReportedAsADocumentThatCannotBeRead()
    {
        // XPath counts UTF-16 units, so five of them end inside the character outside the basic plane.
        XslFoStylesheet stylesheet = XslFoStylesheet.Parse("""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/"><a><xsl:value-of select="substring(name, 1, 5)"/></a></xsl:template>
            </xsl:stylesheet>
            """);
        XslFoLoadOptions options = new() { Stylesheet = stylesheet };
        Assert.Throws<DocumentException>(() => XslFoFormat.Parse("<name>abcd\U0001F600</name>", options));
    }

    [Fact]
    public void AParameterValueXmlCannotHoldIsRefusedByName()
    {
        XslFoStylesheet stylesheet = XslFoStylesheet.Parse("""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:param name="p"/><xsl:template match="/"><a><xsl:value-of select="$p"/></a></xsl:template>
            </xsl:stylesheet>
            """);
        XslFoLoadOptions options = new() { Stylesheet = stylesheet, StylesheetParameters = new Dictionary<string, string> { ["p"] = "\u0001" } };
        ArgumentException refused = Assert.Throws<ArgumentException>(() => XslFoFormat.Parse("<x/>", options));
        Assert.Contains("'p'", refused.Message, StringComparison.Ordinal);
    }
}
