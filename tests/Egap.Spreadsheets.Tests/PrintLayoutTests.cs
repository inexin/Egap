using System.Diagnostics;

using Egami;
using Egami.Formats.Png;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Pdf;
using Egap.Spreadsheets.Printing;

namespace Egap.Spreadsheets.Tests;

/// <summary>Where cells, headings and pictures print, and what a cell too narrow for its value shows.</summary>
public sealed class PrintLayoutTests
{
    private static readonly SheetPrintOptions Portable = new() { Fonts = FontSettings.Portable, PrintTime = new DateTime(2026, 11, 5, 9, 30, 0) };

    private static Worksheet Sheet()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet.PageSetup.PaperSize = 9;
        return sheet;
    }

    private static string Text(Worksheet sheet, int page = 0)
    {
        using MemoryStream stream = new();
        sheet.SaveAsPdf(stream, new SheetPdfOptions { Print = Portable });
        using PdfDocument pdf = PdfDocument.Open(stream.ToArray());
        return pdf.Pages[page].ExtractText().Trim();
    }

    private static byte[] Red()
    {
        using Raster<Rgba8> raster = Raster.Create(8, 8, new Rgba8(255, 0, 0, 255));

        using MemoryStream png = new();
        raster.Save(png, PngFormat.Info);
        return png.ToArray();
    }

    [Theory]
    [InlineData(43, 100, 148)]
    [InlineData(70, 105, 148)]
    [InlineData(75, 279.4, 215.9)]
    [InlineData(88, 128, 182)]
    [InlineData(118, 458, 324)]
    public void APaperCodeHasItsWindowsSize(int code, double width, double height)
    {
        Worksheet sheet = Sheet();
        sheet.PageSetup.PaperSize = code;
        sheet["A1"].Value = 1;

        SheetPage page = sheet.Paginate(Portable).Pages[0];

        Assert.Equal(width * 72 / 25.4, page.Width, 0.01);
        Assert.Equal(height * 72 / 25.4, page.Height, 0.01);
    }

    [Fact]
    public void APictureInsideAHiddenRowDoesNotPrint()
    {
        Worksheet sheet = Sheet();
        SheetDrawing picture = sheet.Drawings.AddPicture(RangeAddress.Parse("B5:B5"), Red());
        picture.From = new DrawingPosition(CellAddress.Parse("B5"), 0, 10_000);
        picture.To = new DrawingPosition(CellAddress.Parse("C5"), 0, 900_000);
        sheet.Rows[4].Hidden = true;
        sheet["D10"].Value = "below";

        using Raster<Rgba8> page = sheet.Paginate(Portable).Pages.Single().Render(72);
        for (int y = 0; y < page.Height; y++)
        {
            for (int x = 0; x < page.Width; x++)
            {
                Rgba8 pixel = page.GetPixel(x, y);
                Assert.False(pixel.R > 200 && pixel.G < 60, $"picture at {x}, {y}");
            }
        }
    }

    [Fact]
    public void ANumberTooWideForItsColumnDoesNotWrap()
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = 123456789;
        sheet["A1"].Style = CellStyle.Default with { NumberFormat = "0", Alignment = CellAlignment.Default with { WrapText = true } };
        sheet.Columns[0].Width = 4;

        Assert.Matches("^#+$", Text(sheet));
    }

    [Fact]
    public void ANumberTooWideForItsMergedCellsShowsAsHashes()
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = 123456789;
        sheet["A1"].Style = CellStyle.Default with { NumberFormat = "0" };
        sheet.Columns[0].Width = 2;
        sheet.Columns[1].Width = 2;
        sheet.MergedCells.Add(RangeAddress.Parse("A1:B1"));

        Assert.Matches("^#+$", Text(sheet));
    }

    [Theory]
    [InlineData(1234567890.0, 9.71, "1.235E+09")]
    [InlineData(1234567890.0, 7.71, "1.2E+09")]
    [InlineData(1234567.89, 6.71, "1E+06")]
    [InlineData(-1234567890.0, 8.0, "-1.2E+09")]
    public void ALargeGeneralNumberShowsWithAnExponent(double number, double width, string shown)
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = number;
        sheet.Columns[0].Width = width;

        Assert.Equal(shown, Text(sheet));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    public void TurnedTextWrapsAtTheRowsHeight(int rotation)
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = "alpha bravo charlie delta";
        sheet["A1"].Style = CellStyle.Default with { Alignment = CellAlignment.Default with { TextRotation = rotation, WrapText = true } };
        sheet.Columns[0].Width = 20;
        sheet.Rows[0].Height = 60;

        using Raster<Rgba8> image = sheet.Paginate(Portable).Pages[0].Render(72);
        int top = int.MaxValue, bottom = 0, left = int.MaxValue, right = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (image.GetPixel(x, y).R < 200)
                {
                    (top, bottom) = (Math.Min(top, y), Math.Max(bottom, y));
                    (left, right) = (Math.Min(left, x), Math.Max(right, x));
                }
            }
        }

        // Lines side by side fill more than one line's thickness, and stay inside the row.
        Assert.True(right - left > 15, $"{right - left} points across");
        Assert.InRange(bottom - top, 30, 60);
        foreach (string word in new[] { "alpha", "bravo", "charlie", "delta" })
        {
            Assert.Contains(word, Text(sheet), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void HeadingsFollowAColumnWiderThanThePage()
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = string.Concat(Enumerable.Repeat("wide ", 200));
        sheet["B1"].Value = "bee";
        sheet["C1"].Value = "sea";
        sheet.Columns[0].Width = 255;
        sheet.PageSetup.PrintHeadings = true;

        SheetPrintLayout layout = sheet.Paginate(Portable);
        using MemoryStream stream = new();
        sheet.SaveAsPdf(stream, new SheetPdfOptions { Print = Portable });
        using PdfDocument pdf = PdfDocument.Open(stream.ToArray());
        PdfPage page = pdf.Pages[layout.Pages.Count - 1];

        // Every heading of the last page is on the paper, over its own column.
        double Left(string text) => page.GetText().Lines.SelectMany(l => l.Words).Single(w => w.Text == text).Box.Left;
        Assert.InRange(Left("B"), 0, page.DisplayWidth);
        Assert.InRange(Left("C"), 0, page.DisplayWidth);
        Assert.InRange(Left("B") - Left("bee"), -5, 60);
        Assert.InRange(Left("C") - Left("sea"), -5, 60);
    }

    [Fact]
    public void AHiddenColumnBeforeAWideOneDoesNotStopItsSplit()
    {
        Worksheet sheet = Sheet();
        sheet["B1"].Value = string.Concat(Enumerable.Repeat("wide ", 50));
        sheet.Columns[1].Width = 255;
        int without = sheet.Paginate(Portable).Pages.Count;
        sheet.Columns[0].Hidden = true;

        SheetPrintLayout layout = sheet.Paginate(Portable);

        Assert.True(without > 1);
        // One page fewer: the hidden column had one of its own.
        Assert.Equal(without - 1, layout.Pages.Count);
        Assert.All(layout.Pages, p => Assert.Equal(1, p.Cells.First.Column));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyRowsWithAFarRightCellPaginateSoon()
    {
        Worksheet sheet = Sheet();
        for (int r = 1; r <= 300_000; r++)
        {
            sheet[r, 0].Value = "x";
        }

        sheet["XFD1"].Value = "end";
        sheet.PageSetup.PrintArea = [];
        Stopwatch time = Stopwatch.StartNew();

        Assert.Throws<Egap.Documents.DocumentLimitException>(() => sheet.Paginate(Portable));

        Assert.True(time.Elapsed < TimeSpan.FromSeconds(8), time.Elapsed.ToString());
    }

    [Fact]
    public void ManyMergesDrawOnTheirPages()
    {
        Worksheet sheet = Sheet();
        for (int r = 0; r < 400; r++)
        {
            sheet[r, 0].Value = $"row {r}";
            sheet.MergedCells.Add(new RangeAddress(r, 0, r, 2));
        }

        SheetPrintLayout layout = sheet.Paginate(Portable);

        Assert.Contains("row 399", Text(sheet, layout.Pages.Count - 1), StringComparison.Ordinal);
        Assert.Contains("row 0", Text(sheet), StringComparison.Ordinal);
    }

    [Fact]
    public void PageNumbersCarryOnOverTheSheetsOfAWorkbook()
    {
        Workbook book = Workbook.Create();
        List<Worksheet> sheets = [book.Worksheets[0], book.Worksheets.Add(), book.Worksheets.Add()];
        foreach (Worksheet sheet in sheets)
        {
            sheet.PageSetup.Footer = "&CPage &P of &N";
            sheet["A1"].Value = "a";
            sheet["A2"].Value = "b";
            sheet.PageSetup.RowBreaks.Add(1);
        }

        sheets[1].PageSetup.FirstPageNumber = 10;

        using MemoryStream stream = new();
        book.SaveAsPdf(stream, new SheetPdfOptions { Print = Portable });
        using PdfDocument pdf = PdfDocument.Open(stream.ToArray());

        Assert.Equal([1, 2, 10, 11, 12, 13], book.Paginate(Portable).Pages.Select(p => p.Number));
        Assert.Contains("Page 12 of 6", pdf.Pages[4].ExtractText(), StringComparison.Ordinal);
        Assert.Contains("Page 2 of 6", pdf.Pages[1].ExtractText(), StringComparison.Ordinal);
    }
}
