using System.Buffers;
using System.Globalization;
using System.Xml.Linq;

using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Charts;

using static Egap.Documents.Odf.OdfNames;

using Theme = Egap.Documents.Theme;

namespace Egap.Presentations.Odp;

/// <summary>
/// A DrawingML chart (ECMA-376 Part 1, 21.2) as an ODF chart object (ODF 1.3 Part 3, 11): the office:chart document with its
/// chart:chart, the plot area's axes and series, the title and legend, and the chart's own data table ("local-table") the series
/// take their values from. Every colour, line and font is written resolved, as the chart's theme and style give them, so that
/// an application draws the chart as Egap does without the PowerPoint chart style. A plot ODF has no class for takes the class
/// nearest it: a pie of pie or bar of pie a pie, a surface a line chart.
/// </summary>
internal sealed class OdpChartWriter
{
    private static readonly XNamespace ChartNs = OdpWriter.ChartNs;
    private static readonly XNamespace Dr3dNs = OdpWriter.Dr3dNs;
    private const string Table = "local-table";
    private const int MaxSeries = 255;

    /// <summary>The most levels of category labels joined into one.</summary>
    private const int MaxLevels = 16;
    private static readonly SearchValues<char> ElapsedUnits = SearchValues.Create("hmsHMS");

    private readonly Chart chart;
    private readonly Theme theme;
    private readonly ChartPalette palette;
    private readonly double width, height;
    private readonly OdpStyleSet styles = new("ch");
    private readonly OdpNamedStyles named = new();
    private readonly List<Column> columns = [];
    private readonly int seriesCount;
    private readonly float baseSize;
    private readonly bool baseSizeSet;
    private readonly long maxCells;

    /// <summary>The cells with a value or text that the data table holds.</summary>
    public long Cells { get; private set; }

    /// <summary>A chart for a frame <paramref name="width"/> by <paramref name="height"/> points, its colours from <paramref name="theme"/>.</summary>
    public OdpChartWriter(Chart chart, Theme theme, double width, double height, long maxCells)
    {
        this.maxCells = maxCells;
        this.chart = chart;
        this.theme = theme;
        this.width = width;
        this.height = height;
        palette = new ChartPalette(theme, chart.Style ?? 2);
        seriesCount = chart.Series.Count;
        baseSizeSet = chart.TextFormat.Size is not null;
        baseSize = (float)(chart.TextFormat.Size is > 0 and < 1000 ? chart.TextFormat.Size.Value : 10);
    }

    /// <summary>Whether the chart can be written as an ODF chart: a classic chart (<c>c:</c>, not <c>cx:</c>) whose plots all have an ODF class.</summary>
    public static bool Writes(Chart chart) =>
        !chart.IsExtended && chart.Plots.Count > 0 && chart.Plots.All(p => Class(p) is not null) && chart.Series.Count is > 0 and <= MaxSeries;

    /// <summary>The ODF chart class (without its prefix) of a plot, or null when there is none near it.</summary>
    private static string? Class(ChartPlot plot) => plot.Type switch
    {
        ChartType.Column or ChartType.Bar => "bar",
        ChartType.Line or ChartType.Surface => "line",
        ChartType.Area => "area",
        ChartType.Pie or ChartType.PieOfPie or ChartType.BarOfPie => "circle",
        ChartType.Doughnut => "ring",
        ChartType.Scatter => "scatter",
        ChartType.Bubble => "bubble",
        // PowerPoint knows no chart:filled-radar: its filled radar is a radar whose series are filled and have no symbols.
        ChartType.Radar => "radar",
        ChartType.Stock => "stock",
        _ => null,
    };

    /// <summary>The chart object's content.xml and styles.xml roots.</summary>
    public (XElement Content, XElement Styles) Write()
    {
        ChartPlot main = chart.Plots[0];
        string kind = Class(main)!;
        bool threeD = chart.Plots.Any(p => p.Is3D);
        bool pie = kind is "circle" or "ring";
        bool xy = kind is "scatter" or "bubble";

        // Column A holds the categories; each series adds its own columns after it.
        columns.Add(new Column(null, Categories(main, xy)));

        XElement plotArea = new(ChartNs + "plot-area", new XAttribute(ChartNs + "data-source-has-labels", "both"));
        (ChartAxis? xAxis, ChartAxis? yAxis) = AxesOf(main);
        bool percent = main.Grouping == ChartGrouping.PercentStacked;

        if (!pie)
        {
            plotArea.Add(Axis(xAxis, "x", "primary-x", xy ? null : "local-table.$A$2:.$A$" + Row(columns[0].Cells.Count), percent: false, main));
            plotArea.Add(Axis(yAxis, "y", "primary-y", null, percent, main));
        }
        else
        {
            plotArea.Add(new XElement(ChartNs + "axis", new XAttribute(ChartNs + "dimension", "x"), new XAttribute(ChartNs + "name", "primary-x"),
                new XElement(ChartNs + "categories", new XAttribute(TableNs + "cell-range-address", "local-table.$A$2:.$A$" + Row(columns[0].Cells.Count)))));
            plotArea.Add(new XElement(ChartNs + "axis", new XAttribute(ChartNs + "dimension", "y"), new XAttribute(ChartNs + "name", "primary-y")));
        }

        // A plot on other axes than the first plot's goes on the secondary y axis.
        ChartAxis? secondary = null;
        bool smooth = false;
        List<XElement> series = [];
        foreach (ChartPlot plot in chart.Plots)
        {
            ChartAxis? plotY = AxesOf(plot).Y;
            bool onSecondary = plot != main && plotY is not null && yAxis is not null && plotY.Element != yAxis.Element;
            if (onSecondary)
            {
                secondary ??= plotY;
            }

            List<ChartSeries> ordered = [.. plot.Series.OrderBy(s => s.Order)];
            if (plot.Type == ChartType.Stock)
            {
                ordered = StockOrder(ordered);
            }
            List<XElement> written = [];
            foreach (ChartSeries s in ordered)
            {
                smooth |= s.Smooth == true || plot.ScatterStyle is ChartScatterStyle.Smooth or ChartScatterStyle.SmoothMarker;
                // Without up and down bars, a stock chart's close shows only by its mark.
                bool close = plot.Type == ChartType.Stock && ordered.Count == 3 && written.Count == 2;
                written.Add(Series(s, plot, Class(plot)!, onSecondary ? "secondary-y" : "primary-y", close));
            }

            if (plot.Type == ChartType.Area && !plot.Is3D && plot.Grouping is not (ChartGrouping.Stacked or ChartGrouping.PercentStacked))
            {
                // Areas in front of each other: PowerPoint writes and reads them last series first, so that the first is in front.
                // Their columns keep the series' order, which is the order a reader takes them in.
                written.Reverse();
            }

            series.AddRange(written);
        }

        if (secondary is not null)
        {
            // Its bars' gaps and its format are those of the plot on it.
            ChartPlot attached = chart.Plots.FirstOrDefault(p => p != main && AxesOf(p).Y?.Element == secondary.Element) ?? main;
            plotArea.Add(Axis(secondary, "y", "secondary-y", null, attached.Grouping == ChartGrouping.PercentStacked, attached));
        }

        if (threeD && !pie)
        {
            plotArea.Add(new XElement(ChartNs + "axis", new XAttribute(ChartNs + "dimension", "z"), new XAttribute(ChartNs + "name", "primary-z"),
                new XAttribute(ChartNs + "style-name", Legacy
                    ? styles.Style("chart", new XElement(StyleNs + "chart-properties", new XAttribute(ChartNs + "visible", "true"), new XAttribute(ChartNs + "display-label", "true")),
                        new XElement(StyleNs + "graphic-properties", new XAttribute(DrawNs + "stroke", "solid"), new XAttribute(SvgNs + "stroke-color", "#000000"), new XAttribute(SvgNs + "stroke-width", "0.5pt")))
                    : styles.Style("chart", new XElement(StyleNs + "chart-properties", new XAttribute(ChartNs + "visible", "false"))))));
        }

        plotArea.Add(series);

        XElement typeProperties = TypeProperties(main, kind, threeD, smooth);
        XElement plotGraphic = new(StyleNs + "graphic-properties", new XAttribute(DrawNs + "fill", "none"), new XAttribute(DrawNs + "stroke", "none"));
        XElement plotProperties = new(typeProperties);
        if (threeD)
        {
            plotProperties.SetAttributeValue(ChartNs + "right-angled-axes", !pie && chart.View3D.RightAngleAxes != false ? "true" : "false");
            Camera(plotArea, pie);
        }

        if (pie && main.Series.Count > 0 && main.Series[0].Explosion is > 0 and var explosion)
        {
            plotProperties.SetAttributeValue(ChartNs + "pie-offset", Math.Min(explosion, 400).ToString(CultureInfo.InvariantCulture));
        }

        if (!threeD && !pie)
        {
            // As PowerPoint, a flat plot area's fill goes on the plot area as well as its wall.
            Fill(plotGraphic, chart.PlotAreaFormat, null);
        }

        plotArea.SetAttributeValue(ChartNs + "style-name", styles.Style("chart", plotProperties, plotGraphic));
        XElement wall = new(StyleNs + "graphic-properties");
        Fill(wall, chart.PlotAreaFormat, null);
        Line(wall, chart.PlotAreaFormat, null, 0.75);
        if (chart.Plots.FirstOrDefault(p => p.Type == ChartType.Stock) is { } stock)
        {
            // ODF 1.3 Part 3, 11.11 to 11.13: PowerPoint draws a stock chart's hi-low lines only when they are written.
            if (stock.HasUpDownBars)
            {
                plotArea.Add(StockPart("stock-gain-marker", Rgba8.White), StockPart("stock-loss-marker", Rgba8.Black));
            }

            plotArea.Add(StockPart("stock-range-line", null));
        }

        plotArea.Add(new XElement(ChartNs + "wall", new XAttribute(ChartNs + "style-name", styles.Style("chart", wall))));
        if (threeD)
        {
            // An unstyled chart's floor has PowerPoint's grey hairline edge.
            XElement floor = new(StyleNs + "graphic-properties", new XAttribute(DrawNs + "fill", "none"), new XAttribute(DrawNs + "stroke", "none"));
            if (Legacy)
            {
                floor.SetAttributeValue(DrawNs + "stroke", "solid");
                floor.SetAttributeValue(SvgNs + "stroke-color", "#898989");
                floor.SetAttributeValue(SvgNs + "stroke-width", "0.5pt");
            }

            plotArea.Add(new XElement(ChartNs + "floor", new XAttribute(ChartNs + "style-name", styles.Style("chart", floor))));
        }

        XElement chartGraphic = new(StyleNs + "graphic-properties");
        Fill(chartGraphic, chart.Format, null);
        Line(chartGraphic, chart.Format, null, 0.75);
        XElement element = new(ChartNs + "chart",
            new XAttribute(ChartNs + "class", "chart:" + kind),
            new XAttribute(SvgNs + "width", OdpWriter.Pt(width)), new XAttribute(SvgNs + "height", OdpWriter.Pt(height)),
            new XAttribute(ChartNs + "style-name", styles.Style("chart", typeProperties, chartGraphic, TextProperties(chart.TextFormat, baseSize, false))));
        if (chart.HasTitle)
        {
            XElement title = Title(chart.Title, TitleSize(), TitleText());
            if (chart.Title.Overlay != false)
            {
                // A title over the plot takes no room from it: ODF has no such title, so the title and the plot area get
                // the places PowerPoint gives them (the plot area the whole chart less a margin and the legend).
                OverPlot(title, plotArea);
            }

            element.Add(title);
        }

        if (chart.HasLegend)
        {
            element.Add(Legend());
        }

        element.Add(plotArea, DataTable());

        XElement content = new(OfficeNs + "document-content", Namespaces(), new XAttribute(OfficeNs + "version", "1.3"),
            new XElement(OfficeNs + "automatic-styles", styles.Styles),
            new XElement(OfficeNs + "body", new XElement(OfficeNs + "chart", element)));
        FixDomains(content);
        XElement stylesRoot = new(OfficeNs + "document-styles", Namespaces(), new XAttribute(OfficeNs + "version", "1.3"),
            new XElement(OfficeNs + "styles", named.Styles));
        return (content, stylesRoot);
    }

    /// <summary>
    /// The 3-D view of the plot area (ODF 1.3 Part 3, 10.5.2 and 11.3: dr3d:transform and the camera), as PowerPoint writes it: its
    /// fixed camera, and the scene turned by the chart's x and y rotations less the camera's own tilt (10 degrees) and turn (25).
    /// </summary>
    private void Camera(XElement plotArea, bool pie)
    {
        double rotX = chart.View3D.RotationX ?? (pie ? 30 : 15), rotY = chart.View3D.RotationY ?? (pie ? 0 : 20);
        // PowerPoint's cameras, measured from the ODP it writes: a pie's, a plot's with right-angled axes, and one in perspective.
        bool perspective = !pie && chart.View3D.RightAngleAxes == false;
        double[,] m = pie
            ? Multiply(Rotate('x', 90 - rotX + 10), Rotate('y', rotY - 25))
            : perspective
                ? Transpose(Multiply(Multiply(Rotate('y', 25), Rotate('x', rotX - 10)), Rotate('y', -rotY)))
                : Transpose(Multiply(Rotate('y', 25.5 - rotY), Rotate('x', rotX - 10.5)));
        string matrix = string.Join(' ', Enumerable.Range(0, 9).Select(i => m[i / 3, i % 3].ToString("R", CultureInfo.InvariantCulture)));
        string vrp = "(17634.6218373783 10271.4823817647 24594.8639082739)";
        if (pie || perspective)
        {
            // The view point moves along one line, nearer as the perspective grows.
            double distance = ViewDistance(chart.View3D.Perspective ?? 30);
            vrp = "(" + string.Join(' ', new[] { 1, 0.582461170, 1.394691880 }.Select(f => (f * distance).ToString("0.####", CultureInfo.InvariantCulture))) + ")";
        }

        plotArea.Add(
            new XAttribute(Dr3dNs + "transform", "matrix (" + matrix + " 0cm 0cm 0cm)"),
            new XAttribute(Dr3dNs + "vrp", vrp),
            new XAttribute(Dr3dNs + "vpn", "(0.416199821709347 0.173649045905254 0.892537795986984)"),
            new XAttribute(Dr3dNs + "vup", "(-0.0733876362771618 0.984807599917971 -0.157379306090273)"),
            new XAttribute(Dr3dNs + "projection", "perspective"),
            new XAttribute(Dr3dNs + "distance", "4.2cm"),
            new XAttribute(Dr3dNs + "focal-length", "8cm"));

        static double[,] Rotate(char axis, double degrees)
        {
            double a = degrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            return axis == 'x' ? new[,] { { 1, 0, 0 }, { 0, c, -s }, { 0, s, c } } : new[,] { { c, 0, s }, { 0, 1, 0 }, { -s, 0, c } };
        }

        static double[,] Multiply(double[,] a, double[,] b)
        {
            double[,] r = new double[3, 3];
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    r[i, j] = (a[i, 0] * b[0, j]) + (a[i, 1] * b[1, j]) + (a[i, 2] * b[2, j]);
                }
            }

            return r;
        }

        // PowerPoint's view point x for a perspective, at the perspectives measured; in between, 1/x is interpolated.
        static double ViewDistance(int perspective)
        {
            ReadOnlySpan<double> angles = [0, 15, 30, 45, 60, 90, 120, 240];
            ReadOnlySpan<double> distances = [107939.416161701, 42943.1638166431, 25200.9704004218, 18426.3385586978, 14009.3950484174, 9487.79268940218, 6976.38775280173, 2427.77968551625];
            double p = Math.Clamp(perspective, 0, 240);
            int i = 1;
            while (i < angles.Length - 1 && angles[i] < p)
            {
                i++;
            }

            double t = (p - angles[i - 1]) / (angles[i] - angles[i - 1]);
            return 1 / (((1 - t) / distances[i - 1]) + (t / distances[i]));
        }

        static double[,] Transpose(double[,] a) => new[,] { { a[0, 0], a[1, 0], a[2, 0] }, { a[0, 1], a[1, 1], a[2, 1] }, { a[0, 2], a[1, 2], a[2, 2] } };
    }

    private static IEnumerable<XAttribute> Namespaces() =>
    [
        new(XNamespace.Xmlns + "office", OfficeNs.NamespaceName),
        new(XNamespace.Xmlns + "style", StyleNs.NamespaceName),
        new(XNamespace.Xmlns + "text", TextNs.NamespaceName),
        new(XNamespace.Xmlns + "table", TableNs.NamespaceName),
        new(XNamespace.Xmlns + "draw", DrawNs.NamespaceName),
        new(XNamespace.Xmlns + "fo", FoNs.NamespaceName),
        new(XNamespace.Xmlns + "xlink", XLinkNs.NamespaceName),
        new(XNamespace.Xmlns + "number", NumberNs.NamespaceName),
        new(XNamespace.Xmlns + "svg", SvgNs.NamespaceName),
        new(XNamespace.Xmlns + "chart", ChartNs.NamespaceName),
        new(XNamespace.Xmlns + "dr3d", Dr3dNs.NamespaceName),
    ];

    // ----- Type -----

    /// <summary>The chart-properties a plot's type, grouping and look give: 3-D, stacking, bar direction, curves and pie settings.</summary>
    private XElement TypeProperties(ChartPlot plot, string kind, bool threeD, bool smooth)
    {
        XElement properties = new(StyleNs + "chart-properties");
        properties.SetAttributeValue(ChartNs + "three-dimensional", threeD ? "true" : "false");
        // A 3-D plot of standard grouping sets its series behind each other.
        properties.SetAttributeValue(ChartNs + "deep", threeD && plot.Grouping == ChartGrouping.Standard && kind is "bar" or "line" or "area" ? "true" : "false");
        if (plot.Type == ChartType.Bar)
        {
            properties.SetAttributeValue(ChartNs + "vertical", "true");
        }

        ChartGrouping? grouping = plot.Grouping;
        if (grouping is ChartGrouping.Stacked or ChartGrouping.PercentStacked && kind is "bar" or "line" or "area")
        {
            // As PowerPoint: a percent-stacked plot is marked by chart:percentage alone.
            properties.SetAttributeValue(grouping == ChartGrouping.PercentStacked ? ChartNs + "percentage" : ChartNs + "stacked", "true");
        }

        if (smooth)
        {
            properties.SetAttributeValue(ChartNs + "interpolation", "cubic-spline");
        }

        if (kind is "circle" or "ring")
        {
            // PowerPoint writes its first slice's angle (clockwise from 12 o'clock) as chart:angle-offset, and reads it back so.
            properties.SetAttributeValue(ChartNs + "angle-offset", (((plot.FirstSliceAngle ?? 0) % 360) + 360) % 360);
        }

        if (kind == "ring")
        {
            properties.SetAttributeValue(ChartNs + "hole-size", Math.Clamp(plot.HoleSize ?? 50, 10, 90).ToString(CultureInfo.InvariantCulture) + "%");
        }

        if (plot.Type == ChartType.Stock && plot.HasUpDownBars)
        {
            properties.SetAttributeValue(ChartNs + "japanese-candle-stick", "true");
        }

        if (plot.Type == ChartType.Bubble)
        {
            properties.SetAttributeValue(ChartNs + "symbol-type", "none");
        }

        properties.SetAttributeValue(ChartNs + "treat-empty-cells", chart.DisplayBlanksAs switch
        {
            ChartBlanks.Zero => "use-zero",
            ChartBlanks.Span => "ignore",
            _ => "leave-gap",
        });
        return properties;
    }

    /// <summary>
    /// A plot's x and y axes: its category (or date) axis and its value axis, or for an XY plot its two value axes in the
    /// order the plot names them.
    /// </summary>
    private static (ChartAxis? X, ChartAxis? Y) AxesOf(ChartPlot plot)
    {
        IReadOnlyList<ChartAxis> axes = plot.Axes;
        if (plot.Type is ChartType.Scatter or ChartType.Bubble)
        {
            List<string> ids = [.. plot.Element.Elements().Where(e => e.Name.LocalName == "axId").Select(e => (string?)e.Attribute("val") ?? "")];
            List<ChartAxis> ordered = [.. axes.OrderBy(a => ids.IndexOf((string?)a.Element.Elements().FirstOrDefault(e => e.Name.LocalName == "axId")?.Attribute("val") ?? ""))];
            return (ordered.Count > 0 ? ordered[0] : null, ordered.Count > 1 ? ordered[1] : null);
        }

        return (axes.FirstOrDefault(a => a.Kind != ChartAxisKind.Value), axes.FirstOrDefault(a => a.Kind == ChartAxisKind.Value));
    }

    /// <summary>A stock plot's series in ODF's order (ODF 1.3 Part 3, 11.11: opening, low, high and closing values) from DrawingML's (high, low, close; or open, high, low, close).</summary>
    private static List<ChartSeries> StockOrder(List<ChartSeries> series) => series.Count switch
    {
        3 => [series[1], series[0], series[2]],
        4 => [series[0], series[2], series[1], series[3]],
        _ => series,
    };

    private XElement StockPart(string name, Rgba8? fill)
    {
        XElement graphic = new(StyleNs + "graphic-properties");
        if (fill is { } color)
        {
            graphic.SetAttributeValue(DrawNs + "fill", "solid");
            graphic.SetAttributeValue(DrawNs + "fill-color", OdpWriter.Hex(color));
        }

        Line(graphic, default, Rgba8.Black, 0.75);
        return new XElement(ChartNs + name, new XAttribute(ChartNs + "style-name", styles.Style("chart", graphic)));
    }

    // ----- Series -----

    private XElement Series(ChartSeries s, ChartPlot plot, string kind, string axis, bool close)
    {
        bool pie = kind is "circle" or "ring";
        bool filled = kind == "radar" && plot.RadarStyle == ChartRadarStyle.Filled;
        // A 3-D line is a ribbon, filled and without symbols.
        bool ribbon = kind == "line" && plot.Is3D;
        bool lines = (kind is "line" && !ribbon) || kind is "scatter" or "stock" || (kind == "radar" && !filled);
        Rgba8 own = palette.Series(s.Index, seriesCount);

        XElement graphic = new(StyleNs + "graphic-properties");
        XElement chartProperties = new(StyleNs + "chart-properties");
        if (lines)
        {
            // A line series' colour is its line's; ODF fills its symbols with the series' fill colour.
            Rgba8 lineColor = LineColor(s.Format) ?? own;
            bool noLine = s.Format.LineKind == ChartLineKind.None || plot.ScatterStyle is ChartScatterStyle.Marker or ChartScatterStyle.None;
            XElement symbol = new(StyleNs + "chart-properties");
            Symbol(symbol, s, plot, kind, close);
            if ((string?)symbol.Attribute(ChartNs + "symbol-type") == "none")
            {
                // A filled line series is a filled radar to PowerPoint.
                graphic.SetAttributeValue(DrawNs + "fill", "none");
            }
            else
            {
                graphic.SetAttributeValue(DrawNs + "fill", "solid");
                graphic.SetAttributeValue(DrawNs + "fill-color", OdpWriter.Hex(MarkerColor(s) ?? lineColor));
            }

            if (noLine || kind == "stock")
            {
                graphic.SetAttributeValue(DrawNs + "stroke", "none");
            }
            else
            {
                Line(graphic, s.Format, lineColor, s.Format.LineWidth is not null ? 0.75 : Legacy ? 1.5 : 2.25);
            }

            Symbol(chartProperties, s, plot, kind, close);
        }
        else
        {
            Fill(graphic, s.Format, pie && plot.VaryColors != false ? null : own);
            Line(graphic, s.Format, null, 0.75);
            if (filled || ribbon)
            {
                chartProperties.SetAttributeValue(ChartNs + "symbol-type", "none");
            }
        }

        if (pie && s.Explosion is > 0)
        {
            chartProperties.SetAttributeValue(ChartNs + "pie-offset", Math.Min(s.Explosion.Value, 400).ToString(CultureInfo.InvariantCulture));
        }

        Labels(chartProperties, s.HasDataLabels ? s.DataLabels : plot.DataLabels, kind, out XElement? labelText);

        // The data table: the series' values, and its x values and sizes for an XY plot.
        string label = Header(s.Name);
        XElement element = new(ChartNs + "series");
        int values;
        if (kind is "scatter" or "bubble")
        {
            ChartData xData = s.Categories;
            int x = AddColumn(null, xData.IsNumeric ? Numbers(xData) : Texts(xData));
            int y = AddColumn(kind == "scatter" ? label : null, Numbers(s.Values));
            if (kind == "bubble")
            {
                values = AddColumn(label, Numbers(s.BubbleSizes));
                element.Add(Domain(x), Domain(y));
            }
            else
            {
                values = y;
                element.Add(Domain(x));
            }
        }
        else
        {
            values = AddColumn(label, Numbers(s.Values));
        }

        string letters = Letters(values);
        int count = columns[values].Cells.Count;
        element.Add(
            new XAttribute(ChartNs + "values-cell-range-address", $"{Table}.${letters}$2:.${letters}${Row(count)}"),
            new XAttribute(ChartNs + "label-cell-address", $"{Table}.${letters}$1"),
            new XAttribute(ChartNs + "class", "chart:" + kind),
            new XAttribute(ChartNs + "attached-axis", axis),
            new XAttribute(ChartNs + "style-name", styles.Style("chart", chartProperties, graphic, labelText)));
        element.Add(Points(s, plot, kind, columns[values].Cells, chartProperties, graphic, labelText));
        return element;
    }

    /// <summary>The data points: one with a style of its own where it differs from its series (every slice of a pie of varied colours), runs of the rest.</summary>
    private IEnumerable<XElement> Points(ChartSeries s, ChartPlot plot, string kind, List<Cell> values, XElement chartProperties, XElement graphic, XElement? labelText)
    {
        int count = values.Count;
        bool vary = kind is "circle" or "ring" && plot.VaryColors != false;
        Dictionary<int, ChartPoint> own = [];
        foreach (ChartPoint point in s.Points)
        {
            if (point.Index >= 0 && point.Index < count)
            {
                own[point.Index] = point;
            }
        }

        int plain = 0;
        for (int i = 0; i < count; i++)
        {
            own.TryGetValue(i, out ChartPoint? point);
            if (!vary && point is null)
            {
                plain++;
                continue;
            }

            if (plain > 0)
            {
                yield return Repeated(plain);
                plain = 0;
            }

            // A blank point's style counts as a cell: the data table counts only the cells with something in them.
            if (values[i].IsBlank)
            {
                Count(1);
            }

            XElement pointGraphic = new(graphic);
            XElement pointChart = new(chartProperties);

            // A point takes its own explosion only: the series' would pull it out twice.
            pointChart.Attribute(ChartNs + "pie-offset")?.Remove();
            if (vary)
            {
                Fill(pointGraphic, point?.Format, palette.Series(i, count));
                if (point is not null && point.Format.LineKind != ChartLineKind.Automatic)
                {
                    Line(pointGraphic, point.Format, null, 0.75);
                }
            }
            else if (point is not null)
            {
                if (kind is "line" or "scatter" or "radar")
                {
                    if (LineColor(point.Format) is { } color)
                    {
                        pointGraphic.SetAttributeValue(SvgNs + "stroke-color", OdpWriter.Hex(color));
                    }
                }
                else
                {
                    if (point.Format.FillKind != ChartFillKind.Automatic)
                    {
                        Fill(pointGraphic, point.Format, null);
                    }

                    if (point.Format.LineKind != ChartLineKind.Automatic)
                    {
                        Line(pointGraphic, point.Format, null, 0.75);
                    }
                }
            }

            if (point?.Explosion is > 0)
            {
                pointChart.SetAttributeValue(ChartNs + "pie-offset", Math.Min(point.Explosion.Value, 400).ToString(CultureInfo.InvariantCulture));
            }

            yield return new XElement(ChartNs + "data-point", new XAttribute(ChartNs + "style-name", styles.Style("chart", pointChart, pointGraphic, labelText)));
        }

        if (plain > 0)
        {
            yield return Repeated(plain);
        }

        static XElement Repeated(int n) => n == 1 ? new XElement(ChartNs + "data-point")
            : new XElement(ChartNs + "data-point", new XAttribute(ChartNs + "repeated", n.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>A line series' symbol: none, automatic, or a named one of the marker's size.</summary>
    private static void Symbol(XElement properties, ChartSeries s, ChartPlot plot, string kind, bool close = false)
    {
        ChartMarkerSymbol? symbol = s.Marker.Symbol;
        if (close && symbol is null or ChartMarkerSymbol.Automatic)
        {
            symbol = ChartMarkerSymbol.Dash;
        }
        bool shows = kind switch
        {
            "scatter" => plot.ScatterStyle is not (ChartScatterStyle.Line or ChartScatterStyle.Smooth),
            "stock" => false,
            _ => plot.ShowMarkers != false,
        };
        if (symbol == ChartMarkerSymbol.None || (symbol is null or ChartMarkerSymbol.Automatic && !shows))
        {
            properties.SetAttributeValue(ChartNs + "symbol-type", "none");
            return;
        }

        string? name = symbol switch
        {
            ChartMarkerSymbol.Circle or ChartMarkerSymbol.Dot => "circle",
            ChartMarkerSymbol.Square => "square",
            ChartMarkerSymbol.Diamond => "diamond",
            ChartMarkerSymbol.Triangle => "arrow-up",
            ChartMarkerSymbol.X => "x",
            ChartMarkerSymbol.Plus => "plus",
            ChartMarkerSymbol.Star => "asterisk",
            ChartMarkerSymbol.Dash => "horizontal-bar",
            _ => null,
        };
        if (name is null)
        {
            properties.SetAttributeValue(ChartNs + "symbol-type", "automatic");
            return;
        }

        properties.SetAttributeValue(ChartNs + "symbol-type", "named-symbol");
        properties.SetAttributeValue(ChartNs + "symbol-name", name);
        string size = OdpWriter.Pt(Math.Clamp(s.Marker.Size ?? 5, 2, 72));
        properties.SetAttributeValue(ChartNs + "symbol-width", size);
        properties.SetAttributeValue(ChartNs + "symbol-height", size);
    }

    private Rgba8? MarkerColor(ChartSeries s) =>
        s.Marker.Format.FillKind == ChartFillKind.Solid && s.Marker.Format.FillColor is { } color ? palette.Resolve(color) : null;

    /// <summary>Data labels: what they show, where, and their text's look (returned for the series' style).</summary>
    private void Labels(XElement properties, ChartDataLabels labels, string kind, out XElement? text)
    {
        text = null;
        if (labels.Deleted)
        {
            return;
        }

        bool value = labels.ShowValue || (kind == "bubble" && labels.ShowBubbleSize), percent = labels.ShowPercent;
        bool category = labels.ShowCategoryName, series = labels.ShowSeriesName;
        if (!value && !percent && !category && !series)
        {
            return;
        }

        properties.SetAttributeValue(ChartNs + "data-label-number", value && percent ? "value-and-percentage" : percent ? "percentage" : value ? "value" : "none");
        if (category)
        {
            properties.SetAttributeValue(ChartNs + "data-label-text", "true");
        }

        if (series)
        {
            properties.SetAttributeValue(ChartNs + "data-label-series", "true");
        }

        if (labels.ShowLegendKey)
        {
            properties.SetAttributeValue(ChartNs + "data-label-symbol", "true");
        }

        if (labels.Position is { } position)
        {
            properties.SetAttributeValue(ChartNs + "label-position", position switch
            {
                ChartLabelPosition.BestFit => "avoid-overlap",
                ChartLabelPosition.Center => "center",
                ChartLabelPosition.InsideBase => "near-origin",
                ChartLabelPosition.InsideEnd => "inside",
                ChartLabelPosition.OutsideEnd => "outside",
                ChartLabelPosition.Left => "left",
                ChartLabelPosition.Right => "right",
                ChartLabelPosition.Top => "top",
                _ => "bottom",
            });
        }

        text = TextProperties(labels.TextFormat, baseSize, false);
    }

    // ----- Axes -----

    private XElement Axis(ChartAxis? axis, string dimension, string name, string? categories, bool percent, ChartPlot plot)
    {
        XElement element = new(ChartNs + "axis", new XAttribute(ChartNs + "dimension", dimension), new XAttribute(ChartNs + "name", name));
        if (axis is null)
        {
            element.Add(new XAttribute(ChartNs + "style-name", styles.Style("chart", new XElement(StyleNs + "chart-properties", new XAttribute(ChartNs + "visible", "false")))));
            if (categories is not null)
            {
                element.Add(new XElement(ChartNs + "categories", new XAttribute(TableNs + "cell-range-address", categories)));
            }

            return element;
        }

        double scale = percent ? 100 : 1;
        XElement properties = new(StyleNs + "chart-properties",
            new XAttribute(ChartNs + "visible", axis.Hidden ? "false" : "true"),
            new XAttribute(ChartNs + "display-label", axis.TickLabelPosition == ChartTickLabelPosition.None ? "false" : "true"),
            new XAttribute(ChartNs + "logarithmic", axis.LogBase is not null ? "true" : "false"),
            new XAttribute(ChartNs + "reverse-direction", axis.Reversed ? "true" : "false"));
        if (axis.Minimum is { } min)
        {
            properties.Add(new XAttribute(ChartNs + "minimum", Number(min * scale)));
        }

        if (axis.Maximum is { } max)
        {
            properties.Add(new XAttribute(ChartNs + "maximum", Number(max * scale)));
        }

        if (axis.MajorUnit is { } major && major > 0)
        {
            properties.Add(new XAttribute(ChartNs + "interval-major", Number(major * scale)));
            if (axis.MinorUnit is { } minor && minor > 0)
            {
                properties.Add(new XAttribute(ChartNs + "interval-minor-divisor", Math.Clamp((int)Math.Round(major / minor), 1, 1000).ToString(CultureInfo.InvariantCulture)));
            }
        }

        Ticks(properties, "major", axis.MajorTickMark ?? ChartTickMark.None);
        Ticks(properties, "minor", axis.MinorTickMark ?? ChartTickMark.None);
        properties.Add(new XAttribute(ChartNs + "axis-label-position", axis.TickLabelPosition switch
        {
            ChartTickLabelPosition.High => "outside-end",
            ChartTickLabelPosition.Low => "outside-start",
            _ => "near-axis",
        }));
        properties.Add(new XAttribute(ChartNs + "axis-position", axis.Crosses switch
        {
            ChartCrosses.Maximum => "end",
            null when axis.CrossesAt is { } at => Number(at),
            _ => "start",
        }));

        // Bars' gaps and overlap belong to the axis their series are attached to.
        if (dimension == "y" && plot.Type is ChartType.Column or ChartType.Bar)
        {
            properties.Add(new XAttribute(ChartNs + "gap-width", (plot.GapWidth ?? 150).ToString(CultureInfo.InvariantCulture)));
            int overlap = plot.Grouping == ChartGrouping.Stacked ? 100 : plot.Overlap ?? 0;
            properties.Add(new XAttribute(ChartNs + "overlap", overlap.ToString(CultureInfo.InvariantCulture)));
        }

        // As PowerPoint, the format is written out: the axis' own, or that of the cells it shows.
        ChartSeries? first = plot.Series.Count > 0 ? plot.Series[0] : null;
        string? code = axis.NumberFormat ?? (dimension == "x" ? first?.Categories.FormatCode : first?.Values.FormatCode);
        XElement dataStyle = (code is null or "General" ? null : DataStyle(code)) ?? new XElement(NumberNs + "number-style", new XElement(NumberNs + "number", new XAttribute(NumberNs + "min-integer-digits", "1")));
        if (percent && code is null or "General")
        {
            dataStyle = new XElement(NumberNs + "percentage-style", new XElement(NumberNs + "number", new XAttribute(NumberNs + "decimal-places", "0"), new XAttribute(NumberNs + "min-integer-digits", "1")), new XElement(NumberNs + "text", "%"));
        }

        properties.Add(new XAttribute(ChartNs + "link-data-style-to-source", "false"));

        XElement graphic = new(StyleNs + "graphic-properties");
        Line(graphic, axis.Format, Legacy ? Rgba8.Black : null, Legacy ? 0.5 : 0.75);
        XElement text = TextProperties(axis.TextFormat, baseSize, false);
        if (axis.TextFormat.Rotation is { } rotation && rotation != 0)
        {
            properties.Add(new XAttribute(StyleNs + "rotation-angle", Number(-rotation)));
        }

        string styleName = styles.StyleWithData("chart", styles.DataStyle(dataStyle), properties, graphic, text);
        element.Add(new XAttribute(ChartNs + "style-name", styleName));

        if (axis.HasTitle)
        {
            element.Add(Title(axis.Title, baseSizeSet ? baseSize : baseSize, axis.Title.Text ?? ""));
        }

        if (categories is not null)
        {
            element.Add(new XElement(ChartNs + "categories", new XAttribute(TableNs + "cell-range-address", categories)));
        }

        if (axis.HasMajorGridlines)
        {
            element.Add(Grid(axis.MajorGridlines, "major"));
        }

        if (axis.HasMinorGridlines)
        {
            element.Add(Grid(axis.MinorGridlines, "minor"));
        }

        return element;
    }

    private static void Ticks(XElement properties, string kind, ChartTickMark mark)
    {
        properties.Add(new XAttribute(ChartNs + "tick-marks-" + kind + "-inner", mark is ChartTickMark.Inside or ChartTickMark.Cross ? "true" : "false"));
        properties.Add(new XAttribute(ChartNs + "tick-marks-" + kind + "-outer", mark is ChartTickMark.Outside or ChartTickMark.Cross ? "true" : "false"));
    }

    private XElement Grid(ChartFormat format, string kind)
    {
        XElement graphic = new(StyleNs + "graphic-properties", new XAttribute(DrawNs + "fill", "none"));
        Line(graphic, format, Legacy ? Rgba8.Black : palette.AutomaticLine, Legacy ? 0.5 : 0.75);
        return new XElement(ChartNs + "grid", new XAttribute(ChartNs + "class", kind), new XAttribute(ChartNs + "style-name", styles.Style("chart", graphic)));
    }

    /// <summary>Excel's longest number format code.</summary>
    private const int MaxFormatLength = 255;

    /// <summary>
    /// An ODF data style for an Excel number format code: a percentage, a date or time, or a number with its decimals,
    /// grouping, scale, exponent or fraction and the text around and within it; null for a code it does not read.
    /// </summary>
    internal static XElement? DataStyle(string code)
    {
        if (code.Length > MaxFormatLength)
        {
            return null;
        }

        List<(char Char, bool Literal)> parts = Parts(code);
        string plain = new([.. parts.Where(p => !p.Literal).Select(p => p.Char)]);
        if (parts.Count == 0 || plain.Contains('@', StringComparison.Ordinal) || (parts.Count == 7 && plain.Equals("General", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        // General among text shows the number.
        bool general = false;
        for (int i = 0; i + 7 <= parts.Count; i++)
        {
            if (parts.Skip(i).Take(7).All(p => !p.Literal) && new string([.. parts.Skip(i).Take(7).Select(p => p.Char)]).Equals("General", StringComparison.OrdinalIgnoreCase))
            {
                parts.RemoveRange(i, 7);
                parts.Insert(i, ('0', false));
                general = true;
            }
        }

        string lower = plain.ToLowerInvariant();
        if (!lower.Contains("general", StringComparison.Ordinal)
            && (lower.IndexOfAny(['d', 'y', 'h', 's']) >= 0 || (lower.Contains('m', StringComparison.Ordinal) && !lower.Contains('0', StringComparison.Ordinal) && !lower.Contains('#', StringComparison.Ordinal))))
        {
            return DateStyle(parts);
        }

        bool Is(int i, char c) => !parts[i].Literal && parts[i].Char == c;
        bool Digit(int i) => !parts[i].Literal && parts[i].Char is '0' or '#' or '?';

        // The digits run from the first placeholder (or a point before it) to the last, with the commas that scale the number.
        int first = -1, last = -1;
        for (int i = 0; i < parts.Count; i++)
        {
            if (Digit(i))
            {
                first = first < 0 ? (i > 0 && Is(i - 1, '.') ? i - 1 : i) : first;
                last = i;
            }
        }

        bool percentage = plain.Contains('%', StringComparison.Ordinal);
        XElement style = new(NumberNs + (percentage ? "percentage-style" : "number-style"));
        System.Text.StringBuilder text = new();
        void Flush()
        {
            if (text.Length > 0)
            {
                style.Add(new XElement(NumberNs + "text", text.ToString()));
                text.Clear();
            }
        }

        for (int i = 0; i < (first < 0 ? parts.Count : first); i++)
        {
            text.Append(parts[i].Char);
        }

        int exponent = -1, slash = -1;
        for (int i = 1; i + 1 < parts.Count; i++)
        {
            (char next, bool literal) = parts[i + 1];
            if ((Is(i, 'E') || Is(i, 'e')) && !literal && next is '+' or '-' && first >= 0 && first < i)
            {
                exponent = i;
                break;
            }

            if (Is(i, '/') && Digit(i - 1) && !literal && (next is '#' or '?' || char.IsAsciiDigit(next)))
            {
                slash = i;
                break;
            }
        }

        if (first >= 0 || slash >= 0)
        {
            XElement? number;
            int after;
            if (exponent >= 0 || slash >= 0)
            {
                // ODF has these in number styles alone.
                number = percentage ? null : exponent >= 0 ? Scientific(parts, first, exponent) : Fraction(parts, first, slash);
                if (number is null)
                {
                    return null;
                }

                after = exponent >= 0 ? After(exponent + 2, c => c is '0' or '#' or '?') : After(slash + 1, c => c is '#' or '?' || char.IsAsciiDigit(c));
            }
            else if (Decimal(parts, first, last, general, out after) is { } plainNumber)
            {
                number = plainNumber;
            }
            else
            {
                return null;
            }

            Flush();
            style.Add(number);
            for (int i = after; i < parts.Count; i++)
            {
                text.Append(parts[i].Char);
            }
        }

        Flush();
        return style;

        // Past the run of characters of a kind that starts at an index.
        int After(int i, Func<char, bool> of)
        {
            while (i < parts.Count && !parts[i].Literal && of(parts[i].Char))
            {
                i++;
            }

            return i;
        }
    }

    private static bool IsPlain((char Char, bool Literal) part, char c) => !part.Literal && part.Char == c;

    private static bool IsPlaceholder((char Char, bool Literal) part) => !part.Literal && part.Char is '0' or '#' or '?';

    private static XAttribute Count(string name, int count) => new(NumberNs + name, count.ToString(CultureInfo.InvariantCulture));

    /// <summary>A number's digits from <paramref name="first"/> to <paramref name="last"/>, with any text among its whole digits.</summary>
    private static XElement? Decimal(List<(char Char, bool Literal)> parts, int first, int last, bool general, out int after)
    {
        int point = first;
        while (point <= last && !IsPlain(parts[point], '.'))
        {
            point++;
        }

        int decimals = 0;
        while (point + 1 + decimals <= last && IsPlaceholder(parts[point + 1 + decimals]))
        {
            decimals++;
        }

        after = last + 1;
        if (point < last && point + decimals < last)
        {
            return null;
        }

        bool grouping = false;
        int commas = 0, zeros = 0, digits = 0;
        List<(int Before, System.Text.StringBuilder Text)> embedded = [];
        for (int i = first; i < Math.Min(point, last + 1); i++)
        {
            if (IsPlain(parts[i], ','))
            {
                commas++;
            }
            else if (IsPlaceholder(parts[i]))
            {
                if (commas > 0)
                {
                    grouping = true;
                    commas = 0;
                }

                digits++;
                zeros += parts[i].Char == '0' ? 1 : 0;
            }
            else
            {
                if (embedded.Count == 0 || embedded[^1].Before != digits)
                {
                    embedded.Add((digits, new()));
                }

                embedded[^1].Text.Append(parts[i].Char);
            }
        }

        while (after < parts.Count && IsPlain(parts[after], ','))
        {
            commas++;
            after++;
        }

        XElement number = new(NumberNs + "number", general ? null : Count("decimal-places", decimals),
            Count("min-integer-digits", embedded.Count > 0 ? Math.Max(1, zeros) : 1));
        if (grouping)
        {
            number.Add(new XAttribute(NumberNs + "grouping", "true"));
        }

        if (commas > 0)
        {
            number.Add(new XAttribute(NumberNs + "display-factor", Number(Math.Pow(1000, Math.Min(commas, 5)))));
        }

        // A text's position counts the digits to its right.
        number.Add(embedded.Select(e => new XElement(NumberNs + "embedded-text", Count("position", digits - e.Before), e.Text.ToString())));
        return number;
    }

    /// <summary>A format such as <c>0.00E+00</c>: its digits before <paramref name="exponent"/> and after the sign.</summary>
    private static XElement? Scientific(List<(char Char, bool Literal)> parts, int first, int exponent)
    {
        int places = 0, zeros = 0, decimals = 0, exponentDigits = 0;
        bool point = false, grouping = false;
        for (int i = first; i < exponent; i++)
        {
            if (IsPlaceholder(parts[i]))
            {
                if (point)
                {
                    decimals++;
                }
                else
                {
                    places++;
                    zeros += parts[i].Char == '0' ? 1 : 0;
                }
            }
            else if (IsPlain(parts[i], '.'))
            {
                point = true;
            }
            else if (IsPlain(parts[i], ','))
            {
                grouping = true;
            }
            else if (parts[i].Char != ' ')
            {
                return null;
            }
        }

        for (int i = exponent + 2; i < parts.Count && IsPlaceholder(parts[i]); i++)
        {
            exponentDigits++;
        }

        XElement number = new(NumberNs + "scientific-number", Count("decimal-places", decimals), Count("min-integer-digits", zeros),
            Count("min-exponent-digits", Math.Max(1, exponentDigits)),
            new XAttribute(NumberNs + "forced-exponent-sign", parts[exponent + 1].Char == '+' ? "true" : "false"));
        if (places > 1)
        {
            number.Add(Count("exponent-interval", places));
        }

        if (grouping)
        {
            number.Add(new XAttribute(NumberNs + "grouping", "true"));
        }

        return number;
    }

    /// <summary>A format such as <c># ??/??</c> or <c>?/8</c>: the digits around <paramref name="slash"/>.</summary>
    private static XElement? Fraction(List<(char Char, bool Literal)> parts, int first, int slash)
    {
        int numerator = slash;
        while (numerator > 0 && IsPlaceholder(parts[numerator - 1]))
        {
            numerator--;
        }

        XElement number = new(NumberNs + "fraction", Count("min-numerator-digits", Math.Max(1, parts.Take(slash).Skip(numerator).Count(p => p.Char != '#'))));

        // The whole number's digits, apart from the numerator's by spaces.
        if (first < numerator)
        {
            int zeros = 0;
            bool space = false;
            for (int i = first; i < numerator; i++)
            {
                if (IsPlaceholder(parts[i]) && !space)
                {
                    zeros += parts[i].Char == '0' ? 1 : 0;
                }
                else if (parts[i].Char == ' ')
                {
                    space = true;
                }
                else if (IsPlain(parts[i], ','))
                {
                    number.SetAttributeValue(NumberNs + "grouping", "true");
                }
                else
                {
                    return null;
                }
            }

            number.Add(Count("min-integer-digits", zeros));
        }

        List<char> denominator = [];
        for (int i = slash + 1; i < parts.Count && !parts[i].Literal && (parts[i].Char is '#' or '?' || char.IsAsciiDigit(parts[i].Char)); i++)
        {
            denominator.Add(parts[i].Char);
        }

        if (denominator.Count > 9)
        {
            return null;
        }

        if (denominator.Any(c => c is >= '1' and <= '9'))
        {
            number.Add(new XAttribute(NumberNs + "denominator-value", new string([.. denominator.Where(char.IsAsciiDigit)])));
        }
        else
        {
            number.Add(Count("min-denominator-digits", Math.Max(1, denominator.Count(c => c != '#'))),
                Count("max-denominator-value", (int)Math.Pow(10, denominator.Count) - 1));
        }

        return number;
    }

    /// <summary>
    /// The first section of a format code (ECMA-376 Part 1, 18.8.31) as its characters, each with whether it is text to show
    /// (quoted, escaped, or a currency symbol of [$x-lcid]). A colour, condition or locale shows nothing, nor does the width
    /// of a character (_) or a fill (*); elapsed hours, minutes and seconds keep their letters.
    /// </summary>
    private static List<(char Char, bool Literal)> Parts(string code)
    {
        List<(char, bool)> parts = [];
        bool quoted = false;
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            int close;
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (quoted)
            {
                parts.Add((c, true));
            }
            else if (c == ';')
            {
                break;
            }
            else if (c == '\\')
            {
                if (i + 1 < code.Length)
                {
                    parts.Add((code[++i], true));
                }
            }
            else if (c is '_' or '*')
            {
                i++;
            }
            else if (c == '[' && (close = code.IndexOf(']', i + 1)) >= 0)
            {
                ReadOnlySpan<char> inside = code.AsSpan(i + 1, close - i - 1);
                if (inside.StartsWith("$"))
                {
                    int dash = inside.IndexOf('-');
                    foreach (char symbol in inside[1..(dash < 0 ? inside.Length : dash)])
                    {
                        parts.Add((symbol, true));
                    }
                }
                else if (!inside.ContainsAnyExcept(ElapsedUnits))
                {
                    foreach (char unit in inside)
                    {
                        parts.Add((unit, false));
                    }
                }

                i = close;
            }
            else
            {
                parts.Add((c, false));
            }
        }

        return parts;
    }

    private static XElement DateStyle(List<(char Char, bool Literal)> parts)
    {
        XElement style = new(NumberNs + "date-style");
        System.Text.StringBuilder text = new();
        void Add(XElement element)
        {
            if (text.Length > 0)
            {
                style.Add(new XElement(NumberNs + "text", text.ToString()));
                text.Clear();
            }

            style.Add(element);
        }

        string code = new([.. parts.Select(p => p.Literal ? '"' : char.ToLowerInvariant(p.Char))]);
        bool hours = false;
        int i = 0;
        while (i < code.Length)
        {
            char c = code[i];
            int run = 1;
            while (i + run < code.Length && code[i + run] == c)
            {
                run++;
            }

            XAttribute? longForm = run >= 2 ? new XAttribute(NumberNs + "style", "long") : null;
            switch (c)
            {
                case 'd' when run >= 3:
                    Add(new XElement(NumberNs + "day-of-week", run >= 4 ? new XAttribute(NumberNs + "style", "long") : null));
                    break;
                case 'd':
                    Add(new XElement(NumberNs + "day", longForm));
                    break;
                case 'y':
                    Add(new XElement(NumberNs + "year", run >= 3 ? new XAttribute(NumberNs + "style", "long") : null));
                    break;
                case 'h':
                    hours = true;
                    Add(new XElement(NumberNs + "hours", longForm));
                    break;
                case 'm' when hours:
                    Add(new XElement(NumberNs + "minutes", longForm));
                    break;
                case 'm':
                    Add(new XElement(NumberNs + "month", run >= 3 ? new XAttribute(NumberNs + "textual", "true") : null,
                        run == 2 || run >= 4 ? new XAttribute(NumberNs + "style", "long") : null));
                    break;
                case 's':
                    Add(new XElement(NumberNs + "seconds", longForm));
                    break;
                default:
                    if (code.AsSpan(i).StartsWith("am/pm", StringComparison.Ordinal))
                    {
                        Add(new XElement(NumberNs + "am-pm"));
                        run = 5;
                    }
                    else
                    {
                        for (int k = 0; k < run; k++)
                        {
                            text.Append(parts[i + k].Char);
                        }
                    }

                    break;
            }

            i += run;
        }

        if (text.Length > 0)
        {
            style.Add(new XElement(NumberNs + "text", text.ToString()));
        }

        return style;
    }

    // ----- Title and legend -----

    /// <summary>Places a title over the plot area: the title centred at the top, the plot area filling the chart less its legend.</summary>
    private void OverPlot(XElement title, XElement plotArea)
    {
        const double Margin = 11;
        float size = TitleSize();
        string text = TitleText();
        // PowerPoint's title box: about 0.467 of the size a character, and a small margin.
        double titleWidth = (text.Split('\n').Max(l => l.Length) * size * 0.467) + (size * 0.17);
        title.Add(new XAttribute(SvgNs + "x", OdpWriter.Pt(Math.Max((width - titleWidth) / 2, 0))), new XAttribute(SvgNs + "y", OdpWriter.Pt(6)));

        double x = Margin, y = Margin, w = width - (2 * Margin), h = height - (2 * Margin);

        // A pie with labels is inset to leave its labels room, by as much as PowerPoint insets it.
        if (chart.Plots[0].Type is ChartType.Pie or ChartType.Doughnut && chart.Series.Any(s => Shown(s.HasDataLabels ? s.DataLabels : chart.Plots[0].DataLabels)))
        {
            double across = baseSize * 4.995, down = baseSize * 2.925;
            x += across;
            y += down;
            w -= 2 * across;
            h -= 2 * down;
        }

        if (chart.HasLegend && chart.Legend.Overlay != true)
        {
            // A pie's legend lists its categories, other charts' their series.
            bool pie = chart.Plots[0].Type is ChartType.Pie or ChartType.Doughnut or ChartType.PieOfPie or ChartType.BarOfPie && chart.Plots[0].VaryColors != false;
            IEnumerable<string> entries = pie && chart.Series.Count > 0 ? chart.Series[0].Categories.Text.Select(t => t ?? "") : chart.Series.Select(series => series.Name ?? "");
            int longest = entries.Select(entry => entry.Length).DefaultIfEmpty(0).Max();
            double legendWidth = (longest * baseSize * 0.274) + 32.63 + KeyWidth();
            double legendHeight = (baseSize * 1.5) + Margin;
            switch (chart.Legend.Position ?? ChartLegendPosition.Right)
            {
                case ChartLegendPosition.Left:
                    x += legendWidth;
                    w -= legendWidth;
                    break;
                case ChartLegendPosition.Top:
                    y += legendHeight;
                    h -= legendHeight;
                    break;
                case ChartLegendPosition.Bottom:
                    h -= legendHeight;
                    break;
                default:
                    w -= legendWidth;
                    break;
            }
        }

        plotArea.Add(new XAttribute(SvgNs + "x", OdpWriter.Pt(x)), new XAttribute(SvgNs + "y", OdpWriter.Pt(y)),
            new XAttribute(SvgNs + "width", OdpWriter.Pt(Math.Max(w, 1))), new XAttribute(SvgNs + "height", OdpWriter.Pt(Math.Max(h, 1))));
    }

    /// <summary>What a legend's keys add to its width for series with symbols, as PowerPoint measures them.</summary>
    private double KeyWidth()
    {
        double? largest = null;
        foreach (ChartPlot plot in chart.Plots.Where(p => (p.Type is ChartType.Line && !p.Is3D) || p.Type == ChartType.Scatter || (p.Type == ChartType.Radar && p.RadarStyle != ChartRadarStyle.Filled)))
        {
            string kind = Class(plot) ?? "";
            foreach (ChartSeries series in plot.Series)
            {
                XElement symbol = new(StyleNs + "chart-properties");
                Symbol(symbol, series, plot, kind);
                if ((string?)symbol.Attribute(ChartNs + "symbol-type") is { } type && type != "none")
                {
                    double size = type == "named-symbol" ? Math.Clamp(series.Marker.Size ?? 5, 2, 72) : 5;
                    largest = Math.Max(largest ?? 0, size);
                }
            }
        }

        if (largest is not { } marker)
        {
            return 0;
        }

        // Beside other plots' keys a symbol's key is wider still.
        return chart.Plots.Any(p => p.Type is not (ChartType.Line or ChartType.Scatter or ChartType.Radar)) ? 16.8 : 13 + (Math.Max(marker - 5, 0) * 2.5);
    }

    /// <summary>
    /// A chart with no style number: PowerPoint draws its automatic axis and grid lines as black hairlines and its series
    /// lines thinner, and writes them so to ODP.
    /// </summary>
    private bool Legacy => chart.Style is null;

    private static bool Shown(ChartDataLabels labels) =>
        !labels.Deleted && (labels.ShowValue || labels.ShowPercent || labels.ShowCategoryName || labels.ShowSeriesName);

    private float TitleSize() => baseSizeSet ? baseSize * 1.2f : baseSize * 1.8f;

    /// <summary>The chart title's text: its own, or the name of the chart's one series, as PowerPoint shows an automatic title.</summary>
    private string TitleText() => chart.Title.Text is { Length: > 0 } text ? text : chart.Series.Count == 1 ? chart.Series[0].Name ?? "" : "Chart Title";

    private XElement Title(ChartTitle title, float size, string text)
    {
        XElement graphic = new(StyleNs + "graphic-properties");
        Fill(graphic, title.Format, null);
        Line(graphic, title.Format, null, 0.75);
        XElement element = new(ChartNs + "title", new XAttribute(ChartNs + "style-name",
            styles.Style("chart", new XElement(StyleNs + "chart-properties", new XAttribute(ChartNs + "auto-position", "true")), graphic, TextProperties(title.TextFormat, size, false))));
        foreach (string line in text.Split('\n'))
        {
            element.Add(new XElement(TextNs + "p", line.TrimEnd('\r')));
        }

        return element;
    }

    private XElement Legend()
    {
        ChartLegend legend = chart.Legend;
        XElement graphic = new(StyleNs + "graphic-properties");
        Fill(graphic, legend.Format, null);
        Line(graphic, legend.Format, null, 0.75);
        return new XElement(ChartNs + "legend",
            new XAttribute(ChartNs + "legend-position", legend.Position switch
            {
                ChartLegendPosition.Left => "start",
                ChartLegendPosition.Top => "top",
                ChartLegendPosition.Bottom => "bottom",
                ChartLegendPosition.TopRight => "top-end",
                _ => "end",
            }),
            new XAttribute(ChartNs + "legend-align", "center"),
            new XAttribute(ChartNs + "style-name", styles.Style("chart",
                new XElement(StyleNs + "chart-properties", new XAttribute(ChartNs + "auto-position", "true")), graphic, TextProperties(legend.TextFormat, baseSize, false))));
    }

    // ----- Looks -----

    /// <summary>Text properties: the font, size, weight, slant and colour the text format gives, or the chart's, or the defaults.</summary>
    private XElement TextProperties(ChartTextFormat format, float size, bool bold)
    {
        ChartTextFormat all = chart.TextFormat;
        string font = format.FontName ?? all.FontName ?? "+mn-lt";
        font = font switch
        {
            "+mn-lt" or "+mn-ea" or "+mn-cs" => theme.MinorLatinFont,
            "+mj-lt" or "+mj-ea" or "+mj-cs" => theme.MajorLatinFont,
            _ => font,
        };
        if (string.IsNullOrWhiteSpace(font))
        {
            font = string.IsNullOrWhiteSpace(theme.MinorLatinFont) ? "Calibri" : theme.MinorLatinFont;
        }

        double points = format.Size is > 0 and < 1000 ? format.Size.Value : size;
        Rgba8 color = format.Color is { } own ? palette.Resolve(own) : all.Color is { } shared ? palette.Resolve(shared) : palette.IsDarkStyle ? palette.Light : palette.Dark;
        string weight = format.Bold ?? all.Bold ?? bold ? "bold" : "normal";
        string style = format.Italic ?? all.Italic ?? false ? "italic" : "normal";
        return new XElement(StyleNs + "text-properties",
            new XAttribute(FoNs + "font-family", OdpWriter.Quote(font)),
            new XAttribute(FoNs + "font-size", OdpWriter.Pt(points)), new XAttribute(StyleNs + "font-size-asian", OdpWriter.Pt(points)), new XAttribute(StyleNs + "font-size-complex", OdpWriter.Pt(points)),
            new XAttribute(FoNs + "font-weight", weight), new XAttribute(StyleNs + "font-weight-asian", weight), new XAttribute(StyleNs + "font-weight-complex", weight),
            new XAttribute(FoNs + "font-style", style), new XAttribute(StyleNs + "font-style-asian", style), new XAttribute(StyleNs + "font-style-complex", style),
            new XAttribute(FoNs + "color", OdpWriter.Hex(color)));
    }

    /// <summary>A fill: none, a colour, or (for a gradient) two colours; automatic takes <paramref name="automatic"/>, or none without one.</summary>
    private void Fill(XElement graphic, ChartFormat? format, Rgba8? automatic)
    {
        ChartFillKind kind = format?.FillKind ?? ChartFillKind.Automatic;
        switch (kind)
        {
            case ChartFillKind.Solid when format!.FillColor is { } color:
                Solid(palette.Resolve(color));
                break;
            case ChartFillKind.Gradient when format!.GradientStops is { Count: >= 2 } stops:
                {
                    Rgba8 start = stops[0].Color is { } first ? palette.Resolve(first) : automatic ?? palette.Dark;
                    Rgba8 end = stops[^1].Color is { } last ? palette.Resolve(last) : start;

                    // DrawingML's angle runs clockwise from left to right; ODF's counter-clockwise from top to bottom.
                    double angle = ((((-(format.GradientAngle ?? 0)) + 90) % 360) + 360) % 360;
                    XElement gradient = new(DrawNs + "gradient",
                        new XAttribute(DrawNs + "style", "linear"),
                        new XAttribute(DrawNs + "start-color", OdpWriter.Hex(start)), new XAttribute(DrawNs + "end-color", OdpWriter.Hex(end)),
                        new XAttribute(DrawNs + "start-intensity", "100%"), new XAttribute(DrawNs + "end-intensity", "100%"),
                        new XAttribute(DrawNs + "angle", OdpWriter.Number(angle, 1) + "deg"), new XAttribute(DrawNs + "border", "0%"));
                    graphic.SetAttributeValue(DrawNs + "fill", "gradient");
                    graphic.SetAttributeValue(DrawNs + "fill-gradient-name", named.Add(gradient, "Gradient"));
                    break;
                }

            case ChartFillKind.Pattern when format!.PatternForeground is { } foreground:
                Solid(palette.Resolve(foreground));
                break;
            case ChartFillKind.None:
                graphic.SetAttributeValue(DrawNs + "fill", "none");
                break;
            default:
                if (automatic is { } own)
                {
                    Solid(own);
                }
                else
                {
                    graphic.SetAttributeValue(DrawNs + "fill", "none");
                }

                break;
        }

        void Solid(Rgba8 color)
        {
            graphic.SetAttributeValue(DrawNs + "fill", "solid");
            graphic.SetAttributeValue(DrawNs + "fill-color", OdpWriter.Hex(color));
            if (color.A < 255)
            {
                graphic.SetAttributeValue(DrawNs + "opacity", OdpWriter.Percent(color.A / 255.0));
            }
        }
    }

    /// <summary>An outline: none, or a colour, width and dash; automatic takes <paramref name="automatic"/>, or none without one.</summary>
    private void Line(XElement graphic, ChartFormat? format, Rgba8? automatic, double automaticWidth)
    {
        ChartLineKind kind = format?.LineKind ?? ChartLineKind.Automatic;
        Rgba8? color = kind == ChartLineKind.None ? null : LineColor(format) ?? automatic;
        if (color is not { } stroke)
        {
            graphic.SetAttributeValue(DrawNs + "stroke", "none");
            return;
        }

        double lineWidth = format?.LineWidth ?? automaticWidth;
        graphic.SetAttributeValue(SvgNs + "stroke-color", OdpWriter.Hex(stroke));
        graphic.SetAttributeValue(SvgNs + "stroke-width", OdpWriter.Pt(lineWidth));
        if (stroke.A < 255)
        {
            graphic.SetAttributeValue(SvgNs + "stroke-opacity", OdpWriter.Percent(stroke.A / 255.0));
        }

        if (format?.LineDash is { } dash && dash != ChartLineDash.Solid && Dash(dash) is { } pattern)
        {
            graphic.SetAttributeValue(DrawNs + "stroke", "dash");
            graphic.SetAttributeValue(DrawNs + "stroke-dash", named.Add(pattern, "Dash"));
        }
        else
        {
            graphic.SetAttributeValue(DrawNs + "stroke", "solid");
        }
    }

    private Rgba8? LineColor(ChartFormat? format)
    {
        if (format is null)
        {
            return null;
        }

        return format.LineKind switch
        {
            ChartLineKind.Solid or ChartLineKind.Pattern or ChartLineKind.Gradient when format.LineColor is { } color => palette.Resolve(color),
            _ => null,
        };
    }

    /// <summary>A dash as a draw:stroke-dash, in lengths relative to the line's width.</summary>
    private static XElement? Dash(ChartLineDash dash)
    {
        (int dots1, int length1, int dots2, int length2, int distance) = dash switch
        {
            ChartLineDash.Dot or ChartLineDash.SystemDot => (1, 100, 0, 0, 100),
            ChartLineDash.Dash or ChartLineDash.SystemDash => (1, 400, 0, 0, 300),
            ChartLineDash.LargeDash => (1, 800, 0, 0, 300),
            ChartLineDash.DashDot or ChartLineDash.SystemDashDot => (1, 400, 1, 100, 300),
            ChartLineDash.LargeDashDot => (1, 800, 1, 100, 300),
            ChartLineDash.LargeDashDotDot or ChartLineDash.SystemDashDotDot => (1, 800, 2, 100, 300),
            _ => (0, 0, 0, 0, 0),
        };
        if (dots1 == 0)
        {
            return null;
        }

        XElement element = new(DrawNs + "stroke-dash", new XAttribute(DrawNs + "style", "rect"),
            new XAttribute(DrawNs + "dots1", dots1.ToString(CultureInfo.InvariantCulture)), new XAttribute(DrawNs + "dots1-length", length1.ToString(CultureInfo.InvariantCulture) + "%"));
        if (dots2 > 0)
        {
            element.Add(new XAttribute(DrawNs + "dots2", dots2.ToString(CultureInfo.InvariantCulture)), new XAttribute(DrawNs + "dots2-length", length2.ToString(CultureInfo.InvariantCulture) + "%"));
        }

        element.Add(new XAttribute(DrawNs + "distance", distance.ToString(CultureInfo.InvariantCulture) + "%"));
        return element;
    }

    // ----- Data table -----

    /// <summary>A column of the data table: its header (a series' name) and its cells.</summary>
    private sealed record Column(string? Header, List<Cell> Cells);

    /// <summary>A cell of the data table: a number, a text, or both (a number with how it shows), or neither.</summary>
    private readonly record struct Cell(double? Value, string? Text)
    {
        public bool IsBlank => Value is null && Text is null;
    }

    /// <summary>The most columns or rows one table element stands for: what every reader of repeats takes.</summary>
    private const int MaxRepeat = 100;

    /// <summary>The longest text an Excel cell holds, and so the longest label joined from levels.</summary>
    private const int MaxLabel = 32_767;

    /// <summary>The characters of a label that count as one more cell.</summary>
    private const int CharactersPerCell = 32;

    private static string Header(string? name) => name ?? "";

    private int AddColumn(string? header, List<Cell> cells)
    {
        columns.Add(new Column(header, cells));
        return columns.Count - 1;
    }

    /// <summary>The category column: the first series' categories, or for an XY plot its x values as text.</summary>
    private List<Cell> Categories(ChartPlot plot, bool xy)
    {
        ChartSeries? first = plot.Series.OrderBy(s => s.Order).FirstOrDefault();
        if (first is null)
        {
            return [];
        }

        ChartData data = first.Categories;
        if (data.Count == 0)
        {
            // Without categories, the points are numbered from 1.
            return [.. Enumerable.Range(1, first.Values.PlottedNumbers().Count).Select(i => new Cell(null, i.ToString(CultureInfo.InvariantCulture)))];
        }

        if (!xy && data.IsNumeric)
        {
            return Numbers(data);
        }

        return xy ? Texts(data) : Joined(data.PlottedTextLevels());
    }

    /// <summary>
    /// Labels in levels as one label a point, outermost first ("2023 Q1"), as PowerPoint writes them: it shows only the first
    /// column of a category range. An outer label counts until the next one.
    /// </summary>
    private List<Cell> Joined(IReadOnlyList<IReadOnlyList<string?>> levels)
    {
        if (levels.Count < 2)
        {
            return levels.Count == 0 ? [] : [.. levels[0].Select(text => new Cell(null, text))];
        }

        int depth = Math.Min(levels.Count, MaxLevels);
        string?[] current = new string?[depth];
        List<Cell> cells = new(levels[0].Count);
        long joined = Cells;
        for (int i = 0; i < levels[0].Count; i++)
        {
            for (int level = depth - 1; level >= 0; level--)
            {
                if (level == 0)
                {
                    current[level] = Cut(levels[level][i]);
                }
                else if (levels[level][i] is { } outer)
                {
                    // A new group: the labels inside it start again.
                    current[level] = Cut(outer);
                    Array.Clear(current, 0, level);
                }
            }

            string label = Cut(string.Join(' ', current.Reverse().Where(text => !string.IsNullOrEmpty(text))))!;

            // Each label is a copy of its own: stop making them where the data table could not take them.
            joined += label.Length / CharactersPerCell;
            if (joined > maxCells)
            {
                Count(joined - Cells);
            }

            cells.Add(new Cell(null, label.Length == 0 ? null : label));
        }

        return cells;
    }

    /// <summary>A label cut to the longest text an Excel cell holds, not between a surrogate pair.</summary>
    private static string? Cut(string? text) =>
        text is { Length: > MaxLabel } ? text[..(char.IsHighSurrogate(text[MaxLabel - 1]) ? MaxLabel - 1 : MaxLabel)] : text;

    private static List<Cell> Numbers(ChartData data)
    {
        IReadOnlyList<double?> numbers = data.PlottedNumbers();
        List<Cell> cells = new(numbers.Count);
        foreach (double? number in numbers)
        {
            cells.Add(new Cell(number is { } n && double.IsFinite(n) ? n : null, null));
        }

        return cells;
    }

    private static List<Cell> Texts(ChartData data)
    {
        IReadOnlyList<IReadOnlyList<string?>> levels = data.PlottedTextLevels();
        return levels.Count == 0 ? [] : [.. levels[0].Select(text => new Cell(null, text))];
    }

    private static XElement Domain(int column)
    {
        string letters = Letters(column);
        return new XElement(ChartNs + "domain", new XAttribute(TableNs + "cell-range-address", $"{Table}.${letters}$2:.${letters}$" + MaxRowPlaceholder));
    }

    private const string MaxRowPlaceholder = "{rows}";

    /// <summary>The table:table the series name their cells in: a header row of series names, then one row a point.</summary>
    private XElement DataTable()
    {
        int rows = columns.Max(c => c.Cells.Count);
        XElement header = new(TableNs + "table-row", new XElement(TableNs + "table-cell"));
        foreach (Column column in columns.Skip(1))
        {
            Count((column.Header?.Length ?? 0) / CharactersPerCell);
            header.Add(column.Header is null ? new XElement(TableNs + "table-cell")
                : new XElement(TableNs + "table-cell", new XAttribute(OfficeNs + "value-type", "string"), new XElement(TextNs + "p", column.Header)));
        }

        // The table ends at its last row with anything in it: the series' ranges say how many points they have. Blank cells
        // and rows are written as one that repeats.
        int used = 1;
        foreach (Column column in columns)
        {
            for (int row = column.Cells.Count - 1; row >= used; row--)
            {
                if (!column.Cells[row].IsBlank)
                {
                    used = row + 1;
                    break;
                }
            }
        }

        XElement body = new(TableNs + "table-rows");
        for (int row = 0; row < used; row++)
        {
            XElement tableRow = new(TableNs + "table-row");
            if (IsBlankRow(row))
            {
                int repeat = 1;
                while (repeat < MaxRepeat && row + repeat < used && IsBlankRow(row + repeat))
                {
                    repeat++;
                }

                if (repeat > 1)
                {
                    tableRow.Add(new XAttribute(TableNs + "number-rows-repeated", repeat));
                }

                AddBlanks(tableRow, columns.Count);
                row += repeat - 1;
            }
            else
            {
                int blanks = 0;
                foreach (Column column in columns)
                {
                    Cell cell = row < column.Cells.Count ? column.Cells[row] : default;
                    if (cell.IsBlank)
                    {
                        blanks++;
                        continue;
                    }

                    AddBlanks(tableRow, blanks);
                    blanks = 0;
                    Count(1 + ((cell.Text?.Length ?? 0) / CharactersPerCell));

                    tableRow.Add(cell.Value is { } value
                        ? new XElement(TableNs + "table-cell", new XAttribute(OfficeNs + "value-type", "float"), new XAttribute(OfficeNs + "value", Number(value)),
                            new XElement(TextNs + "p", cell.Text ?? Number(value)))
                        : new XElement(TableNs + "table-cell", new XAttribute(OfficeNs + "value-type", "string"), new XElement(TextNs + "p", cell.Text)));
                }

                AddBlanks(tableRow, blanks);
            }

            body.Add(tableRow);
        }

        // The domains were written before the table's height was known.
        string last = Row(rows).ToString(CultureInfo.InvariantCulture);
        return new XElement(TableNs + "table", new XAttribute(TableNs + "name", Table),
            new XElement(TableNs + "table-header-columns", new XElement(TableNs + "table-column")),
            new XElement(TableNs + "table-columns", new XElement(TableNs + "table-column", new XAttribute(TableNs + "number-columns-repeated", Math.Max(columns.Count - 1, 1).ToString(CultureInfo.InvariantCulture)))),
            new XElement(TableNs + "table-header-rows", header),
            body);
    }

    /// <summary>Counts cells of the data table and points of their own against the limit, a long text as several.</summary>
    private void Count(long cells)
    {
        Cells += cells;
        if (Cells > maxCells)
        {
            throw new DocumentLimitException("The presentation's charts have more data cells than the limit allows.");
        }
    }

    private bool IsBlankRow(int row)
    {
        foreach (Column column in columns)
        {
            if (row < column.Cells.Count && !column.Cells[row].IsBlank)
            {
                return false;
            }
        }

        return true;
    }

    private static void AddBlanks(XElement row, int count)
    {
        for (; count > 0; count -= MaxRepeat)
        {
            XElement cell = new(TableNs + "table-cell");
            if (count > 1)
            {
                cell.Add(new XAttribute(TableNs + "number-columns-repeated", Math.Min(count, MaxRepeat)));
            }

            row.Add(cell);
        }
    }

    /// <summary>Fills in the domains' last row once the table's height is known.</summary>
    private void FixDomains(XElement content)
    {
        int rows = columns.Max(c => c.Cells.Count);
        foreach (XElement domain in content.Descendants(ChartNs + "domain"))
        {
            if (domain.Attribute(TableNs + "cell-range-address") is { } address)
            {
                address.Value = address.Value.Replace(MaxRowPlaceholder, Row(rows).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            }
        }
    }

    /// <summary>The table row (1-based, under the header row) of the last of <paramref name="count"/> points.</summary>
    private static int Row(int count) => Math.Max(count, 1) + 1;

    private static string Letters(int column)
    {
        string letters = "";
        for (int c = column + 1; c > 0; c = (c - 1) / 26)
        {
            letters = (char)('A' + ((c - 1) % 26)) + letters;
        }

        return letters;
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
