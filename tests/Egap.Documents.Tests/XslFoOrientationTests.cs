using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary>XSL-FO's reference-orientation on block containers and page masters, and display-align in containers.</summary>
public sealed class XslFoOrientationTests
{
    private static Document Parse(string flow, string master = "", string size = """page-width="300pt" page-height="400pt" margin="20pt" """)
    {
        Document document = XslFoFormat.Parse($"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="p" {size} {master}><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>
            </fo:root>
            """, out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("Rotated", StringComparison.Ordinal));
        return document;
    }

    [Theory]
    [InlineData(90, -90, 120, 60)]
    [InlineData(-90, -270, 120, 60)]
    [InlineData(180, -180, 60, 120)]
    public void ATurnedContainerIsATextBoxTurnedInItsFrame(int orientation, double angle, double width, double height)
    {
        Document document = Parse($"""<fo:block-container reference-orientation="{orientation}" width="60pt" height="120pt"><fo:block>Turned</fo:block></fo:block-container>""");
        PageLayout page = document.Layout().Pages[0];
        ObjectBox box = page.Boxes.SelectMany(b => b.Descendants()).OfType<ObjectBox>().Single();
        Assert.Equal(width, box.Bounds.Width, 0.01);
        Assert.Equal(height, box.Bounds.Height, 0.01);
        TurnedBox turned = Assert.IsType<TurnedBox>(Assert.Single(box.Children));
        Assert.Equal(angle, turned.Angle);

        // The content is laid out across the frame: its line as long as the frame is wide.
        LineBox line = turned.Descendants().OfType<LineBox>().First();
        Assert.True(line.Bounds.Width <= 60.01);
    }

    [Theory]
    [InlineData("before", 0)]
    [InlineData("center", 0.5)]
    [InlineData("after", 1)]
    public void DisplayAlignPlacesAContainersContent(string align, double share)
    {
        Document document = Parse($"""<fo:block-container height="100pt" display-align="{align}"><fo:block>Aligned</fo:block></fo:block-container>""");
        PageLayout page = document.Layout().Pages[0];
        ContainerBox container = page.Boxes.SelectMany(b => b.Descendants()).OfType<ContainerBox>().Single();
        LineBox line = page.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().Single(l => l.Text.Contains("Aligned", StringComparison.Ordinal));
        double room = container.Bounds.Height - line.Bounds.Height;
        Assert.Equal(container.Bounds.Y + (room * share), line.Bounds.Y, 1.0);
    }

    [Fact]
    public void AnAbsoluteContainerTakesRightAndBottom()
    {
        Document document = Parse("""<fo:block-container absolute-position="absolute" right="0pt" bottom="0pt" width="80pt" height="40pt"><fo:block>Corner</fo:block></fo:block-container><fo:block>Text</fo:block>""");
        ObjectBox box = document.Layout().Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<ObjectBox>().Single();
        Assert.Equal(280 - 80, box.Bounds.X, 0.5);
        Assert.Equal(380 - 40, box.Bounds.Y, 0.5);
    }

    [Theory]
    [InlineData(90, 270)]
    [InlineData(180, 180)]
    [InlineData(270, 90)]
    public void ATurnedPageIsLaidOutOnItsSideAndShownTurned(int orientation, int rotate)
    {
        Document document = Parse("<fo:block>Text on a turned page</fo:block>", $"""reference-orientation="{orientation}" """,
            """page-width="200pt" page-height="300pt" margin-top="10pt" margin-left="30pt" margin-bottom="20pt" margin-right="40pt" """);
        PageLayout page = document.Layout().Pages[0];
        bool sideways = orientation != 180;
        Assert.Equal(sideways ? 300 : 200, page.Width, 0.01);

        // The page's margins turn with it: the text starts at the edge the page's left margin turns to.
        double expectedLeft = orientation switch { 90 => 20, 180 => 40, _ => 10 };
        Assert.Equal(expectedLeft, page.BodyLines.First().Bounds.X, 0.5);

        using MemoryStream pdf = new();
        document.SaveAsPdf(pdf);
        using PdfDocument read = PdfDocument.Open(pdf.ToArray());
        Assert.Equal(rotate, read.Pages[0].Rotate);
        Egami.Raster<Egami.Pixels.Rgba8> shown = page.Render(72);
        Assert.Equal((200, 300), (shown.Width, shown.Height));
    }
}
