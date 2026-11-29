using BenchmarkDotNet.Attributes;

namespace Egap.Presentations.Benchmarks;

/// <summary>
/// Saving the ten slides of <see cref="RenderBenchmarks"/> as a PDF, with the deck's render cache warm: slides, and handouts
/// at six to a page.
/// </summary>
[MemoryDiagnoser]
public class PdfBenchmarks
{
    private readonly RenderBenchmarks source = new();
    private Presentation deck = null!;

    [GlobalSetup]
    public void Setup()
    {
        source.Setup();
        deck = source.Deck;
        deck.SaveAsPdf(Stream.Null);
    }

    [Benchmark(Description = "Save ten slides as PDF")]
    public long Slides()
    {
        using MemoryStream stream = new();
        deck.SaveAsPdf(stream);
        return stream.Length;
    }

    [Benchmark(Description = "Save ten slides as PDF handouts, six to a page")]
    public long Handouts()
    {
        using MemoryStream stream = new();
        deck.SaveAsPdf(stream, new PresentationPdfOptions { Content = PresentationPdfContent.Handouts, SlidesPerPage = 6 });
        return stream.Length;
    }
}
