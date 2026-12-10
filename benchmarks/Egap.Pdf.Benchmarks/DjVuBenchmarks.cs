using BenchmarkDotNet.Attributes;

namespace Egap.Pdf.Benchmarks;

/// <summary>
/// A DjVu book made into a PDF and written: a bilevel page (one G4 stencil and its text), a colour page (JPEG paper and a
/// stencil per text colour) and a photo page (one JPEG), from the test files.
/// </summary>
[MemoryDiagnoser]
public class DjVuBenchmarks
{
    private byte[] book = [];

    [Params("bilevel", "colour", "photo", "book")]
    public string File { get; set; } = "book";

    [GlobalSetup]
    public void Setup() => book = System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "djvu", File + ".djvu"));

    [Benchmark]
    public long FromDjVu()
    {
        using PdfDocument pdf = PdfDocument.FromDjVu(book);
        using MemoryStream saved = new();
        pdf.Save(saved);
        return saved.Length;
    }
}
