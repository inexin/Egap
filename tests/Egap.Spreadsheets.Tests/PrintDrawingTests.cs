using System.IO.Compression;

using Egami;
using Egami.Formats.Png;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Pdf;
using Egap.Spreadsheets.Printing;

namespace Egap.Spreadsheets.Tests;

/// <summary>Pictures and shapes on printed pages.</summary>
public sealed class PrintDrawingTests
{
    private static readonly SheetPrintOptions Portable = new() { Fonts = FontSettings.Portable, PrintTime = new DateTime(2026, 11, 5, 9, 30, 0) };

    /// <summary>A PNG of the left half red and the right half blue.</summary>
    private static byte[] TwoColors(int width = 40, int height = 40)
    {
        using Raster<Rgba8> raster = Raster.Create(width, height, new Rgba8(255, 0, 0, 255));
        for (int y = 0; y < height; y++)
        {
            for (int x = width / 2; x < width; x++)
            {
                raster.SetPixel(x, y, new Rgba8(0, 0, 255, 255));
            }
        }

        return Png(raster);
    }

    private static byte[] Png(Raster<Rgba8> raster)
    {
        using MemoryStream png = new();
        raster.Save(png, PngFormat.Info);
        return png.ToArray();
    }

    /// <summary>A sheet with a picture over B2:D6, saved and loaded again with its drawing part changed.</summary>
    private static Worksheet Anchored(Func<string, string> change, byte[]? image = null)
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet.PageSetup.PaperSize = 9;
        sheet["A1"].Value = "a";
        sheet.Drawings.AddPicture(RangeAddress.Parse("B2:D6"), image ?? TwoColors());
        using MemoryStream file = new();
        book.Save(file);
        using (ZipArchive zip = new(file, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.Entries.Single(e => e.FullName.StartsWith("xl/drawings/drawing", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal));
            string xml;
            using (StreamReader reader = new(entry.Open()))
            {
                xml = reader.ReadToEnd();
            }

            string name = entry.FullName, changed = change(xml);
            Assert.NotEqual(xml, changed);
            entry.Delete();
            using StreamWriter writer = new(zip.CreateEntry(name).Open());
            writer.Write(changed);
        }

        file.Position = 0;
        return Workbook.Load(file).Worksheets[0];
    }

    /// <summary>The pixels of a colour on the first page: how many, and the box around them.</summary>
    private static (int Count, int Width, int Height) Colored(Worksheet sheet, Func<Rgba8, bool> wanted)
    {
        using Raster<Rgba8> image = sheet.Paginate(Portable).Pages[0].Render(72);
        int count = 0, left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (wanted(image.GetPixel(x, y)))
                {
                    count++;
                    (left, top) = (Math.Min(left, x), Math.Min(top, y));
                    (right, bottom) = (Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return count == 0 ? default : (count, right - left + 1, bottom - top + 1);
    }

    private static bool IsRed(Rgba8 p) => p.R > 200 && p.G < 60 && p.B < 60;

    private static bool IsBlue(Rgba8 p) => p.B > 200 && p.R < 60 && p.G < 60;

    private static (byte[] Pdf, List<ConversionWarning> Warnings) Save(Worksheet sheet, bool tagged = false)
    {
        List<ConversionWarning> warnings = [];
        using MemoryStream stream = new();
        sheet.SaveAsPdf(stream, new SheetPdfOptions { Print = Portable, Tagged = tagged, OnWarning = warnings.Add });
        return (stream.ToArray(), warnings);
    }

    [Fact]
    public void APictureOnEveryPageIsStoredOnce()
    {
        using Raster<Rgba8> noise = Raster.Create(200, 200, new Rgba8(0, 0, 0, 255));
        Random random = new(1);
        for (int y = 0; y < 200; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                noise.SetPixel(x, y, new Rgba8((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 255));
            }
        }

        byte[] logo = Png(noise);
        Worksheet sheet = Workbook.Create().Worksheets[0];
        for (int r = 0; r < 600; r++)
        {
            sheet[r, 0].Value = r;
        }

        sheet.Drawings.AddPicture(RangeAddress.Parse("C1:D1"), logo);
        sheet.PageSetup.PrintTitleRows = RangeAddress.Parse("1:1");
        Assert.True(sheet.Paginate(Portable).Pages.Count >= 10);

        (byte[] pdf, _) = Save(sheet);

        Assert.InRange(pdf.Length, logo.Length / 2, logo.Length * 3);
    }

    [Fact]
    public void ACroppedPictureShowsOnlyWhatIsLeft()
    {
        Worksheet sheet = Anchored(xml => xml.Replace("<a:stretch", "<a:srcRect l=\"50000\"/><a:stretch", StringComparison.Ordinal));

        Assert.Equal(0, Colored(sheet, IsRed).Count);
        Assert.True(Colored(sheet, IsBlue).Width > 100);
    }

    [Theory]
    [InlineData("rot=\"5400000\"", false)]
    [InlineData("rot=\"10800000\"", true)]
    [InlineData("flipH=\"1\"", true)]
    public void ATurnedOrMirroredPicturePrintsSo(string turn, bool sideBySide)
    {
        Worksheet sheet = Anchored(xml => xml.Replace("<a:prstGeom", "<a:xfrm " + turn + "/><a:prstGeom", StringComparison.Ordinal));
        using Raster<Rgba8> image = sheet.Paginate(Portable).Pages[0].Render(72);
        (double redX, double redY) = Centre(image, IsRed);
        (double blueX, double blueY) = Centre(image, IsBlue);

        // Red was left of blue: turned a quarter it is above, turned a half or mirrored it is right of it.
        if (sideBySide)
        {
            Assert.True(redX > blueX + 20);
            Assert.InRange(redY - blueY, -2, 2);
        }
        else
        {
            Assert.True(redY < blueY - 20);
            Assert.InRange(redX - blueX, -2, 2);
        }

        static (double X, double Y) Centre(Raster<Rgba8> image, Func<Rgba8, bool> wanted)
        {
            double sumX = 0, sumY = 0;
            int count = 0;
            for (int y = 0; y < image.Height; y++)
            {
                for (int x = 0; x < image.Width; x++)
                {
                    if (wanted(image.GetPixel(x, y)))
                    {
                        sumX += x;
                        sumY += y;
                        count++;
                    }
                }
            }

            Assert.True(count > 0);
            return (sumX / count, sumY / count);
        }
    }

    [Theory]
    [InlineData("<xdr:clientData />", "<xdr:clientData fPrintsWithSheet=\"0\" />")]
    [InlineData("<xdr:cNvPr ", "<xdr:cNvPr hidden=\"1\" ")]
    public void APictureSetNotToPrintStaysOffPaper(string from, string to)
    {
        Worksheet sheet = Anchored(xml => xml.Replace(from, to, StringComparison.Ordinal));

        Assert.Equal(0, Colored(sheet, IsRed).Count);
        Assert.Equal(RangeAddress.Parse("A1:A1"), sheet.Paginate(Portable).Pages.Single().Cells);
        Assert.Empty(Save(sheet, tagged: true).Warnings);
    }

    private static string Shape(string xml, string body)
    {
        int start = xml.IndexOf("<xdr:pic>", StringComparison.Ordinal);
        int end = xml.IndexOf("</xdr:pic>", StringComparison.Ordinal) + "</xdr:pic>".Length;
        return xml[..start]
            + "<xdr:sp><xdr:nvSpPr><xdr:cNvPr id=\"2\" name=\"Box\"/><xdr:cNvSpPr txBox=\"1\"/></xdr:nvSpPr><xdr:spPr/>" + body + "</xdr:sp>"
            + xml[end..];
    }

    [Fact]
    public void ATextBoxPrintsItsTextAndSaysSo()
    {
        Worksheet sheet = Anchored(xml => Shape(xml,
            "<xdr:txBody><a:bodyPr anchor=\"ctr\"/><a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr sz=\"1400\" b=\"1\"/><a:t>boxed words</a:t></a:r></a:p></xdr:txBody>"));

        (byte[] bytes, List<ConversionWarning> warnings) = Save(sheet, tagged: true);

        using PdfDocument pdf = PdfDocument.Open(bytes);
        Assert.Contains("boxed words", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        ConversionWarning warning = Assert.Single(warnings);
        Assert.Equal(ConversionWarningKind.DrawingDropped, warning.Kind);
    }

    [Fact]
    public void AShapeWithoutTextIsReported()
    {
        Worksheet sheet = Anchored(xml => Shape(xml, ""));

        (_, List<ConversionWarning> warnings) = Save(sheet);

        Assert.Equal(ConversionWarningKind.DrawingDropped, Assert.Single(warnings).Kind);
    }

    [Theory]
    [InlineData("shape")]
    [InlineData("cropped")]
    public void TheDrawingsAfterOneLeftOutStillPrint(string first)
    {
        // Two drawings over the same cells: a shape without text or a picture cropped to nothing, then the picture.
        Worksheet sheet = Anchored(xml =>
        {
            int start = xml.IndexOf("<xdr:twoCellAnchor", StringComparison.Ordinal);
            int end = xml.IndexOf("</xdr:twoCellAnchor>", StringComparison.Ordinal) + "</xdr:twoCellAnchor>".Length;
            string anchor = xml[start..end];
            return xml.Insert(start, first == "shape" ? Shape(anchor, "") : anchor.Replace("<a:stretch", "<a:srcRect l=\"100000\"/><a:stretch", StringComparison.Ordinal));
        });
        Assert.Equal(2, sheet.Drawings.Count);

        (byte[] bytes, List<ConversionWarning> warnings) = Save(sheet, tagged: true);

        using PdfDocument pdf = PdfDocument.Open(bytes);
        Assert.Single(pdf.Pages[0].GetImages());
        Assert.Single(pdf.Structure.Descendants(), e => e.Type == PdfStructureType.Figure);
        Assert.Equal(first == "shape" ? 1 : 0, warnings.Count);
        Assert.True(Colored(sheet, IsRed).Width > 50);
    }

    [Fact]
    public void APictureThatCannotBeReadIsReported()
    {
        byte[] broken = TwoColors();
        Array.Clear(broken, 8, broken.Length - 8);
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet["A1"].Value = "a";
        sheet.Drawings.AddPicture(RangeAddress.Parse("B2:D6"), broken);

        (_, List<ConversionWarning> warnings) = Save(sheet, tagged: true);

        Assert.Equal(ConversionWarningKind.PictureDropped, Assert.Single(warnings).Kind);
    }

    [Fact]
    public void AnEnhancedMetafilePrints()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet.Drawings.AddPicture(RangeAddress.Parse("B2:D6"), RedEmf());

        Assert.True(Colored(sheet, IsRed).Width > 100);
        Assert.Empty(Save(sheet).Warnings);
    }

    /// <summary>An EMF of one red rectangle: header, brush, selection, rectangle, end.</summary>
    private static byte[] RedEmf()
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);
        void Record(params int[] values)
        {
            foreach (int value in values)
            {
                writer.Write(value);
            }
        }

        Record(1, 88, 0, 0, 99, 99, 0, 0, 2540, 2540, 0x464D4520, 0x10000, 88 + 24 + 12 + 24 + 20, 5, 2, 0, 0, 0, 1000, 1000, 254, 254);
        Record(39, 24, 1, 0, 0x000000FF, 0);
        Record(37, 12, 1);
        Record(43, 24, 0, 0, 100, 100);
        Record(14, 20, 0, 0x10, 20);
        writer.Flush();
        return stream.ToArray();
    }
}
