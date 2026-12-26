using System.Globalization;

using Egap.Documents;
using Egap.Documents.Pdf;

using DocumentHyperlink = Egap.Documents.Hyperlink;

namespace Egap.Spreadsheets.Tests;

/// <summary>What the bridges keep of a value, a table and a sheet: values as written, rows' places, merges, breaks and links.</summary>
public sealed class BridgeValueTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("egap-bridge-values").FullName;

    public BridgeValueTests()
    {
        SpreadsheetFormat.Register();
    }

    public void Dispose()
    {
        Directory.Delete(folder, recursive: true);
    }

    private static string Shown(string written)
    {
        Workbook book = Workbook.Create();
        PdfValues values = PdfValues.For([], CultureInfo.InvariantCulture, null, null, book);
        (CellValue value, string? format) = Assert.NotNull(values.Read(written));
        Cell cell = book.Worksheets[0]["A1"];
        book.Worksheets[0].Cells.SetValue(0, 0, value.Number);
        cell.NumberFormat = format ?? "General";
        return cell.Text;
    }

    [Theory]
    [InlineData("99.999%")]
    [InlineData("0.125%")]
    [InlineData("12.5%")]
    [InlineData("12%")]
    [InlineData("12.50%")]
    [InlineData("1,234.5%")]
    [InlineData("-12.5%")]
    [InlineData("+472212")]
    [InlineData("+12.5")]
    [InlineData("+1,234.50")]
    [InlineData("+5%")]
    [InlineData("+0")]
    [InlineData("+5 kr")]
    [InlineData("$+5.00")]
    [InlineData("-$1,234.50")]
    [InlineData("-€5.00")]
    public void ANumberFromAPdfShowsAsItWasWritten(string written)
    {
        Assert.Equal(written, Shown(written));
    }

    [Theory]
    [InlineData("+4722123456")]
    [InlineData("+4722123")]
    [InlineData(" +123456789012 ")]
    public void APlusAndSevenOrMoreDigitsStaysText(string written)
    {
        PdfValues values = PdfValues.For([], CultureInfo.InvariantCulture, null, null, Workbook.CreateEmpty());

        Assert.Null(values.Read(written));
    }

    [Fact]
    public void APhoneNumberInATableOfAPdfStaysText()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(0, 0);
        foreach ((string name, string phone) in new[] { ("Name", "Phone"), ("Ann", "+4722123456"), ("Ola", "+4798765432") })
        {
            Row row = table.AddRow();
            row.AddCell().AddParagraph(name);
            row.AddCell().AddParagraph(phone);
        }

        using MemoryStream stream = new();
        document.SaveAsPdf(stream);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(stream.ToArray());

        Workbook imported = Workbook.FromTables(pdf);
        Workbook pages = Workbook.FromPdf(pdf);

        Assert.Equal("+4722123456", imported.Worksheets[0]["B4"].Value.Text);
        Assert.Equal("+4722123456", pages.Worksheets[0]["B4"].Value.Text);
    }

    [Fact]
    public void AMinusBeforeTheCurrencyMakesTheAmountNegative()
    {
        PdfValues values = PdfValues.For([], CultureInfo.InvariantCulture, null, null, Workbook.CreateEmpty());

        Assert.Equal(-1234.5, Assert.NotNull(values.Read("-$1,234.50")).Value.Number);
        Assert.Equal(-5, Assert.NotNull(values.Read("\u2212€5.00")).Value.Number);
        Assert.Null(values.Read("-$-5.00"));
        Assert.Null(values.Read("-5 kr 3"));
    }

    [Fact]
    public void ACurrencyCodeWithAYearsLetterIsNoDate()
    {
        PdfValues values = PdfValues.For([], CultureInfo.InvariantCulture, null, null, Workbook.CreateEmpty());

        Assert.Null(values.Read("JPY 5000 10:06"));
        Assert.Equal("mm-dd-yy hh:mm", Assert.NotNull(values.Read("12/20/2001 10:06")).Format);
    }

    [Theory]
    [InlineData("people.tsv", "Name, first\tAmount\nHansen, Ola\t12\n")]
    [InlineData("people.tab", "Name, first, last\tAmount\nHansen, Ola\t12\n")]
    public void ATabSeparatedFileLoadsAsADocumentSplitAtItsTabs(string name, string text)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, text);

        Table table = Assert.Single(Document.Load(path).Sections[0].Body.Tables);

        Assert.Equal(2, table.Rows[0].Cells.Count);
        Assert.Equal("Hansen, Ola", table.Rows[1].Cells[0].GetText().TrimEnd());
        Assert.Equal("12", table.Rows[1].Cells[1].GetText().TrimEnd());
    }

    [Fact]
    public void ARowThatStartsSomeColumnsInKeepsItsCellsUnderTheirColumns()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(0, 0);
        foreach (string[] texts in (string[][])[["a", "b", "c"], ["d", "e"], ["f", "g"]])
        {
            Row row = table.AddRow();
            foreach (string text in texts)
            {
                row.AddCell().Paragraphs.Single().AddRun(text);
            }
        }

        table.Rows[1].Format.GridBefore = 1;
        table.Rows[2].Format.GridBefore = 1;
        table.Rows[1].Cells[1].Format.VerticalMerge = VerticalMerge.Restart;
        table.Rows[2].Cells[1].Format.VerticalMerge = VerticalMerge.Continue;

        Worksheet sheet = Workbook.FromTables(document).Worksheets[0];

        Assert.Equal("d", sheet["B2"].Text);
        Assert.Equal("e", sheet["C2"].Text);
        Assert.Equal("", sheet["A2"].Text);
        Assert.Equal(RangeAddress.Parse("C2:C3"), Assert.Single(sheet.MergedCells));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManySpannedCellsMergeInTimeThatGrowsWithTheirNumber()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(0, 0);
        for (int i = 0; i < 100_000; i++)
        {
            table.AddRow().AddCell().Format.GridSpan = 2;
        }

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Worksheet sheet = Workbook.FromTables(document).Worksheets[0];

        Assert.Equal(100_000, sheet.MergedCells.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Merging took {watch.Elapsed}.");
    }

    [Fact]
    public void ALineBreakInACellIsABreakInTheDocument()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = "Storgata 1\n0155 Oslo";
        sheet["B1"].Value = "Bold\r\n\r\ntitle";
        sheet["B1"].Style = CellStyle.Default with { Font = CellFont.Default with { Bold = true } };
        sheet["C1"].Value = "first\nsecond";
        sheet.Hyperlinks.Add("C1", "https://example.com/");

        Document document = book.ToDocument();

        Row row = Assert.Single(Assert.Single(document.Sections[0].Body.Tables).Rows);
        Paragraph address = row.Cells[0].Paragraphs.Single();
        Assert.Equal(["Storgata 1", "0155 Oslo"], address.Runs.Select(run => run.Text));
        Assert.Single(address.Inlines.OfType<Break>());
        Paragraph title = row.Cells[1].Paragraphs.Single();
        Assert.Equal(2, title.Inlines.OfType<Break>().Count());
        Assert.All(title.Runs, run => Assert.True(run.Format.Bold));
        Paragraph link = row.Cells[2].Paragraphs.Single();
        Assert.Equal(2, link.Inlines.OfType<DocumentHyperlink>().Count());
        Assert.Single(link.Inlines.OfType<Break>());
        Assert.All(address.Runs.Concat(title.Runs), run => Assert.DoesNotContain('\n', run.Text));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AMergedCellsTextShowsWhileAnyOfItsRowsAndColumnsDoes(bool hideColumn, bool hideRow)
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = "Annual report";
        sheet.MergedCells.Add(RangeAddress.Parse("A1:C2"));
        sheet["B3"].Value = "x";
        sheet["C3"].Value = "y";
        sheet.Columns[0].Hidden = hideColumn;
        sheet.Rows[0].Hidden = hideRow;

        Document document = book.ToDocument();

        Table table = Assert.Single(document.Sections[0].Body.Tables);
        Assert.Contains("Annual report", table.Rows[0].Cells[0].GetText());
        Assert.Equal(hideColumn ? 2 : 3, table.Rows[0].Cells[0].Format.GridSpan);
    }

    [Fact]
    public void AMergedRangeThatIsAllHiddenStaysOut()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = "gone";
        sheet.MergedCells.Add(RangeAddress.Parse("A1:B1"));
        sheet["A2"].Value = "kept";
        sheet.Rows[0].Hidden = true;

        Document document = book.ToDocument();

        Assert.DoesNotContain("gone", document.GetText());
    }

    [Fact]
    public void AWebLinkKeepsItsPlaceInThePageAndALinkIntoTheWorkbookIsReported()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = "guide";
        sheet["B1"].Value = "below";
        sheet.Hyperlinks.Add("A1", "https://example.com/guide").Location = "install";
        sheet.Hyperlinks.AddLocation("B1", "Sheet1!A5");

        Document document = book.ToDocument(out IReadOnlyList<ConversionWarning> warnings);

        Row row = Assert.Single(Assert.Single(document.Sections[0].Body.Tables).Rows);
        Assert.Equal("https://example.com/guide#install", Assert.Single(row.Cells[0].Paragraphs.Single().Inlines.OfType<DocumentHyperlink>()).Address);
        Assert.Contains(warnings, warning => warning.Kind == ConversionWarningKind.FormattingDropped && warning.Message.Contains("places in the workbook", StringComparison.Ordinal));
    }
}
