using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>XSL-FO's side regions (region-start, region-end) and how the regions before and after meet them.</summary>
public sealed class XslFoRegionTests
{
    private const string Masters = """
        <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="300pt" page-height="300pt" margin="10pt">
          <fo:region-body margin-left="60pt" margin-right="50pt" margin-top="30pt" margin-bottom="30pt"/>
          <fo:region-before extent="25pt" {0}/>
          <fo:region-start extent="55pt"/><fo:region-end extent="45pt" display-align="after"/>
        </fo:simple-page-master></fo:layout-master-set>
        """;

    private static DocumentLayout Lay(string before = "")
    {
        Document document = XslFoFormat.Parse($"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              {Masters.Replace("{0}", before, StringComparison.Ordinal)}
              <fo:page-sequence master-reference="p">
                <fo:static-content flow-name="xsl-region-before"><fo:block>Header</fo:block></fo:static-content>
                <fo:static-content flow-name="xsl-region-start"><fo:block>Start</fo:block></fo:static-content>
                <fo:static-content flow-name="xsl-region-end"><fo:block>End</fo:block></fo:static-content>
                <fo:flow flow-name="xsl-region-body"><fo:block>Body</fo:block></fo:flow>
              </fo:page-sequence>
            </fo:root>
            """, out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("Start and end regions", StringComparison.Ordinal));
        return document.Layout();
    }

    private static LineBox Line(PageLayout page, string text) =>
        page.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First(l => l.Text.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void SideRegionsRunDownTheContentRectangleEdges()
    {
        PageLayout page = Lay().Pages[0];
        LineBox start = Line(page, "Start");
        Assert.InRange(start.Bounds.X, 9.5, 12);
        Assert.InRange(start.Bounds.Y, 9.5, 12);

        // display-align="after" sets the end region's text at the content rectangle's bottom, inside its 45 points.
        LineBox end = Line(page, "End");
        Assert.InRange(end.Bounds.X, 244.5, 250);
        Assert.InRange(end.Bounds.Bottom, 284, 290.5);
    }

    [Fact]
    public void TheRegionBeforeStopsAtTheSideRegionsUnlessItTakesPrecedence()
    {
        Assert.InRange(Line(Lay().Pages[0], "Header").Bounds.X, 64.5, 67);
        Assert.InRange(Line(Lay("""precedence="true" """).Pages[0], "Header").Bounds.X, 9.5, 12);
        Assert.InRange(Line(Lay("""precedence="true" """).Pages[0], "Start").Bounds.Y, 34.5, 37);
    }
}
