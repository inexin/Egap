using System.Diagnostics;

namespace Egap.Documents.Tests;

/// <summary>Building <see cref="FontFeatures"/> sets.</summary>
public class FontFeatureSetTests
{
    [Fact]
    public void ALaterTagWinsAndTakesItsPlace()
    {
        FontFeatures features = FontFeatures.Of([("liga", 1), ("tnum", 1), ("liga", 0), ("kern", 1), ("tnum", 2)]);

        Assert.Equal("liga=0, kern, tnum=2", features.ToString());
        Assert.Same(FontFeatures.None, FontFeatures.Of([]));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyTagsAreGatheredQuickly()
    {
        (string, int)[] tags = [.. Enumerable.Range(0, 60_000).Select(i => (i.ToString("x4", System.Globalization.CultureInfo.InvariantCulture), 1))];

        Stopwatch watch = Stopwatch.StartNew();
        Assert.Equal(60_000, FontFeatures.Of(tags).Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }
}
