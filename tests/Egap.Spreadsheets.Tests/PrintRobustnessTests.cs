using System.Diagnostics;
using System.IO.Compression;

using Egami;
using Egami.Formats.Png;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Pdf;
using Egap.Spreadsheets.Printing;

namespace Egap.Spreadsheets.Tests;

/// <summary>Printing extreme layouts and unusual alignments.</summary>
public sealed class PrintRobustnessTests
{
    private static readonly SheetPrintOptions Portable = new() { Fonts = FontSettings.Portable, PrintTime = new DateTime(2026, 11, 5, 9, 30, 0) };

    private static Worksheet Sheet()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet.PageSetup.PaperSize = 9;
        return sheet;
    }

    private static CellStyle Aligned(CellHorizontalAlignment horizontal = CellHorizontalAlignment.General, int rotation = 0) =>
        CellStyle.Default with { Alignment = CellAlignment.Default with { Horizontal = horizontal, TextRotation = rotation } };

    /// <summary>The left and right edges of the dark pixels of the first page, at a point to the pixel, or null when it is blank.</summary>
    private static (int Left, int Right)? Ink(Worksheet sheet)
    {
        using Raster<Rgba8> image = sheet.Paginate(Portable).Pages[0].Render(72);
        int left = int.MaxValue, right = -1;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (image.GetPixel(x, y).R < 250)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
            }
        }

        return right < 0 ? null : (left, right);
    }

    private static string Text(Worksheet sheet)
    {
        using MemoryStream stream = new();
        sheet.SaveAsPdf(stream, new SheetPdfOptions { Print = Portable });
        using PdfDocument pdf = PdfDocument.Open(stream.ToArray());
        return pdf.Pages[0].ExtractText();
    }

    [Fact]
    public void AShownFormulaLongerThanACellHoldsIsCut()
    {
        // A file may hold a longer formula than one typed in.
        Worksheet written = Sheet();
        written["A1"].Formula = "1+1";
        using MemoryStream file = new();
        written.Workbook.Save(file);
        using (ZipArchive zip = new(file, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.GetEntry("xl/worksheets/sheet1.xml")!;
            string xml;
            using (StreamReader reader = new(entry.Open()))
            {
                xml = reader.ReadToEnd();
            }

            entry.Delete();
            using StreamWriter writer = new(zip.CreateEntry("xl/worksheets/sheet1.xml").Open());
            writer.Write(xml.Replace(">1+1<", ">1" + string.Concat(Enumerable.Repeat("+1", 20_000)) + "<", StringComparison.Ordinal));
        }

        file.Position = 0;
        Worksheet sheet = Workbook.Load(file).Worksheets[0];
        sheet.View.ShowFormulas = true;

        Assert.True(sheet["A1"].Formula!.Length > CellValue.MaxTextLength);
        Assert.Contains("=1+1+1", Text(sheet), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CellHorizontalAlignment.Fill, "General", ".")]
    [InlineData(CellHorizontalAlignment.General, "@*.", "x")]
    public void AFillAcrossAVeryWideMergeIsBuiltOnlyForThePage(CellHorizontalAlignment horizontal, string format, string value)
    {
        Worksheet sheet = Sheet();
        for (int c = 0; c < 128; c++)
        {
            sheet.Columns[c].Width = 255;
        }

        sheet["A1"].Value = value;
        sheet["A1"].Style = Aligned(horizontal) with { NumberFormat = format, Font = CellStyle.Default.Font with { Size = 1 } };
        sheet.MergedCells.Add(RangeAddress.Parse("A1:DX1"));
        sheet.PageSetup.PrintArea = [RangeAddress.Parse("A1:A1")];
        SheetPage page = sheet.Paginate(Portable).Pages[0];
        page.Render(36).Dispose();

        long before = GC.GetAllocatedBytesForCurrentThread();
        page.Render(36).Dispose();

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40_000_000);
        Assert.NotNull(Ink(sheet));
    }

    [Fact]
    public void ATitleCentredAcrossASelectionIsCentredOverIt()
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = "Consolidated statement of financial position";
        for (int c = 0; c < 6; c++)
        {
            sheet[0, c].Style = Aligned(CellHorizontalAlignment.CenterContinuous);
        }

        SheetPage page = sheet.Paginate(Portable).Pages[0];
        (int left, int right) = Ink(sheet)!.Value;
        SheetGrid grid = page.Paginator.Grid;

        double margin = sheet.PageSetup.LeftMargin * 72;
        Assert.True(left > margin, $"The text starts at {left}, left of the first column.");
        Assert.Equal(margin + (grid.Columns(0, 5) / 2), (left + right) / 2.0, 3.0);
    }

    [Theory]
    [InlineData(CellHorizontalAlignment.General)]
    [InlineData(CellHorizontalAlignment.Left)]
    [InlineData(CellHorizontalAlignment.Right)]
    public void StackedTextPrintsInItsCell(CellHorizontalAlignment horizontal)
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = "ABC";
        sheet["A1"].Style = Aligned(horizontal, 255);
        sheet.Rows[0].Height = 80;

        (int left, int right) = Assert.NotNull(Ink(sheet));
        double margin = sheet.PageSetup.LeftMargin * 72;
        double width = sheet.Paginate(Portable).Pages[0].Paginator.Grid.Column(0);
        Assert.InRange(left, margin, margin + width);
        Assert.InRange(right, margin, margin + width);
    }

    [Theory]
    [InlineData(45)]
    [InlineData(135)]
    public void AngledTextRunsPastItsNarrowColumn(int rotation)
    {
        Worksheet sheet = Sheet();
        sheet.Columns[3].Width = 5;
        sheet["D1"].Value = "Quarterly revenue";
        sheet["D1"].Style = Aligned(rotation: rotation);
        sheet.Rows[0].Height = 90;

        (int left, int right) = Ink(sheet)!.Value;

        SheetGrid grid = sheet.Paginate(Portable).Pages[0].Paginator.Grid;
        Assert.True(right - left > 1.5 * grid.Column(3), $"The text is {right - left} points wide.");
    }

    [Fact]
    public void AnAngledHeaderInTheLastColumnIsPrintedWhole()
    {
        Worksheet sheet = Sheet();
        sheet.Columns[0].Width = 5;
        sheet["A1"].Value = "Quarterly revenue at the end";
        sheet["A1"].Style = Aligned(rotation: 30);
        sheet.Rows[0].Height = 120;

        SheetPage page = sheet.Paginate(Portable).Pages[0];

        Assert.True(page.Cells.Last.Column >= 2, $"The page ends at column {page.Cells.Last.Column}.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APictureThatCannotBeDecodedIsLeftOut(bool optimize)
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = "Kept";
        using Raster<Rgba8> raster = Raster.Create(40, 40, new Rgba8(200, 0, 0, 255));
        using MemoryStream png = new();
        raster.Save(png, PngFormat.Info);
        byte[] bytes = png.ToArray();
        // The header stays whole; the compressed image data past its first bytes is damaged.
        int data = bytes.AsSpan().IndexOf("IDAT"u8) + 4;
        bytes.AsSpan(data + 2, 8).Fill(0xFF);
        sheet.Drawings.AddPicture(RangeAddress.Parse("A3:C6"), bytes);

        using MemoryStream stream = new();
        sheet.SaveAsPdf(stream, new SheetPdfOptions { Print = Portable, Tagged = true, Optimize = optimize ? PdfOptimizeOptions.Ebook : null });

        using PdfDocument pdf = PdfDocument.Open(stream.ToArray());
        Assert.Contains("Kept", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        sheet.Paginate(Portable).Pages[0].Render(36).Dispose();
    }

    [Fact]
    public void APrintOfTooManyPagesIsRefused()
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = "x";
        sheet["XFD10000"].Value = "x";

        Assert.Throws<DocumentLimitException>(() => sheet.Paginate(Portable));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NearlyNoRoomForAColumnDoesNotSplitItIntoSlivers(bool fit)
    {
        Worksheet sheet = Sheet();
        sheet.PageSetup.PaperSize = 1;
        sheet["A1"].Value = "x";
        // 612 points of Letter less the margins leaves 1.2001, a hair over what fitting keeps free.
        sheet.PageSetup.LeftMargin = sheet.PageSetup.RightMargin = (612 - 1.2001) / 144;
        sheet.PageSetup.FitToPage = fit;
        sheet.Paginate(Portable);

        long before = GC.GetAllocatedBytesForCurrentThread();
        SheetPrintLayout layout = sheet.Paginate(Portable);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4_000_000);
        Assert.Single(layout.Pages);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AMergeThatStartsWithManyHiddenRowsPrintsQuickly()
    {
        Worksheet sheet = Sheet();
        sheet.DefaultRowHeight = 0;
        for (int r = CellAddress.MaxRows - 60; r < CellAddress.MaxRows; r++)
        {
            sheet.Rows[r].Height = 12;
        }

        sheet.MergedCells.Add(RangeAddress.Parse("A1:XFD1048576"));
        sheet.PageSetup.PrintArea = [RangeAddress.Parse("A1:J1048575")];
        SheetPrintLayout layout = sheet.Paginate(Portable);

        Assert.Equal(CellAddress.MaxRows - 2, layout.Pages[0].Cells.Last.Row);

        Stopwatch watch = Stopwatch.StartNew();
        layout.Pages[0].Render(36).Dispose();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"One page took {watch.Elapsed.TotalSeconds:0.0} s.");
    }
}
