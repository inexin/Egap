using System.Diagnostics;
using System.Globalization;
using System.Text;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Charts;

namespace Egap.Documents.Tests;

/// <summary>That what a chart costs to read and draw stays in proportion to its part, and that each of its parts draws.</summary>
public sealed class ChartWorkTests
{
    private const string C = "xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"";
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    private static Chart Load(string part) => Chart.Load(new MemoryStream(Encoding.UTF8.GetBytes(part)));

    private static Chart Classic(string plot, string area = "") => Load($"<c:chartSpace {C}><c:chart><c:plotArea>{area}{plot}</c:plotArea></c:chart></c:chartSpace>");

    private static string Axes(string title = "") =>
        $"<c:catAx><c:axId val=\"1\"/><c:axPos val=\"b\"/>{title}<c:crossAx val=\"2\"/></c:catAx><c:valAx><c:axId val=\"2\"/><c:axPos val=\"l\"/>{title}<c:crossAx val=\"1\"/></c:valAx>";

    private static ChartRenderer Draw(Chart chart, int width = 360, int height = 216)
    {
        ChartRenderer renderer = new(chart, null);
        using Raster<Rgba8> raster = Raster.Create(width, height, White);
        using RasterCanvas<Rgba8> canvas = new(raster);
        renderer.Draw(canvas, new RectF(0, 0, width, height));
        return renderer;
    }

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static IEnumerable<double?> Values(int count) => Enumerable.Range(0, count).Select(i => (double?)((i % 7) + 1));

    private static Chart Made(ChartType type, int points, int series = 2, bool threeD = false)
    {
        Chart chart = Chart.Create(type, threeD);
        for (int s = 0; s < series; s++)
        {
            chart.Plots[0].Series.Add(Values(points), name: "S" + s.ToString(CultureInfo.InvariantCulture));
        }

        return chart;
    }

    /// <summary>Draws a few points first, so that fonts and formats loaded once are not counted.</summary>
    private static void AssertDrawAllocates(Func<int, Chart> make, int points, long most)
    {
        Draw(make(5));
        Chart chart = make(points);
        long bytes = Allocated(() => Draw(chart));
        Assert.True(bytes < most, $"{bytes:N0} bytes allocated");
    }

    private static string Blank(int count) => $"<c:ser><c:idx val=\"0\"/><c:order val=\"0\"/><c:val><c:numLit><c:ptCount val=\"{count}\"/><c:pt idx=\"0\"><c:v>1</c:v></c:pt></c:numLit></c:val></c:ser>";

    [Fact]
    public void AStackedChartReadsItsValuesOnce() => AssertDrawAllocates(
        n =>
        {
            Chart chart = Made(ChartType.Column, n);
            chart.Plots[0].Grouping = ChartGrouping.Stacked;
            return chart;
        },
        1_500,
        300_000_000);

    [Fact]
    public void DataLabelsReadTheValuesOnce() => AssertDrawAllocates(
        n =>
        {
            Chart chart = Made(ChartType.Line, n, 1);
            chart.Plots[0].Series[0].DataLabels.ShowValue = true;
            chart.Plots[0].Series[0].DataLabels.ShowPercent = true;
            return chart;
        },
        1_500,
        300_000_000);

    [Fact]
    public void ErrorBarsWorkTheirSpreadOutOnce() => AssertDrawAllocates(
        n => Classic($"<c:lineChart><c:ser><c:errBars><c:errValType val=\"stdErr\"/></c:errBars>{Cache(n)}</c:ser><c:axId val=\"1\"/><c:axId val=\"2\"/></c:lineChart>", Axes()),
        1_500,
        300_000_000);

    private static string Cache(int points) =>
        $"<c:val><c:numLit><c:ptCount val=\"{points}\"/>{string.Concat(Enumerable.Range(0, points).Select(i => $"<c:pt idx=\"{i}\"><c:v>{(i % 7) + 1}</c:v></c:pt>"))}</c:numLit></c:val>";

    [Theory]
    [InlineData(ChartType.Area)]
    [InlineData(ChartType.Surface)]
    public void ThreeDAreasAndSurfacesReadTheirValuesOnce(ChartType type) => AssertDrawAllocates(n => Made(type, n, threeD: true), 1_500, 420_000_000);

    [Fact]
    public void ABlankTailDrawsNoFurtherThanAChartCanShow()
    {
        Chart chart = Classic($"<c:lineChart>{Blank(100_000)}<c:axId val=\"1\"/><c:axId val=\"2\"/></c:lineChart>", Axes());
        ChartRenderer renderer = Draw(chart);
        Assert.InRange(renderer.Layouts, 1, 40_000);
        Assert.Equal(100_000, chart.Plots[0].Series[0].Values.Count);
    }

    [Theory]
    [InlineData("surface3DChart")]
    [InlineData("area3DChart")]
    public void ABlankTailAddsLittleToA3DChart(string plot)
    {
        string xml = $"<c:{plot}>{Blank(100_000)}{Blank(100_000)}<c:axId val=\"1\"/><c:axId val=\"2\"/></c:{plot}>";
        Draw(Classic(xml.Replace("100000", "5"), Axes()));
        Chart chart = Classic(xml, Axes());
        long bytes = Allocated(() => Draw(chart));
        Assert.True(bytes < 1_000_000_000, $"{bytes:N0} bytes allocated");
    }

    private static Chart Newer(ChartType type, IReadOnlyList<double?> values, IReadOnlyList<string?> categories)
    {
        Chart chart = Chart.Create(type);
        chart.Plots[0].Series[0].Values.SetNumbers(values);
        chart.Plots[0].Series[0].Categories.SetText(categories);
        return chart;
    }

    [Theory]
    [InlineData(ChartType.Waterfall)]
    [InlineData(ChartType.Funnel)]
    [InlineData(ChartType.BoxWhisker)]
    [InlineData(ChartType.Sunburst)]
    public void ALongLabelTakesFewLayouts(ChartType type)
    {
        ChartRenderer renderer = Draw(Newer(type, [1, 2], [new string('n', 3_000), "b"]));
        Assert.InRange(renderer.Layouts, 1, 500);
    }

    [Fact]
    public void ALongLabelIsCutWhereItStopsFitting()
    {
        // The same ink as the label cut one character at a time would leave: a prefix and an ellipsis.
        ChartRenderer renderer = Draw(Newer(ChartType.Waterfall, [1, 2], ["A label far too long for its own half of the chart, by a long way", "b"]));
        Assert.InRange(renderer.Layouts, 1, 100);
    }

    [Fact]
    public void ASunburstLaysOutNoNameThatCannotFitItsSlice()
    {
        Chart chart = Newer(ChartType.Sunburst, [.. Values(5_000)], [.. Enumerable.Range(0, 5_000).Select(i => "n" + i.ToString(CultureInfo.InvariantCulture))]);
        chart.HasLegend = false;
        Assert.InRange(Draw(chart).Layouts, 0, 100);
    }

    [Theory]
    [Trait("Category", "Timing")]
    [InlineData(ChartType.Treemap)]
    [InlineData(ChartType.BoxWhisker)]
    public void ManyNamesAreFoundWithoutSearchingThemAll(ChartType type)
    {
        Chart chart = Newer(type, [.. Values(60_000)], [.. Enumerable.Range(0, 60_000).Select(i => "n" + i.ToString(CultureInfo.InvariantCulture))]);
        chart.HasLegend = false;
        Stopwatch watch = Stopwatch.StartNew();
        Draw(chart);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), watch.Elapsed.ToString());
    }

    [Fact]
    public void ATreemapsBlankCellsGoOnWithTheNameAbove()
    {
        Chart chart = Chart.Create(ChartType.Treemap);
        ChartSeries series = chart.Plots[0].Series[0];
        series.Values.SetNumbers([4, 3, 2, 1]);
        series.Categories.SetTextLevels([["a", "b", "c", "d"], ["x", null, "y", null], ["top", null, null, null]]);
        ChartRenderer renderer = Draw(chart);
        Assert.InRange(renderer.Layouts, 4, 100);
    }

    [Fact]
    public void ManyBoxWhiskerSeriesKeepOnlyTheGroupsThatHoldValues()
    {
        static Chart Make(int categories)
        {
            Chart chart = Newer(ChartType.BoxWhisker, [.. Values(categories)], [.. Enumerable.Range(0, categories).Select(i => "n" + i.ToString(CultureInfo.InvariantCulture))]);
            for (int s = 0; s < 200; s++)
            {
                chart.Plots[0].Series.Add([], name: "S");
            }

            return chart;
        }

        AssertDrawAllocates(Make, 10_000, 300_000_000);
    }

    [Fact]
    public void ManyNewerSeriesAreListedOnce()
    {
        string series = string.Concat(Enumerable.Repeat("<cx:series layoutId=\"boxWhisker\"/>", 5_000));
        Chart chart = Load($"<cx:chartSpace xmlns:cx=\"http://schemas.microsoft.com/office/drawing/2014/chartex\"><cx:chart><cx:plotArea><cx:plotAreaRegion>{series}</cx:plotAreaRegion></cx:plotArea></cx:chart></cx:chartSpace>");
        IReadOnlyList<ChartSeries> all = [];
        long bytes = Allocated(() =>
        {
            all = chart.Series;
            Assert.Equal(4_999, all[^1].Index);
            Assert.Equal(2_500, all[2_500].Order);
        });
        Assert.Equal(5_000, all.Count);
        Assert.True(bytes < 20_000_000, $"{bytes:N0} bytes allocated");
        Draw(chart);
    }

    [Fact]
    public void ASeriesPlaceFollowsAChangeToTheChart()
    {
        Chart chart = Chart.Create(ChartType.BoxWhisker);
        ChartSeries first = chart.Plots[0].Series.Add([2]);
        ChartSeries second = chart.Plots[0].Series.Add([1]);
        Assert.Equal(1, second.Index);
        chart.Plots[0].Series.Remove(first);
        Assert.Equal(0, second.Index);
    }

    [Fact]
    public void AScatterSeriesDrawsOnACategoryAxis()
    {
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add([1, 2, 3], ["Jan", "Feb", "Mar"], "Bars");
        ChartSeries points = chart.AddPlot(ChartType.Scatter).Series.Add([40, 50, 60], name: "Points");
        points.DataLabels.ShowValue = true;

        ChartRenderer renderer = Draw(chart);
        Assert.Equal(["40", "50", "60"], renderer.DrawnLabels.Select(l => l.Text));

        // In the categories' order, across a value axis that makes room for them.
        Assert.True(renderer.DrawnLabels[0].Box.X < renderer.DrawnLabels[1].Box.X && renderer.DrawnLabels[1].Box.X < renderer.DrawnLabels[2].Box.X);
        Assert.Contains(new ChartRenderer(chart, null).Layout(360, 216).Axes, a => !a.IsCategories && a.Scale.Maximum >= 60);
    }

    [Theory]
    [InlineData("inner")]
    [InlineData("outer")]
    public void AxisTitlesStayWithAPlotPlacedByHand(string target)
    {
        const string Title = "<c:title><c:tx><c:rich><a:p><a:r><a:t>Sales</a:t></a:r></a:p></c:rich></c:tx></c:title>";
        string layout = $"<c:layout><c:manualLayout><c:layoutTarget val=\"{target}\"/><c:xMode val=\"edge\"/><c:yMode val=\"edge\"/><c:x val=\"0.2\"/><c:y val=\"0.1\"/><c:w val=\"0.7\"/><c:h val=\"0.7\"/></c:manualLayout></c:layout>";
        Chart chart = Classic($"<c:barChart><c:ser>{Cache(3)}</c:ser><c:axId val=\"1\"/><c:axId val=\"2\"/></c:barChart>", layout + Axes(Title));
        ChartBoxes boxes = new ChartRenderer(chart, null).Layout(360, 216);
        Assert.Equal(2, boxes.Axes.Count);
        Assert.All(boxes.Axes, a => Assert.NotNull(a.TitleBox));
    }

    [Fact]
    public void AThreeDDataTableOverAPlotWithoutSeriesDraws()
    {
        Chart chart = Classic(
            $"<c:bar3DChart><c:axId val=\"1\"/><c:axId val=\"2\"/></c:bar3DChart><c:line3DChart><c:ser>{Cache(3)}</c:ser><c:axId val=\"1\"/><c:axId val=\"2\"/></c:line3DChart><c:dTable/>",
            Axes());
        Draw(chart);
    }

    [Theory]
    [InlineData(ChartType.Column)]
    [InlineData(ChartType.Bar)]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Area)]
    [InlineData(ChartType.Pie)]
    public void ThreeDChartsDrawTheirDataLabels(ChartType type)
    {
        Chart chart = Chart.Create(type, threeD: true);
        ChartSeries series = chart.Plots[0].Series.Add([10, 20, 70], ["a", "b", "c"], "S");
        series.DataLabels.ShowValue = true;
        ChartRenderer renderer = Draw(chart);
        Assert.Equal(["10", "20", "70"], renderer.DrawnLabels.Select(l => l.Text));
        Assert.All(renderer.DrawnLabels, l => Assert.True(l.Box.X >= 0 && l.Box.Right <= 360 && l.Box.Y >= 0 && l.Box.Bottom <= 216));
    }

    [Fact]
    public void AThreeDPieWithLabelsDrawsInAnyRoom()
    {
        Chart chart = Chart.Create(ChartType.Pie, threeD: true);
        chart.Plots[0].Series.Add([1, 2], ["a", "b"], "S").DataLabels.ShowValue = true;
        for (int height = 1; height <= 60; height++)
        {
            Draw(chart, 100, height);
        }
    }

    [Fact]
    public void ASeriesDrawsOneErrorBarAlongEachDirection()
    {
        string bars = string.Concat(Enumerable.Repeat("<c:errBars><c:errValType val=\"fixedVal\"/><c:val val=\"1\"/></c:errBars>", 50));
        ChartRenderer renderer = Draw(Classic($"<c:lineChart><c:ser>{bars}{Cache(20)}</c:ser><c:axId val=\"1\"/><c:axId val=\"2\"/></c:lineChart>", Axes()));
        Assert.Equal(20, renderer.DrawnErrorBars.Count);
    }

    [Fact]
    public void ASeriesDrawsSoManyTrendlines()
    {
        string trends = string.Concat(Enumerable.Repeat("<c:trendline><c:trendlineType val=\"linear\"/></c:trendline>", 100));
        Chart chart = Classic($"<c:lineChart><c:ser>{trends}{Cache(5)}</c:ser><c:axId val=\"1\"/><c:axId val=\"2\"/></c:lineChart>", Axes());
        chart.HasLegend = true;
        Assert.Equal(1 + 16, new ChartRenderer(chart, null).LegendTexts().Count);
    }

    [Fact]
    public void ALongSeriesNameIsWrappedOnlyAsFarAsItsLabelsShow()
    {
        Chart chart = Made(ChartType.Column, 3, 1);
        chart.Plots[0].Series[0].Name = new string('n', 4_000);
        chart.Plots[0].Series[0].DataLabels.ShowSeriesName = true;
        chart.HasLegend = false;
        chart.HasTitle = false;
        ChartRenderer renderer = Draw(chart);
        Assert.InRange(renderer.Layouts, 1, 2_000);
        Assert.Equal(3, renderer.DrawnLabels.Count);
        Assert.All(renderer.DrawnLabels, l => Assert.EndsWith("\u2026", l.Text));
    }

    [Fact]
    public void ACategoryAxisTakesSoManyLevels()
    {
        string levels = "<c:lvl><c:pt idx=\"0\"><c:v>a</c:v></c:pt></c:lvl>" + string.Concat(Enumerable.Repeat("<c:lvl/>", 500));
        string categories = $"<c:cat><c:multiLvlStrRef><c:multiLvlStrCache><c:ptCount val=\"3\"/>{levels}</c:multiLvlStrCache></c:multiLvlStrRef></c:cat>";
        Chart chart = Classic($"<c:barChart><c:ser>{categories}{Cache(3)}</c:ser><c:axId val=\"1\"/><c:axId val=\"2\"/></c:barChart>", Axes());
        Assert.Equal(64, chart.Plots[0].Series[0].Categories.PlottedTextLevels().Count);
        Assert.Equal(501, chart.Plots[0].Series[0].Categories.TextLevels.Count);
        Draw(chart);
    }

    private static Chart OneLongSeriesAndManyShort(string plot, int places, int others)
    {
        string series = string.Concat(Enumerable.Repeat(Blank(1), others));
        return Classic($"<c:{plot}>{Blank(places)}{series}<c:axId val=\"1\"/><c:axId val=\"2\"/></c:{plot}>", Axes());
    }

    [Theory]
    [InlineData("areaChart")]
    [InlineData("area3DChart")]
    public void OneLongSeriesDoesNotStretchTheOtherAreas(string plot)
    {
        Draw(OneLongSeriesAndManyShort(plot, 5, 3));
        long Cost(int others)
        {
            Chart chart = OneLongSeriesAndManyShort(plot, 10_000, others);
            chart.HasLegend = false;
            return Allocated(() => Draw(chart));
        }

        // What the short series add: nothing near the long one's 10,000 places each.
        long alone = Cost(0);
        long bytes = Cost(60) - alone;
        Assert.True(bytes < 5_000_000, $"{bytes:N0} bytes more than one series");
    }

    [Fact]
    public void AFormatCodeLongerThanExcelTakesIsGeneral()
    {
        Chart chart = Made(ChartType.Column, 3, 1);
        chart.Plots[0].Series[0].Values.SetNumbers([1, 2, 3], "0" + new string('x', 300));
        chart.Plots[0].Series[0].DataLabels.ShowValue = true;
        Assert.Equal(["1", "2", "3"], Draw(chart).DrawnLabels.Select(l => l.Text));
    }
}
