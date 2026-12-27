using System.Text;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Charts;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary>How particular chart settings and values draw, as Excel draws them.</summary>
public sealed class ChartDrawingRulesTests
{
    private const int Width = 360;
    private const int Height = 216;
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    private static Chart Xml(string plotArea, string extra = "", string view = "")
    {
        string part = "<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">"
            + "<c:chart><c:autoTitleDeleted val=\"1\"/>" + view + "<c:plotArea>" + plotArea + "</c:plotArea>" + extra + "</c:chart></c:chartSpace>";
        return Chart.Load(new MemoryStream(Encoding.UTF8.GetBytes(part)));
    }

    private static string Text(IEnumerable<string> values) => string.Concat(values.Select((v, i) => $"<c:pt idx=\"{i}\"><c:v>{v}</c:v></c:pt>"));

    private static string Fill(string color) => color == "none" ? "<c:spPr><a:noFill/></c:spPr>" : "<c:spPr><a:solidFill><a:srgbClr val=\"" + color + "\"/></a:solidFill></c:spPr>";

    /// <summary>A series of values, filled in a colour or left to the chart, over categories A, B and so on.</summary>
    private static string Series(int index, string? color, string extra, params double[] values)
    {
        string[] names = [.. Enumerable.Range(0, values.Length).Select(i => ((char)('A' + i)).ToString())];
        return $"<c:ser><c:idx val=\"{index}\"/><c:order val=\"{index}\"/><c:tx><c:v>S{index}</c:v></c:tx>" + (color is null ? "" : Fill(color)) + extra
            + $"<c:cat><c:strLit><c:ptCount val=\"{values.Length}\"/>{Text(names)}</c:strLit></c:cat>"
            + $"<c:val><c:numLit><c:ptCount val=\"{values.Length}\"/>{Text(values.Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture)))}</c:numLit></c:val></c:ser>";
    }

    private static string Axes(bool categoriesReversed = false, string scaling = "", bool depth = false, bool depthReversed = false) =>
        "<c:catAx><c:axId val=\"1\"/><c:scaling><c:orientation val=\"" + (categoriesReversed ? "maxMin" : "minMax") + "\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"b\"/><c:crossAx val=\"2\"/></c:catAx>"
        + "<c:valAx><c:axId val=\"2\"/><c:scaling><c:orientation val=\"minMax\"/>" + scaling + "</c:scaling><c:delete val=\"0\"/><c:axPos val=\"l\"/><c:crossAx val=\"1\"/></c:valAx>"
        + (depth ? "<c:serAx><c:axId val=\"3\"/><c:scaling><c:orientation val=\"" + (depthReversed ? "maxMin" : "minMax") + "\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"b\"/><c:crossAx val=\"2\"/></c:serAx>" : "");

    private static Raster<Rgba8> Drawn(Chart chart, int width = Width, int height = Height)
    {
        Raster<Rgba8> raster = Raster.Create(width, height, White);
        using RasterCanvas<Rgba8> canvas = new(raster);
        chart.Draw(canvas, new RectF(0, 0, width, height));
        return raster;
    }

    private static List<(int X, int Y)> Where(Raster<Rgba8> raster, Func<Rgba8, bool> match)
    {
        List<(int X, int Y)> found = [];
        for (int y = 0; y < raster.Height; y++)
        {
            ReadOnlySpan<Rgba8> row = raster.Row(y);
            for (int x = 0; x < raster.Width; x++)
            {
                if (match(row[x]))
                {
                    found.Add((x, y));
                }
            }
        }

        return found;
    }

    private static bool Red(Rgba8 c) => c.R > 90 && c.G < 60 && c.B < 60;

    private static bool Blue(Rgba8 c) => c.B > 90 && c.R < 60 && c.G < 60;

    private static bool Green(Rgba8 c) => c.G > 200 && c.R < 60 && c.B < 60;

    private static bool Same(Raster<Rgba8> a, Raster<Rgba8> b)
    {
        for (int y = 0; y < a.Height; y++)
        {
            if (!a.Row(y).SequenceEqual(b.Row(y)))
            {
                return false;
            }
        }

        return true;
    }

    [Fact]
    public void ABarChartsOuterCategoryLevelsStandBesideTheAxis()
    {
        static Chart Bars(string outerA, string outerB) => Xml(
            "<c:barChart><c:barDir val=\"bar\"/><c:grouping val=\"clustered\"/><c:ser><c:idx val=\"0\"/><c:order val=\"0\"/>"
            + "<c:cat><c:multiLvlStrRef><c:multiLvlStrCache><c:ptCount val=\"4\"/><c:lvl>" + Text(["Q1", "Q2", "Q1", "Q2"]) + "</c:lvl>"
            + "<c:lvl><c:pt idx=\"0\"><c:v>" + outerA + "</c:v></c:pt><c:pt idx=\"2\"><c:v>" + outerB + "</c:v></c:pt></c:lvl></c:multiLvlStrCache></c:multiLvlStrRef></c:cat>"
            + "<c:val><c:numLit><c:ptCount val=\"4\"/>" + Text(["4", "6", "5", "7"]) + "</c:numLit></c:val></c:ser><c:axId val=\"1\"/><c:axId val=\"2\"/></c:barChart>"
            + Axes().Replace("axPos val=\"b\"", "axPos val=\"x\"", StringComparison.Ordinal).Replace("axPos val=\"l\"", "axPos val=\"b\"", StringComparison.Ordinal).Replace("axPos val=\"x\"", "axPos val=\"l\"", StringComparison.Ordinal));

        using Raster<Rgba8> named = Drawn(Bars("2023", "2024"));
        using Raster<Rgba8> other = Drawn(Bars("1111", "8888"));
        Assert.False(Same(named, other));
    }

    [Fact]
    public void AHistogramWithManyBinsStillSpreadsItsValuesOverThem()
    {
        Chart chart = Chart.Create(ChartType.Histogram);
        chart.Plots[0].Series.Add([.. Enumerable.Range(0, 5001).Select(i => (double?)i)]);
        chart.Plots[0].Series[0].Binning.BinSize = 1;

        (string[] names, double[] heights) = new ChartRenderer(chart, null).BinsOf(chart.Plots[0].Series[0]);

        Assert.Equal(1000, heights.Length);
        Assert.Equal(1000, names.Length);
        Assert.Equal(5001, heights.Sum());
        Assert.True(heights.Max() <= 6, heights.Max().ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ABlankMiddleLevelDoesNotTakeTheNameFromAnotherBranch()
    {
        static string Level(params string[] names) => "<cx:lvl ptCount=\"3\">" + string.Concat(names.Select((n, i) => n.Length == 0 ? "" : $"<cx:pt idx=\"{i}\">{n}</cx:pt>")) + "</cx:lvl>";
        string part = "<cx:chartSpace xmlns:cx=\"http://schemas.microsoft.com/office/drawing/2014/chartex\"><cx:chartData><cx:data id=\"0\">"
            + "<cx:strDim type=\"cat\">" + Level("Week 4", "", "Week 1") + Level("Mar", "", "") + Level("1st", "2nd", "") + "</cx:strDim>"
            + "<cx:numDim type=\"size\"><cx:lvl ptCount=\"3\"><cx:pt idx=\"0\">10</cx:pt><cx:pt idx=\"1\">50</cx:pt><cx:pt idx=\"2\">20</cx:pt></cx:lvl></cx:numDim>"
            + "</cx:data></cx:chartData><cx:chart><cx:plotArea><cx:plotAreaRegion><cx:series layoutId=\"sunburst\"><cx:dataId val=\"0\"/></cx:series></cx:plotAreaRegion></cx:plotArea></cx:chart></cx:chartSpace>";
        Chart chart = Chart.Load(new MemoryStream(Encoding.UTF8.GetBytes(part)));
        ChartRenderer renderer = new(chart, null);

        List<ChartRenderer.TreeNode> top = renderer.TreeOf(chart.Plots[0].Series[0]);

        Assert.Equal(["1st", "2nd"], top.Select(n => n.Name));
        Assert.Equal(["Mar"], top[0].Children.Select(n => n.Name));
        Assert.DoesNotContain(top[1].Children, n => n.Name == "Mar");

        // A blank with something deeper on its row still goes on with its own branch's name.
        Assert.Equal(["Week 1"], top[1].Children.Select(n => n.Name));
    }

    [Theory]
    [InlineData(ChartTrendlineType.Exponential, 1.0)]
    [InlineData(ChartTrendlineType.Polynomial, 0.0)]
    public void ASetInterceptHoldsForTheCurve(ChartTrendlineType type, double intercept)
    {
        List<(double X, double Y)> data = [(1, 3), (2, 7), (3, 12), (4, 20)];

        Func<double, double> fit = ChartRenderer.Fit(type, 2, data, intercept)!;

        Assert.Equal(intercept, fit(0), 9);
    }

    [Theory]
    [InlineData(2, 0.0001)]
    [InlineData(3, 45000)]
    public void APolynomialFitsSmallAndLargeValuesOfX(int order, double start)
    {
        double step = start < 1 ? 0.0001 : 1;
        List<(double X, double Y)> data = [.. Enumerable.Range(0, 10).Select(i => (start + (i * step), (double)((i * i) + 1)))];

        Func<double, double> fit = ChartRenderer.Fit(ChartTrendlineType.Polynomial, order, data, null)!;

        foreach ((double x, double y) in data)
        {
            Assert.Equal(y, fit(x), 4);
        }
    }

    [Fact]
    public void ALinearTrendlineFitsTimesASecondApart()
    {
        List<(double X, double Y)> data = [.. Enumerable.Range(0, 60).Select(i => (1_700_000_000.0 + i, (double)i))];

        Func<double, double> fit = ChartRenderer.Fit(ChartTrendlineType.Linear, 2, data, null)!;

        foreach ((double x, double y) in data)
        {
            Assert.Equal(y, fit(x), 3);
        }
    }

    [Fact]
    public void ABoxChartsMeanLineRunsLeftToRightWhateverTheRowOrder()
    {
        static Chart Boxes(string categories, double[] values)
        {
            Chart chart = Chart.Create(ChartType.BoxWhisker);
            string[] first = ["A", "A", "B", "B", "C", "C"];
            chart.Plots[0].Series.Add([1, 2, 3, 4, 5, 6], first, "One").ShowMeanLine = true;
            chart.Plots[0].Series.Add(values.Select(v => (double?)v), categories.Select(c => c.ToString()), "Two").ShowMeanLine = true;
            return chart;
        }

        using Raster<Rgba8> inOrder = Drawn(Boxes("AABBCC", [1, 2, 8, 9, 3, 4]));
        using Raster<Rgba8> shuffled = Drawn(Boxes("AACCBB", [1, 2, 3, 4, 8, 9]));

        Assert.True(Same(inOrder, shuffled));
    }

    [Theory]
    [InlineData("pie")]
    [InlineData("bar")]
    public void TheSliceForTheSecondPlotIsLabelledLikeTheOthers(string type)
    {
        Chart chart = Xml("<c:ofPieChart><c:ofPieType val=\"" + type + "\"/><c:varyColors val=\"1\"/>"
            + Series(0, null, "<c:dLbls><c:numFmt formatCode=\"$#,##0.00\" sourceLinked=\"0\"/><c:showVal val=\"1\"/><c:showCatName val=\"1\"/></c:dLbls>", 50, 30, 0.1, 0.2)
            + "<c:splitType val=\"cust\"/><c:custSplit><c:secondPiePt val=\"2\"/><c:secondPiePt val=\"3\"/></c:custSplit></c:ofPieChart>");
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, Width, Height));
        using (PdfCanvas canvas = new(page))
        {
            chart.Draw(canvas, new RectF(0, 0, Width, Height));
        }

        using MemoryStream saved = new();
        pdf.Save(saved);
        using PdfDocument opened = PdfDocument.Open(saved.ToArray());
        string text = opened.Pages[0].ExtractText();

        Assert.Contains("Other", text, StringComparison.Ordinal);
        Assert.Contains("$0.30", text, StringComparison.Ordinal);
        Assert.DoesNotContain("0.3000000", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADateAxisJoinsPointsInDateOrder(bool area)
    {
        // March, January, February: in date order the values rise to February's and fall again.
        string cells = "<c:cat><c:numLit><c:formatCode>m/d/yyyy</c:formatCode><c:ptCount val=\"3\"/>" + Text(["45352", "45292", "45323"]) + "</c:numLit></c:cat>"
            + "<c:val><c:numLit><c:ptCount val=\"3\"/>" + Text(["1", "1", "5"]) + "</c:numLit></c:val>";
        string series = "<c:ser><c:idx val=\"0\"/><c:order val=\"0\"/>" + (area ? Fill("FF0000") : "<c:spPr><a:ln w=\"25400\"><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:ln></c:spPr><c:marker><c:symbol val=\"none\"/></c:marker>") + cells + "</c:ser>";
        string plot = area ? "<c:areaChart><c:grouping val=\"standard\"/>" : "<c:lineChart><c:grouping val=\"standard\"/>";
        Chart chart = Xml(plot + series + "<c:axId val=\"1\"/><c:axId val=\"2\"/>" + (area ? "</c:areaChart>" : "</c:lineChart>")
            + Axes().Replace("<c:catAx>", "<c:dateAx>", StringComparison.Ordinal).Replace("</c:catAx>", "</c:dateAx>", StringComparison.Ordinal));
        using Raster<Rgba8> raster = Drawn(chart);
        List<(int X, int Y)> red = Where(raster, Red);
        ChartBoxes boxes = new ChartRenderer(chart, null).Layout(Width, Height);
        DrawnAxis dates = boxes.Axes.First(a => a.IsCategories);
        DrawnAxis values = boxes.Axes.First(a => !a.IsCategories);
        int middle = (int)((dates.Category(2, boxes.Plot) + dates.Category(0, boxes.Plot)) / 2);
        int low = (int)values.Value(1, boxes.Plot);

        // Halfway from February to March: a flat line from March back to January would run here, the tent does not.
        if (area)
        {
            Assert.Contains(red, p => p.X == middle && p.Y < low - 20);
        }
        else
        {
            Assert.DoesNotContain(red, p => p.X == middle && Math.Abs(p.Y - low) <= 2);
        }
    }

    [Theory]
    [InlineData("pieChart")]
    [InlineData("doughnutChart")]
    public void APieDrawsNegativeValuesByTheirSize(string kind)
    {
        Chart chart = Xml("<c:" + kind + "><c:varyColors val=\"1\"/>" + Series(0, null, "<c:dLbls><c:showVal val=\"0\"/><c:showPercent val=\"1\"/></c:dLbls>", 30, -20, 50) + "</c:" + kind + ">");
        ChartRenderer renderer = new(chart, null);
        using Raster<Rgba8> raster = Raster.Create(Width, Height, White);
        using RasterCanvas<Rgba8> canvas = new(raster);
        renderer.Draw(canvas, new RectF(0, 0, Width, Height));

        Assert.Equal(["30%", "20%", "50%"], renderer.DrawnLabels.Select(l => l.Text));
    }

    private static Chart Bars3D(string inner, bool reversed = false, string shape = "box", string direction = "col") => Xml(
        "<c:bar3DChart><c:barDir val=\"" + direction + "\"/><c:grouping val=\"clustered\"/>" + inner + "<c:shape val=\"" + shape + "\"/><c:axId val=\"1\"/><c:axId val=\"2\"/></c:bar3DChart>" + Axes(reversed));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClusteredThreeDimensionalBarsMirrorWithTheirCategories(bool reversed)
    {
        using Raster<Rgba8> raster = Drawn(Bars3D(Series(0, "FF0000", "", 5) + Series(1, "0000FF", "", 5), reversed));

        double red = Where(raster, Red).Average(p => p.X);
        double blue = Where(raster, Blue).Average(p => p.X);

        Assert.Equal(reversed, red > blue);
    }

    [Theory]
    [InlineData("coneToMax")]
    [InlineData("pyramidToMax")]
    public void AShapeTowardsTheMaximumStaysInItsPlaceForNegativeValues(string shape)
    {
        using Raster<Rgba8> raster = Drawn(Bars3D(Series(0, "FF0000", "", 10, -100), shape: shape));
        using Raster<Rgba8> plain = Drawn(Bars3D(Series(0, "FF0000", "", 10, -100)));

        static int Span(Raster<Rgba8> r)
        {
            List<(int X, int Y)> red = Where(r, Red);
            return red.Max(p => p.X) - red.Min(p => p.X);
        }

        Assert.True(Span(raster) <= Span(plain) + 6, $"{Span(raster)} against {Span(plain)}");
    }

    [Theory]
    [InlineData(-5.0)]
    [InlineData(5.0)]
    public void ACylinderShowsItsUpperEnd(double value)
    {
        using Raster<Rgba8> raster = Drawn(Bars3D(Series(0, "FF0000", "", value), shape: "cylinder"));
        Rgba8 top = new((byte)(255 * 0.76f), 0, 0, 255);
        List<(int X, int Y)> red = Where(raster, Red);
        List<(int X, int Y)> caps = Where(raster, c => c == top);

        Assert.NotEmpty(caps);
        double middle = (red.Min(p => p.Y) + red.Max(p => p.Y)) / 2.0;
        Assert.All(caps, p => Assert.True(p.Y < middle, $"cap at {p.Y}, middle {middle}"));
    }

    [Fact]
    public void AReversedThreeDimensionalAreaKeepsItsTops()
    {
        static Chart Area(bool reversed) => Xml("<c:area3DChart><c:grouping val=\"standard\"/>" + Series(0, "FF0000", "", 3, 3, 3) + "<c:axId val=\"1\"/><c:axId val=\"2\"/></c:area3DChart>" + Axes(reversed));
        Rgba8 top = new((byte)(255 * 0.76f), 0, 0, 255);
        using Raster<Rgba8> straight = Drawn(Area(false));
        using Raster<Rgba8> mirrored = Drawn(Area(true));

        int wanted = Where(straight, c => c == top).Count;
        Assert.True(wanted > 50, wanted.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(Where(mirrored, c => c == top).Count > wanted / 2);
    }

    private static Chart Surface(bool categoriesReversed = false, bool depthReversed = false, string scaling = "", string first = "S0", string second = "S1", params double[] values)
    {
        double[] row = values.Length > 0 ? values : [94, 10, 10];
        string series = Series(0, null, "", row).Replace("<c:v>S0</c:v>", "<c:v>" + first + "</c:v>", StringComparison.Ordinal)
            + Series(1, null, "", row).Replace("<c:v>S1</c:v>", "<c:v>" + second + "</c:v>", StringComparison.Ordinal);
        return Xml(
            "<c:surface3DChart><c:wireframe val=\"0\"/>" + series + "<c:axId val=\"1\"/><c:axId val=\"2\"/><c:axId val=\"3\"/></c:surface3DChart>" + Axes(categoriesReversed, scaling, true, depthReversed),
            "<c:legend><c:legendPos val=\"r\"/></c:legend>");
    }

    [Fact]
    public void ASurfacesBandsReachAnEndThatIsNotOnAStep()
    {
        Chart chart = Surface(scaling: "<c:max val=\"95\"/><c:min val=\"0\"/>");
        ChartRenderer renderer = new(chart, null);
        renderer.Layout(Width, Height);

        Assert.Contains(renderer.LegendTexts(), t => t.EndsWith("-95", StringComparison.Ordinal));
    }

    [Fact]
    public void ASurfaceMirrorsWithItsCategories()
    {
        using Raster<Rgba8> straight = Drawn(Surface());
        using Raster<Rgba8> mirrored = Drawn(Surface(categoriesReversed: true));

        static int Peak(Raster<Rgba8> r) => Where(r, c => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) > 40 && c.R < 250).Where(p => p.X < Width * 3 / 4).MinBy(p => p.Y).X;

        // The raised end is that of the first category, wherever the axis starts.
        Assert.True(Peak(straight) < Peak(mirrored), $"{Peak(straight)} against {Peak(mirrored)}");
    }

    [Fact]
    public void AReversedSeriesAxisMovesTheNamesWithTheirRows()
    {
        // Rows of the same values: swapping the names and reversing the axis draws the same picture.
        using Raster<Rgba8> straight = Drawn(Surface(first: "North", second: "A"));
        using Raster<Rgba8> mirrored = Drawn(Surface(depthReversed: true, first: "A", second: "North"));

        Assert.True(Same(straight, mirrored));
    }

    [Fact]
    public void AReversedSeriesAxisBringsTheLastThreeDimensionalColumnsToTheFront()
    {
        static Chart Columns(bool reversed) => Xml(
            "<c:bar3DChart><c:barDir val=\"col\"/><c:grouping val=\"standard\"/>" + Series(0, "FF0000", "", 10, 10) + Series(1, "0000FF", "", 5, 5)
            + "<c:axId val=\"1\"/><c:axId val=\"2\"/><c:axId val=\"3\"/></c:bar3DChart>" + Axes(depth: true, depthReversed: reversed));
        using Raster<Rgba8> straight = Drawn(Columns(false));
        using Raster<Rgba8> mirrored = Drawn(Columns(true));

        Assert.True(Where(mirrored, Blue).Count > 1.4 * Where(straight, Blue).Count);
    }

    private static Chart PieOfPie(string type, string extra, string color = "FF0000", string names = "") => Xml(
        "<c:ofPieChart><c:ofPieType val=\"" + type + "\"/><c:varyColors val=\"0\"/>"
        + Series(0, color, extra, 40, 30, 20, 10).Replace("<c:v>D</c:v>", "<c:v>" + (names.Length > 0 ? names : "D") + "</c:v>", StringComparison.Ordinal)
        + "</c:ofPieChart>");

    [Fact]
    public void ALongLabelDoesNotSqueezeABarOfPieAway()
    {
        Chart chart = PieOfPie("bar", "<c:dLbls><c:showVal val=\"0\"/><c:showCatName val=\"1\"/></c:dLbls>", names: new string('m', 80));
        using Raster<Rgba8> raster = Drawn(chart, 200, 150);

        // The pie and bar keep a place inside the chart, neither gone nor turned inside out over it.
        List<(int X, int Y)> red = Where(raster, Red);
        Assert.True(red.Count > 1000, red.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(red.Max(p => p.X) < 190 && red.Min(p => p.Y) > 5);
    }

    [Theory]
    [InlineData("pie")]
    [InlineData("bar")]
    public void APieOfPieSaysWhatItsPointsLabelsSay(string type)
    {
        const string All = "<c:dLbls><c:showVal val=\"1\"/></c:dLbls>";
        using Raster<Rgba8> shared = Drawn(PieOfPie(type, All));
        using Raster<Rgba8> deleted = Drawn(PieOfPie(type, "<c:dLbls><c:dLbl><c:idx val=\"3\"/><c:delete val=\"1\"/></c:dLbl><c:showVal val=\"1\"/></c:dLbls>"));
        using Raster<Rgba8> written = Drawn(PieOfPie(type, "<c:dLbls><c:dLbl><c:idx val=\"3\"/><c:tx><c:rich><a:bodyPr/><a:p><a:r><a:t>own words</a:t></a:r></a:p></c:rich></c:tx><c:showVal val=\"1\"/></c:dLbl><c:showVal val=\"1\"/></c:dLbls>"));

        Assert.False(Same(shared, deleted));
        Assert.False(Same(shared, written));
        Assert.False(Same(deleted, written));
    }

    [Theory]
    [InlineData("pie")]
    [InlineData("bar")]
    public void APieOfPieSliceWithNoFillIsLeftUnpainted(string type)
    {
        using Raster<Rgba8> raster = Drawn(PieOfPie(type, "", "none"));

        // Nothing but the greys of the outlines: a slice's automatic colour would be saturated.
        Assert.Empty(Where(raster, c => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) > 40));
    }

    [Theory]
    [InlineData("<c:bar3DChart><c:barDir val=\"col\"/><c:grouping val=\"clustered\"/>", "</c:bar3DChart>", true)]
    [InlineData("<c:pieChart><c:varyColors val=\"1\"/>", "</c:pieChart>", false)]
    [InlineData("<c:doughnutChart><c:varyColors val=\"1\"/>", "</c:doughnutChart>", false)]
    [InlineData("<c:ofPieChart><c:ofPieType val=\"pie\"/><c:varyColors val=\"1\"/>", "</c:ofPieChart>", false)]
    [InlineData("<c:surface3DChart><c:wireframe val=\"0\"/>", "</c:surface3DChart>", true)]
    public void ThePlotAreasOwnFillIsDrawnBehindEveryKindOfPlot(string start, string end, bool axes)
    {
        Chart chart = Xml(start + Series(0, "FF0000", "", 3, 2, 1) + (axes ? "<c:axId val=\"1\"/><c:axId val=\"2\"/>" : "") + end + (axes ? Axes() : "")
            + "<c:spPr><a:solidFill><a:srgbClr val=\"00FF00\"/></a:solidFill></c:spPr>");
        using Raster<Rgba8> raster = Drawn(chart);

        Assert.True(Where(raster, Green).Count > 1000);
    }
}
