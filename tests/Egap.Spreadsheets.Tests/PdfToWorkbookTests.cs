using System.Globalization;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

using DocumentCell = Egap.Documents.Cell;

namespace Egap.Spreadsheets.Tests;

/// <summary>Workbook.FromPdf: pages laid out on sheets with their tables, text, values, styles, links, headers and footers.</summary>
public sealed class PdfToWorkbookTests
{
    private static readonly PdfExportOptions Portable = new() { Layout = new Egap.Documents.Layout.LayoutOptions { Fonts = Egap.Documents.Layout.FontSettings.Portable } };

    /// <summary>The document as a PDF read back from its bytes, as a converter meets it.</summary>
    internal static PdfDocument Pdf(Document document)
    {
        using PdfDocument made = document.ToPdf(Portable);
        MemoryStream bytes = new();
        made.Save(bytes);
        bytes.Position = 0;
        return PdfDocument.Open(bytes);
    }

    [Fact]
    public void EachPageIsASheetWithItsTextAndItsTable()
    {
        using PdfDocument pdf = Pdf(Report());

        Workbook book = Workbook.FromPdf(pdf);

        Worksheet sheet = Assert.Single(book.Worksheets);
        Assert.Equal("Page 1", sheet.Name);
        Assert.Equal("Quarterly report", Find(sheet, "Quarterly report").Text);
        Cell item = Find(sheet, "Item");
        Assert.True(item.Style.Font.Bold);
        Cell amount = sheet[item.Row, item.Column + 1];
        Assert.Equal("Amount", amount.Text);

        // The body rows under the header, one sheet row each, with values read from the text.
        Assert.Equal("Rent", sheet[item.Row + 1, item.Column].Text);
        Assert.Equal(1234.5, sheet[item.Row + 1, item.Column + 1].Value.Number);
        Assert.Equal("#,##0.00", sheet[item.Row + 1, item.Column + 1].NumberFormat);
        Assert.Equal(-12d, sheet[item.Row + 2, item.Column + 1].Value.Number);
        Assert.Equal(5d, sheet[item.Row + 3, item.Column + 1].Value.Number);
        Assert.Contains("$", sheet[item.Row + 3, item.Column + 1].NumberFormat, StringComparison.Ordinal);
        Assert.Equal(0.12, sheet[item.Row + 4, item.Column + 1].Value.Number, 6);
        Assert.Equal(new DateTime(2024, 3, 15), DateTime.FromOADate(sheet[item.Row + 5, item.Column + 1].Value.Number));

        // Text after the table is on a row below it; the rows and columns take the page's measures.
        Cell after = Find(sheet, "Prepared by the finance team.");
        Assert.True(after.Row > item.Row + 5);
        Assert.NotNull(sheet.Rows[item.Row].Height);
        Assert.NotNull(sheet.Columns[item.Column].Width);
    }

    [Fact]
    public void ASpanIsMergedAndAHeaderCellKeepsItsFont()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Table table = Grid(body);
        Row top = table.AddRow();
        top.Format.IsHeader = true;
        Cell2(top, "Region", "Sales");
        Row merged = table.AddRow();
        DocumentCellOf(merged, "Both columns").Format.GridSpan = 2;
        Row plain = table.AddRow();
        Cell2(plain, "North", "100");
        using PdfDocument pdf = Pdf(document);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        Cell both = Find(sheet, "Both columns");
        RangeAddress range = Assert.Single(sheet.MergedCells, m => m.First.Row == both.Row);
        Assert.Equal((both.Column, both.Column + 1), (range.First.Column, range.Last.Column));
        Assert.Equal(100d, sheet[both.Row + 1, both.Column + 1].Value.Number);
    }

    [Fact]
    public void OneSheetStacksThePagesAndJoinsATableWithoutItsRepeatedHeader()
    {
        using PdfDocument pdf = Pdf(LongTable());
        Assert.True(pdf.Pages.Count > 1);

        Workbook book = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { Layout = PdfSheetLayout.OneSheet });

        Worksheet sheet = Assert.Single(book.Worksheets);
        Assert.Equal("Document", sheet.Name);
        Cell header = Find(sheet, "Item");
        Assert.Equal(1, Cells(sheet).Count(c => c.Text == "Item"));
        for (int i = 0; i < 120; i++)
        {
            Assert.Equal($"Line {i}", sheet[header.Row + 1 + i, header.Column].Text);
            Assert.Equal(i * 10d, sheet[header.Row + 1 + i, header.Column + 1].Value.Number);
        }
    }

    [Fact]
    public void ASheetPerPageRepeatsNothingAndASheetPerTableIsFromTables()
    {
        using PdfDocument pdf = Pdf(LongTable());

        Workbook pages = Workbook.FromPdf(pdf);
        Workbook tables = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { Layout = PdfSheetLayout.SheetPerTable });
        Workbook old = Workbook.FromTables(pdf);

        Assert.Equal(Enumerable.Range(1, pdf.Pages.Count).Select(i => $"Page {i}"), pages.Worksheets.Select(s => s.Name));
        Assert.Equal(old.Worksheets.Select(s => s.Name), tables.Worksheets.Select(s => s.Name));
        Assert.Equal(Cells(old.Worksheets[0]).Select(c => (c.Row, c.Column, c.Text)), Cells(tables.Worksheets[0]).Select(c => (c.Row, c.Column, c.Text)));
    }

    [Fact]
    public void PagesChooseWhichPagesAreRead()
    {
        using PdfDocument pdf = Pdf(LongTable());

        Workbook book = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { Pages = PdfPageRange.Parse("2") });

        Worksheet sheet = Assert.Single(book.Worksheets);
        Assert.Equal("Page 2", sheet.Name);
        Assert.DoesNotContain(Cells(sheet), c => c.Text == "Line 0");
    }

    [Theory]
    [InlineData(PdfSheetLayout.SheetPerPage)]
    [InlineData(PdfSheetLayout.OneSheet)]
    [InlineData(PdfSheetLayout.SheetPerTable)]
    public void APageNamedTwiceIsReadOnceWhereItFirstComes(PdfSheetLayout layout)
    {
        using PdfDocument pdf = Pdf(LongTable());

        Workbook twice = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { Layout = layout, Pages = PdfPageRange.Parse("1,1") });
        Workbook order = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { Layout = layout, Pages = PdfPageRange.Parse("2,1,2") });

        if (layout == PdfSheetLayout.SheetPerPage)
        {
            Assert.Equal("Page 1", Assert.Single(twice.Worksheets).Name);
            Assert.Equal(["Page 2", "Page 1"], order.Worksheets.Select(s => s.Name));
        }
        else
        {
            Assert.Single(twice.Worksheets);
            Assert.Equal(1, Cells(twice.Worksheets[0]).Count(c => c.Text == "Line 0"));
        }
    }

    [Fact]
    public void RightAlignedFiguresKeptAsTextStayRightAligned()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        foreach ((string name, string value) in new[] { ("Revenue", "12,500.00"), ("Costs", "3,200.50") })
        {
            Paragraph line = body.AddParagraph();
            line.Format.TabStops = [new TabStop(300, TabAlignment.Right)];
            line.AddRun(name);
            line.AddTab();
            line.AddRun(value);
        }

        using PdfDocument pdf = Pdf(document);

        Worksheet sheet = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { DetectTypes = false }).Worksheets[0];

        Cell figure = Find(sheet, "12,500.00");
        Assert.Equal(CellValueKind.Text, figure.Value.Kind);
        Assert.Equal(CellHorizontalAlignment.Right, figure.Style.Alignment.Horizontal);
        Assert.Equal(CellHorizontalAlignment.General, Find(sheet, "Revenue").Style.Alignment.Horizontal);
    }

    [Fact]
    public void AmountsSetWithRightTabsGetAColumnOfTheirOwn()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        foreach ((string name, string value) in new[] { ("Revenue", "12,500.00"), ("Costs", "(3,200.50)"), ("Profit before tax", "9,299.50") })
        {
            Paragraph line = body.AddParagraph();
            line.Format.TabStops = [new TabStop(300, TabAlignment.Right)];
            line.AddRun(name);
            line.AddTab();
            line.AddRun(value);
        }

        using PdfDocument pdf = Pdf(document);

        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];

        Cell revenue = Find(sheet, "Revenue");
        Cell number = Cells(sheet).Single(c => c.Row == revenue.Row && c.Column != revenue.Column);
        Assert.Equal(12500d, number.Value.Number);
        Assert.Equal(-3200.5, sheet[revenue.Row + 1, number.Column].Value.Number);
        Assert.Equal("#,##0.00;(#,##0.00)", sheet[revenue.Row + 1, number.Column].NumberFormat);
        Assert.Equal(9299.5, sheet[revenue.Row + 2, number.Column].Value.Number);
        Assert.Equal("Profit before tax", sheet[revenue.Row + 2, revenue.Column].Text);
    }

    [Fact]
    public void RunningHeadersAndFootersAndLinksCarryOver()
    {
        Document document = new();
        Section section = document.AddSection();
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("Acme Ltd annual figures");
        Paragraph footer = section.HeadersFooters.GetOrAdd(HeaderFooterKind.FooterPrimary).AddParagraph("Page ");
        footer.AddField(FieldKind.Page);
        for (int i = 0; i < 90; i++)
        {
            section.Body.AddParagraph($"Paragraph {i} of the figures, with enough words to fill a line.");
        }

        section.Body.AddParagraph("See ").AddHyperlink("the website", "https://example.com/figures");
        using PdfDocument pdf = Pdf(document);
        Assert.True(pdf.Pages.Count > 1);

        Workbook book = Workbook.FromPdf(pdf);

        Worksheet first = book.Worksheets[0];
        Assert.Contains("Acme Ltd annual figures", first.PageSetup.Header, StringComparison.Ordinal);
        Assert.Matches("""^&[LCR]&"[^"]+,Regular"&\d+Acme""", first.PageSetup.Header);
        Assert.Contains("&P", first.PageSetup.Footer, StringComparison.Ordinal);
        Assert.DoesNotContain(Cells(first), c => c.Text.Contains("Acme", StringComparison.Ordinal));
        Worksheet last = book.Worksheets[^1];
        Hyperlink link = Assert.Single(last.Hyperlinks);
        Assert.Equal("https://example.com/figures", link.Address);
    }

    [Fact]
    public void CellsTakeTheFontOfTheirText()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        Run run = paragraph.AddRun("Warning in red");
        run.Format.Bold = true;
        run.Format.Italic = true;
        run.Format.Size = 16;
        run.Format.Color = DocumentColor.FromRgb(new Egami.Pixels.Rgba8(200, 0, 0, 255));
        run.Format.FontName = "Liberation Sans";
        using PdfDocument pdf = Pdf(document);

        Cell cell = Find(Workbook.FromPdf(pdf).Worksheets[0], "Warning in red");

        CellFont font = cell.Style.Font;
        Assert.True(font.Bold);
        Assert.True(font.Italic);
        Assert.Equal(16, font.Size);
        Assert.Equal(CellColor.FromRgb(200, 0, 0), font.Color);
        Assert.Equal("Liberation Sans", font.Name);
    }

    [Fact]
    public void WithoutDetectTypesEveryCellIsText()
    {
        using PdfDocument pdf = Pdf(Report());

        Worksheet sheet = Workbook.FromPdf(pdf, new PdfToWorkbookOptions { DetectTypes = false }).Worksheets[0];

        Assert.All(Cells(sheet), c => Assert.Equal(CellValueKind.Text, c.ValueKind));
        Assert.Contains(Cells(sheet), c => c.Text == "1,234.50");
    }

    [Theory]
    [InlineData(new[] { "1.234,56", "12,5", "3.000.000" }, ",", ".")]
    [InlineData(new[] { "1,234.56", "12.5", "3,000,000" }, ".", ",")]
    [InlineData(new[] { "1 234,56", "12,50" }, ",", " ")]
    [InlineData(new string[0], ".", ",")]
    public void SeparatorsAreGuessedFromTheDocument(string[] texts, string decimalMark, string group)
    {
        PdfValues.Guess guess = PdfValues.Guess.From(texts);

        Assert.Equal((decimalMark, group), (guess.Decimal, guess.Group));
    }

    [Fact]
    public void GuessedSeparatorsAndDayFirstDatesAreRead()
    {
        Workbook book = Workbook.CreateEmpty();
        PdfValues values = PdfValues.For(["1.234,56", "31.12.2024", "12,5 %"], null, null, null, book);

        Assert.Equal(1234.56, values.Read("1.234,56")!.Value.Value.Number);
        Assert.Equal(new DateTime(2024, 12, 31), DateTime.FromOADate(values.Read("31.12.2024")!.Value.Value.Number));
        Assert.Equal(new DateTime(2024, 2, 1), DateTime.FromOADate(values.Read("1.2.2024")!.Value.Value.Number));
        Assert.Equal(-1500d, values.Read("1.500,00-")!.Value.Value.Number);
        (CellValue kroner, string? format) = values.Read("1.500,00 kr")!.Value;
        Assert.Equal(1500d, kroner.Number);
        Assert.Equal("#,##0.00 \"kr\"", format);
        Assert.Null(values.Read("Total"));
        Assert.Null(values.Read("(note)"));
    }

    [Fact]
    public void ACultureOrSeparatorsGivenWin()
    {
        Workbook book = Workbook.CreateEmpty();

        PdfValues german = PdfValues.For(["1,234.56"], CultureInfo.GetCultureInfo("de-DE"), null, null, book);
        PdfValues forced = PdfValues.For(["1,234.56"], null, ",", ".", book);

        Assert.Equal(1234.56, german.Read("1.234,56")!.Value.Value.Number);
        Assert.Equal(1234.56, forced.Read("1.234,56")!.Value.Value.Number);
        Assert.Null(forced.Read("1,234.56"));
    }

    [Theory]
    [InlineData("05-mar-08", "nb-NO", 2008, 3, 5, "dd-mmm-yy")]
    [InlineData("5. mars 2008", "nb-NO", 2008, 3, 5, "d. mmmm yyyy")]
    [InlineData("desember 6, 2001", "nb-NO", 2001, 12, 6, "mmmm d, yyyy")]
    [InlineData("March 5, 2008", "en-US", 2008, 3, 5, "mmmm d, yyyy")]
    [InlineData("1-Sep-01", "en-US", 2001, 9, 1, "d-mmm-yy")]
    [InlineData("Mar-08", "en-US", 2008, 3, 1, "mmm-yy")]
    public void DatesWithMonthNamesAreDates(string text, string culture, int year, int month, int day, string format)
    {
        PdfValues values = PdfValues.For([], CultureInfo.GetCultureInfo(culture), null, null, Workbook.CreateEmpty());

        (CellValue value, string? code) = values.Read(text)!.Value;

        Assert.Equal(new DateTime(year, month, day), DateTime.FromOADate(value.Number));
        Assert.Equal(format, code);
        Assert.Null(values.Read("Cal 03"));
        Assert.Null(values.Read("Page 12"));
    }

    [Theory]
    [InlineData("March 5, 0000")]
    [InlineData("March 5, 1899")]
    [InlineData("5-Mar-0000")]
    [InlineData("March \u0665, \u0662\u0660\u0660\u0668")]
    [InlineData("\u0665-Mar-\u0660\u0668")]
    [InlineData("Mar-\u0660\u0668")]
    [InlineData("\u0661\u0660:\u0660\u0666")]
    [InlineData("\u0661\u0662.\u0660\u0663.\u0662\u0660\u0660\u0668")]
    [InlineData("\u0661,\u0662\u0663\u0664.\u0665\u0666")]
    public void DatesOutOfRangeAndOtherDigitsStayText(string text)
    {
        PdfValues values = PdfValues.For([text], CultureInfo.GetCultureInfo("en-US"), null, null, Workbook.CreateEmpty());
        PdfValues guessed = PdfValues.For([text, text], null, null, null, Workbook.CreateEmpty());

        Assert.Null(values.Read(text));
        Assert.Null(guessed.Read(text));
    }

    [Fact]
    public void DateTimesLeadingZerosAndDashesAmongNumbersAreValues()
    {
        PdfValues values = PdfValues.For([], CultureInfo.GetCultureInfo("nb-NO"), null, null, Workbook.CreateEmpty());

        (CellValue stamp, string? code) = values.Read("20.12.2001 10:06")!.Value;
        Assert.Equal(new DateTime(2001, 12, 20, 10, 6, 0), DateTime.FromOADate(stamp.Number));
        Assert.EndsWith(" hh:mm", code);
        Assert.Equal((1d, "00"), (values.Read("01")!.Value.Value.Number, values.Read("01")!.Value.Format));
        Assert.Null(values.Read("0123456"));

        Document document = new();
        Table table = document.AddSection().Body.AddTable(0, 0);
        foreach ((string name, string amount) in ((string, string)[])[("Rent", "1200"), ("Fees", "-"), ("Notes", "n/a")])
        {
            Row row = table.AddRow();
            row.AddCell().Paragraphs.Single().AddRun(name);
            row.AddCell().Paragraphs.Single().AddRun(amount);
        }

        using PdfDocument pdf = Pdf(document);
        Worksheet sheet = Workbook.FromPdf(pdf).Worksheets[0];
        Cell fees = Cells(sheet).Single(c => c.Text == "Fees");
        Cell zero = sheet[fees.Row, fees.Column + 1];
        Assert.Equal(CellValueKind.Number, zero.Value.Kind);
        Assert.Equal(0, zero.Value.Number);
        Assert.Equal("-", zero.Text);
    }

    [Theory]
    [InlineData("nb-NO")]
    [InlineData("fr-FR")]
    public void ACultureGroupingWithNoBreakSpacesReadsThemAndPlainOnes(string name)
    {
        PdfValues values = PdfValues.For([], CultureInfo.GetCultureInfo(name), null, null, Workbook.CreateEmpty());

        Assert.Equal(2987d, values.Read("2\u00A0987")!.Value.Value.Number);
        Assert.Equal(22619.5, values.Read("22\u202F619,5")!.Value.Value.Number);
        Assert.Equal(1034d, values.Read("1 034")!.Value.Value.Number);
        Assert.Equal("0.00", values.Read("2,50")!.Value.Format);
        Assert.Equal("#,##0.0", values.Read("1 034,0")!.Value.Format);
        Assert.Null(values.Read("12")!.Value.Format);
    }

    [Fact]
    public void FromPdfReadsAPathOrAStream()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egap-frompdf-{Guid.NewGuid():N}.pdf");
        try
        {
            using (PdfDocument pdf = Report().ToPdf(Portable))
            {
                pdf.Save(path);
            }

            Workbook fromPath = Workbook.FromPdf(path);
            using FileStream stream = File.OpenRead(path);
            Workbook fromStream = Workbook.FromPdf(stream);

            Assert.True(stream.CanRead);
            Assert.Equal(Cells(fromPath.Worksheets[0]).Select(c => c.Text), Cells(fromStream.Worksheets[0]).Select(c => c.Text));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Document Report()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Run title = body.AddParagraph().AddRun("Quarterly report");
        title.Format.Bold = true;
        title.Format.Size = 18;
        Table table = Grid(body);
        Row header = table.AddRow();
        header.Format.IsHeader = true;
        Cell2(header, "Item", "Amount");
        foreach ((string name, string value) in new[] { ("Rent", "1,234.50"), ("Refund", "(12.00)"), ("Fee", "$5.00"), ("Rate", "12%"), ("Due", "2024-03-15") })
        {
            Cell2(table.AddRow(), name, value);
        }

        foreach (DocumentCell cell in header.Cells)
        {
            foreach (Run run in cell.Paragraphs.SelectMany(p => p.Runs))
            {
                run.Format.Bold = true;
            }
        }

        body.AddParagraph("Prepared by the finance team.");
        return document;
    }

    private static Document LongTable()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Report");
        Table table = Grid(body);
        Row header = table.AddRow();
        header.Format.IsHeader = true;
        Cell2(header, "Item", "Amount");
        for (int i = 0; i < 120; i++)
        {
            Cell2(table.AddRow(), $"Line {i}", (i * 10).ToString(CultureInfo.InvariantCulture));
        }

        return document;
    }

    private static Table Grid(Body body)
    {
        Table table = body.AddTable(0, 0);
        table.Style = (TableStyle)body.Document.Styles.AddBuiltIn(BuiltInStyle.TableGrid);
        return table;
    }

    private static void Cell2(Row row, string first, string second)
    {
        DocumentCellOf(row, first);
        DocumentCellOf(row, second);
    }

    private static DocumentCell DocumentCellOf(Row row, string text)
    {
        DocumentCell cell = row.AddCell();
        cell.Paragraphs.Single().AddRun(text);
        return cell;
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

    private static Cell Find(Worksheet sheet, string text)
    {
        return Cells(sheet).FirstOrDefault(c => c.Text == text) ?? throw new Xunit.Sdk.XunitException($"No cell holds \"{text}\": {string.Join(" | ", Cells(sheet).Select(c => c.Text))}");
    }
}
