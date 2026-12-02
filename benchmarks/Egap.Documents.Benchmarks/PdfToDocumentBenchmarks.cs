using BenchmarkDotNet.Attributes;

using Egap.Documents.Docx;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// PDF to a document: the HTML sample (<see cref="Samples.Html"/>, medium size: headings, paragraphs, links, lists, ruled
/// tables and code) exported to PDF once in setup, then read back. <see cref="Analyze"/> times layout analysis alone,
/// <see cref="Convert"/> the whole conversion to the document model, and <see cref="ToDocx"/> that and saving as Word.
/// </summary>
[MemoryDiagnoser]
public class PdfToDocumentBenchmarks : IDisposable
{
    private readonly MemoryStream output = new();
    private byte[] pdf = null!;

    [GlobalSetup]
    public void Setup()
    {
        using PdfDocument document = HtmlFormat.Parse(Samples.Html(Samples.Sections("Medium"))).Layout(ExportSamples.Isolated).ToPdf();
        using MemoryStream bytes = new();
        document.Save(bytes);
        pdf = bytes.ToArray();
    }

    public void Dispose()
    {
        output.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public int Analyze()
    {
        using PdfDocument document = PdfDocument.Open(pdf);
        return PdfLayoutAnalyzer.Analyze(document).Sum(p => p.Elements.Count);
    }

    [Benchmark]
    public int Convert()
    {
        using PdfDocument document = PdfDocument.Open(pdf);
        return PdfToDocument.Convert(document).Sections.Count;
    }

    [Benchmark]
    public long ToDocx()
    {
        using PdfDocument document = PdfDocument.Open(pdf);
        output.SetLength(0);
        DocxFormat.Save(PdfToDocument.Convert(document), output);
        return output.Length;
    }
}
