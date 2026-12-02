using Egami;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Substitutes;
using Egami.Ocr;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

using DocumentCell = Egap.Documents.Cell;

namespace Egap.Spreadsheets.Tests;

/// <summary>How a PDF's pages look on sheets (PDF to Excel stage X2): borders, fills, pictures, scans and OCR.</summary>
public sealed class PdfToWorkbookLookTests
{
    private static readonly SolidPaint Ink = new(new RgbaF32(0, 0, 0, 1));

    /// <summary>Reads two lines at fixed places of whatever image it gets.</summary>
    private sealed class FakeEngine : IOcrEngine
    {
        public OcrEngineInfo Info { get; } = new("fake");

        public Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken cancellationToken = default)
        {
            float w = request.Image.Width, h = request.Image.Height;
            OcrLine Line(float top, params string[] words) => new([.. words.Select((word, i) =>
                new OcrWord(word, OcrQuad.FromBounds((0.1f + (i * 0.2f)) * w, top * h, 0.15f * w, 0.02f * h), 0.9))]);
            return Task.FromResult(new OcrResult([Line(0.1f, "Scanned", "invoice"), Line(0.15f, "Total", "1,250.00")]));
        }
    }

    [Fact]
    public void TableRulesBecomeCellBordersAsWideDashedAndColouredAsDrawn()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(0, 0);
        Border thin = new(BorderStyle.Single, 0.5);
        table.Format.BorderTop = new Border(BorderStyle.Single, 2.25, DocumentColor.FromRgb(new Rgba8(200, 0, 0, 255)));
        table.Format.BorderBottom = new Border(BorderStyle.Dashed, 0.75);
        table.Format.BorderLeft = thin;
        table.Format.BorderRight = thin;
        table.Format.BorderInsideHorizontal = thin;
        table.Format.BorderInsideVertical = thin;
        for (int r = 0; r < 3; r++)
        {
            Row row = table.AddRow();
            Add(row, $"Name {r}");
            Add(row, $"Value {r}");
        }

        using PdfDocument pdf = PdfToWorkbookTests.Pdf(document);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        Cell first = Find(sheet, "Name 0"), inside = Find(sheet, "Value 1"), last = Find(sheet, "Name 2");
        Assert.Equal(CellBorderStyle.Thick, first.Style.Borders.Top.Style);
        Assert.Equal(CellColor.FromRgb(200, 0, 0), first.Style.Borders.Top.Color);
        Assert.Equal(CellBorderStyle.Thin, first.Style.Borders.Left.Style);
        Assert.Equal(CellBorderStyle.Thin, inside.Style.Borders.Top.Style);
        Assert.Equal(CellBorderStyle.Thin, inside.Style.Borders.Left.Style);
        Assert.Equal(CellBorderStyle.Thin, inside.Style.Borders.Right.Style);
        Assert.Equal(CellBorderStyle.Dashed, last.Style.Borders.Bottom.Style);
    }

    [Fact]
    public void ShadedCellsAreFilledEmptyOnesToo()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(0, 0);
        table.Style = (TableStyle)document.Styles.AddBuiltIn(BuiltInStyle.TableGrid);
        Row header = table.AddRow();
        Add(header, "Item").Format.Shading = Shading.Solid(DocumentColor.FromRgb(new Rgba8(255, 230, 150, 255)));
        Add(header, "").Format.Shading = Shading.Solid(DocumentColor.FromRgb(new Rgba8(255, 230, 150, 255)));
        Row body = table.AddRow();
        Add(body, "Paper");
        Add(body, "12");

        using PdfDocument pdf = PdfToWorkbookTests.Pdf(document);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        Cell item = Find(sheet, "Item"), paper = Find(sheet, "Paper");
        Assert.Equal(CellColor.FromRgb(255, 230, 150), item.Style.Fill.Foreground);
        Assert.Equal(CellColor.FromRgb(255, 230, 150), sheet[item.Row, item.Column + 1].Style.Fill.Foreground);
        Assert.Equal(CellFillPattern.None, paper.Style.Fill.Pattern);
    }

    [Fact]
    public void PicturesGoOverTheCellsAtTheirSize()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("A picture follows.");
        using Raster<Rgba8> image = Raster.Create<Rgba8>(40, 30, new Rgba8(10, 120, 200, 255));
        using MemoryStream png = new();
        image.Save(png, "png");
        body.AddParagraph().AddPicture(ImageData.FromBytes(png.ToArray()), 120, 90);
        body.AddParagraph("And text after it.");
        using PdfDocument pdf = PdfToWorkbookTests.Pdf(document);
        List<ConversionWarning> warnings = [];

        Worksheet sheet = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { OnWarning = warnings.Add }).Worksheets[0];

        SheetDrawing picture = Assert.Single(sheet.Drawings);
        Assert.Equal(SheetDrawingKind.Picture, picture.Kind);
        Assert.Equal(160 * 9525L, picture.Width);
        Assert.Equal(120 * 9525L, picture.Height);
        Assert.True(picture.From.Cell.Row > Find(sheet, "A picture follows.").Row);
        Assert.True(picture.From.Cell.Row < Find(sheet, "And text after it.").Row);
        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.PictureDropped);
    }

    [Fact]
    public void AStoredJpegStaysAJpeg()
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(64, 48, new Rgba8(200, 80, 20, 255));
        using MemoryStream jpeg = new();
        image.Save(jpeg, "jpg");
        using PdfDocument created = PdfDocument.Create();
        PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, 595, 842));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawImage(EncodedImage.Load(jpeg.ToArray()), new RectF(100, 300, 192, 144));
        }

        using PdfDocument pdf = Reopen(created);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        SheetDrawing picture = Assert.Single(sheet.Drawings);
        Assert.Equal("image/jpeg", picture.ImageContentType);
        Assert.Equal(jpeg.ToArray(), picture.ImageData);
    }

    [Fact]
    public void AScannedPageIsAPictureWithAWarning()
    {
        using PdfDocument pdf = PdfDocument.Open(Scan());
        List<ConversionWarning> warnings = [];

        Worksheet sheet = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { OnWarning = warnings.Add }).Worksheets[0];

        Assert.Single(sheet.Drawings);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.LayoutApproximated && w.Message.Contains("scanned", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FromPdfAsyncReadsAScanIntoCells()
    {
        using PdfDocument pdf = PdfDocument.Open(Scan());
        List<ConversionWarning> warnings = [];

        Workbook book = await Workbook.FromPdfAsync(pdf, new PdfToWorkbookOptions { OcrEngine = new FakeEngine(), OnWarning = warnings.Add },
            TestContext.Current.CancellationToken);

        Worksheet sheet = book.Worksheets[0];
        Assert.Empty(sheet.Drawings);
        Assert.Contains(Texts(sheet), t => t.Contains("Scanned", StringComparison.Ordinal));
        Assert.Contains(Cells(sheet), c => c.Value.Kind == CellValueKind.Number && c.Value.Number == 1250);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("scanned", StringComparison.Ordinal));

        Workbook without = await Workbook.FromPdfAsync(pdf, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Single(without.Worksheets[0].Drawings);
    }

    [Fact]
    public void EveryColumnHasACellStartingInIt()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Heading at the margin");
        Paragraph indented = body.AddParagraph("An indented note, alone at its indent");
        indented.Format.LeftIndent = 37;
        Table table = body.AddTable(0, 0);
        table.Style = (TableStyle)document.Styles.AddBuiltIn(BuiltInStyle.TableGrid);
        for (int r = 0; r < 3; r++)
        {
            Row row = table.AddRow();
            Add(row, $"A{r}");
            Add(row, $"B{r}");
            Add(row, $"C{r}");
        }

        using PdfDocument pdf = PdfToWorkbookTests.Pdf(document);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        int columns = Cells(sheet).Max(c => c.Column) + 1;
        for (int column = 0; column < columns; column++)
        {
            Assert.Contains(Cells(sheet), c => c.Column == column && c.Text.Length > 0);
        }
    }

    [Fact]
    public void ASheetPrintsOnItsPagesPaperFromWhereItsTextStarts()
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.PageWidth = 841.9;
        section.PageSetup.PageHeight = 595.3;
        section.PageSetup.Orientation = PageOrientation.Landscape;
        (section.PageSetup.MarginLeft, section.PageSetup.MarginTop) = (90, 60);
        section.Body.AddParagraph("First line of the page");
        section.Body.AddParagraph("Second line");
        using PdfDocument pdf = PdfToWorkbookTests.Pdf(document);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        PageSetup setup = sheet.PageSetup;
        Assert.Equal(9, setup.PaperSize);
        Assert.Equal(PrintOrientation.Landscape, setup.Orientation);
        Assert.True(setup.FitToPage);
        Assert.InRange(setup.LeftMargin * 72, 85, 90);
        Assert.InRange(setup.TopMargin * 72, 55, 64);
    }

    [Fact]
    public void TextTheLayoutLeavesOutGoesIntoCells()
    {
        using PdfDocument created = PdfDocument.Create();
        PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, 595, 842));
        Font font = new(SubstituteFonts.Find("Liberation Sans", new FontStyle(400, 5, FontSlant.Upright))!, 10);
        using (PdfCanvas canvas = new(page))
        using (Raster<Rgba8> strip = Raster.Create<Rgba8>(60, 27, new Rgba8(240, 240, 230, 255)))
        {
            canvas.DrawText("Body text at the top of the page.", new System.Numerics.Vector2(60, 80), font, Ink);
            canvas.DrawImage(strip, new RectF(0, 300, 595, 280));
            canvas.BeginArtifact();
            canvas.DrawText("Recognised words over the picture.", new System.Numerics.Vector2(60, 420), font, Ink);
            canvas.EndTag();
        }

        using PdfDocument pdf = Reopen(created);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        Assert.Contains(Cells(sheet), c => c.Text == "Body text at the top of the page.");
        Assert.Contains(Cells(sheet), c => c.Text == "Recognised words over the picture.");
    }

    [Fact]
    public void EmptyRowsOfARuledGridStay()
    {
        using PdfDocument created = PdfDocument.Create();
        PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, 595, 842));
        Font font = new(SubstituteFonts.Find("Liberation Sans", new FontStyle(400, 5, FontSlant.Upright))!, 10);
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawText("Remarks", new System.Numerics.Vector2(60, 90), font, Ink);
            for (int i = 0; i < 4; i++)
            {
                canvas.DrawLine(new System.Numerics.Vector2(60, 100 + (15 * i)), new System.Numerics.Vector2(400, 100 + (15 * i)), new Stroke(0.5f), Ink);
            }

            foreach (float x in (float[])[60, 200, 400])
            {
                canvas.DrawLine(new System.Numerics.Vector2(x, 100), new System.Numerics.Vector2(x, 145), new Stroke(0.5f), Ink);
            }
        }

        using PdfDocument pdf = Reopen(created);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        int below = Find(sheet, "Remarks").Address.Row;
        List<int> ruled = [.. Enumerable.Range(below + 1, 6).Where(r => Enumerable.Range(0, 3).Any(c => sheet[r, c].Style.Borders.Top.Style != CellBorderStyle.None))];
        Assert.True(ruled.Count >= 3, $"{ruled.Count} ruled rows below the text");
    }

    [Fact]
    public void ANarrowRuledGridKeepsItsColumnsApart()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(0, 0);
        table.Format.Layout = TableLayoutKind.Fixed;
        table.Grid = [30, 4.5, 4.5, 4.5, 20];
        (table.Format.CellMarginLeft, table.Format.CellMarginRight) = (0.5, 0.5);
        Border thin = new(BorderStyle.Single, 0.25);
        (table.Format.BorderTop, table.Format.BorderBottom, table.Format.BorderLeft, table.Format.BorderRight) = (thin, thin, thin, thin);
        (table.Format.BorderInsideHorizontal, table.Format.BorderInsideVertical) = (thin, thin);
        for (int r = 0; r < 3; r++)
        {
            Row row = table.AddRow();
            foreach (string text in (string[])[$"Part {r}", "S", "1", "A", $"Q{r}"])
            {
                row.AddCell().Paragraphs.Single().AddRun(text).Format.Size = 3;
            }
        }

        using PdfDocument pdf = PdfToWorkbookTests.Pdf(document);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        Cell s = Find(sheet, "S");
        Assert.Equal(1.0, sheet[s.Address.Row, s.Address.Column + 1].Value.Number);
        Assert.Equal("A", sheet[s.Address.Row, s.Address.Column + 2].Text);
        Assert.Equal("Q0", sheet[s.Address.Row, s.Address.Column + 3].Text);
    }

    [Fact]
    public void HeaderFooterAndLinkAddressesLeaveOutControlCharacters()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];

        sheet.PageSetup.Header = "&CQuarter\u0018ly";
        sheet.PageSetup.Footer = "&RPage \u0001&P";
        Hyperlink link = sheet.Hyperlinks.Add("A1", "https://example.com/a\u0002b");
        using MemoryStream saved = new();
        book.Save(saved);
        saved.Position = 0;
        Worksheet back = Workbook.Load(saved).Worksheets[0];

        Assert.Equal("&CQuarterly", sheet.PageSetup.Header);
        Assert.Equal("&RPage &P", sheet.PageSetup.Footer);
        Assert.Equal("https://example.com/ab", link.Address);
        Assert.Equal("&CQuarterly", back.PageSetup.Header);
    }

    private static DocumentCell Add(Row row, string text)
    {
        DocumentCell cell = row.AddCell();
        cell.Paragraphs.Single().AddRun(text);
        return cell;
    }

    private static byte[] Scan()
    {
        using PdfDocument created = PdfDocument.Create();
        PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, 595, 842));
        using (PdfCanvas canvas = new(page))
        {
            using Raster<Rgba8> scan = Raster.Create<Rgba8>(60, 80, new Rgba8(240, 240, 230, 255));
            canvas.DrawImage(scan, new RectF(0, 0, 595, 842));
        }

        using MemoryStream saved = new();
        created.Save(saved);
        return saved.ToArray();
    }

    private static PdfDocument Reopen(PdfDocument created)
    {
        MemoryStream saved = new();
        created.Save(saved);
        saved.Position = 0;
        return PdfDocument.Open(saved);
    }

    private static List<Cell> Cells(Worksheet sheet)
    {
        List<Cell> cells = [];
        if (sheet.UsedRange?.Address is not RangeAddress used)
        {
            return cells;
        }

        for (int row = used.First.Row; row <= used.Last.Row; row++)
        {
            for (int column = used.First.Column; column <= used.Last.Column; column++)
            {
                if (!sheet[row, column].IsEmpty)
                {
                    cells.Add(sheet[row, column]);
                }
            }
        }

        return cells;
    }

    private static IEnumerable<string> Texts(Worksheet sheet) => Cells(sheet).Select(c => c.Text);

    private static Cell Find(Worksheet sheet, string text)
    {
        return Cells(sheet).FirstOrDefault(c => c.Text == text) ?? throw new Xunit.Sdk.XunitException($"No cell holds \"{text}\": {string.Join(" | ", Texts(sheet))}");
    }
}
