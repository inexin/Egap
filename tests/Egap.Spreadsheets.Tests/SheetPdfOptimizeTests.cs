using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Spreadsheets.Tests;

/// <summary>Pictures made smaller as a workbook is exported (<see cref="SheetPdfOptions.Optimize"/>).</summary>
public sealed class SheetPdfOptimizeTests
{
    private static readonly SheetPrintOptions Portable = new() { Fonts = FontSettings.Portable, PrintTime = new DateTime(2026, 11, 30, 9, 30, 0) };

    /// <summary>A sheet with a 1600 by 1200 JPEG photo shown in about 300 by 220 points of cells.</summary>
    private static Worksheet Photo()
    {
        using Raster<Rgb8> photo = Raster.Create<Rgb8>(1600, 1200);
        Random random = new(5);
        for (int y = 0; y < photo.Height; y++)
        {
            Span<Rgb8> row = photo.Row(y);
            for (int x = 0; x < photo.Width; x++)
            {
                int grain = random.Next(-10, 11);
                row[x] = new Rgb8((byte)Math.Clamp((x / 8) + grain, 0, 255), (byte)Math.Clamp((y / 6) + grain, 0, 255), (byte)Math.Clamp(128 + (int)(60 * Math.Sin(x / 40.0)) + grain, 0, 255));
            }
        }

        using MemoryStream jpeg = new();
        photo.Save(jpeg, JpegFormat.Info, new JpegWriterOptions { Quality = 95 });
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet.PageSetup.PaperSize = 9;
        sheet[0, 0].Value = "Photo";
        sheet.Drawings.AddPicture(RangeAddress.Parse("B2:G16"), jpeg.ToArray());
        return sheet;
    }

    private static byte[] Save(Worksheet sheet, PdfOptimizeOptions? optimize)
    {
        using MemoryStream stream = new();
        sheet.SaveAsPdf(stream, new SheetPdfOptions { Print = Portable, Save = new PdfSaveOptions { Deterministic = true }, Optimize = optimize });
        return stream.ToArray();
    }

    [Fact]
    public void WithoutOptimizeTheFileIsTheSame()
    {
        Worksheet sheet = Photo();

        Assert.Equal(Save(sheet, null), Save(sheet, null));
    }

    [Fact]
    public void EbookDownsamplesThePhoto()
    {
        Worksheet sheet = Photo();

        byte[] plain = Save(sheet, null);
        byte[] small = Save(sheet, PdfOptimizeOptions.Ebook);

        Assert.True(small.Length < plain.Length / 2, $"{small.Length} of {plain.Length} bytes");
        using PdfDocument pdf = PdfDocument.Open(small);
        PdfPlacedImage placed = Assert.Single(pdf.Pages[0].GetImages());
        Assert.Equal("DCTDecode", placed.Image.ImageCodec?.Value);
        Assert.True(placed.Image.Width < 1600 / 2, $"{placed.Image.Width} samples across");
    }

    [Fact]
    public void ToPdfReportsWhatWasDone()
    {
        using PdfDocument pdf = Photo().ToPdf(new SheetPdfOptions { Print = Portable, Optimize = PdfOptimizeOptions.Screen });

        PdfOptimizeReport report = Assert.IsType<PdfOptimizeReport>(pdf.LastOptimizeReport);
        PdfOptimizedImage image = Assert.Single(report.Images);
        Assert.Equal((1, 1600, "JPEG"), (image.Page, image.OldWidth, image.Encoding));
        Assert.Equal(96, image.NewResolution!.Value, 0);
        Assert.True(report.BytesAfter > 0);
    }
}
