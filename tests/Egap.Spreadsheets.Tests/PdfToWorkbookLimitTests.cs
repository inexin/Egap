using System.Numerics;

using Egami;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Substitutes;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Spreadsheets.Tests;

/// <summary>PDF pages and documents made into workbooks: values, merges and limits.</summary>
public sealed class PdfToWorkbookLimitTests
{
    private static readonly SolidPaint Ink = new(new RgbaF32(0, 0, 0, 1));

    private static Font Type(float size) => new(SubstituteFonts.Find("Liberation Sans", new FontStyle(400, 5, FontSlant.Upright))!, size);

    [Fact]
    public void ASheetPerTableReadsDatesAndAmountsAsTheOtherLayoutsDo()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(0, 0);
        table.Style = (TableStyle)document.Styles.AddBuiltIn(BuiltInStyle.TableGrid);
        foreach (string[] values in (string[][])[["25/12/2024", "(1,234.50)"], ["03/12/2024", "$1,234.50"]])
        {
            Row row = table.AddRow();
            foreach (string value in values)
            {
                row.AddCell().Paragraphs.Single().AddRun(value);
            }
        }

        using PdfDocument pdf = PdfToWorkbookTests.Pdf(document);

        Worksheet sheet = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { Layout = PdfSheetLayout.SheetPerTable }).Worksheets[0];

        Assert.Equal(new DateTime(2024, 12, 3).ToOADate(), sheet["A2"].Value.Number);
        Assert.Equal(new DateTime(2024, 12, 25).ToOADate(), sheet["A1"].Value.Number);
        Assert.Equal(-1234.5, sheet["B1"].Value.Number);
        Assert.Equal(1234.5, sheet["B2"].Value.Number);
    }

    [Theory]
    [InlineData("4111111111111111234")]
    [InlineData("12345678901234567890")]
    [InlineData("1,234,567,890,123,456,789")]
    [InlineData("$1,234,567,890,123,456.78")]
    public void NumbersOfMoreDigitsThanACellHoldsStayText(string text)
    {
        PdfValues values = PdfValues.For([], System.Globalization.CultureInfo.InvariantCulture, null, null, Workbook.CreateEmpty());
        Assert.Null(values.Read(text));
    }

    [Theory]
    [InlineData("5901234123457", "0")]
    [InlineData("100000000000000000", "0")]
    [InlineData("12345678901", null)]
    public void LongWholeNumbersShowAllTheirDigits(string text, string? format)
    {
        PdfValues values = PdfValues.For([], System.Globalization.CultureInfo.InvariantCulture, null, null, Workbook.CreateEmpty());
        (CellValue value, string? shown) = values.Read(text)!.Value;
        Assert.Equal(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture), value.Number);
        Assert.Equal(format, shown);
    }

    [Theory]
    [InlineData("0.125", "0.250", "0.032")]
    [InlineData("0.125", "1,250", "0.032")]
    public void NumbersStartingWithZeroAreNotGroupedByThousands(string first, string second, string third)
    {
        PdfValues values = PdfValues.For([first, second, third], null, null, null, Workbook.CreateEmpty());
        Assert.Equal(0.125, values.Read(first)!.Value.Value.Number);
        Assert.Equal(0.032, values.Read(third)!.Value.Value.Number);
    }

    [Fact]
    public void AMergedCellStopsBeforeTheTextOfAnother()
    {
        using PdfDocument created = PdfDocument.Create();
        PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, 595, 842));
        Font font = Type(10);
        using (PdfCanvas canvas = new(page))
        {
            foreach ((float x1, float y1, float x2, float y2) in (ReadOnlySpan<(float, float, float, float)>)
                [(60, 100, 400, 100), (60, 160, 400, 160), (60, 100, 60, 160), (400, 100, 400, 160), (230, 130, 400, 130), (230, 130, 230, 160)])
            {
                canvas.DrawLine(new Vector2(x1, y1), new Vector2(x2, y2), new Stroke(0.5f), Ink);
            }

            canvas.DrawText("Sender address", new Vector2(70, 118), font, Ink);
            canvas.DrawText("Invoice 17", new Vector2(240, 148), font, Ink);
        }

        using PdfDocument pdf = Reopen(created);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        CellAddress invoice = Assert.Single(sheet.FindAll("Invoice 17")).Address;
        Assert.DoesNotContain(sheet.MergedCells, merge => merge.Contains(invoice) && merge.First != invoice);
    }

    [Fact]
    public void FillsOverVeryManyRowsAndColumnsStyleALimitedNumberOfCells()
    {
        const int Count = 1150;
        const float Size = (Count * 12) + 100;
        using PdfDocument created = PdfDocument.Create();
        PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, Size, Size));
        Font font = Type(4);
        using (PdfCanvas canvas = new(page))
        {
            canvas.FillRect(new RectF(20, 20, Size * 0.93f, Size * 0.93f), new SolidPaint(new RgbaF32(0.8f, 0.8f, 0.8f, 1)));
            for (int i = 0; i < Count; i++)
            {
                canvas.DrawText("a", new Vector2(40, 40 + (12 * i)), font, Ink);
                canvas.DrawText("b", new Vector2(40 + (12 * i), 40), font, Ink);
                canvas.DrawText("c", new Vector2(40 + (12 * i), 48), font, Ink);
            }
        }

        using PdfDocument pdf = Reopen(created);
        List<ConversionWarning> warnings = [];

        Worksheet sheet = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { OnWarning = warnings.Add }).Worksheets[0];

        Assert.Contains(warnings, w => w.Message.Contains("too many cells", StringComparison.Ordinal));
        Assert.InRange(sheet.Cells.Count, 1, 1_010_000);
    }

    [Fact]
    public void CellsDrawnOneByOneKeepTheirBordersOnALongPage()
    {
        // Each cell is a rectangle of its own, as many report writers draw tables.
        const int Rows = 1200;
        const int Columns = 6;
        const float Height = (Rows * 11) + 40;
        using PdfDocument created = PdfDocument.Create();
        PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, 400, Height));
        Font font = Type(8);
        using (PdfCanvas canvas = new(page))
        {
            for (int row = 0; row < Rows; row++)
            {
                for (int column = 0; column < Columns; column++)
                {
                    canvas.StrokeRect(new RectF(20 + (column * 60), 20 + (row * 11), 60, 11), new Stroke(0.5f), Ink);
                }

                canvas.DrawText("item", new Vector2(24, 29 + (row * 11)), font, Ink);
                canvas.DrawText("12", new Vector2(324, 29 + (row * 11)), font, Ink);
            }
        }

        using PdfDocument pdf = Reopen(created);
        List<ConversionWarning> warnings = [];

        Worksheet sheet = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { OnWarning = warnings.Add }).Worksheets[0];

        Assert.DoesNotContain(warnings, w => w.Message.Contains("too many cells", StringComparison.Ordinal));
        CellAddress last = sheet.UsedRange!.Value.Address.Last;
        Assert.NotEqual(CellBorderStyle.None, sheet[last.Row, 0].Style.Borders.Left.Style);
    }

    [Fact]
    public void TextInAContentControlInATableCellIsKept()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(0, 0);
        Egap.Documents.Cell cell = table.AddRow().AddCell();
        ContentControl control = new(document);
        control.Blocks.Add(new Paragraph(document));
        ((Paragraph)control.Blocks[0]).AddRun("Ola Hansen");
        cell.Blocks.Insert(0, control);

        Assert.Equal("Ola Hansen", Workbook.FromTables(document).Worksheets[0]["A1"].Text);
    }

    [Fact]
    public void ADoclingCellAtANegativeOffsetIsReadAtTheTablesStart()
    {
        const string Json = """{"schema_name":"DoclingDocument","body":{"children":[{"$ref":"#/tables/0"}]},"texts":[],"tables":[{"self_ref":"#/tables/0","data":{"num_rows":1,"num_cols":1,"table_cells":[{"start_row_offset_idx":-1,"end_row_offset_idx":0,"start_col_offset_idx":-1,"end_col_offset_idx":0,"text":"c"}]}}],"groups":[],"pictures":[],"pages":{"1":{"page_no":1,"size":{"width":612,"height":792}}}}""";

        Workbook book = Workbook.FromTables(DoclingJson.Read(Json));

        Assert.Equal("c", book.Worksheets[0]["A1"].Text);
    }

    [Fact]
    public void SheetsOfADocumentShareOneLimitOfTableCells()
    {
        Workbook book = Workbook.Create();
        book.Worksheets.Add("Second");
        foreach (Worksheet sheet in book.Worksheets)
        {
            for (int i = 0; i < 10; i++)
            {
                sheet[i, i].Value = i;
            }
        }

        Document document = WorkbookDocument.Build(book, sheetHeadings: false, out IReadOnlyList<ConversionWarning> warnings, maxTotalCells: 40);

        Assert.InRange(document.Sections.SelectMany(s => s.Body.Descendants<Egap.Documents.Cell>()).Count(), 1, 60);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.TableSimplified);
    }

    private static PdfDocument Reopen(PdfDocument created)
    {
        MemoryStream saved = new();
        created.Save(saved);
        saved.Position = 0;
        return PdfDocument.Open(saved);
    }
}
