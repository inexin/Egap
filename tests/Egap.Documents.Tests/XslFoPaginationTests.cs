using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Where XSL-FO's page breaks, ids, headers, footers, footnotes and list labels end up.</summary>
public sealed class XslFoPaginationTests
{
    private static string Root(string masters, string sequences) => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format"><fo:layout-master-set>{masters}</fo:layout-master-set>{sequences}</fo:root>
        """;

    private static string Master(string name, string body = "<fo:region-body/>") =>
        $"""<fo:simple-page-master master-name="{name}" page-width="200pt" page-height="200pt" margin="10pt">{body}</fo:simple-page-master>""";

    private static string Page(string flow) => Root(Master("p"), $"""<fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>""");

    private static List<List<string>> Lines(Document document) =>
        [.. document.Layout().Pages.Select(p => p.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().Select(l => l.Text.Trim().Trim('\u200B')).Where(t => t.Length > 0).ToList())];

    private const string Boxed = """<fo:block background-color="#eeeeee" break-before="page"><fo:block>Title</fo:block></fo:block>""";

    private const string Table = """<fo:table break-before="page"><fo:table-body><fo:table-row><fo:table-cell><fo:block>Title</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>""";

    private const string Turned = """<fo:block-container reference-orientation="90" width="100pt" height="50pt" break-before="page"><fo:block>Title</fo:block></fo:block-container>""";

    private const string AfterBoxed = """<fo:block break-after="page">First</fo:block><fo:block background-color="#eeeeee"><fo:block>Title</fo:block></fo:block>""";

    private const string AfterTable = """<fo:block break-after="page">First</fo:block><fo:table><fo:table-body><fo:table-row><fo:table-cell><fo:block>Title</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>""";

    private const string AfterInside = """<fo:block background-color="#eeeeee"><fo:block break-after="page">Title</fo:block></fo:block>""";

    [Theory]
    [InlineData(Boxed)]
    [InlineData(Table)]
    [InlineData(Turned)]
    public void ABreakBeforeABoxATableOrATurnedContainerStandsBeforeIt(string block)
    {
        Document document = XslFoFormat.Parse(Page($"<fo:block>First</fo:block>{block}<fo:block>Next</fo:block>"));
        DocumentLayout layout = document.Layout();
        Assert.Equal(2, layout.Pages.Count);
        List<List<string>> pages = Lines(document);
        Assert.Equal(["First"], pages[0]);
        Assert.Equal("Next", pages[1][^1]);
    }

    [Theory]
    [InlineData(AfterBoxed)]
    [InlineData(AfterTable)]
    public void ABreakAfterABlockStandsBeforeTheBoxOrTableThatFollows(string flow)
    {
        List<List<string>> pages = Lines(XslFoFormat.Parse(Page(flow)));
        Assert.Equal(2, pages.Count);
        Assert.Equal(["First"], pages[0]);
        Assert.Equal(["Title"], pages[1]);
    }

    [Fact]
    public void ABreakAfterTheLastBlockInABoxIsKept()
    {
        List<List<string>> pages = Lines(XslFoFormat.Parse(Page(AfterInside + "<fo:block>Next</fo:block>")));
        Assert.Equal(2, pages.Count);
        Assert.Equal(["Title"], pages[0]);
        Assert.Equal(["Next"], pages[1]);
    }

    [Fact]
    public void AFootnoteBodyThatIsAListShowsItsMarkOnce()
    {
        Document document = XslFoFormat.Parse(Page("""
            <fo:block>Text<fo:footnote><fo:inline>1</fo:inline><fo:footnote-body><fo:list-block><fo:list-item>
              <fo:list-item-label><fo:block>1</fo:block></fo:list-item-label><fo:list-item-body><fo:block>Note</fo:block></fo:list-item-body>
            </fo:list-item></fo:list-block></fo:footnote-body></fo:footnote></fo:block>
            """));
        Footnote note = Assert.Single(document.Descendants<Footnote>());
        Paragraph paragraph = Assert.Single(note.Descendants<Paragraph>());
        Assert.Equal("Note", string.Concat(paragraph.Inlines.OfType<Run>().Select(r => r.Text)));
        Assert.Empty(paragraph.Inlines.OfType<Tab>());
    }

    [Theory]
    [InlineData("doc", "")]
    [InlineData("", "doc")]
    public void TheIdOfAPageSequenceOrItsFlowCanBeCited(string sequence, string flow)
    {
        string before = """<fo:static-content flow-name="xsl-region-before"><fo:block>Page <fo:page-number/> of <fo:page-number-citation-last ref-id="doc"/></fo:block></fo:static-content>""";
        string body = """<fo:block>one</fo:block><fo:block break-before="page">two</fo:block><fo:block break-before="page">three</fo:block>""";
        static string Id(string id) => id.Length > 0 ? $"id=\"{id}\"" : "";
        Document document = XslFoFormat.Parse(Root(
            Master("p", """<fo:region-body margin-top="30pt"/><fo:region-before extent="20pt"/>"""),
            $"""<fo:page-sequence master-reference="p" {Id(sequence)}>{before}<fo:flow flow-name="xsl-region-body" {Id(flow)}>{body}</fo:flow></fo:page-sequence>"""));
        List<List<string>> pages = Lines(document);
        Assert.Equal(3, pages.Count);
        Assert.Equal("Page 1 of 3", pages[0][0]);
        Assert.Contains(document.Descendants<BookmarkStart>(), b => b.Name == "doc");
    }

    private static string Static(string region, string text) => $"""<fo:static-content flow-name="{region}"><fo:block>{text}</fo:block></fo:static-content>""";

    private const string Regions = """<fo:region-body margin-top="30pt" margin-bottom="30pt"/><fo:region-before extent="20pt"/><fo:region-after extent="20pt"/>""";

    [Fact]
    public void AFirstPageMasterWithoutRegionsShowsNoHeaderOrFooter()
    {
        string masters = Master("cover") + Master("rest", Regions) + """
            <fo:page-sequence-master master-name="s"><fo:repeatable-page-master-alternatives>
              <fo:conditional-page-master-reference page-position="first" master-reference="cover"/>
              <fo:conditional-page-master-reference page-position="any" master-reference="rest"/>
            </fo:repeatable-page-master-alternatives></fo:page-sequence-master>
            """;
        Document document = XslFoFormat.Parse(Root(masters,
            $"""<fo:page-sequence master-reference="s">{Static("xsl-region-before", "HEAD")}{Static("xsl-region-after", "FOOT")}<fo:flow flow-name="xsl-region-body"><fo:block>one</fo:block><fo:block break-before="page">two</fo:block></fo:flow></fo:page-sequence>"""));
        List<List<string>> pages = Lines(document);
        Assert.Equal(2, pages.Count);
        Assert.Equal(["one"], pages[0]);
        Assert.Contains("HEAD", pages[1]);
        Assert.Contains("FOOT", pages[1]);
    }

    [Fact]
    public void EvenPagesAfterABlockThatSpansTheColumnsKeepTheirHeader()
    {
        static string Named(string name) => Master(name, $"""<fo:region-body margin-top="30pt" column-count="2"/><fo:region-before region-name="{name}-head" extent="20pt"/>""");
        string masters = Named("odd") + Named("even") + """
            <fo:page-sequence-master master-name="s"><fo:repeatable-page-master-alternatives>
              <fo:conditional-page-master-reference odd-or-even="odd" master-reference="odd"/>
              <fo:conditional-page-master-reference odd-or-even="even" master-reference="even"/>
            </fo:repeatable-page-master-alternatives></fo:page-sequence-master>
            """;
        string text = string.Concat(Enumerable.Repeat("<fo:block>line</fo:block>", 60));
        Document document = XslFoFormat.Parse(Root(masters,
            $"""<fo:page-sequence master-reference="s">{Static("odd-head", "ODD")}{Static("even-head", "EVEN")}<fo:flow flow-name="xsl-region-body"><fo:block span="all">Heading</fo:block>{text}</fo:flow></fo:page-sequence>"""));
        List<List<string>> pages = Lines(document);
        Assert.True(pages.Count >= 3);
        Assert.Contains("ODD", pages[0]);
        Assert.Contains("EVEN", pages[1]);
        Assert.Contains("ODD", pages[2]);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    public void AListThatStartsTheFirstPageWithOtherColumnsKeepsItsLabelBeforeItsText(int earlier)
    {
        string masters = Master("first") + Master("later", """<fo:region-body column-count="2"/>""") + """
            <fo:page-sequence-master master-name="s"><fo:repeatable-page-master-alternatives>
              <fo:conditional-page-master-reference page-position="first" master-reference="first"/>
              <fo:conditional-page-master-reference page-position="any" master-reference="later"/>
            </fo:repeatable-page-master-alternatives></fo:page-sequence-master>
            """;
        string before = string.Concat(Enumerable.Repeat("<fo:block>Title</fo:block>", earlier)) + """<fo:block break-after="page">Date</fo:block>""";
        Document document = XslFoFormat.Parse(Root(masters, $"""
            <fo:page-sequence master-reference="s"><fo:flow flow-name="xsl-region-body">{before}<fo:list-block><fo:list-item>
              <fo:list-item-label><fo:block>1.</fo:block></fo:list-item-label><fo:list-item-body><fo:block>Text</fo:block></fo:list-item-body>
            </fo:list-item></fo:list-block></fo:flow></fo:page-sequence>
            """));
        Paragraph item = document.Sections[^1].Body.Blocks.OfType<Paragraph>().Single(p => p.Inlines.OfType<Run>().Any(r => r.Text == "Text"));
        Assert.Equal("1.|Text", string.Join("|", item.Inlines.OfType<Run>().Select(r => r.Text)));
    }
}
