using BenchmarkDotNet.Attributes;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Making the photos document of <see cref="PdfExportBenchmarks"/> smaller: with the Ebook preset at export
/// (<see cref="EbookAtExport"/>), and the way it was done before, export, open and optimize (<see cref="ExportThenOptimize"/>).
/// </summary>
[MemoryDiagnoser]
public class PdfExportOptimizeBenchmarks : IDisposable
{
    private readonly MemoryStream output = new();
    private DocumentLayout photos = null!;

    [GlobalSetup]
    public void Setup()
    {
        photos = ExportSamples.Photos().Layout(ExportSamples.Isolated);
    }

    public void Dispose()
    {
        output.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public long EbookAtExport()
    {
        output.SetLength(0);
        using PdfDocument pdf = new PdfExporter(photos, new PdfExportOptions { Optimize = PdfOptimizeOptions.Ebook }, measure: false).Export();
        pdf.Save(output);
        return output.Length;
    }

    [Benchmark(Baseline = true)]
    public long ExportThenOptimize()
    {
        output.SetLength(0);
        using PdfDocument exported = photos.ToPdf();
        using MemoryStream first = new();
        exported.Save(first);
        using PdfDocument pdf = PdfDocument.Open(first.ToArray());
        pdf.Optimize(PdfOptimizeOptions.Ebook);
        pdf.Save(output);
        return output.Length;
    }
}
