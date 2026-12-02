using System.Globalization;

using BenchmarkDotNet.Attributes;

using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

using DocumentCell = Egap.Documents.Cell;

namespace Egap.Presentations.Benchmarks;

/// <summary>
/// PDF to a deck: a statement of about ten pages (a heading, paragraphs, and a ruled table of 400 rows with a date, a
/// description and two amounts, its header repeated on each page) exported to PDF once in setup, then read back.
/// <see cref="Analyze"/> is the layout analysis alone as the baseline, <see cref="FromPdf"/> makes a slide per page, and
/// <see cref="ToPptx"/> does that and saves the deck.
/// </summary>
[MemoryDiagnoser]
public class PdfToPresentationBenchmarks : IDisposable
{
    private readonly MemoryStream output = new();
    private byte[] pdf = null!;

    [GlobalSetup]
    public void Setup()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Run title = body.AddParagraph().AddRun("Account statement");
        title.Format.Bold = true;
        title.Format.Size = 18;
        body.AddParagraph("Period 1 January to 31 December 2024. All amounts in dollars.");
        Table table = body.AddTable(0, 0);
        table.Style = (TableStyle)document.Styles.AddBuiltIn(BuiltInStyle.TableGrid);
        Row header = table.AddRow();
        header.Format.IsHeader = true;
        foreach (string name in (string[])["Date", "Description", "Amount", "Balance"])
        {
            Add(header, name).Paragraphs.Single().Runs.Single().Format.Bold = true;
        }

        DateTime day = new(2024, 1, 2);
        double balance = 1000;
        for (int i = 0; i < 400; i++)
        {
            double amount = ((i * 7919) % 2000 - 900) / 4.0;
            balance += amount;
            Row row = table.AddRow();
            Add(row, day.AddDays(i * 0.9).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(row, $"Payment {i} to supplier {i % 37}");
            Add(row, amount < 0 ? $"({(-amount).ToString("#,##0.00", CultureInfo.InvariantCulture)})" : amount.ToString("#,##0.00", CultureInfo.InvariantCulture));
            Add(row, "$" + balance.ToString("#,##0.00", CultureInfo.InvariantCulture));
        }

        body.AddParagraph("Closing balance carried to next year.");
        using PdfDocument made = document.ToPdf(new PdfExportOptions { Layout = new LayoutOptions { Fonts = FontSettings.Portable } });
        using MemoryStream bytes = new();
        made.Save(bytes);
        pdf = bytes.ToArray();
    }

    public void Dispose()
    {
        output.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark(Baseline = true)]
    public int Analyze()
    {
        using PdfDocument document = PdfDocument.Open(pdf);
        return PdfLayoutAnalyzer.Analyze(document).Count;
    }

    [Benchmark]
    public int FromPdf()
    {
        using PdfDocument document = PdfDocument.Open(pdf);
        return Presentation.FromPdf(document).Slides.Count;
    }

    [Benchmark]
    public long ToPptx()
    {
        using PdfDocument document = PdfDocument.Open(pdf);
        output.SetLength(0);
        Presentation.FromPdf(document).Save(output);
        return output.Length;
    }

    private static DocumentCell Add(Row row, string text)
    {
        DocumentCell cell = row.AddCell();
        cell.Paragraphs.Single().AddRun(text);
        return cell;
    }
}
