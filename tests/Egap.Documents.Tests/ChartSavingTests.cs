using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egami.Pixels;

using Egap.Documents.Charts;

namespace Egap.Documents.Tests;

/// <summary>What the chart model reads from a part and writes to it.</summary>
public sealed class ChartSavingTests
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace Cx = "http://schemas.microsoft.com/office/drawing/2014/chartex";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private static Chart Parsed(string xml) => Chart.Load(new MemoryStream(Encoding.UTF8.GetBytes(xml)));

    /// <summary>A <c>c:</c> chart part around a plot area's content.</summary>
    private static Chart Classic(string plotArea, string extra = "") => Parsed(
        "<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">"
        + "<c:chart>" + extra + "<c:plotArea>" + plotArea + "</c:plotArea></c:chart></c:chartSpace>");

    private static string Bars(string inside) =>
        "<c:barChart><c:barDir val=\"col\"/><c:grouping val=\"clustered\"/>" + inside + "<c:axId val=\"1\"/><c:axId val=\"2\"/></c:barChart>"
        + "<c:catAx><c:axId val=\"1\"/><c:crossAx val=\"2\"/></c:catAx><c:valAx><c:axId val=\"2\"/><c:crossAx val=\"1\"/></c:valAx>";

    private static XElement Saved(Chart chart)
    {
        using MemoryStream stream = new();
        chart.Save(stream);
        stream.Position = 0;
        return XDocument.Load(stream).Root!;
    }

    [Fact]
    public void AThreeDimensionalLineChartNamesThreeAxes()
    {
        Chart chart = Chart.Create(ChartType.Line, threeD: true);
        XElement plot = Assert.Single(Saved(chart).Descendants(C + "line3DChart"));

        string[] ids = [.. plot.Elements(C + "axId").Select(e => (string)e.Attribute("val")!)];
        Assert.Equal(3, ids.Length);
        Assert.Equal(ids.Order(), Saved(chart).Descendants(C + "plotArea").Elements().Elements(C + "axId").Where(e => e.Parent!.Name != C + "line3DChart")
            .Select(e => (string)e.Attribute("val")!).Order());
    }

    [Theory]
    [InlineData(ChartType.Waterfall)]
    [InlineData(ChartType.Treemap)]
    [InlineData(ChartType.Sunburst)]
    [InlineData(ChartType.Funnel)]
    [InlineData(ChartType.Histogram)]
    [InlineData(ChartType.BoxWhisker)]
    [InlineData(ChartType.Pareto)]
    public void TheFirstSeriesAddedToANewerChartIsItsFirst(ChartType type)
    {
        Chart chart = Chart.Create(type);
        int before = chart.Plots[0].Series.Count;

        chart.Plots[0].Series.Add([10, 20, 5], ["a", "b", "c"], "North");

        Assert.Equal(before, chart.Plots[0].Series.Count);
        Assert.Equal("North", chart.Plots[0].Series[0].Name);
        Assert.Equal(3, chart.Plots[0].Series[0].Values.Numbers.Count);

        chart.Plots[0].Series.Add([1], ["a"], "South");
        Assert.Equal(before + 1, chart.Plots[0].Series.Count);
    }

    [Theory]
    [InlineData("ar-SA")]
    [InlineData("he-IL")]
    [InlineData("fa-IR")]
    public void NegativeAxisIdsAreReadInEveryCulture(string culture)
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            Chart chart = Classic(Bars("").Replace("val=\"1\"", "val=\"-2126539048\"", StringComparison.Ordinal));

            Assert.Equal(-2126539048, chart.Axes[0].Id);
            Assert.Equal(2, chart.Plots[0].Axes.Count);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void ALineBreakInATitleIsKept()
    {
        Chart chart = Classic(Bars(""), "<c:title><c:tx><c:rich><a:bodyPr/><a:p><a:r><a:t>Sales</a:t></a:r><a:br/><a:r><a:t>by region</a:t></a:r></a:p></c:rich></c:tx></c:title>");

        Assert.Equal("Sales\nby region", chart.Title.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FormattingSwitchedOffLabelsDropsTheSwitch(bool text)
    {
        Chart chart = Classic(Bars("<c:dLbls><c:delete val=\"1\"/></c:dLbls>"));
        ChartDataLabels labels = chart.Plots[0].DataLabels;

        if (text)
        {
            labels.TextFormat.Size = 12;
        }
        else
        {
            labels.Format.FillColor = ChartColor.FromRgb(new Rgba8(255, 0, 0, 255));
        }

        XElement saved = Assert.Single(Saved(chart).Descendants(C + "dLbls"));
        Assert.Empty(saved.Elements(C + "delete"));
        Assert.Single(saved.Elements(C + (text ? "txPr" : "spPr")));
        Assert.NotEmpty(saved.Elements(C + "showVal"));
    }

    [Theory]
    [InlineData(ChartLineDash.Dash)]
    [InlineData(null)]
    public void APresetDashReplacesCustomDashes(ChartLineDash? dash)
    {
        Chart chart = Classic(Bars("<c:ser><c:idx val=\"0\"/><c:order val=\"0\"/><c:spPr><a:ln><a:custDash><a:ds d=\"100000\" sp=\"100000\"/></a:custDash></a:ln></c:spPr></c:ser>"));

        chart.Plots[0].Series[0].Format.LineDash = dash;

        XElement line = Assert.Single(Saved(chart).Descendants(A + "ln"));
        Assert.Empty(line.Elements(A + "custDash"));
        Assert.Equal(dash is null ? 0 : 1, line.Elements(A + "prstDash").Count());
    }

    [Theory]
    [InlineData("<a:defRPr sz=\"1400\" b=\"0\"/>")]
    [InlineData("<a:defRPr/>")]
    public void ATitleRunsOwnLookWinsOverTheParagraphs(string paragraphDefault)
    {
        Chart chart = Classic(Bars(""), "<c:title><c:tx><c:rich><a:bodyPr/><a:p><a:pPr>" + paragraphDefault + "</a:pPr>"
            + "<a:r><a:rPr sz=\"2400\" b=\"1\" i=\"1\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill><a:latin typeface=\"Arial\"/></a:rPr><a:t>Sales</a:t></a:r></a:p></c:rich></c:tx></c:title>");
        ChartTextFormat look = chart.Title.TextFormat;

        Assert.Equal(24, look.Size);
        Assert.True(look.Bold);
        Assert.True(look.Italic);
        Assert.Equal("Arial", look.FontName);
        Assert.Equal(new Rgba8(255, 0, 0, 255), look.Color!.Rgb);
    }

    [Fact]
    public void FormattingATitleOfSeveralLinesReachesEveryLine()
    {
        Chart chart = Chart.Create(ChartType.Column);
        chart.Title.Text = "Sales\n2024";

        chart.Title.TextFormat.Size = 20;
        chart.Title.TextFormat.Color = ChartColor.FromRgb(new Rgba8(255, 0, 0, 255));
        chart.Title.TextFormat.FontName = "Arial";

        List<XElement> defaults = [.. Saved(chart).Descendants(C + "title").Descendants(A + "p").Select(p => p.Element(A + "pPr")!.Element(A + "defRPr")!)];
        Assert.Equal(2, defaults.Count);
        Assert.All(defaults, d =>
        {
            Assert.Equal("2000", (string?)d.Attribute("sz"));
            Assert.NotNull(d.Element(A + "solidFill"));
            Assert.Equal("Arial", (string?)d.Element(A + "latin")?.Attribute("typeface"));
        });
    }

    [Fact]
    public void ChangingAPlotsTypeKeepsTheSettingsBothTypesHave()
    {
        Chart chart = Classic(Bars("<c:varyColors val=\"1\"/><c:gapWidth val=\"50\"/><c:overlap val=\"-27\"/>"));

        ChartPlot bars = chart.Plots[0].ChangeType(ChartType.Bar);

        Assert.Equal(50, bars.GapWidth);
        Assert.Equal(-27, bars.Overlap);
        Assert.True(bars.VaryColors);
    }

    [Fact]
    public void ADoughnutTurnedToAPieKeepsItsStartingAngle()
    {
        Chart chart = Classic("<c:doughnutChart><c:varyColors val=\"1\"/><c:firstSliceAng val=\"90\"/><c:holeSize val=\"60\"/></c:doughnutChart>");

        chart.Plots[0].ChangeType(ChartType.Pie);

        XElement pie = Assert.Single(Saved(chart).Descendants(C + "pieChart"));
        Assert.Equal("90", (string?)pie.Element(C + "firstSliceAng")?.Attribute("val"));
        Assert.Empty(pie.Elements(C + "holeSize"));
    }

    [Fact]
    public void ANameFromSeveralCellsHoldsThemAll()
    {
        const string Cache = "<c:strRef><c:f>Sheet1!$B$1:$B$2</c:f><c:strCache><c:ptCount val=\"2\"/><c:pt idx=\"0\"><c:v>2024</c:v></c:pt><c:pt idx=\"1\"><c:v>Sales</c:v></c:pt></c:strCache></c:strRef>";
        Chart chart = Classic(Bars("<c:ser><c:idx val=\"0\"/><c:order val=\"0\"/><c:tx>" + Cache + "</c:tx></c:ser>"), "<c:title><c:tx>" + Cache + "</c:tx></c:title>");

        Assert.Equal("2024 Sales", chart.Plots[0].Series[0].Name);
        Assert.Equal("2024 Sales", chart.Title.Text);
    }

    [Fact]
    public void PercentagesWrittenWithASignAreRead()
    {
        Chart chart = Classic(Bars("<c:gapWidth val=\"219%\"/><c:overlap val=\"-27%\"/>"));

        Assert.Equal(219, chart.Plots[0].GapWidth);
        Assert.Equal(-27, chart.Plots[0].Overlap);
    }

    [Fact]
    public void ColourChangesWrittenWithASignAreRead()
    {
        Chart chart = Classic(Bars("<c:ser><c:idx val=\"0\"/><c:order val=\"0\"/><c:spPr><a:solidFill><a:srgbClr val=\"FF0000\"><a:lumMod val=\"75%\"/></a:srgbClr></a:solidFill></c:spPr></c:ser>"));

        ChartColorChange change = Assert.Single(chart.Plots[0].Series[0].Format.FillColor!.Changes);
        Assert.Equal(0.75, change.Value, 6);
    }

    [Fact]
    public void ANewerChartsFormattingComesBeforeItsColourMapOverride()
    {
        Chart chart = Parsed("<cx:chartSpace xmlns:cx=\"http://schemas.microsoft.com/office/drawing/2014/chartex\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">"
            + "<cx:chartData/><cx:chart><cx:plotArea><cx:plotAreaRegion/></cx:plotArea></cx:chart><cx:clrMapOvr bg1=\"lt1\"/></cx:chartSpace>");

        chart.Format.FillColor = ChartColor.FromRgb(new Rgba8(255, 0, 0, 255));
        chart.TextFormat.Size = 12;

        Assert.Equal(["chartData", "chart", "spPr", "txPr", "clrMapOvr"], Saved(chart).Elements().Select(e => e.Name.LocalName));
        Assert.Equal(Cx, Saved(chart).Name.Namespace);
    }
}
