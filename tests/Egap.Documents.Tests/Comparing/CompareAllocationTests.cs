using Egap.Documents.Benchmarks;
using Egap.Documents.Comparing;

namespace Egap.Documents.Tests.Comparing;

/// <summary>
/// The compare's allocation budgets, on the compare benchmarks' documents: a comparison allocates at most three times what
/// copying its two inputs does. They run alone, as the size of a result is read from the whole process's heap.
/// </summary>
[Collection(nameof(CompareAllocationTests))]
public sealed class CompareAllocationTests
{
    [Theory]
    [InlineData(0.01, 2)]
    [InlineData(0.10, 3)]
    public void EditedDocumentAllocatesAtMostThreeTimesItsInputs(double share, int seed)
    {
        Document original = CompareSamples.Make(300, seed: 1);
        Document revised = CompareSamples.Edit(original, share, seed);

        (long compare, long inputs, _) = Measure(original, revised);

        Assert.True(compare <= 3 * inputs, $"compare allocated {compare:N0} bytes, the inputs' copies {inputs:N0}");
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void RewrittenDocumentAllocatesBeyondItsResultAtMostThreeTimesItsInputs()
    {
        // Two documents of the same words, every paragraph rewritten: most of what the comparison allocates is the result,
        // which holds both documents' text as tracked changes.
        Document original = CompareSamples.Make(1000, seed: 4);
        Document revised = CompareSamples.Make(1000, seed: 5);

        (long compare, long inputs, long result) = Measure(original, revised);

        Assert.True(compare - result <= 3 * inputs, $"compare allocated {compare:N0} bytes with a result of {result:N0}, the inputs' copies {inputs:N0}");
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void UnrelatedDocumentAllocatesAtMostThreeTimesItsInputs()
    {
        // Two documents written from different words: every paragraph is deleted and inserted whole.
        Document original = CompareSamples.Make(1000, seed: 4);
        Document revised = CompareSamples.Make(1000, seed: 5, otherWords: true);

        (long compare, long inputs, _) = Measure(original, revised);

        Assert.True(compare <= 3 * inputs, $"compare allocated {compare:N0} bytes, the inputs' copies {inputs:N0}");
    }

    /// <summary>What a warm comparison allocates, what copying both inputs does, and what the comparison's result keeps.</summary>
    private static (long Compare, long Inputs, long Result) Measure(Document original, Document revised)
    {
        _ = DocumentCompare.Run(original, revised);
        long heap = GC.GetTotalMemory(forceFullCollection: true);
        long before = GC.GetAllocatedBytesForCurrentThread();
        DocumentComparison result = DocumentCompare.Run(original, revised);
        long compare = GC.GetAllocatedBytesForCurrentThread() - before;
        long kept = GC.GetTotalMemory(forceFullCollection: true) - heap;
        GC.KeepAlive(result);

        before = GC.GetAllocatedBytesForCurrentThread();
        Document a = original.Clone(), b = revised.Clone();
        long inputs = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(a);
        GC.KeepAlive(b);
        return (compare, inputs, kept);
    }
}

/// <summary>Runs <see cref="CompareAllocationTests"/> after the other tests, with none beside them.</summary>
[CollectionDefinition(nameof(CompareAllocationTests), DisableParallelization = true)]
public sealed class CompareAllocationRunsAlone;
