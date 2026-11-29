using System.Globalization;
using System.Text.RegularExpressions;

using BenchmarkDotNet.Attributes;

using Egap.Documents.Charts;

namespace Egap.Presentations.Benchmarks;

/// <summary>
/// Content editing on a 20-slide deck made with Egap (a title, six bullets, a 4x4 table and notes a slide, and a chart on
/// every fifth): find and replace, plain and by regex, across slides, tables and notes; every body placeholder fitted; and
/// every chart's values changed and saved with its workbook. Each edit starts from a freshly loaded deck, whose load is
/// measured alone too.
/// </summary>
[MemoryDiagnoser]
public partial class ContentBenchmarks
{
    private byte[] file = [];

    [GlobalSetup]
    public void Setup()
    {
        Presentation deck = Presentation.Create();
        SlideMaster master = deck.SlideMasters[0];
        for (int i = 0; i < 20; i++)
        {
            Slide slide = deck.Slides.Add(master.GetLayout(SlideLayoutType.TitleAndContent)!);
            slide.SetPlaceholderText(PlaceholderType.Title, "Slide " + (i + 1).ToString(CultureInfo.InvariantCulture) + " for {{customer}}");
            slide.SetPlaceholderText(PlaceholderType.Body, string.Join('\r', Enumerable.Range(1, 6).Select(n => "Point " + n.ToString(CultureInfo.InvariantCulture) + " about {{product}}, with a longer line of text that wraps")));
            SlideTable table = slide.Shapes.AddTable(4, 4, ShapeTransform.FromPoints(500, 300, 400, 160)).Table!;
            table.Cell(1, 1).Text = "{{price}}";
            slide.NotesText = "Speaker notes for {{customer}}.";
            if (i % 5 == 0)
            {
                Chart chart = Chart.Create(ChartType.Column);
                chart.Plots[0].Series.Add([1, 2, 3, 4], ["Q1", "Q2", "Q3", "Q4"], "Sales");
                chart.Plots[0].Series.Add([4, 3, 2, 1], ["Q1", "Q2", "Q3", "Q4"], "Costs");
                slide.Shapes.AddChart(chart, ShapeTransform.FromPoints(60, 300, 400, 200));
            }
        }

        using MemoryStream stream = new();
        deck.Save(stream);
        file = stream.ToArray();
    }

    [Benchmark(Baseline = true, Description = "Load 20 slides")]
    public int Load() => Load(file).Slides.Count;

    [Benchmark(Description = "Load, replace 3 tokens on 20 slides")]
    public int Replace()
    {
        Presentation deck = Load(file);
        return deck.Replace("{{customer}}", "Fabrikam") + deck.Replace("{{product}}", "Egap") + deck.Replace("{{price}}", "12 EUR");
    }

    [Benchmark(Description = "Load, replace by regex on 20 slides")]
    public int ReplaceRegex() => Load(file).Replace(Token(), m => m.Groups[1].Value.ToUpperInvariant());

    [Benchmark(Description = "Load, fit text on 20 slides")]
    public int Fit()
    {
        Presentation deck = Load(file);
        deck.FitText();
        return deck.Slides.Count;
    }

    [Benchmark(Description = "Load, change 4 charts, save")]
    public long Charts()
    {
        Presentation deck = Load(file);
        foreach (Slide slide in deck.Slides)
        {
            foreach (GraphicFrame frame in slide.Shapes.OfType<GraphicFrame>())
            {
                if (frame.Chart is { } chart)
                {
                    chart.Series[0].Values.SetNumbers([5, 6, 7, 8, 9]);
                    chart.Series[0].Categories.SetText(["Q1", "Q2", "Q3", "Q4", "Q5"]);
                }
            }
        }

        using MemoryStream saved = new();
        deck.Save(saved);
        return saved.Length;
    }

    private static Presentation Load(byte[] bytes) => Presentation.Load(new MemoryStream(bytes, writable: false));

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex Token();
}
