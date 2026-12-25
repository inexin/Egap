using System.Diagnostics;
using System.Text;

using Egami.Pixels;

namespace Egap.Pdf.Tests.Pages;

public sealed partial class XpsTests
{
    private const string Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private static (long Allocated, bool Skipped) Measure(XpsFile xps)
    {
        byte[] bytes = xps.Bytes();
        long before = GC.GetAllocatedBytesForCurrentThread();
        using PdfDocument pdf = PdfDocument.FromXps(bytes);
        return (GC.GetAllocatedBytesForCurrentThread() - before, Skipped(pdf));
    }

    private static string Resources(string definitions) => $"<FixedPage.Resources><ResourceDictionary>{definitions}</ResourceDictionary></FixedPage.Resources>";

    // 16.1 a story fragments part that several pages name is read once
    [Fact]
    public void ReadsAStoryFragmentsPartOnce()
    {
        static XpsFile File(int pages)
        {
            XpsFile xps = new();
            xps.Document(Enumerable.Repeat(Page(Line("a", 20), 96, 96), pages).ToArray());
            xps.Add("/shared.frag", "application/vnd.ms-package.xps-storyfragments+xml",
                $"<StoryFragments xmlns=\"{Microsoft}/documentstructure\">{string.Concat(Enumerable.Repeat("<a/>", 250_000))}</StoryFragments>");
            for (int page = 1; page <= pages; page++)
            {
                xps.Relate($"/Documents/1/Pages/{page}.fpage", ("storyfragments", "/shared.frag"));
            }

            return xps;
        }

        (long once, _) = Measure(File(1));
        (long often, bool skipped) = Measure(File(10));

        Assert.InRange(often - once, long.MinValue, 40_000_000);
        Assert.False(skipped);
    }

    // 16.1 and a document structure part that several documents name
    [Fact]
    public void ReadsADocumentStructurePartOnce()
    {
        static XpsFile File(int documents)
        {
            XpsFile xps = new();
            xps.Add("/shared.struct", "application/vnd.ms-package.xps-documentstructure+xml",
                $"<DocumentStructure xmlns=\"{Microsoft}/documentstructure\">{string.Concat(Enumerable.Repeat("<a/>", 250_000))}</DocumentStructure>");
            for (int document = 1; document <= documents; document++)
            {
                xps.Document(Page(Line("a", 20), 96, 96));
                xps.Relate($"/Documents/{document}/FixedDocument.fdoc", ("documentstructure", "/shared.struct"));
            }

            return xps;
        }

        (long once, _) = Measure(File(1));
        (long often, _) = Measure(File(10));

        Assert.InRange(often - once, long.MinValue, 40_000_000);
    }

    // 15.2 a colour profile that cannot be used is read once, however many colours name it
    [Fact]
    public void ReadsAnUnusableProfileOnce()
    {
        static XpsFile File(int colours)
        {
            XpsFile xps = new();
            xps.Add("/p.icc", "application/vnd.ms-color.iccprofile", new byte[1 << 20]);
            xps.Document(Page(string.Concat(Enumerable.Repeat("""<Path Fill="ContextColor /p.icc 1,1,0,0" Data="M0,0 H96 V96 H0 Z"/>""", colours)), 96, 96));
            return xps;
        }

        (long once, _) = Measure(File(1));
        (long often, _) = Measure(File(100));

        Assert.InRange(often - once, long.MinValue, 20_000_000);
    }

    // 9.3 markup compatibility takes linear time, whatever it drops or unwraps
    [Theory]
    [Trait("Category", "Timing")]
    [InlineData("<n:b/>", "", 60_000)]
    [InlineData("<n:b><a/></n:b>", "mc:ProcessContent=\"n:b\"", 25_000)]
    [InlineData("<mc:AlternateContent/>", "", 60_000)]
    [InlineData("<mc:AlternateContent><mc:Fallback><a/></mc:Fallback></mc:AlternateContent>", "", 25_000)]
    public void AppliesMarkupCompatibilityInLinearTime(string dropped, string attributes, int count)
    {
        XpsFile xps = new();
        xps.Document(Page(
            string.Concat(Enumerable.Repeat("<a/>", count)) + string.Concat(Enumerable.Repeat(dropped, count)),
            96,
            96,
            $"""xmlns:mc="{Compatibility}" xmlns:n="urn:newer" mc:Ignorable="n" {attributes}"""));
        byte[] bytes = xps.Bytes();

        Stopwatch time = Stopwatch.StartNew();
        using PdfDocument pdf = PdfDocument.FromXps(bytes);

        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(3));
        Assert.Single(pdf.Pages);
    }

    // 9.3 markup compatibility: what is dropped and unwrapped leaves the rest in its order
    [Fact]
    public void KeepsTheOrderOfWhatStays()
    {
        static string Square(string color) => $"""<Path Fill="{color}" Data="M0,0 H96 V96 H0 Z" n:gone="1"/>""";
        using PdfDocument pdf = PdfDocument.FromXps(Compatible(
            $"""{Square("#FF0000")}<n:drop/><mc:AlternateContent><mc:Fallback>{Square("#00FF00")}</mc:Fallback></mc:AlternateContent><n:wrap>{Square("#0000FF")}</n:wrap>""",
            "mc:ProcessContent=\"n:wrap\""));

        Assert.Equal(new Rgba8(0, 0, 255, 255), Pixel(pdf, 48, 48));
        Assert.Empty(pdf.Warnings);
    }

    // 9.3 a ProcessContent name with no prefix names nothing
    [Fact]
    public void PassesOverAProcessContentNameWithoutAPrefix()
    {
        using PdfDocument pdf = PdfDocument.FromXps(Compatible("""<Path Fill="#000000" Data="M0,0 H96 V96 H0 Z"/>""", "mc:ProcessContent=\":a\""));

        Assert.Equal(0, Pixel(pdf, 48, 48).R);
        Assert.Empty(pdf.Warnings);
    }

    [Theory]
    [InlineData(900, false)]
    [InlineData(1001, true)]
    public void LimitsTheAttributesOfMarkupThatUsesCompatibility(int attributes, bool refused)
    {
        string many = string.Concat(Enumerable.Range(0, attributes).Select(i => $"n:a{i}=\"\" "));
        using PdfDocument pdf = PdfDocument.FromXps(Compatible($"<Canvas {many}/>", ""));

        Assert.Equal(refused, Skipped(pdf));
    }

    private static byte[] Compatible(string content, string attributes)
    {
        XpsFile xps = new();
        xps.Document(Page(content, 96, 96, $"""xmlns:mc="{Compatibility}" xmlns:n="urn:newer" mc:Ignorable="n" {attributes}"""));
        return xps.Bytes();
    }

    // 14.1 canvases nest only so far, those inside visual brushes counted
    [Theory]
    [InlineData(10, false)]
    [InlineData(40, true)]
    public void LimitsCanvasesAcrossVisualBrushes(int canvases, bool refused)
    {
        string open = string.Concat(Enumerable.Repeat("<Canvas>", canvases));
        string close = string.Concat(Enumerable.Repeat("</Canvas>", canvases));
        string Filled(string fill) => $"""{open}<Path Fill="{fill}" Data="M0,0 H96 V96 H0 Z"/>{close}""";
        string brushes = string.Concat(Enumerable.Range(0, 16).Select(i =>
            $"""<VisualBrush x:Key="b{i}" Viewbox="0,0,96,96" Viewport="0,0,96,96"><VisualBrush.Visual>{Filled(i == 0 ? "#000000" : $"{{StaticResource b{i - 1}}}")}</VisualBrush.Visual></VisualBrush>"""));

        using PdfDocument pdf = Convert(Resources(brushes) + Filled("{StaticResource b15}"));

        Assert.Equal(refused, Skipped(pdf));
    }

    // 14.2 a geometry or matrix resource is read once, however many elements refer to it
    [Theory]
    [InlineData("geometry")]
    [InlineData("figures")]
    [InlineData("matrix")]
    public void ReadsASharedResourceOnce(string kind)
    {
        XpsFile File(int references)
        {
            (string resource, string path) = kind switch
            {
                "geometry" => (
                    $"""<PathGeometry x:Key="g">{string.Concat(Enumerable.Repeat("<PathFigure StartPoint=\"1,1\" IsFilled=\"false\"/>", 20_000))}</PathGeometry>""",
                    """<Path Data="{StaticResource g}" Fill="#000000"/>"""),
                "figures" => (
                    $"""<PathGeometry x:Key="g" Figures="M1,1{new string(' ', 1_000_000)}"/>""",
                    """<Path Data="{StaticResource g}" Fill="#000000"/>"""),
                _ => (
                    $"""<MatrixTransform x:Key="m" Matrix="1,0,0,1,0,{new string(' ', 1_000_000)}0"/>""",
                    """<Path RenderTransform="{StaticResource m}" Data="M0,0 H1 V1 Z" Fill="#000000"/>"""),
            };
            XpsFile xps = new();
            xps.Document(Page(Resources(resource) + string.Concat(Enumerable.Repeat(path, references)), 96, 96));
            return xps;
        }

        (long once, _) = Measure(File(1));
        (long often, bool skipped) = Measure(File(200));

        Assert.InRange(often - once, long.MinValue, 40_000_000);
        Assert.False(skipped);
    }

    // 14.2 a geometry that has to be read again for each place it is seen from costs its size each time
    [Fact]
    public void ChargesForReadingAGeometryAgain()
    {
        XpsFile xps = new();
        string figures = string.Concat(Enumerable.Repeat("<PathFigure StartPoint=\"1,1\" IsFilled=\"false\"/>", 20_000));
        xps.Add("/shared.dict", "application/vnd.ms-package.xps-resourcedictionary+xml",
            $"""<ResourceDictionary xmlns="{Microsoft}" xmlns:x="{Microsoft}/resourcedictionary-key"><MatrixTransform x:Key="m" Matrix="1,0,0,1,0,0"/><PathGeometry x:Key="g" Transform="{"{"}StaticResource m{"}"}">{figures}</PathGeometry></ResourceDictionary>""");

        // Each outer canvas has resources of its own, so the dictionary inside it is seen from a place of its own.
        string canvases = string.Concat(Enumerable.Range(0, 400).Select(i =>
            $"""<Canvas><Canvas.Resources><ResourceDictionary><SolidColorBrush x:Key="c" Color="#000000"/></ResourceDictionary></Canvas.Resources><Canvas><Canvas.Resources><ResourceDictionary Source="/shared.dict"/></Canvas.Resources><Path Data="{"{"}StaticResource g{"}"}" Fill="#000000"/></Canvas></Canvas>"""));
        xps.Document(Page(canvases, 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.True(Skipped(pdf));
    }

    // 18.6.8 the dots of figures of no length count toward what a document may repeat
    [Fact]
    public void ChargesForDots()
    {
        string figures = string.Concat(Enumerable.Repeat("<PathFigure StartPoint=\"5,5\"><PolyLineSegment Points=\"5,5\"/></PathFigure>", 1000));
        string paths = string.Concat(Enumerable.Repeat("""<Path Data="{StaticResource g}" Stroke="#000000" StrokeStartLineCap="Round"/>""", 200));

        using PdfDocument pdf = Convert(Resources($"""<PathGeometry x:Key="g">{figures}</PathGeometry>""") + paths);

        Assert.True(Skipped(pdf));
    }

    // 16.1 structure elements that no content came to are taken away in linear time
    [Fact]
    [Trait("Category", "Timing")]
    public void TakesAwayManyEmptyStructureElementsInLinearTime()
    {
        XpsFile xps = new();
        xps.Document(Page(Line("a", 20), 96, 96));
        Fragments(xps, 1, $"""<StoryFragment StoryName="a">{string.Concat(Enumerable.Repeat("<ParagraphStructure/>", 15_000))}</StoryFragment>""");
        byte[] bytes = xps.Bytes();

        Stopwatch time = Stopwatch.StartNew();
        using PdfDocument pdf = PdfDocument.FromXps(bytes);

        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(3));
        Assert.DoesNotContain(pdf.Structure.Root!.DescendantsAndSelf(), e => e.Type == PdfStructureType.Sect);
    }
}
