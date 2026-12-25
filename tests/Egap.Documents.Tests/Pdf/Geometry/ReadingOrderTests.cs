using Egap.Documents.Pdf;

namespace Egap.Documents.Tests.Pdf.Geometry;

/// <summary>The XY cut on pages with very many items.</summary>
public sealed class ReadingOrderTests
{
    [Fact]
    public void CutsStopAtAHundredLevelsAndReadTheRestByPosition()
    {
        // A spiral: a band across the top of what is left, then a column down its left side, 75 times over; then, in the
        // corner, two boxes that columns would read left to right and top-then-left order reads the other way round.
        List<PageBox> boxes = [];
        double x = 0, y = 0;
        for (int i = 0; i < 75; i++)
        {
            boxes.Add(new(x, y, 5000, y + 5));
            y += 45;
            boxes.Add(new(x, y, x + 5, 5000));
            x += 45;
        }

        boxes.Add(new(x, y + 2, x + 5, y + 7));
        boxes.Add(new(x + 40, y, x + 45, y + 5));

        List<int> order = ReadingOrder.Order(boxes, [.. Enumerable.Range(0, boxes.Count)], 10, LayoutThresholds.Default,
            TestContext.Current.CancellationToken);

        Assert.Equal([.. Enumerable.Range(0, 150), 151, 150], order);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyBandsAreJoinedQuickly()
    {
        // 600 lines one under the other, then 300 rows of two columns.
        List<PageBox> boxes = [.. Enumerable.Range(0, 600).Select(i => new PageBox(50, i * 14, 100, (i * 14) + 10))];
        boxes.AddRange(Enumerable.Range(0, 600).Select(i => new PageBox(50 + (i % 2 * 150), 8400 + (i / 2 * 14), 100 + (i % 2 * 150), 8410 + (i / 2 * 14))));

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        List<int> order = ReadingOrder.Order(boxes, [.. Enumerable.Range(0, boxes.Count)], 10, LayoutThresholds.Default,
            TestContext.Current.CancellationToken);

        Assert.Equal(boxes.Count, order.Count);
        Assert.True(watch.Elapsed.TotalSeconds < 3, $"took {watch.Elapsed}");
    }
}
