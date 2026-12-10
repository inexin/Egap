using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>fo:marker and fo:retrieve-marker as the layout fills them in on each page.</summary>
public sealed class XslFoMarkerTests
{
    private static readonly string[] Words = ["apple", "banana", "cherry", "date", "elder", "fig", "grape", "hazel"];

    private static string Fo(string header, string extra = "") => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <fo:layout-master-set>
            <fo:simple-page-master master-name="p" page-width="200pt" page-height="200pt" margin="10pt">
              <fo:region-body margin-top="30pt"/><fo:region-before extent="20pt"/>
            </fo:simple-page-master>
          </fo:layout-master-set>
          <fo:page-sequence master-reference="p">
            <fo:static-content flow-name="xsl-region-before"><fo:block>{header}|</fo:block></fo:static-content>
            <fo:flow flow-name="xsl-region-body">
              {string.Concat(Words.Select((w, i) => $"""<fo:block{(i % 3 == 0 && i > 0 ? " break-before=\"page\"" : "")}><fo:marker marker-class-name="w">{w}</fo:marker>{w}</fo:block>"""))}
              <fo:block break-before="page">No markers</fo:block>
            </fo:flow>
          </fo:page-sequence>
          {extra}
        </fo:root>
        """;

    private static List<string> Headers(string fo)
    {
        Document document = XslFoFormat.Parse(fo, out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("marker", StringComparison.OrdinalIgnoreCase));
        return [.. document.Layout().Pages.Select(p => string.Concat(p.Boxes.OfType<AreaBox>().Where(b => b.Area == PageArea.Header)
            .SelectMany(b => b.Descendants()).OfType<LineBox>().Select(l => l.Text)).Trim().TrimEnd('|'))];
    }

    private static string Retrieve(string position, string boundary = "page-sequence")
        => $"""<fo:retrieve-marker retrieve-class-name="w" retrieve-position="{position}" retrieve-boundary="{boundary}"/>""";

    // Pages: apple banana cherry | date elder fig | grape hazel | No markers.
    [Theory]
    [InlineData("first-starting-within-page", "page-sequence", "apple,date,grape,hazel")]
    [InlineData("last-starting-within-page", "page-sequence", "cherry,fig,hazel,hazel")]
    [InlineData("last-ending-within-page", "page-sequence", "cherry,fig,hazel,hazel")]
    [InlineData("first-including-carryover", "page-sequence", "apple,date,grape,hazel")]
    [InlineData("first-starting-within-page", "page", "apple,date,grape,")]
    public void EachPageShowsTheMarkerItsPositionPicks(string position, string boundary, string expected)
    {
        Assert.Equal(expected.Split(','), Headers(Fo(Retrieve(position, boundary))));
    }

    [Fact]
    public void APageSequenceBoundaryDoesNotLookIntoTheSequenceBefore()
    {
        string second = """
            <fo:page-sequence master-reference="p">
              <fo:static-content flow-name="xsl-region-before"><fo:block><fo:retrieve-marker retrieve-class-name="w" retrieve-boundary="page-sequence"/>|<fo:retrieve-marker retrieve-class-name="w" retrieve-boundary="document"/></fo:block></fo:static-content>
              <fo:flow flow-name="xsl-region-body"><fo:block>Second</fo:block></fo:flow>
            </fo:page-sequence>
            """;
        Assert.Equal("|hazel", Headers(Fo(Retrieve("first-starting-within-page"), second))[^1]);
    }

    [Fact]
    public void TableMarkersLookInTheirTableOnThePage()
    {
        string rows = string.Concat(Enumerable.Range(1, 40).Select(i =>
            $"""<fo:table-row><fo:table-cell><fo:block><fo:marker marker-class-name="t">row {i}</fo:marker>Row {i}</fo:block></fo:table-cell></fo:table-row>"""));
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="200pt" page-height="200pt" margin="10pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">
                <fo:block><fo:marker marker-class-name="t">outside</fo:marker>Before</fo:block>
                <fo:table><fo:table-column column-width="150pt"/>
                  <fo:table-header><fo:table-row><fo:table-cell><fo:block>Head <fo:retrieve-table-marker retrieve-class-name="t" retrieve-position-within-table="first-starting" retrieve-boundary-within-table="table-fragment"/></fo:block></fo:table-cell></fo:table-row></fo:table-header>
                  <fo:table-body>{rows}</fo:table-body>
                </fo:table>
              </fo:flow></fo:page-sequence>
            </fo:root>
            """;
        Document document = XslFoFormat.Parse(fo, out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("marker", StringComparison.OrdinalIgnoreCase));
        List<string> heads = [.. document.Layout().Pages.Select(p => p.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>()
            .Select(l => l.Text.Trim()).First(t => t.StartsWith("Head", StringComparison.Ordinal)))];
        Assert.True(heads.Count > 1);
        Assert.Equal("Head row 1", heads[0]);
        Assert.All(heads.Skip(1), h => Assert.Matches(@"^Head row \d+$", h));
        Assert.Equal(heads.Count, heads.Distinct().Count());
    }

    [Fact]
    public void ManyMarkersOnManyPagesStayBounded()
    {
        string blocks = string.Concat(Enumerable.Range(0, 2000).Select(i => $"""<fo:block><fo:marker marker-class-name="w">m{i}</fo:marker><fo:marker marker-class-name="w">n{i}</fo:marker>{i}</fo:block>"""));
        string fo = Fo(Retrieve("last-ending-within-page")).Replace("<fo:block break-before=\"page\">No markers</fo:block>", blocks, StringComparison.Ordinal);
        List<string> headers = Headers(fo);
        Assert.Equal("n1999", headers[^1]);
    }
}
