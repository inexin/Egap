using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Spreadsheets.Tests;

/// <summary>The pages a workbook's PDF export writes and the stamps it adds.</summary>
public sealed class SheetPdfPagesTests
{
    private static readonly SheetPrintOptions Portable = new() { Fonts = FontSettings.Portable, PrintTime = new DateTime(2026, 11, 30, 9, 30, 0) };

    /// <summary>A sheet of 150 numbered rows on A4: three printed pages.</summary>
    private static Worksheet Rows()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet.PageSetup.PaperSize = 9;
        for (int r = 0; r < 150; r++)
        {
            sheet[r, 0].Value = "Row " + (r + 1);
        }

        return sheet;
    }

    private static PdfDocument Reopen(Worksheet sheet, SheetPdfOptions options)
    {
        using MemoryStream stream = new();
        sheet.SaveAsPdf(stream, options with { Print = Portable });
        return PdfDocument.Open(stream.ToArray());
    }

    private static string Text(PdfPage page) => string.Join(" ", page.GetText().Lines.Select(l => l.Text));

    [Fact]
    public void ARangeWritesTheChosenPagesWithTheirPrintedPlaces()
    {
        Worksheet sheet = Rows();
        int total = sheet.Paginate(Portable).Pages.Count;
        Assert.True(total >= 3);

        using PdfDocument pdf = Reopen(sheet, new SheetPdfOptions { Pages = PdfPageRange.Parse("2-z") });

        Assert.Equal(total - 1, pdf.Pages.Count);
        Assert.Equal("2", pdf.Pages.GetLabel(0));
        Assert.Equal(total.ToString(System.Globalization.CultureInfo.InvariantCulture), pdf.Pages.GetLabel(pdf.Pages.Count - 1));
        Assert.DoesNotContain("Row 1 ", Text(pdf.Pages[0]) + " ", StringComparison.Ordinal);
        Assert.Contains("Row 150", Text(pdf.Pages[^1]), StringComparison.Ordinal);
    }

    [Fact]
    public void ARangeOfATaggedExportKeepsItValid()
    {
        using PdfDocument pdf = Reopen(Rows(), new SheetPdfOptions { UniversalAccessibility = true, Title = "Rows", Pages = PdfPageRange.Parse("z") });

        Assert.Single(pdf.Pages);
        PdfAReport ua = PdfAConverter.CheckUniversalAccessibility(pdf);
        Assert.True(ua.Succeeded, string.Join("\n", ua.Unmet.Select(i => i.Clause + " " + i.Description)));
        Assert.DoesNotContain(pdf.Structure.Descendants(), e => e.Type != PdfStructureType.Document && e.Children.Count == 0);
    }

    [Fact]
    public void StampsCountThePdfsOwnPages()
    {
        using PdfDocument pdf = Reopen(Rows(), new SheetPdfOptions { Pages = PdfPageRange.Parse("1,3"), Stamps = [PdfStamp.Text("Sheet {page} of {total-pages}")] });

        Assert.Equal(2, pdf.Pages.Count);
        Assert.Contains("Sheet 2 of 2", Text(pdf.Pages[1]), StringComparison.Ordinal);
        Assert.Equal(2, pdf.RemoveStamps());
    }

    [Fact]
    public void AStampedAccessibleExportStaysValid()
    {
        using PdfDocument pdf = Reopen(Rows(), new SheetPdfOptions { UniversalAccessibility = true, Title = "Rows", Stamps = [PdfStamp.Watermark("DRAFT")] });

        PdfAReport ua = PdfAConverter.CheckUniversalAccessibility(pdf);
        Assert.True(ua.Succeeded, string.Join("\n", ua.Unmet.Select(i => i.Clause + " " + i.Description)));
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1b)]
    [InlineData(PdfAConformance.PdfA2b)]
    public void AWatermarkInPdfAStaysValid(PdfAConformance conformance)
    {
        List<Egap.Documents.ConversionWarning> warnings = [];
        using PdfDocument pdf = Reopen(Rows(), new SheetPdfOptions { Conformance = conformance, Title = "Rows", Stamps = [PdfStamp.Watermark("DRAFT")], OnWarning = warnings.Add });

        PdfAReport report = PdfAConverter.Check(pdf, conformance);
        Assert.True(report.Succeeded, string.Join("\n", report.Unmet.Select(i => i.Clause + " " + i.Description)));
        Assert.Equal(pdf.Pages.Count, pdf.RemoveStamps());
        if (conformance == PdfAConformance.PdfA1b)
        {
            Egap.Documents.ConversionWarning warning = Assert.Single(warnings);
            Assert.Equal(Egap.Documents.ConversionWarningKind.StampDrawnOpaque, warning.Kind);
            Assert.Contains("DRAFT", warning.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(warnings);
        }
    }

    [Fact]
    public void TheDefaultsWriteTheSameFileAsBefore()
    {
        Worksheet sheet = Rows();
        PdfSaveOptions save = new() { Deterministic = true };

        Assert.Equal(Save(new SheetPdfOptions { Save = save }), Save(new SheetPdfOptions { Save = save, Pages = PdfPageRange.All, Stamps = [] }));

        byte[] Save(SheetPdfOptions options)
        {
            using MemoryStream stream = new();
            sheet.SaveAsPdf(stream, options with { Print = Portable });
            return stream.ToArray();
        }
    }
}
