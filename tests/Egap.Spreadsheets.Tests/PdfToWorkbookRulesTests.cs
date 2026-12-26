using Egap.Pdf;

namespace Egap.Spreadsheets.Tests;

/// <summary>Ruling lines drawn as filled and stroked boxes, or as bars filled in one path, become cell borders.</summary>
public sealed class PdfToWorkbookRulesTests
{
    private const string Text = "BT /F1 11 Tf 80 706 Td (Item) Tj 100 0 Td (Price) Tj -100 -20 Td (Paper) Tj 100 0 Td (12) Tj -100 -20 Td (Ink) Tj 100 0 Td (30) Tj ET";

    [Theory]
    [InlineData("0.9 g 0 G 0.5 w 72 700 100 20 re B 172 700 100 20 re B 72 680 100 20 re B 172 680 100 20 re B 72 660 100 20 re B 172 660 100 20 re B 0 g ")]
    [InlineData("72 720 200 0.5 re 72 700 200 0.5 re 72 680 200 0.5 re 72 660 200 0.5 re 72 660 0.5 60.5 re 172 660 0.5 60.5 re 271.5 660 0.5 60.5 re f ")]
    public void GridsKeepTheirBorders(string grid)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference font = pdf.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type1"),
            ["BaseFont"] = PdfName.Get("Helvetica"),
            ["Encoding"] = PdfName.Get("WinAnsiEncoding"),
        });
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 612, 792));
        page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
        page.SetContent(PdfContent.Parse(System.Text.Encoding.Latin1.GetBytes(grid + Text)));

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        Cell paper = Assert.Single(Enumerable.Range(0, 5).Select(r => sheet.Cells[r, 0]), c => c.Text == "Paper");
        Assert.Equal(CellBorderStyle.Thin, paper.Style.Borders.Top.Style);
        Assert.Equal(CellBorderStyle.Thin, paper.Style.Borders.Left.Style);
        Assert.Equal(CellBorderStyle.Thin, sheet.Cells[1, 1].Style.Borders.Right.Style);
    }
}
