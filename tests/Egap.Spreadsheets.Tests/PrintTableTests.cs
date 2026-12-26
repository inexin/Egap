using Egap.Documents.Layout;
using Egap.Pdf;
using Egap.Spreadsheets.Printing;

namespace Egap.Spreadsheets.Tests;

/// <summary>The tables of a tagged PDF of a sheet.</summary>
public sealed class PrintTableTests
{
    private static readonly SheetPrintOptions Portable = new() { Fonts = FontSettings.Portable, PrintTime = new DateTime(2026, 11, 5, 9, 30, 0) };

    private static Worksheet Sheet()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet.PageSetup.PaperSize = 9;
        return sheet;
    }

    private static PdfDocument Tagged(Worksheet sheet, string? pages = null)
    {
        using MemoryStream stream = new();
        sheet.SaveAsPdf(stream, new SheetPdfOptions { Print = Portable, Tagged = true, Pages = pages is null ? null : PdfPageRange.Parse(pages) });
        return PdfDocument.Open(stream.ToArray());
    }

    /// <summary>Each row's cells: H for a header cell, D for another, and + when it has content.</summary>
    private static string[] Rows(PdfDocument pdf) => [.. pdf.Structure.Descendants()
        .Where(e => e.Type == PdfStructureType.TR)
        .Select(row => string.Join(" ", row.Elements.Select(cell => (cell.Type == PdfStructureType.TH ? "H" : "D") + (cell.Children.Count > 0 ? "+" : ""))))];

    [Fact]
    public void AnEmptyCellKeepsItsPlaceInTheRow()
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = "Name";
        sheet["B1"].Value = "Phone";
        sheet["C1"].Value = "City";
        sheet["A2"].Value = "Ann";
        sheet["C2"].Value = "Oslo";
        sheet["B3"].Value = "1234";
        sheet.PageSetup.PrintTitleRows = RangeAddress.Parse("1:1");

        using PdfDocument pdf = Tagged(sheet);

        Assert.Equal(["H+ H+ H+", "D+ D D+", "D D+ D"], Rows(pdf));
    }

    [Fact]
    public void SpansCountTheTablesColumnsAndRows()
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = "Title";
        sheet.MergedCells.Add(RangeAddress.Parse("A1:C1"));
        sheet["A2"].Value = "tall";
        sheet.MergedCells.Add(RangeAddress.Parse("A2:A4"));
        sheet["B2"].Value = 1;
        sheet["C3"].Value = 2;
        // Column D is in no row, and row 4 has nothing of its own.
        sheet["E2"].Value = 3;

        using PdfDocument pdf = Tagged(sheet);

        Assert.Equal(["D+ D", "D+ D+ D D+", "D D+ D"], Rows(pdf));
        PdfStructureElement[] spanning = [.. pdf.Structure.Descendants().Where(e => e.Attributes.Any(a => a.ContainsKey(PdfName.Get("ColSpan"))))];
        Assert.Equal(["3x1", "1x2"], spanning.Select(e =>
        {
            PdfDictionary spans = e.Attributes.Single(a => a.ContainsKey(PdfName.Get("ColSpan")));
            return $"{spans.Get<PdfInteger>("ColSpan")!.Value}x{spans.Get<PdfInteger>("RowSpan")!.Value}";
        }));
    }

    [Fact]
    public void ChosenPagesKeepTheEmptyCellsOfTheirRows()
    {
        Worksheet sheet = Sheet();
        for (int r = 0; r < 120; r++)
        {
            sheet[r, 0].Value = r;
            sheet[r, 2].Value = r;
        }

        sheet["B1"].Value = "b";

        using PdfDocument pdf = Tagged(sheet, "2");

        string[] rows = Rows(pdf);
        Assert.InRange(rows.Length, 40, 60);
        Assert.All(rows, row => Assert.Equal("D+ D D+", row));
    }

    [Fact]
    public void ASparseSheetTooLargeForEmptyCellsStillTags()
    {
        Worksheet sheet = Sheet();
        for (int i = 0; i < 1_500; i++)
        {
            sheet[i, i % 1_000].Value = 1;
        }

        sheet.PageSetup.FitToPage = true;
        sheet.PageSetup.FitToWidth = 1;
        sheet.PageSetup.FitToHeight = 1;

        using PdfDocument pdf = Tagged(sheet);

        Assert.Equal(1_500, pdf.Structure.Descendants().Count(e => e.Type == PdfStructureType.TD));
    }
}
