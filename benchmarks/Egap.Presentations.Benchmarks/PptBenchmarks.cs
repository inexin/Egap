using BenchmarkDotNet.Attributes;

namespace Egap.Presentations.Benchmarks;

/// <summary>
/// Decks PowerPoint saved as PowerPoint 97-2003 (seven slides of titles, bullets, numbering, a table and a picture; six
/// slides with notes), loaded beside the same decks as PPTX, as Egap saves them after loading the PPT.
/// </summary>
[MemoryDiagnoser]
public class PptBenchmarks
{
    private byte[] ppt = [];
    private byte[] pptx = [];

    [Params("d-text", "b4-notes")]
    public string Deck { get; set; } = "d-text";

    [GlobalSetup]
    public void Setup()
    {
        ppt = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Oracle", "ppt", Deck + ".ppt"));
        using MemoryStream saved = new();
        Presentation.Load(new MemoryStream(ppt, writable: false)).Save(saved);
        pptx = saved.ToArray();
    }

    [Benchmark(Baseline = true, Description = "Load, PPTX")]
    public Presentation LoadPptx() => Presentation.Load(new MemoryStream(pptx, writable: false));

    [Benchmark(Description = "Load, PPT")]
    public Presentation LoadPpt() => Presentation.Load(new MemoryStream(ppt, writable: false));
}
