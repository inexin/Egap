using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Egap.Documents.Charts;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>
/// Charts of an OpenDocument presentation (ODF 1.3 Part 3, 11: an office:chart object with its own data table) as DrawingML
/// chart parts (ECMA-376 Part 1, 21.2): the chart type, its grouping and 3-D look, the series with their values, categories and
/// formatting, the axes, gridlines, title and legend. PowerPoint keeps no picture of a chart in the files it saves, so the
/// chart is drawn from this data.
/// </summary>
internal static partial class OdpCharts
{
    public static readonly XNamespace ChartNs = "urn:oasis:names:tc:opendocument:xmlns:chart:1.0";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace R = PptxNames.R;
    private const int Scope = OdpStyles.ContentScope;
    private const int MaxSeries = 255;

    /// <summary>The most levels of category labels read.</summary>
    private const int MaxLevels = 16;

    /// <summary>The columns of a chart's data table that are read: an x, a y and a size for each series, and the categories in their levels.</summary>
    private const int MaxColumns = (MaxSeries * 3) + 1 + MaxLevels;

    /// <summary>The columns a row holds before each more counts against the chart data limit.</summary>
    private const int FreeColumns = MaxSeries + 1 + MaxLevels;

    /// <summary>The characters of a text copied into a chart that count as one more point.</summary>
    private const int CharactersPerPoint = 32;

    /// <summary>The empty cells a range may name past the table's own rows.</summary>
    private const int MinRangeRows = 4000;

    /// <summary>A chart part (c:chartSpace) for a chart object, or null when it holds no chart Egap can make.</summary>
    public static XDocument? Convert(XElement chart, XElement content, XElement? stylesRoot, OdpContext context)
    {
        OdpStyles styles = new(stylesRoot, content, flat: false);
        Builder builder = new(chart, styles, context);
        return builder.Build();
    }

    private sealed class Builder(XElement chart, OdpStyles styles, OdpContext context)
    {
        private readonly DataTable table = new(chart.Element(TableNs + "table"), context);
        private int nextAxis = 50000001;

        public XDocument? Build()
        {
            XElement? plotArea = chart.Element(ChartNs + "plot-area");
            if (plotArea is null)
            {
                return null;
            }

            string kind = Kind(chart.Attr(ChartNs, "class"));
            IReadOnlyDictionary<XName, string> plotProps = Props(plotArea.Attr(ChartNs, "style-name"), "chart-properties");
            IReadOnlyDictionary<XName, string> chartProps = Props(chart.Attr(ChartNs, "style-name"), "chart-properties");
            string Prop(string name) => plotProps.Get(ChartNs, name) ?? chartProps.Get(ChartNs, name) ?? "";
            bool threeD = Prop("three-dimensional") == "true";
            bool stacked = Prop("stacked") == "true", percent = Prop("percentage") == "true";
            bool horizontal = Prop("vertical") == "true";
            bool smooth = Prop("interpolation") is "cubic-spline" or "b-spline";
            string grouping = percent ? "percentStacked" : stacked ? "stacked" : kind is "bar" ? "clustered" : "standard";

            // PowerPoint orders a chart's series by the columns of their values, whatever order the file lists them in.
            List<XElement> seriesElements = [.. plotArea.Elements(ChartNs + "series").Take(MaxSeries)
                .Select((s, i) => (Series: s, Index: i, Column: DataTable.ColumnOf(s.Attr(ChartNs, "values-cell-range-address")) ?? int.MaxValue))
                .OrderBy(x => x.Column).ThenBy(x => x.Index).Select(x => x.Series)];
            if (seriesElements.Count == 0)
            {
                return null;
            }

            // A stock chart draws three series (low, high, close) or four (open first) as one; bars of volume may join them.
            if (kind == "stock" && (threeD || seriesElements.Count(s => s.Attr(ChartNs, "class") is not { } type || Kind(type) == "stock") is not (3 or 4)))
            {
                context.Warn("A stock chart without three or four stock series is drawn as lines.");
                kind = "line";
                grouping = "standard";
            }

            XElement? xAxis = plotArea.Elements(ChartNs + "axis").FirstOrDefault(a => a.Attr(ChartNs, "dimension") == "x");
            List<XElement> yAxes = [.. plotArea.Elements(ChartNs + "axis").Where(a => a.Attr(ChartNs, "dimension") == "y").Take(2)];
            XElement? yAxis = yAxes.Count > 0 ? yAxes[0] : null;
            Cells? categories = table.Range(xAxis?.Element(ChartNs + "categories")?.Attr(TableNs, "cell-range-address"));
            bool pie = kind is "pie" or "doughnut";

            // Bars, lines and areas may share a chart, and a flat chart with axes may draw some series on a second value axis
            // (chart:class and chart:attached-axis of a series, ODF 1.3 Part 3, 11.11).
            bool combines = !threeD && kind is "bar" or "line" or "area" or "stock";
            string? secondName = !threeD && !pie && kind != "radar" && yAxes.Count > 1 ? yAxes[1].Attr(ChartNs, "name") : null;
            List<(XElement Series, int Index, string Kind, bool Second)> placed = [.. seriesElements.Select((series, index) =>
            {
                string own = series.Attr(ChartNs, "class") is { } type ? Kind(type) : kind;
                if (own != kind && !(combines && own is "bar" or "line" or "area"))
                {
                    // A stock chart holds its own three or four series and no more: another is a line beside them.
                    context.Warn(kind == "stock" ? "A chart series of a type that cannot share a stock chart is drawn as a line."
                        : "A chart series of a type that cannot share the chart is drawn as the chart's type.");
                    own = kind == "stock" ? "line" : kind;
                }

                return (series, index, own, secondName is not null && series.Attr(ChartNs, "attached-axis") == secondName);
            })];

            // A stock chart is one plot, so its series share a value axis: the first one's.
            if (kind == "stock")
            {
                bool stockAxis = placed.First(s => s.Kind == "stock").Second;
                if (placed.Exists(s => s.Kind == "stock" && s.Second != stockAxis))
                {
                    context.Warn("A stock chart's series on two value axes are drawn on one.");
                    placed = [.. placed.Select(s => (s.Series, s.Index, s.Kind, s.Kind == "stock" ? stockAxis : s.Second))];
                }
            }

            // With every series on the second axis there is only one.
            if (placed.All(s => s.Item4))
            {
                yAxis = yAxes.Count > 1 ? yAxes[1] : yAxis;
                placed = [.. placed.Select(s => (s.Series, s.Index, s.Kind, false))];
            }

            XElement plotAreaElement = new(C + "plotArea", new XElement(C + "layout"));
            long xId = nextAxis++, yId = nextAxis++, secondX = nextAxis++, secondY = nextAxis++;

            // One plot for each axis and class: areas behind bars, bars behind lines.
            foreach (var group in placed.GroupBy(s => (s.Second, s.Kind)).OrderBy(g => g.Key.Second).ThenBy(g => g.Key.Kind switch { "area" => 0, "bar" => 1, "stock" => 2, _ => 3 }))
            {
                (bool second, string plotKind) = group.Key;
                bool main = plotKind == kind;
                XElement plot = new(C + PlotName(plotKind, threeD));
                string plotGrouping = main ? grouping : plotKind == "bar" ? "clustered" : "standard";
                switch (plotKind)
                {
                    case "bar":
                        plot.Add(Val("barDir", horizontal ? "bar" : "col"), Val("grouping", plotGrouping));
                        break;
                    case "line" or "area":
                        plot.Add(Val("grouping", plotGrouping));
                        break;
                    case "radar":
                        plot.Add(Val("radarStyle", FilledRadar(chart, seriesElements[0]) ? "filled" : "marker"));
                        break;
                    case "scatter":
                        plot.Add(Val("scatterStyle", smooth ? "smoothMarker" : "lineMarker"));
                        break;
                }

                // Every plot but c:stockChart has c:varyColors (ECMA-376 Part 1, CT_StockChart).
                if (plotKind != "stock")
                {
                    plot.Add(Val("varyColors", pie ? "1" : "0"));
                }

                List<(XElement Series, int Index, string Kind, bool Second)> members = [.. group];
                if (plotKind == "stock")
                {
                    // ODF's order is (open,) low, high, close; DrawingML's is (open,) high, low, close.
                    int low = members.Count - 3;
                    if (low >= 0)
                    {
                        (members[low], members[low + 1]) = (members[low + 1], members[low]);
                    }
                }

                for (int i = 0; i < members.Count; i++)
                {
                    context.Count();
                    (XElement series, int index, _, _) = members[i];
                    XElement ser = Series(series, index, plotKind, categories, smooth, pie);
                    if (plotKind == "stock")
                    {
                        // The places the stock series have, in DrawingML's order: another series may stand between them.
                        ser.Element(C + "order")!.SetAttributeValue("val", group.ElementAt(i).Index);

                        // Without up and down bars the last value, the close, shows only by its mark (as in PowerPoint's chart).
                        if (members.Count == 3 && i == 2)
                        {
                            ser.Element(C + "marker")!.ReplaceNodes(Val("symbol", "dot"), Val("size", "3"));
                        }
                    }

                    plot.Add(ser);
                }

                // The 3-D plots hold fewer settings (ECMA-376 Part 1, the chart schema): c:bar3DChart has no c:overlap,
                // c:line3DChart no c:marker and c:pie3DChart no c:firstSliceAng, and PowerPoint repairs a file that has them.
                XElement? valueAxis = second ? yAxes[1] : yAxis;
                IReadOnlyDictionary<XName, string> yProps = Props(valueAxis?.Attr(ChartNs, "style-name"), "chart-properties");
                switch (plotKind)
                {
                    case "bar":
                        plot.Add(Val("gapWidth", yProps.Get(ChartNs, "gap-width") ?? chartProps.Get(ChartNs, "gap-width") ?? "150"));
                        string? overlap = yProps.Get(ChartNs, "overlap") ?? chartProps.Get(ChartNs, "overlap");
                        if (main && (stacked || percent))
                        {
                            overlap = "100";
                        }

                        if (overlap is not null && !threeD)
                        {
                            plot.Add(Val("overlap", overlap));
                        }

                        if (threeD)
                        {
                            plot.Add(Val("shape", "box"));
                        }

                        break;
                    case "line" when !threeD:
                        plot.Add(Val("marker", "1"));
                        break;
                    case "stock":
                        plot.Add(new XElement(C + "hiLowLines", Shape(plotArea.Element(ChartNs + "stock-range-line")?.Attr(ChartNs, "style-name"), line: true)));
                        if (Prop("japanese-candle-stick") == "true")
                        {
                            plot.Add(new XElement(C + "upDownBars", Val("gapWidth", "150"),
                                new XElement(C + "upBars", Shape(plotArea.Element(ChartNs + "stock-gain-marker")?.Attr(ChartNs, "style-name"))),
                                new XElement(C + "downBars", Shape(plotArea.Element(ChartNs + "stock-loss-marker")?.Attr(ChartNs, "style-name")))));
                        }

                        break;
                    case "pie" when !threeD:
                        plot.Add(Val("firstSliceAng", FirstSlice(plotProps)));
                        break;
                    case "doughnut":
                        plot.Add(Val("firstSliceAng", FirstSlice(plotProps)));
                        plot.Add(Val("holeSize", ((int)Math.Clamp(OdpValues.Percent(plotProps.Get(ChartNs, "hole-size")) ?? 50, 10, 90)).ToString(CultureInfo.InvariantCulture)));
                        break;
                    case "bubble":
                        plot.Add(Val("bubbleScale", "100"), Val("showNegBubbles", "0"));
                        break;
                }

                if (!pie)
                {
                    plot.Add(Val("axId", (second ? secondX : xId).ToString(CultureInfo.InvariantCulture)), Val("axId", (second ? secondY : yId).ToString(CultureInfo.InvariantCulture)));
                    if (threeD && plotKind is "bar" or "line" or "area")
                    {
                        plot.Add(Val("axId", "0"));
                    }
                }

                plotAreaElement.Add(plot);
            }

            if (!pie)
            {
                bool valueX = kind is "scatter" or "bubble";
                string xPos = horizontal ? "l" : "b", yPos = horizontal ? "b" : "l";
                plotAreaElement.Add(Axis(xAxis, valueX ? "valAx" : "catAx", xId, yId, xPos, isValue: valueX));
                plotAreaElement.Add(Axis(yAxis, "valAx", yId, xId, yPos, isValue: true, percent, midCategory: kind == "area"));
                if (placed.Exists(s => s.Second))
                {
                    // The second value axis stands across from the first, over an x axis of its own that is not shown.
                    plotAreaElement.Add(Axis(null, valueX ? "valAx" : "catAx", secondX, secondY, xPos, isValue: valueX));
                    plotAreaElement.Add(Axis(yAxes[1], "valAx", secondY, secondX, horizontal ? "t" : "r", isValue: true,
                        percent && placed.Exists(s => s.Second && s.Kind == kind), midCategory: kind == "area", crosses: "max"));
                }
            }

            if (Shape(plotArea.Element(ChartNs + "wall")?.Attr(ChartNs, "style-name")) is { } wall)
            {
                plotAreaElement.Add(wall);
            }

            XElement chartElement = new(C + "chart");
            if (chart.Element(ChartNs + "title") is { } title)
            {
                chartElement.Add(Title(title), Val("autoTitleDeleted", "0"));
            }
            else
            {
                chartElement.Add(Val("autoTitleDeleted", "1"));
            }

            if (threeD)
            {
                chartElement.Add(new XElement(C + "view3D", Val("rotX", pie ? "30" : "15"), Val("rotY", pie ? "0" : "20"), Val("rAngAx", pie ? "0" : "1")));
            }

            chartElement.Add(plotAreaElement);
            if (chart.Element(ChartNs + "legend") is { } legend)
            {
                chartElement.Add(Legend(legend));
            }

            chartElement.Add(Val("plotVisOnly", "1"), Val("dispBlanksAs", chartProps.Get(ChartNs, "treat-empty-cells") == "use-zero" ? "zero" : "gap"));

            XElement space = new(C + "chartSpace", new XAttribute(XNamespace.Xmlns + "c", C.NamespaceName), new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
                Val("date1904", "0"), Val("roundedCorners", "0"), chartElement);
            space.Add(Shape(chart.Attr(ChartNs, "style-name")) ?? new XElement(C + "spPr", new XElement(A + "noFill"), new XElement(A + "ln", new XElement(A + "noFill"))));
            space.Add(TextProperties(chart.Attr(ChartNs, "style-name"), rotation: null));
            return new XDocument(space);
        }

        /// <summary>A series (c:ser): its name, formatting, data points, labels, categories and values.</summary>
        private XElement Series(XElement series, int index, string kind, Cells? categories, bool smooth, bool pie)
        {
            string? styleName = series.Attr(ChartNs, "style-name");
            XElement ser = new(C + "ser", Val("idx", index.ToString(CultureInfo.InvariantCulture)), Val("order", index.ToString(CultureInfo.InvariantCulture)));
            Cells? label = table.Range(series.Attr(ChartNs, "label-cell-address"));
            Cells? values = table.Range(series.Attr(ChartNs, "values-cell-range-address")) ?? table.Column(index + 1);
            if (label is { Count: > 0 })
            {
                ser.Add(new XElement(C + "tx", StringReference(label)));
            }

            IReadOnlyDictionary<XName, string> chartProps = Props(styleName, "chart-properties");
            // A stock series draws no line or marker of its own.
            XElement? spPr = kind == "stock"
                ? new XElement(C + "spPr", new XElement(A + "ln", new XElement(A + "noFill")))
                : Shape(styleName, line: kind is "line" or "scatter" || (kind == "radar" && !FilledRadar(chart, series)));
            if (spPr is not null)
            {
                ser.Add(spPr);
            }

            if (kind is "bar" or "bubble")
            {
                ser.Add(Val("invertIfNegative", "0"));
            }

            if (kind is "line" or "scatter" or "radar")
            {
                ser.Add(Marker(chartProps, spPr));
            }

            if (kind == "stock")
            {
                ser.Add(new XElement(C + "marker", Val("symbol", "none")));
            }

            if (pie && OdpValues.Percent(chartProps.Get(ChartNs, "pie-offset")) is { } explosion && explosion > 0)
            {
                ser.Add(Val("explosion", ((int)explosion).ToString(CultureInfo.InvariantCulture)));
            }

            // Only points the series has values for are given a look of their own.
            int point = 0, count = values?.Count ?? 0;
            foreach (XElement dataPoint in series.Elements(ChartNs + "data-point"))
            {
                context.Count();
                int repeat = Math.Clamp(int.TryParse(dataPoint.Attr(ChartNs, "repeated"), out int r) ? r : 1, 1, ChartData.MaxPoints);
                if (dataPoint.Attr(ChartNs, "style-name") is { } pointStyle && Shape(pointStyle) is { } pointShape)
                {
                    for (int i = 0; i < repeat && point + i < count; i++)
                    {
                        // A point's own look is several times the XML of its value.
                        context.CountChartData(4);
                        XElement dPt = new(C + "dPt", Val("idx", (point + i).ToString(CultureInfo.InvariantCulture)));
                        if (kind is "bar" or "bubble")
                        {
                            dPt.Add(Val("invertIfNegative", "0"));
                        }

                        if (pie || kind == "bubble")
                        {
                            dPt.Add(Val("bubble3D", "0"));
                        }

                        IReadOnlyDictionary<XName, string> pointProps = Props(pointStyle, "chart-properties");
                        if (pie && OdpValues.Percent(pointProps.Get(ChartNs, "pie-offset")) is { } pointExplosion && pointExplosion > 0)
                        {
                            dPt.Add(Val("explosion", ((int)pointExplosion).ToString(CultureInfo.InvariantCulture)));
                        }

                        dPt.Add(new XElement(pointShape));
                        ser.Add(dPt);
                    }
                }

                point = Math.Min(point + repeat, ChartData.MaxPoints);
            }

            if (DataLabels(chartProps, styleName) is { } labels)
            {
                ser.Add(labels);
            }

            List<XElement> domains = [.. series.Elements(ChartNs + "domain")];
            if (kind is "scatter" or "bubble")
            {
                // A scatter series' first domain holds its x values. A bubble series' values are its sizes, its first domain its x
                // values and its second its y values, as PowerPoint writes and reads them; with one domain, that is the y values.
                Cells? x, y;
                if (kind == "bubble")
                {
                    x = domains.Count > 1 ? table.Range(domains[0].Attr(TableNs, "cell-range-address")) : categories;
                    y = domains.Count > 1 ? table.Range(domains[1].Attr(TableNs, "cell-range-address"))
                        : domains.Count > 0 ? table.Range(domains[0].Attr(TableNs, "cell-range-address")) : null;
                }
                else
                {
                    x = domains.Count > 0 ? table.Range(domains[0].Attr(TableNs, "cell-range-address")) : categories;
                    y = values;
                }

                if (x is not null)
                {
                    ser.Add(new XElement(C + "xVal", x.Numeric ? NumberReference(x) : StringReference(x)));
                }

                ser.Add(new XElement(C + "yVal", NumberReference(y ?? Cells.Empty)));
                if (kind == "bubble")
                {
                    ser.Add(new XElement(C + "bubbleSize", NumberReference(values ?? Cells.Empty)), Val("bubble3D", "0"));
                }
                else
                {
                    ser.Add(Val("smooth", smooth ? "1" : "0"));
                }

                return ser;
            }

            if (categories is { Columns: > 1 } && values is { Columns: 1 } && categories.Rows == values.Count)
            {
                ser.Add(new XElement(C + "cat", LevelReference(categories)));
            }
            else if (categories is not null)
            {
                ser.Add(new XElement(C + "cat", categories.Numeric ? NumberReference(categories) : StringReference(categories)));
            }

            ser.Add(new XElement(C + "val", NumberReference(values ?? Cells.Empty)));
            if (kind is "line" or "stock")
            {
                ser.Add(Val("smooth", smooth ? "1" : "0"));
            }

            return ser;
        }

        /// <summary>A series' marker (c:marker) from its symbol: none, or an automatic or named symbol in the series' colour.</summary>
        private static XElement Marker(IReadOnlyDictionary<XName, string> props, XElement? spPr)
        {
            string type = props.Get(ChartNs, "symbol-type") ?? "automatic";
            if (type == "none")
            {
                return new XElement(C + "marker", Val("symbol", "none"));
            }

            string symbol = props.Get(ChartNs, "symbol-name") switch
            {
                "square" => "square",
                "diamond" => "diamond",
                "arrow-down" or "arrow-up" or "arrow-left" or "arrow-right" => "triangle",
                "x" => "x",
                "plus" => "plus",
                "asterisk" or "star" => "star",
                "horizontal-bar" or "vertical-bar" => "dash",
                _ => "circle",
            };
            XElement marker = new(C + "marker", Val("symbol", symbol), Val("size", "5"));
            if (spPr?.Element(A + "ln")?.Element(A + "solidFill") is { } color)
            {
                marker.Add(new XElement(C + "spPr", new XElement(color), new XElement(A + "ln", new XElement(color))));
            }

            return marker;
        }

        /// <summary>A series' data labels (chart:data-label-number, chart:data-label-text and the like) as c:dLbls, or null when it shows none.</summary>
        private XElement? DataLabels(IReadOnlyDictionary<XName, string> props, string? styleName)
        {
            string number = props.Get(ChartNs, "data-label-number") ?? "none";
            bool value = number is "value" or "value-and-percentage";
            bool percent = number is "percentage" or "value-and-percentage";
            bool category = props.Get(ChartNs, "data-label-text") == "true";
            bool series = props.Get(ChartNs, "data-label-series") == "true";
            if (!value && !percent && !category && !series)
            {
                return null;
            }

            return new XElement(C + "dLbls", new XElement(C + "spPr", new XElement(A + "noFill"), new XElement(A + "ln", new XElement(A + "noFill"))), TextProperties(styleName, rotation: null),
                Val("showLegendKey", "0"), Val("showVal", value ? "1" : "0"), Val("showCatName", category ? "1" : "0"), Val("showSerName", series ? "1" : "0"),
                Val("showPercent", percent ? "1" : "0"), Val("showBubbleSize", "0"));
        }

        /// <summary>An axis (c:catAx or c:valAx): scaling, visibility, title, gridlines, tick marks, its line and its labels' text.</summary>
        private XElement Axis(XElement? axis, string name, long id, long crossId, string position, bool isValue, bool percent = false, bool midCategory = false, string crosses = "autoZero")
        {
            string? styleName = axis?.Attr(ChartNs, "style-name");
            IReadOnlyDictionary<XName, string> props = Props(styleName, "chart-properties");
            XElement scaling = new(C + "scaling");
            if (props.Get(ChartNs, "logarithmic") == "true")
            {
                scaling.Add(Val("logBase", "10"));
            }

            scaling.Add(Val("orientation", props.Get(ChartNs, "reverse-direction") == "true" ? "maxMin" : "minMax"));
            if (isValue && Number(props.Get(ChartNs, "maximum")) is { } max)
            {
                scaling.Add(Val("max", Text(percent ? max / 100 : max)));
            }

            if (isValue && Number(props.Get(ChartNs, "minimum")) is { } min)
            {
                scaling.Add(Val("min", Text(percent ? min / 100 : min)));
            }

            bool visible = axis is not null && props.Get(ChartNs, "visible") != "false";
            XElement element = new(C + name, Val("axId", id.ToString(CultureInfo.InvariantCulture)), scaling, Val("delete", visible ? "0" : "1"), Val("axPos", position));
            if (axis?.Elements(ChartNs + "grid").FirstOrDefault(g => g.Attr(ChartNs, "class") != "minor") is { } major)
            {
                element.Add(new XElement(C + "majorGridlines", Shape(major.Attr(ChartNs, "style-name"), line: true)));
            }

            if (axis?.Elements(ChartNs + "grid").FirstOrDefault(g => g.Attr(ChartNs, "class") == "minor") is { } minor)
            {
                element.Add(new XElement(C + "minorGridlines", Shape(minor.Attr(ChartNs, "style-name"), line: true)));
            }

            if (axis?.Element(ChartNs + "title") is { } title)
            {
                element.Add(Title(title));
            }

            // A radar chart's category labels keep their cells' format, as PowerPoint draws them.
            string? format = props.Get(ChartNs, "link-data-style-to-source") == "true" || (name == "catAx" && chart.Attr(ChartNs, "class") is "chart:radar" or "chart:filled-radar") ? null
                : NumberFormat(axis?.Attr(StyleNs, "data-style-name") ?? styles.StyleAttribute(Scope, "chart", styleName, StyleNs + "data-style-name"));
            element.Add(new XElement(C + "numFmt", new XAttribute("formatCode", format ?? (percent ? "0%" : "General")), new XAttribute("sourceLinked", format is null ? "1" : "0")));
            element.Add(Val("majorTickMark", Ticks(props, "major")), Val("minorTickMark", Ticks(props, "minor")),
                Val("tickLblPos", props.Get(ChartNs, "display-label") == "false" ? "none" : "nextTo"));
            element.Add(Shape(styleName, line: true) ?? new XElement(C + "spPr", new XElement(A + "ln", new XElement(A + "noFill"))));
            double? rotation = OdpValues.Degrees(props.Get(StyleNs, "rotation-angle"), tenths: false);
            element.Add(TextProperties(styleName, rotation));
            element.Add(Val("crossAx", crossId.ToString(CultureInfo.InvariantCulture)), Val("crosses", crosses));
            if (name == "catAx")
            {
                element.Add(Val("auto", "1"), Val("lblAlgn", "ctr"), Val("lblOffset", "100"), Val("noMultiLvlLbl", "0"));
            }
            else
            {
                element.Add(Val("crossBetween", midCategory ? "midCat" : "between"));
                if (Number(props.Get(ChartNs, "interval-major")) is { } majorUnit && majorUnit > 0)
                {
                    element.Add(Val("majorUnit", Text(percent ? majorUnit / 100 : majorUnit)));
                }
            }

            return element;
        }

        /// <summary>
        /// The format code (as Excel writes it) of an ODF data style (number:number-style, number:percentage-style,
        /// number:date-style, number:time-style; ODF 1.3 Part 3, 16.29), or null for none or a plain number.
        /// </summary>
        private string? NumberFormat(string? name)
        {
            if (name is null || styles.DataStyle(name) is not { } style)
            {
                return null;
            }

            System.Text.StringBuilder code = new();
            foreach (XElement part in style.Elements())
            {
                bool longForm = part.Attr(NumberNs, "style") == "long";
                switch (part.Name.LocalName)
                {
                    case "number":
                        AppendNumber(code, part);
                        break;
                    case "scientific-number":
                        {
                            int zeros = Digits(part, "min-integer-digits", 1);
                            code.Append('#', Math.Max(0, Digits(part, "exponent-interval", 0) - zeros)).Append('0', zeros);
                            AppendDecimals(code, Digits(part, "decimal-places", 0));
                            code.Append('E').Append(part.Attr(NumberNs, "forced-exponent-sign") == "false" ? '-' : '+').Append('0', Digits(part, "min-exponent-digits", 2));
                            break;
                        }

                    case "fraction":
                        {
                            if (part.Attr(NumberNs, "min-integer-digits") is not null)
                            {
                                int zeros = Digits(part, "min-integer-digits", 0);
                                code.Append(zeros == 0 ? "#" : new string('0', zeros)).Append(' ');
                            }

                            code.Append('?', Math.Max(1, Digits(part, "min-numerator-digits", 1))).Append('/');
                            if (int.TryParse(part.Attr(NumberNs, "denominator-value"), NumberStyles.None, CultureInfo.InvariantCulture, out int denominator) && denominator > 0)
                            {
                                code.Append(denominator.ToString(CultureInfo.InvariantCulture));
                            }
                            else
                            {
                                code.Append('?', Math.Max(1, Digits(part, "min-denominator-digits", 1)));
                            }

                            break;
                        }

                    case "day":
                        code.Append(longForm ? "dd" : "d");
                        break;
                    case "month":
                        code.Append(part.Attr(NumberNs, "textual") == "true" ? (longForm ? "mmmm" : "mmm") : longForm ? "mm" : "m");
                        break;
                    case "year":
                        code.Append(longForm ? "yyyy" : "yy");
                        break;
                    case "day-of-week":
                        code.Append(longForm ? "dddd" : "ddd");
                        break;
                    case "hours":
                        code.Append(longForm ? "hh" : "h");
                        break;
                    case "minutes":
                        code.Append(longForm ? "mm" : "m");
                        break;
                    case "seconds":
                        code.Append(longForm ? "ss" : "s");
                        break;
                    case "am-pm":
                        code.Append("AM/PM");
                        break;
                    case "currency-symbol":
                        AppendLiteral(code, part.Value);
                        break;
                    case "text":
                        {
                            // In a percentage style, the percent sign is the one that multiplies; elsewhere it is text.
                            string literal = part.Value;
                            int percent = style.Name.LocalName == "percentage-style" ? literal.IndexOf('%', StringComparison.Ordinal) : -1;
                            if (percent < 0)
                            {
                                AppendLiteral(code, literal);
                                break;
                            }

                            AppendLiteral(code, literal[..percent]);
                            code.Append('%');
                            AppendLiteral(code, literal[(percent + 1)..]);
                            break;
                        }
                }
            }

            string result = code.ToString();
            return result is "" or "0" or "General" ? null : result;
        }

        /// <summary>The digits an attribute of a data style counts, at most 30.</summary>
        private static int Digits(XElement part, string name, int fallback) =>
            int.TryParse(part.Attr(NumberNs, name), NumberStyles.None, CultureInfo.InvariantCulture, out int count) ? Math.Min(count, 30) : fallback;

        private static void AppendDecimals(System.Text.StringBuilder code, int decimals)
        {
            if (decimals > 0)
            {
                code.Append('.').Append('0', Math.Min(decimals, 15));
            }
        }

        private static void AppendLiteral(System.Text.StringBuilder code, string literal)
        {
            if (literal.Length > 0)
            {
                code.Append(literal is "." or "," or "-" or "/" or ":" or " " or "$" or "+" or "(" or ")" ? literal : "\"" + literal.Replace("\"", "", StringComparison.Ordinal) + "\"");
            }
        }

        /// <summary>A number:number as a format code: its digits, grouping, the text among them and its scale.</summary>
        private static void AppendNumber(System.Text.StringBuilder code, XElement part)
        {
            bool grouping = part.Attr(NumberNs, "grouping") == "true";
            double.TryParse(part.Attr(NumberNs, "display-factor"), NumberStyles.Float, CultureInfo.InvariantCulture, out double factor);
            List<XElement> embedded = [.. part.Elements(NumberNs + "embedded-text")];
            if (part.Attr(NumberNs, "decimal-places") is null && !grouping && !(factor >= 1000) && embedded.Count == 0)
            {
                code.Append("General");
                return;
            }

            if (embedded.Count == 0)
            {
                code.Append(grouping ? "#,##0" : new string('0', Math.Max(1, Digits(part, "min-integer-digits", 1))));
            }
            else
            {
                // Each text stands before as many whole digits as its position says.
                int zeros = Math.Max(1, Digits(part, "min-integer-digits", 1));
                int most = embedded.Max(e => Digits(e, "position", 0));
                int digits = Math.Max(zeros, most + (most >= zeros ? 1 : 0));
                for (int left = digits; left >= 0; left--)
                {
                    foreach (XElement text in embedded.Where(e => Digits(e, "position", 0) == left))
                    {
                        AppendLiteral(code, text.Value);
                    }

                    if (left > 0)
                    {
                        code.Append(left > zeros ? '#' : '0');
                        if (grouping && left > 1 && left % 3 == 1)
                        {
                            code.Append(',');
                        }
                    }
                }
            }

            AppendDecimals(code, Digits(part, "decimal-places", 0));

            // A number shown in thousands takes a comma for each thousand.
            if (factor >= 1000)
            {
                code.Append(',', (int)Math.Clamp(Math.Round(Math.Log10(factor) / 3), 0, 5));
            }
        }

        private static string Ticks(IReadOnlyDictionary<XName, string> props, string kind)
        {
            bool inner = props.Get(ChartNs, "tick-marks-" + kind + "-inner") == "true";
            bool outer = props.Get(ChartNs, "tick-marks-" + kind + "-outer") == "true";
            return inner && outer ? "cross" : inner ? "in" : outer ? "out" : "none";
        }

        /// <summary>A title (c:title) with its text and formatting, overlaying nothing.</summary>
        private XElement Title(XElement title)
        {
            string? styleName = title.Attr(ChartNs, "style-name");
            string text = string.Join("\n", title.Elements(TextNs + "p").Select(p => p.Value));
            context.CountChartData(text.Length / CharactersPerPoint);
            XElement defRPr = RunProperties(styleName, "defRPr");
            List<XElement> paragraphs = [.. text.Split('\n').Select(line =>
                new XElement(A + "p", new XElement(A + "pPr", new XElement(defRPr)), new XElement(A + "r", RunProperties(styleName, "rPr"), new XElement(A + "t", line))))];
            XElement element = new(C + "title", new XElement(C + "tx", new XElement(C + "rich", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), paragraphs)),
                Val("overlay", "0"));
            if (Shape(styleName) is { } shape)
            {
                element.Add(shape);
            }

            return element;
        }

        private XElement Legend(XElement legend)
        {
            string position = legend.Attr(ChartNs, "legend-position") switch
            {
                "start" => "l",
                "top" => "t",
                "bottom" => "b",
                "top-end" => "tr",
                _ => "r",
            };
            string? styleName = legend.Attr(ChartNs, "style-name");
            XElement element = new(C + "legend", Val("legendPos", position), Val("overlay", "0"));
            if (Shape(styleName) is { } shape)
            {
                element.Add(shape);
            }

            element.Add(TextProperties(styleName, rotation: null));
            return element;
        }

        /// <summary>The fill and outline (c:spPr) of a chart style's graphic properties, or null when it has none.</summary>
        private XElement? Shape(string? styleName, bool line = false)
        {
            if (styleName is null || styles.Style(Scope, "chart", styleName) is null)
            {
                return null;
            }

            IReadOnlyDictionary<XName, string> graphic = Props(styleName, "graphic-properties");
            XElement spPr = new(C + "spPr");
            if (line)
            {
                spPr.Add(new XElement(A + "noFill"));
            }
            else
            {
                spPr.Add(graphic.Get(DrawNs, "fill") == "none" ? new XElement(A + "noFill") : OdpGraphics.Fill(graphic, styles, _ => null) ?? new XElement(A + "noFill"));
            }

            spPr.Add(OdpGraphics.Line(graphic, styles) ?? new XElement(A + "ln", new XElement(A + "noFill")));
            return spPr;
        }

        /// <summary>Text properties (c:txPr) from a chart style's text properties: font, size, weight, style and colour.</summary>
        private XElement TextProperties(string? styleName, double? rotation)
        {
            XElement bodyPr = new(A + "bodyPr");
            if (rotation is { } degrees && degrees != 0)
            {
                bodyPr.Add(new XAttribute("rot", (long)Math.Round(-degrees * 60000)), new XAttribute("vert", "horz"));
            }

            return new XElement(C + "txPr", bodyPr, new XElement(A + "lstStyle"),
                new XElement(A + "p", new XElement(A + "pPr", RunProperties(styleName, "defRPr")), new XElement(A + "endParaRPr", new XAttribute("lang", "en-US"))));
        }

        private XElement RunProperties(string? styleName, string name)
        {
            IReadOnlyDictionary<XName, string> text = Props(styleName, "text-properties");
            IReadOnlyDictionary<XName, string> chartText = Props(chart.Attr(ChartNs, "style-name"), "text-properties");
            string? Get(XNamespace ns, string local) => text.Get(ns, local) ?? chartText.Get(ns, local);
            XElement rPr = new(A + name);
            if (OdpValues.Points(Get(FoNs, "font-size")) is { } size && size > 0)
            {
                rPr.Add(new XAttribute("sz", (int)Math.Round(Math.Clamp(size, 1, 4000) * 100)));
            }

            rPr.Add(new XAttribute("b", Get(FoNs, "font-weight") is "bold" or "600" or "700" or "800" or "900" ? "1" : "0"));
            rPr.Add(new XAttribute("i", Get(FoNs, "font-style") is "italic" or "oblique" ? "1" : "0"));
            if (OdpValues.Hex(Get(FoNs, "color")) is { } color)
            {
                rPr.Add(OdpGraphics.Solid(color));
            }

            string? family = Get(FoNs, "font-family") ?? (Get(StyleNs, "font-name") is { } fontName ? styles.FontFamily(fontName) : null);
            if (family is not null)
            {
                rPr.Add(new XElement(A + "latin", new XAttribute("typeface", OdpStyles.Unquote(family))));
            }

            return rPr;
        }

        /// <summary>A filled radar: chart:filled-radar, or (as PowerPoint writes it) a radar whose series are filled and have no symbols.</summary>
        private bool FilledRadar(XElement chart, XElement series)
        {
            string? kind = chart.Attr(ChartNs, "class");
            if (kind == "chart:filled-radar")
            {
                return true;
            }

            string? style = series.Attr(ChartNs, "style-name");
            return kind == "chart:radar" && Props(style, "chart-properties").Get(ChartNs, "symbol-type") == "none"
                && Props(style, "graphic-properties").Get(DrawNs, "fill") is { } fill && fill != "none";
        }

        private IReadOnlyDictionary<XName, string> Props(string? styleName, string kind) => styles.Properties(Scope, "chart", styleName, StyleNs + kind);

        private static string FirstSlice(IReadOnlyDictionary<XName, string> props)
        {
            // PowerPoint writes its first slice angle (clockwise from 12 o'clock) as chart:angle-offset.
            double angle = Number(props.Get(ChartNs, "angle-offset")) ?? 0;
            return ((int)(((angle % 360) + 360) % 360)).ToString(CultureInfo.InvariantCulture);
        }

        private XElement StringReference(Cells cells)
        {
            XElement cache = new(C + "strCache", Val("ptCount", cells.Count.ToString(CultureInfo.InvariantCulture)));
            for (int i = 0; i < cells.Count; i++)
            {
                if (cells.Texts[i] is { } text)
                {
                    CountText(text);
                    cache.Add(new XElement(C + "pt", new XAttribute("idx", i), new XElement(C + "v", text)));
                }
            }

            return new XElement(C + "strRef", new XElement(C + "f", cells.Formula), cache);
        }

        /// <summary>Labels in levels (c:multiLvlStrRef) from cells in columns, the last column the innermost level.</summary>
        private XElement LevelReference(Cells cells)
        {
            XElement cache = new(C + "multiLvlStrCache", Val("ptCount", cells.Rows.ToString(CultureInfo.InvariantCulture)));
            for (int column = cells.Columns - 1; column >= Math.Max(0, cells.Columns - MaxLevels); column--)
            {
                XElement level = new(C + "lvl");
                for (int row = 0; row < cells.Rows; row++)
                {
                    if (cells.Texts[(row * cells.Columns) + column] is { Length: > 0 } text)
                    {
                        CountText(text);
                        level.Add(new XElement(C + "pt", new XAttribute("idx", row), new XElement(C + "v", text)));
                    }
                }

                cache.Add(level);
            }

            return new XElement(C + "multiLvlStrRef", new XElement(C + "f", cells.Formula), cache);
        }

        /// <summary>Counts a text copied into a chart's cache, a long one as several points.</summary>
        private void CountText(string text) => context.CountChartData(1 + (text.Length / CharactersPerPoint));

        private XElement NumberReference(Cells cells)
        {
            XElement cache = new(C + "numCache", new XElement(C + "formatCode", "General"), Val("ptCount", cells.Count.ToString(CultureInfo.InvariantCulture)));
            for (int i = 0; i < cells.Count; i++)
            {
                if (cells.Values[i] is { } value)
                {
                    context.CountChartData();
                    cache.Add(new XElement(C + "pt", new XAttribute("idx", i), new XElement(C + "v", Text(value))));
                }
            }

            return new XElement(C + "numRef", new XElement(C + "f", cells.Formula), cache);
        }
    }

    /// <summary>The kind of plot an ODF chart class makes: bar, line, area, pie, doughnut, scatter, bubble or radar.</summary>
    private static string Kind(string? chartClass) => chartClass switch
    {
        "chart:line" => "line",
        "chart:stock" => "stock",
        "chart:area" => "area",
        "chart:circle" => "pie",
        "chart:ring" => "doughnut",
        "chart:scatter" => "scatter",
        "chart:bubble" => "bubble",
        "chart:radar" or "chart:filled-radar" => "radar",
        _ => "bar",
    };

    private static string PlotName(string kind, bool threeD) => kind switch
    {
        "bar" => threeD ? "bar3DChart" : "barChart",
        "line" => threeD ? "line3DChart" : "lineChart",
        "area" => threeD ? "area3DChart" : "areaChart",
        "pie" => threeD ? "pie3DChart" : "pieChart",
        "doughnut" => "doughnutChart",
        "scatter" => "scatterChart",
        "stock" => "stockChart",
        "bubble" => "bubbleChart",
        _ => "radarChart",
    };

    private static XElement Val(string name, string value) => new(C + name, new XAttribute("val", value));

    private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;

    /// <summary>The cells of a range in the chart's data table: their numbers and texts, and a formula naming them.</summary>
    private sealed class Cells(string formula, List<double?> values, List<string?> texts, int columns = 1)
    {
        /// <summary>The columns the range spans; the cells are held row by row.</summary>
        public int Columns { get; } = columns;

        public int Rows => Values.Count / Columns;

        public static readonly Cells Empty = new("Sheet1!$A$1", [], []);

        public string Formula { get; } = formula;

        public List<double?> Values { get; } = values;

        public List<string?> Texts { get; } = texts;

        public int Count => Values.Count;

        /// <summary>Whether every cell with content holds a number.</summary>
        public bool Numeric => Values.Any(v => v is not null) && Values.Zip(Texts).All(p => p.First is not null || p.Second is null);
    }

    /// <summary>A chart's own data table (table:table "local-table"): header rows and rows, header columns and columns, as a grid.</summary>
    private sealed partial class DataTable
    {
        private readonly List<List<(double? Value, string? Text)>> rows = [];

        private readonly OdpContext context;

        public DataTable(XElement? table, OdpContext context)
        {
            this.context = context;
            if (table is null)
            {
                return;
            }

            foreach (XElement row in table.Descendants(TableNs + "table-row"))
            {
                context.Count();
                int repeatRows = Math.Clamp(int.TryParse(row.Attr(TableNs, "number-rows-repeated"), out int rr) ? rr : 1, 1, 100);
                List<(double?, string?)> cells = [];
                foreach (XElement cell in row.Elements())
                {
                    if (cell.Name != TableNs + "table-cell" && cell.Name != TableNs + "covered-table-cell")
                    {
                        continue;
                    }

                    int repeat = Math.Clamp(int.TryParse(cell.Attr(TableNs, "number-columns-repeated"), out int r) ? r : 1, 1, 100);
                    double? value = cell.Attr(OfficeNs, "value-type") is "float" or "percentage" or "currency" ? Number(cell.Attr(OfficeNs, "value")) : null;
                    string? text = cell.Elements(TextNs + "p").Any() ? string.Join("\n", cell.Elements(TextNs + "p").Select(p => p.Value)) : value?.ToString(CultureInfo.InvariantCulture);
                    int fits = Math.Min(repeat, MaxColumns - cells.Count);
                    for (int i = 0; i < fits; i++)
                    {
                        cells.Add((value, text));
                    }

                    if (fits < repeat && text is not null)
                    {
                        context.Warn("A chart's data table has more columns than are read; the rest are left out.");
                    }
                }

                // Blanks at a row's end are as good as none.
                while (cells.Count > 0 && cells[^1] is (null, null))
                {
                    cells.RemoveAt(cells.Count - 1);
                }

                context.CountChartData(Math.Max(0, cells.Count - FreeColumns));

                for (int i = 0; i < repeatRows && rows.Count <= ChartData.MaxPoints; i++)
                {
                    rows.Add(cells);
                }
            }
        }

        /// <summary>The cells of a range address ("local-table.$B$2:.$B$5"), by row then column; null when there is none.</summary>
        public Cells? Range(string? address)
        {
            if (address is null || RangePattern().Match(address.Split(' ')[0]) is not { Success: true } match)
            {
                return null;
            }

            int column1 = Column(match.Groups[1].Value), row1 = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            int column2 = match.Groups[3].Success ? Column(match.Groups[3].Value) : column1;
            int row2 = match.Groups[4].Success ? int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) : row1;
            (column1, column2) = (Math.Min(column1, column2), Math.Max(column1, column2));
            (row1, row2) = (Math.Min(row1, row2), Math.Max(row1, row2));

            // Rows the table does not have hold nothing: a range does not go on far past its end.
            row2 = Math.Max(row1, Math.Min(row2, Math.Max(rows.Count, MinRangeRows) + 1));
            List<double?> values = [];
            List<string?> texts = [];
            for (int row = row1; row <= row2 && values.Count < ChartData.MaxPoints; row++)
            {
                for (int column = column1; column <= column2 && values.Count < ChartData.MaxPoints; column++)
                {
                    context.CountChartData();
                    (double? value, string? text) = Cell(row - 1, column - 1);
                    values.Add(value);
                    texts.Add(text);
                }
            }

            string formula = string.Create(CultureInfo.InvariantCulture, $"Sheet1!${Letters(column1)}${row1}:${Letters(column2)}${row2}");
            return new Cells(formula, values, texts, Math.Max(1, column2 - column1 + 1));
        }

        /// <summary>The first column a range address names, or null.</summary>
        public static int? ColumnOf(string? address) =>
            address is not null && RangePattern().Match(address.Split(' ')[0]) is { Success: true } match ? Column(match.Groups[1].Value) : null;

        /// <summary>The values of a column under its header row, for a series that names no range.</summary>
        public Cells? Column(int column)
        {
            if (rows.Count < 2)
            {
                return null;
            }

            string letters = Letters(column + 1);
            return Range(string.Create(CultureInfo.InvariantCulture, $"local-table.${letters}$2:.${letters}${rows.Count}"));
        }

        private (double? Value, string? Text) Cell(int row, int column) =>
            row >= 0 && row < rows.Count && column >= 0 && column < rows[row].Count ? rows[row][column] : (null, null);

        private static int Column(string letters)
        {
            int column = 0;
            foreach (char c in letters.ToUpperInvariant())
            {
                column = Math.Min((column * 26) + (c - 'A' + 1), 100000);
            }

            return column;
        }

        private static string Letters(int column)
        {
            string letters = "";
            for (int c = Math.Clamp(column, 1, 100000); c > 0; c = (c - 1) / 26)
            {
                letters = (char)('A' + ((c - 1) % 26)) + letters;
            }

            return letters;
        }

        [GeneratedRegex(@"\.\$?([A-Za-z]{1,3})\$?([0-9]{1,7})(?::[^.]*\.\$?([A-Za-z]{1,3})\$?([0-9]{1,7}))?$")]
        private static partial Regex RangePattern();
    }
}
