using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>XSL-FO files whose elements are empty where content usually is: each reads and lays out without throwing.</summary>
public sealed class XslFoEmptyContentTests
{
    private const string Masters = """
        <fo:layout-master-set>
          <fo:simple-page-master master-name="page" page-width="210mm" page-height="297mm" margin="20mm">
            <fo:region-body margin-top="15mm" margin-bottom="15mm"/>
            <fo:region-before extent="10mm"/>
            <fo:region-after extent="8mm"/>
          </fo:simple-page-master>
        </fo:layout-master-set>
        """;

    private static string Fo(string sequence) => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" xmlns:svg="http://www.w3.org/2000/svg">
          {Masters}
          <fo:page-sequence master-reference="page">{sequence}</fo:page-sequence>
        </fo:root>
        """;

    private static string Flow(string content) => $"""<fo:flow flow-name="xsl-region-body">{content}</fo:flow>""";

    public static TheoryData<string, string> Cases => new()
    {
        { "empty list-item-body", Flow("""<fo:list-block><fo:list-item><fo:list-item-label><fo:block>•</fo:block></fo:list-item-label><fo:list-item-body/></fo:list-item></fo:list-block>""") },
        { "empty list-item-body, two-block label", Flow("""<fo:list-block><fo:list-item><fo:list-item-label><fo:block>a</fo:block><fo:block>b</fo:block></fo:list-item-label><fo:list-item-body/></fo:list-item></fo:list-block>""") },
        { "empty list-item-label", Flow("""<fo:list-block><fo:list-item><fo:list-item-label/><fo:list-item-body><fo:block>Body</fo:block></fo:list-item-body></fo:list-item></fo:list-block>""") },
        { "empty label and body", Flow("""<fo:list-block><fo:list-item><fo:list-item-label/><fo:list-item-body/></fo:list-item></fo:list-block>""") },
        { "empty list-item-label block", Flow("""<fo:list-block><fo:list-item><fo:list-item-label><fo:block/></fo:list-item-label><fo:list-item-body><fo:block/></fo:list-item-body></fo:list-item></fo:list-block>""") },
        { "empty list-block", Flow("""<fo:list-block/>""") },
        { "empty list-item", Flow("""<fo:list-block><fo:list-item/></fo:list-block>""") },
        { "empty table", Flow("""<fo:table/>""") },
        { "empty table-body", Flow("""<fo:table><fo:table-body/></fo:table>""") },
        { "empty table-row", Flow("""<fo:table><fo:table-body><fo:table-row/></fo:table-body></fo:table>""") },
        { "empty table-cell", Flow("""<fo:table><fo:table-body><fo:table-row><fo:table-cell/></fo:table-row></fo:table-body></fo:table>""") },
        { "empty header and footer", Flow("""<fo:table><fo:table-header/><fo:table-footer/><fo:table-body><fo:table-row><fo:table-cell><fo:block>x</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>""") },
        { "columns only", Flow("""<fo:table><fo:table-column column-width="20mm"/></fo:table>""") },
        { "spans past the row", Flow("""<fo:table><fo:table-body><fo:table-row><fo:table-cell number-columns-spanned="5" number-rows-spanned="9"/></fo:table-row></fo:table-body></fo:table>""") },
        { "empty table-and-caption", Flow("""<fo:table-and-caption/>""") },
        { "empty caption", Flow("""<fo:table-and-caption><fo:table-caption/><fo:table><fo:table-body><fo:table-row><fo:table-cell><fo:block>x</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table></fo:table-and-caption>""") },
        { "empty block", Flow("""<fo:block/>""") },
        { "empty bordered block", Flow("""<fo:block border="1pt solid black" padding="2pt" space-before="6pt" keep-together="always"/>""") },
        { "empty block-container", Flow("""<fo:block-container border="1pt solid black" background-color="yellow"/>""") },
        { "empty inline", Flow("""<fo:block><fo:inline/></fo:block>""") },
        { "empty inline-container", Flow("""<fo:block><fo:inline-container/></fo:block>""") },
        { "empty footnote", Flow("""<fo:block>a<fo:footnote/></fo:block>""") },
        { "footnote without body", Flow("""<fo:block>a<fo:footnote><fo:inline>1</fo:inline></fo:footnote></fo:block>""") },
        { "empty footnote-body", Flow("""<fo:block>a<fo:footnote><fo:inline>1</fo:inline><fo:footnote-body/></fo:footnote></fo:block>""") },
        { "empty float", Flow("""<fo:block><fo:float float="start"/>a</fo:block>""") },
        { "empty basic-link", Flow("""<fo:block><fo:basic-link/></fo:block>""") },
        { "empty leader", Flow("""<fo:block><fo:leader/></fo:block>""") },
        { "empty wrapper", Flow("""<fo:wrapper/>""") },
        { "empty instream-foreign-object", Flow("""<fo:block><fo:instream-foreign-object/></fo:block>""") },
        { "external-graphic without src", Flow("""<fo:block><fo:external-graphic/></fo:block>""") },
        { "empty marker", Flow("""<fo:block><fo:marker marker-class-name="m"/>x</fo:block>""") },
        { "empty flow", Flow("") },
        { "empty static-content", """<fo:static-content flow-name="xsl-region-before"/><fo:static-content flow-name="xsl-region-after"/>""" + Flow("""<fo:block>x</fo:block>""") },
        { "retrieve-marker without markers", """<fo:static-content flow-name="xsl-region-before"><fo:block><fo:retrieve-marker retrieve-class-name="none"/></fo:block></fo:static-content>""" + Flow("""<fo:block>x</fo:block>""") },
        { "page-sequence without flow", "" },
        { "page-sequence with only static content", """<fo:static-content flow-name="xsl-region-before"><fo:block>Head</fo:block></fo:static-content>""" },
        { "break before first block", Flow("""<fo:block break-before="page"/><fo:block break-after="page"/>""") },
        { "span all, empty", Flow("""<fo:block span="all"/>""") },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void EmptyContentReadsAndLaysOut(string name, string sequence)
    {
        Assert.NotEmpty(name);
        Document document = XslFoFormat.Parse(Fo(sequence));
        Assert.NotEmpty(document.Sections);
        Assert.NotEmpty(document.Layout().Pages);
        _ = document.Clone();
    }

    [Fact]
    public void EmptyRootReads()
    {
        Document document = XslFoFormat.Parse($"""<fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">{Masters}</fo:root>""");
        Assert.NotNull(document);
        _ = document.Layout();
    }

    [Fact]
    public void EmptyBookmarksRead()
    {
        Document document = XslFoFormat.Parse($"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">{Masters}
              <fo:bookmark-tree><fo:bookmark/><fo:bookmark internal-destination="x"><fo:bookmark-title/></fo:bookmark></fo:bookmark-tree>
              <fo:page-sequence master-reference="page">{Flow("<fo:block id=\"x\">x</fo:block>")}</fo:page-sequence>
            </fo:root>
            """);
        Assert.NotEmpty(document.Layout().Pages);
    }
}
