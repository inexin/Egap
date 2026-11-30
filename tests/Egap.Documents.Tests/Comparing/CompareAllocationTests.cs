using Egap.Documents.Benchmarks;
using Egap.Documents.Comparing;

namespace Egap.Documents.Tests.Comparing;

/// <summary>
/// The compare's allocation budgets, on the compare benchmarks' documents: a comparison allocates at most three times what
/// copying its two inputs does.
/// </summary>
public sealed class CompareAllocationTests
{
    [Theory]
    [InlineData(0.01, 2)]
    [InlineData(0.10, 3)]
    public void EditedDocumentAllocatesAtMostThreeTimesItsInputs(double share, int seed)
    {
        Document original = CompareSamples.Make(300, seed: 1);
        Document revised = CompareSamples.Edit(original, share, seed);

        (long compare, long inputs) = Measure(original, revised);

        Assert.True(compare <= 3 * inputs, $"compare allocated {compare:N0} bytes, the inputs' copies {inputs:N0}");
    }

    /// <summary>What a warm comparison allocates, and what copying both inputs does.</summary>
    private static (long Compare, long Inputs) Measure(Document original, Document revised)
    {
        _ = DocumentCompare.Run(original, revised);
        long before = GC.GetAllocatedBytesForCurrentThread();
        DocumentComparison result = DocumentCompare.Run(original, revised);
        long compare = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(result);

        before = GC.GetAllocatedBytesForCurrentThread();
        Document a = original.Clone(), b = revised.Clone();
        long inputs = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(a);
        GC.KeepAlive(b);
        return (compare, inputs);
    }
}
