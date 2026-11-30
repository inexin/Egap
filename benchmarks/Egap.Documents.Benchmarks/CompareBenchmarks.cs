using BenchmarkDotNet.Attributes;

using Egap.Documents.Comparing;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Comparing documents (compare design Q9): a 300-page document against itself with 1 % and 10 % of its paragraphs edited,
/// two 1,000-page documents written from the same words (every paragraph rewritten, so many still pair), which the
/// edit-distance guard must finish quickly, and two 1,000-page documents written from different words, so nothing pairs.
/// <c>CloneInputs</c> copies the two inputs, so its allocations are the inputs' model size the compare's allocations are
/// measured against.
/// </summary>
[MemoryDiagnoser]
public class CompareBenchmarks
{
    private Document original = null!;
    private Document revised = null!;

    [Params("300 pages 1%", "300 pages 10%", "1000 pages rewritten", "1000 pages unrelated")]
    public string Case { get; set; } = "300 pages 1%";

    [GlobalSetup]
    public void Setup()
    {
        Prepare();
        if (Environment.GetEnvironmentVariable("EGAP_COMPARE_PAGES") == "1")
        {
            Console.WriteLine($"// {Case}: {original.Layout().Pages.Count} and {revised.Layout().Pages.Count} pages");
        }
    }

    private void Prepare()
    {
        switch (Case)
        {
            case "300 pages 1%":
                original = CompareSamples.Make(300, seed: 1);
                revised = CompareSamples.Edit(original, 0.01, seed: 2);
                break;
            case "300 pages 10%":
                original = CompareSamples.Make(300, seed: 1);
                revised = CompareSamples.Edit(original, 0.10, seed: 3);
                break;
            case "1000 pages rewritten":
                original = CompareSamples.Make(1000, seed: 4);
                revised = CompareSamples.Make(1000, seed: 5);
                break;
            default:
                original = CompareSamples.Make(1000, seed: 4);
                revised = CompareSamples.Make(1000, seed: 5, otherWords: true);
                break;
        }
    }

    [Benchmark]
    public int Compare() => DocumentCompare.Run(original, revised).Changes.Count;

    [Benchmark]
    public int CloneInputs() => original.Clone().Sections.Count + revised.Clone().Sections.Count;
}
