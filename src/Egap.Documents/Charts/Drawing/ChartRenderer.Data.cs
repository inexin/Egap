namespace Egap.Documents.Charts;

/// <content>What drawing takes from the series: read from the part once, and no more of it than the part's size accounts for.</content>
internal sealed partial class ChartRenderer
{
    /// <summary>Excel's most series in a chart; drawing takes this many, in the file's order.</summary>
    internal const int MaxDrawnSeries = 255;

    /// <summary>The most trendlines drawn for a series.</summary>
    internal const int MaxDrawnTrendlines = 16;

    /// <summary>Excel's longest period of a moving average.</summary>
    private const int MaxPeriod = 255;

    /// <summary>Past this many labels on an axis, its room is worked out from the longest of them and an even sample.</summary>
    private const int MeasuredLabels = 2_000;

    private readonly Dictionary<ChartSeries, SeriesData> data = [];
    private readonly Dictionary<ChartPlot, List<ChartSeries>> drawn = [];
    private readonly Dictionary<ChartPlot, List<ChartSeries>> ordered = [];
    private readonly Dictionary<IReadOnlyList<double?>, Spread> spreads = [];
    private readonly Dictionary<ChartErrorBars, (IReadOnlyList<double?> Minus, IReadOnlyList<double?> Plus)> custom = [];

    /// <summary>How many texts the last draws laid out: the measure of what labels cost.</summary>
    internal int Layouts { get; private set; }

    /// <summary>The series of a plot that draw, in the file's order.</summary>
    private List<ChartSeries> SeriesIn(ChartPlot plot) => drawn.GetValueOrDefault(plot) ?? [];

    /// <summary>The series of a plot that draw, in drawing order.</summary>
    private List<ChartSeries> Ordered(ChartPlot plot)
    {
        if (!ordered.TryGetValue(plot, out List<ChartSeries>? list))
        {
            ordered[plot] = list = [.. SeriesIn(plot).OrderBy(s => s.Order)];
        }

        return list;
    }

    private void TakeSeries()
    {
        int left = MaxDrawnSeries;
        foreach (ChartPlot plot in plots)
        {
            List<ChartSeries> taken = [.. plot.Series.Take(left)];
            left -= taken.Count;
            drawn[plot] = taken;
        }
    }

    private SeriesData Data(ChartSeries series)
    {
        if (!data.TryGetValue(series, out SeriesData? known))
        {
            data[series] = known = new SeriesData(series);
        }

        return known;
    }

    private ChartPoint? PointOf(ChartSeries series, int index) => Data(series).PointsAt(index).FirstOrDefault();

    /// <summary>What a value takes of a pie: its size, whatever its sign, as Excel draws it.</summary>
    private static double SliceSize(double? value) => value is { } v && double.IsFinite(v) ? Math.Abs(v) : 0;

    private Spread SpreadOf(IReadOnlyList<double?> values)
    {
        if (spreads.TryGetValue(values, out Spread known))
        {
            return known;
        }

        List<double> finite = [];
        double whole = 0;
        foreach (double? value in values)
        {
            whole += SliceSize(value);
            if (value is { } number && double.IsFinite(number))
            {
                finite.Add(number);
            }
        }

        double mean = finite.Count > 0 ? finite.Average() : 0;
        double deviation = finite.Count < 2 ? 0 : Math.Sqrt(finite.Sum(n => (n - mean) * (n - mean)) / (finite.Count - 1));
        return spreads[values] = new Spread(finite.Count, mean, deviation, whole);
    }

    private (IReadOnlyList<double?> Minus, IReadOnlyList<double?> Plus) CustomAmounts(ChartErrorBars bars)
    {
        if (!custom.TryGetValue(bars, out (IReadOnlyList<double?> Minus, IReadOnlyList<double?> Plus) known))
        {
            custom[bars] = known = (bars.Minus.Numbers, bars.Plus.Numbers);
        }

        return known;
    }

    /// <summary>The labels whose sizes stand for all of them.</summary>
    private static IReadOnlyList<string> Measured(IReadOnlyList<string> labels)
    {
        if (labels.Count <= MeasuredLabels)
        {
            return labels;
        }

        int step = labels.Count / (MeasuredLabels / 2);
        return [.. labels.OrderByDescending(l => l.Length).Take(MeasuredLabels / 2), .. Enumerable.Range(0, ((labels.Count - 1) / step) + 1).Select(i => labels[i * step])];
    }

    /// <summary>What a list of values comes to: the count, mean and standard deviation of its numbers, and the sum of the positive ones.</summary>
    private readonly record struct Spread(int Count, double Mean, double Deviation, double Whole);

    /// <summary>One series's data, each part read when first asked for.</summary>
    private sealed class SeriesData(ChartSeries series)
    {
        private IReadOnlyList<double?>? values;
        private IReadOnlyList<double?>? categoryNumbers;
        private IReadOnlyList<IReadOnlyList<string?>>? categoryLevels;
        private IReadOnlyList<double?>? sizes;
        private IReadOnlyList<ChartErrorBars>? errorBars;
        private IReadOnlyList<ChartTrendline>? trendlines;
        private ILookup<int, ChartPoint>? points;
        private bool? numericCategories;
        private (string? Code, bool Read) valueFormat;
        private (string? Code, bool Read) categoryFormat;
        private (string? Code, bool Read) sizeFormat;

        public IReadOnlyList<double?> Values => values ??= series.Values.PlottedNumbers();

        public string? ValueFormat => Read(ref valueFormat, () => series.Values.FormatCode);

        public bool NumericCategories => numericCategories ??= series.Categories.IsNumeric;

        public IReadOnlyList<double?> CategoryNumbers => categoryNumbers ??= series.Categories.PlottedNumbers();

        public IReadOnlyList<IReadOnlyList<string?>> CategoryLevels => categoryLevels ??= series.Categories.PlottedTextLevels();

        public IReadOnlyList<string?> CategoryText => CategoryLevels.Count > 0 ? CategoryLevels[0] : [];

        public int CategoryCount => NumericCategories ? CategoryNumbers.Count : CategoryText.Count;

        public string? CategoryFormat => Read(ref categoryFormat, () => series.Categories.FormatCode);

        public IReadOnlyList<double?> Sizes => sizes ??= series.BubbleSizes.PlottedNumbers();

        public string? SizeFormat => Read(ref sizeFormat, () => series.BubbleSizes.FormatCode);

        /// <summary>The series's error bars as Excel draws them: the first along each direction.</summary>
        public IReadOnlyList<ChartErrorBars> ErrorBars => errorBars ??= [.. series.ErrorBars.DistinctBy(bars => bars.Direction == ChartErrorBarDirection.X)];

        /// <summary>The trendlines that draw: the file's first <see cref="MaxDrawnTrendlines"/>.</summary>
        public IReadOnlyList<ChartTrendline> Trendlines => trendlines ??= [.. series.Trendlines.Take(MaxDrawnTrendlines)];

        /// <summary>What the file says of single points at a position.</summary>
        public IEnumerable<ChartPoint> PointsAt(int index) => (points ??= series.Points.ToLookup(p => p.Index))[index];

        private static string? Read(ref (string? Code, bool Read) known, Func<string?> read)
        {
            if (!known.Read)
            {
                known = (read(), true);
            }

            return known.Code;
        }
    }
}
