using BenchmarkDotNet.Attributes;

using Egami.Barcodes;

using Egap.Documents.Pdf;
using Egap.Documents.Reports;
using Egap.Pdf;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// The fluent invoice report: 560 table rows, a QR code header and a "Page X of Y" footer, 17 A4 pages. <see cref="Build"/> makes
/// the model, <see cref="Save"/> lays it out and writes the PDF, <see cref="BuildAndSave"/> does both as a service would. Read
/// pages a second from the mean (17 pages), and the allocated column for what the garbage collector has to clear.
/// </summary>
[MemoryDiagnoser]
public class ReportBenchmarks : IDisposable
{
    private const int Rows = 560;

    private readonly MemoryStream output = new();
    private Document report = null!;
    private Document? built;

    [GlobalSetup]
    public void Setup() => report = Invoice(Rows);

    public void Dispose()
    {
        output.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public Document Build() => built = Invoice(Rows);

    [Benchmark]
    public long Save() => Write(report);

    [Benchmark]
    public long BuildAndSave() => Write(Invoice(Rows));

    private long Write(Document document)
    {
        output.SetLength(0);
        document.SaveAsPdf(output);
        return output.Length;
    }

    private sealed record Line(string Name, int Qty, decimal Price);

    private sealed class Address(string name, string street) : IComponent
    {
        public void Compose(Container container)
        {
            container.Padding(4).Border(0.5).Column(col =>
            {
                col.Item().Text(name).Bold();
                col.Item().Text(street);
            });
        }
    }

    private static Document Invoice(int rows)
    {
        Line[] lines = [.. Enumerable.Range(1, rows).Select(i => new Line("Item " + i, i % 4 + 1, 10m * i))];
        return Report.Create(r => r
            .Title("Invoice 2026-118")
            .Style("Total", s => s.FontSize(14).Bold())
            .DefaultTextStyle(s => s.FontSize(10))
            .Page(p =>
            {
                p.Size(PdfPageSize.A4).Margins(Length.Mm(15));
                p.Header().BorderBottom(1).Row(row =>
                {
                    row.Spacing(10);
                    row.Fixed(Length.Mm(30)).Barcode(Barcode.Qr("https://egap.dev/i/118"), Length.Mm(20), Length.Mm(20));
                    row.Relative().Text("Invoice 2026-118").Style(s => s.FontSize(20).Bold());
                    row.Auto().AlignRight().Text("21 October 2026");
                });
                p.Content().Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Grid(g => g.Columns(GridTrack.Fraction(1), GridTrack.Fraction(1)).Spacing(0, 12)
                        .Item().Component(new Address("Acme Ltd", "Storgata 1, Oslo")));
                    col.Item().Table(t => t
                        .Columns(c => c.Relative(3).Fixed(40).Fixed(70))
                        .Lines(0.5)
                        .HeaderBackground(DocumentColor.FromHex("EEEEEE"))
                        .Header("Item", "Qty", "Price")
                        .Rows(lines, l => [l.Name, l.Qty, l.Price])
                        .Footer(f => f.Cell(3).AlignRight().Text("continued")));
                    col.Item().KeepTogether().Background("F4F8FC").CornerRadius(6).Padding(8).Column(totals =>
                    {
                        totals.Item().AlignRight().Text("Total: " + lines.Sum(l => l.Qty * l.Price)).Style("Total");
                        totals.Item().AlignRight().Text("Due within 14 days");
                    });
                    col.Item().Row(row =>
                    {
                        row.Auto().CheckBox("paid");
                        row.Relative().Text(" Paid");
                    });
                });
                p.Footer().AlignCenter().Text(t =>
                {
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            }));
    }
}
