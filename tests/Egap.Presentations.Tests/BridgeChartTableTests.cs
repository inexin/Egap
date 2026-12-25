using System.Globalization;

using Egap.Documents;
using Egap.Documents.Charts;

namespace Egap.Presentations.Tests;

/// <summary>The table of a chart's data that a slide's chart becomes in a document.</summary>
public sealed class BridgeChartTableTests
{
    private static Table Convert(Chart chart)
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        slide.Shapes.AddChart(chart, new ShapeTransform(0, 0, 4572000, 2743200));
        return (Table)deck.ToDocument().Sections[0].Body.Blocks.Single(b => b is Table);
    }

    private static Chart Columns(int series, IReadOnlyList<double?> values)
    {
        Chart chart = Chart.Create(ChartType.Column);
        for (int s = 0; s < series; s++)
        {
            chart.Plots[0].Series.Add(values, name: "S" + s.ToString(CultureInfo.InvariantCulture));
        }

        return chart;
    }

    [Fact]
    public void ATableTakesAsManySeriesAsAChartCanShow()
    {
        Table table = Convert(Columns(300, [1, 2]));
        Assert.Equal(256, table.Rows[0].Cells.Count);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal("S254", table.Rows[0].Cells[255].GetText().Trim());
    }

    [Fact]
    public void ATableStopsWhereItsChartStops()
    {
        double?[] values = new double?[100_000];
        values[0] = 7;
        Table table = Convert(Columns(1, values));
        Assert.Equal(10_001, table.Rows.Count);
        Assert.Equal("7", table.Rows[1].Cells[1].GetText().Trim());
    }

    [Fact]
    public void ATableReadsEachColumnOnce()
    {
        Convert(Columns(2, [1, 2]));
        Chart chart = Columns(2, [.. Enumerable.Range(0, 2_000).Select(i => (double?)i)]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Table table = Convert(chart);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(bytes < 300_000_000, $"{bytes:N0} bytes allocated");
        Assert.Equal("1999", table.Rows[2_000].Cells[2].GetText().Trim());
    }
}
