using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Spreadsheets.Ods;

namespace Egap.Spreadsheets.Tests;

/// <summary>
/// What loading and saving OpenDocument spreadsheets is held to: how deep rows and columns may nest, how many rows and
/// formulas repeats may make, how long a number format and how large a count may be, and large ranges and long formulas
/// taking time and memory in proportion to the file.
/// </summary>
public sealed class OdsLimitTests
{
    private static readonly XNamespace TableNs = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace NumberNs = "urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0";

    private static string Flat(string tables, string styles = "") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0"
          xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
          xmlns:number="urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0"
          office:version="1.3" office:mimetype="application/vnd.oasis.opendocument.spreadsheet">
          <office:styles>{styles}</office:styles>
          <office:body><office:spreadsheet>{tables}</office:spreadsheet></office:body>
        </office:document>
        """;

    private static string Table(string name, string content) => $"<table:table table:name=\"{name}\">{content}</table:table>";

    private static string Row(string cells, string attributes = "") => $"<table:table-row {attributes}>{cells}</table:table-row>";

    private const string One = "<table:table-cell office:value-type=\"float\" office:value=\"1\"/>";

    private static Workbook Load(string flat) => Workbook.Load(new MemoryStream(Encoding.UTF8.GetBytes(flat)));

    private static Workbook LoadWithRepeats(string flat, long repeats)
    {
        Workbook book = Workbook.CreateEmpty();
        OdsReader.Read(book, Encoding.UTF8.GetBytes(flat), new DocumentLimits(), maxRepeats: repeats);
        return book;
    }

    /// <summary>Fails when the action takes longer than the time given, without waiting for it to end.</summary>
    private static async Task<T> Within<T>(int seconds, Func<T> action) =>
        await Task.Run(action, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(seconds), TestContext.Current.CancellationToken);

    private static XDocument SavedFlat(Workbook book)
    {
        MemoryStream saved = new();
        book.Save(saved, new WorkbookSaveOptions { Format = WorkbookFormat.Fods });
        saved.Position = 0;
        return XDocument.Load(saved);
    }

    private static Workbook Reloaded(Workbook book, WorkbookFormat format = WorkbookFormat.Ods)
    {
        MemoryStream saved = new();
        book.Save(saved, new WorkbookSaveOptions { Format = format });
        saved.Position = 0;
        return Workbook.Load(saved);
    }

    // ----- Nesting -----

    [Theory]
    [InlineData("table-row-group")]
    [InlineData("table-header-rows")]
    [InlineData("table-column-group")]
    [InlineData("table-header-columns")]
    public void RefusesRowsOrColumnsNestedPastTheDepthLimit(string element)
    {
        string inner = element.Contains("column", StringComparison.Ordinal) ? "<table:table-column/>" : Row(One);
        string nested = string.Concat(Enumerable.Repeat($"<table:{element}>", 300)) + inner + string.Concat(Enumerable.Repeat($"</table:{element}>", 300));

        Assert.Throws<DocumentLimitException>(() => Load(Flat(Table("Sheet1", nested))));
    }

    // ----- Repeats -----

    [Fact]
    public void RefusesMoreRepeatedRowRecordsThanTheLimit()
    {
        string hidden = Row("<table:table-cell><text:p/></table:table-cell>", "table:visibility=\"collapse\" table:number-rows-repeated=\"600\"");
        string two = Flat(Table("A", hidden) + Table("B", hidden));

        Assert.Throws<DocumentLimitException>(() => LoadWithRepeats(two, 1000));
        Assert.Equal(2, LoadWithRepeats(two, 1200).Worksheets.Count);
    }

    [Fact]
    public void RefusesMoreRepeatedFormulasThanTheLimit()
    {
        string formulas = Row(
            "<table:table-cell table:number-columns-repeated=\"10\" table:formula=\"of:=1\" office:value-type=\"float\" office:value=\"1\"/>",
            "table:number-rows-repeated=\"100\"");

        Assert.Throws<DocumentLimitException>(() => LoadWithRepeats(Flat(Table("A", formulas)), 900));
        Assert.Equal("1", LoadWithRepeats(Flat(Table("A", formulas)), 1000).Worksheets[0]["J100"].Formula);
    }

    // ----- Spans -----

    [Theory]
    [InlineData("table:number-rows-spanned=\"2147483647\"", "A3:A1048576")]
    [InlineData("table:number-columns-spanned=\"2147483647\"", "3:3")]
    public void HoldsAMergedRangeToTheSheet(string span, string merged)
    {
        string rows = Row(One, "table:number-rows-repeated=\"2\"") + Row($"<table:table-cell {span} office:value-type=\"float\" office:value=\"1\"/>");

        Workbook book = Load(Flat(Table("Sheet1", rows)));

        Assert.Equal(merged, Assert.Single(book.Worksheets[0].MergedCells).ToString());
    }

    [Fact]
    public void HoldsAnArrayRangeToTheSheet()
    {
        string array = "<table:table-cell table:number-matrix-columns-spanned=\"2147483647\" table:number-matrix-rows-spanned=\"2147483647\" "
            + "table:formula=\"of:=1\" office:value-type=\"float\" office:value=\"1\"/>";
        string rows = Row(One, "table:number-rows-repeated=\"2\"") + Row(One + array);

        Workbook book = Load(Flat(Table("Sheet1", rows)));

        Assert.Equal("1", book.Worksheets[0]["B3"].Formula);
    }

    // ----- Sheet names -----

    private const string LongName = "Quarterly revenue and cost summary 2024";

    [Fact]
    public void FormulasNamesAndPrintRangesFollowASheetThatTakesAnotherName()
    {
        string formulas = Row(
            $"<table:table-cell table:formula=\"of:=['{LongName}'.A1]*2\" office:value-type=\"float\" office:value=\"2\"/>"
            + $"<table:table-cell table:formula=\"of:=SUM([$'{LongName}'.A1:.B2])+'{LongName}'.Local\" office:value-type=\"float\" office:value=\"1\"/>");
        string first = $"<table:table table:name=\"{LongName}\" table:print-ranges=\"$'{LongName}'.A1:$'{LongName}'.B2\">{Row(One)}"
            + "<table:named-expressions><table:named-expression table:name=\"Local\" table:expression=\"of:=1\"/></table:named-expressions></table:table>";
        string names = $"<table:named-expressions><table:named-range table:name=\"Total\" table:cell-range-address=\"$'{LongName}'.$A$1\"/></table:named-expressions>";

        Workbook book = Load(Flat(first + Table("Other", formulas) + names));

        Assert.Equal(["Sheet1", "Other"], book.Worksheets.Select(s => s.Name));
        Assert.Equal("Sheet1!A1*2", book.Worksheets[1]["A1"].Formula);
        Assert.Equal("SUM(Sheet1!A1:B2)+Sheet1!Local", book.Worksheets[1]["B1"].Formula);
        Assert.Equal("Sheet1!$A$1", book.Names.Single(n => n.Name == "Total").Formula);
        Assert.Equal("Sheet1!A1:B2", book.Names.Single(n => n.Name == "_xlnm.Print_Area").Formula);
    }

    [Fact]
    public void ASheetThatTakesAnotherNameLeavesLaterSheetsTheirs()
    {
        string formulas = Row($"<table:table-cell table:formula=\"of:=['{LongName}'.A1]+[$Sheet1.A1]\" office:value-type=\"float\" office:value=\"2\"/>");

        Workbook book = Load(Flat(Table(LongName, Row(One)) + Table("Sheet1", Row(One)) + Table("Other", formulas)));

        Assert.Equal(["Sheet2", "Sheet1", "Other"], book.Worksheets.Select(s => s.Name));
        Assert.Equal("Sheet2!A1+Sheet1!A1", book.Worksheets[2]["A1"].Formula);
    }

    // ----- Quoted names and references to other files -----

    [Fact]
    [Trait("Category", "Timing")]
    public async Task ALongRunOfQuotesIsTranslatedOnce()
    {
        string formula = "of:=" + new string('\'', 400_000);

        string? excel = await Within(10, () => OpenFormula.ToExcel(formula, out _, new HashSet<string>(), (_, _) => 1));

        Assert.Equal(400_000, excel!.Length);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task ALongNameOfACopiedSheetIsReadOnce()
    {
        string name = "'" + string.Concat(Enumerable.Repeat("''#", 800_000));
        string copy = $"<table:table table:name=\"{name}\"><table:table-source/>{Row(One)}</table:table>";

        // No quote of the name closes a file name, so it is a sheet like any other, too long for Excel.
        Workbook book = await Within(10, () => Load(Flat(copy + Table("Sheet1", Row(One)))));

        Assert.Equal(["Sheet2", "Sheet1"], book.Worksheets.Select(s => s.Name));
    }

    [Fact]
    public void ReadsTheFileAndSheetOfACopiedSheet()
    {
        string copy = $"<table:table table:name=\"'file:///c:/it''s''#a.ods'#$'My sheet'\"><table:table-source/>{Row(One)}</table:table>";

        Workbook book = Load(Flat(copy + Table("Sheet1", Row(One))));

        Assert.Equal("file:///c:/it's'#a.ods", Assert.Single(book.ExternalBooks).File);
        Assert.Equal("My sheet", Assert.Single(book.ExternalBooks[0].Sheets).Name);
    }

    // ----- Column styles -----

    [Fact]
    [Trait("Category", "Timing")]
    public async Task RepeatedCellsInTheirColumnsStyleTakeNoLongerForManyColumns()
    {
        const string Styles = "<style:style style:name=\"ce1\" style:family=\"table-cell\"><style:text-properties xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" fo:font-weight=\"bold\"/></style:style>";
        string columns = string.Concat(Enumerable.Repeat("<table:table-column table:default-cell-style-name=\"ce1\"/>", 16_384));
        string rows = string.Concat(Enumerable.Repeat(
            Row("<table:table-cell table:style-name=\"ce1\" table:number-columns-repeated=\"16384\"><table:detective/></table:table-cell>"), 500));

        Workbook book = await Within(15, () => Load(Flat(Table("Sheet1", columns + rows), Styles)));

        // The cells have the style their columns give, so none of them is kept.
        Assert.Null(book.Worksheets[0].UsedRange);
    }

    [Fact]
    public void KeepsCellsWhoseStyleIsNotTheirColumns()
    {
        const string Styles = """
            <style:style style:name="b" style:family="table-cell"><style:text-properties xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" fo:font-weight="bold"/></style:style>
            <style:style style:name="i" style:family="table-cell"><style:text-properties xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" fo:font-style="italic"/></style:style>
            """;
        const string Columns = "<table:table-column table:default-cell-style-name=\"b\" table:number-columns-repeated=\"2\"/>"
            + "<table:table-column table:default-cell-style-name=\"b\"/><table:table-column table:default-cell-style-name=\"i\"/><table:table-column/>";
        string cells = "<table:table-cell table:style-name=\"b\" table:number-columns-repeated=\"5\"/>";

        Worksheet sheet = Load(Flat(Table("Sheet1", Columns + Row(cells)), Styles)).Worksheets[0];

        Assert.True(sheet["D1"].Style.Font.Bold);
        Assert.False(sheet["D1"].Style.Font.Italic);
        Assert.True(sheet["E1"].Style.Font.Bold);
        Assert.Equal("Sheet1!D1:E1", sheet.UsedRange?.ToString());
    }

    // ----- Styles and number formats -----

    private static string Styled(string dataStyles, string style = "N0") => dataStyles
        + $"<style:style style:name=\"ce1\" style:family=\"table-cell\" style:data-style-name=\"{style}\"/>";

    private static string Format(string dataStyles) => Load(Flat(
        Table("Sheet1", Row("<table:table-cell table:style-name=\"ce1\" office:value-type=\"float\" office:value=\"1\"/>")),
        Styled(dataStyles))).Worksheets[0]["A1"].Style.NumberFormat;

    [Fact]
    public void ShowsADataStyleWhoseCodeIsTooLongAsGeneral()
    {
        string text = $"<number:number-style style:name=\"N0\"><number:text>{new string('x', 300)}</number:text><number:number/></number:number-style>";

        Assert.Equal("General", Format(text));
    }

    [Theory]
    [InlineData("<number:number number:min-integer-digits=\"50000000\"/>")]
    [InlineData("<number:number number:decimal-places=\"50000000\"/>")]
    [InlineData("<number:scientific-number number:min-exponent-digits=\"50000000\"/>")]
    [InlineData("<number:fraction number:min-integer-digits=\"50000000\"/>")]
    [InlineData("<number:fraction number:min-numerator-digits=\"50000000\"/>")]
    [InlineData("<number:fraction number:min-denominator-digits=\"50000000\"/>")]
    public void ShowsADataStyleOfTooManyDigitsAsGeneral(string number) =>
        Assert.Equal("General", Format($"<number:number-style style:name=\"N0\">{number}</number:number-style>"));

    [Fact]
    [Trait("Category", "Timing")]
    public async Task ReadsADataStyleThatMapsToItselfOnce()
    {
        string maps = string.Concat(Enumerable.Repeat("<style:map style:condition=\"value()&gt;=0\" style:apply-style-name=\"N0\"/>", 100));
        string style = $"<number:number-style style:name=\"N0\"><number:number number:decimal-places=\"0\" number:min-integer-digits=\"1\"/>{maps}</number:number-style>";

        string code = await Within(10, () => Format(style));

        Assert.StartsWith("[>=0]", code, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task ReadsALongChainOfParentStylesOnce()
    {
        StringBuilder styles = new("<number:boolean-style style:name=\"N0\"><number:boolean/></number:boolean-style>");
        for (int i = 0; i < 20_000; i++)
        {
            string parent = i > 0 ? $" style:parent-style-name=\"s{i - 1}\"" : "";
            styles.Append(CultureInfo.InvariantCulture, $"<style:style style:name=\"s{i}\" style:family=\"table-cell\"{parent}/>");
        }

        string cell = "<table:table-cell table:style-name=\"s19999\" office:value-type=\"float\" office:value=\"1\"/>";
        string flat = Flat(Table("Sheet1", Row(string.Concat(Enumerable.Repeat(cell, 16_000)))), styles.ToString());

        Workbook book = await Within(10, () => Load(flat));

        Assert.Equal(1, book.Worksheets[0]["A1"].Value.Number);
    }

    [Theory]
    [InlineData("*\U0001F600" + "0")]
    [InlineData("0_\U0001F600")]
    [InlineData("0\\\U0001F600")]
    public void SavesAFormatWithACharacterOutsideTheBasicPlane(string code)
    {
        Workbook book = Workbook.Create();
        Cell cell = book.Worksheets[0]["A1"];
        cell.Value = 1;
        cell.Style = cell.Style with { NumberFormat = code };

        Assert.Equal(1, Reloaded(book).Worksheets[0]["A1"].Value.Number);
        Assert.Equal(1, Reloaded(book, WorkbookFormat.Fods).Worksheets[0]["A1"].Value.Number);
    }

    [Fact]
    public void KeepsAFillCharacterOutsideTheBasicPlaneWhole()
    {
        Workbook book = Workbook.Create();
        Cell cell = book.Worksheets[0]["A1"];
        cell.Value = 1;
        cell.Style = cell.Style with { NumberFormat = "*\U0001F6000" };

        Assert.Equal("\U0001F600", SavedFlat(book).Descendants(NumberNs + "fill-character").Single().Value);
    }

    // ----- Saving large ranges -----

    [Fact]
    public void WritesAlikeRowsOfMergedRangesAsOneRepeatedRow()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet.MergedCells.Add(new RangeAddress(0, 0, CellAddress.MaxRows - 1, 1));
        sheet.MergedCells.Add(new RangeAddress(0, 2, CellAddress.MaxRows - 1, 3));
        sheet["E3"].Value = 7;

        long before = GC.GetAllocatedBytesForCurrentThread();
        XDocument saved = SavedFlat(book);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        XElement[] rows = [.. saved.Descendants(TableNs + "table-row")];
        Assert.Equal(["1", "1", "1", "1048573"], rows.Select(r => r.Attribute(TableNs + "number-rows-repeated")?.Value ?? "1"));
        Assert.Equal("4", rows[1].Elements(TableNs + "covered-table-cell").Single().Attribute(TableNs + "number-columns-repeated")?.Value);
        Assert.True(allocated < 8 << 20, $"{allocated:N0} bytes");

        Worksheet read = Reloaded(book).Worksheets[0];
        Assert.Equal(sheet.MergedCells, read.MergedCells);
        Assert.Equal(7, read["E3"].Value.Number);
    }

    [Fact]
    public void KeepsTheRecordsOfRowsInsideAMergedRange()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet.MergedCells.Add(new RangeAddress(0, 0, 4999, 0));
        for (int row = 10; row < 3000; row++)
        {
            sheet.Rows[row].Hidden = true;
        }

        sheet.Rows[4000].Height = 30;

        Worksheet read = Reloaded(book).Worksheets[0];

        Assert.False(read.Rows[9].Hidden);
        Assert.All(Enumerable.Range(10, 2990), row => Assert.True(read.Rows[row].Hidden));
        Assert.False(read.Rows[3000].Hidden);
        Assert.Equal(30, read.Rows[4000].Height);
        Assert.Equal(sheet.MergedCells, read.MergedCells);
    }

    [Fact]
    public void WritesADataTableOverTheWholeSheetOnlyInItsCells()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet.SetFormula(1, 1, "TABLE", 1.0, [new XAttribute("t", "dataTable"), new XAttribute("ref", "B2:XFD1048576"),
            new XAttribute("dt2D", "1"), new XAttribute("dtr", "1"), new XAttribute("r1", "A1"), new XAttribute("r2", "A2")]);
        sheet["C3"].Value = 2;

        long before = GC.GetAllocatedBytesForCurrentThread();
        XDocument saved = SavedFlat(book);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        string[] formulas = [.. saved.Descendants(TableNs + "table-cell").Select(c => c.Attribute(TableNs + "formula")?.Value).OfType<string>()];
        Assert.Equal(
            ["of:=MULTIPLE.OPERATIONS([.$A$1];[.$A$1];[.B$1];[.$A$2];[.$A2])", "of:=MULTIPLE.OPERATIONS([.$A$1];[.$A$1];[.C$1];[.$A$2];[.$A3])"],
            formulas);
        Assert.True(allocated < 8 << 20, $"{allocated:N0} bytes");
    }

    // ----- Stacks, in a process of their own -----

    private const string ChildVariable = "EGAP_TEST_ODS_CHILD";

    /// <summary>Runs a test of this class in a process of its own, with a heap limit, which a failure may end.</summary>
    private static async Task InItsOwnProcess(string method)
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            ArgumentList = { "exec", typeof(OdsLimitTests).Assembly.Location, "-method", $"{typeof(OdsLimitTests).FullName}.{method}" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment[ChildVariable] = "1";
        start.Environment["DOTNET_GCHeapHardLimit"] = "0x40000000";
        using Process child = Process.Start(start)!;
        using CancellationTokenSource time = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        time.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            Task<string> output = child.StandardOutput.ReadToEndAsync(time.Token);
            Task<string> errors = child.StandardError.ReadToEndAsync(time.Token);
            await child.WaitForExitAsync(time.Token);
            string said = await output + await errors;

            Assert.True(child.ExitCode == 0, said.Length > 2000 ? said[..2000] : said);
            Assert.Contains("Total: 1", said, StringComparison.Ordinal);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
        }
    }

    private static bool IsChild => Environment.GetEnvironmentVariable(ChildVariable) is not null;

    [Fact]
    public Task AnInfiniteDisplayFactorIsLeftOut() => InItsOwnProcess(nameof(InfiniteDisplayFactor));

    [Fact]
    public void InfiniteDisplayFactor()
    {
        if (!IsChild)
        {
            return;
        }

        Assert.Equal("0", Format("<number:number-style style:name=\"N0\"><number:number number:display-factor=\"1e400\"/></number:number-style>"));
    }

    [Fact]
    public Task ALongChainOfOtherFilesNamesIsRead() => InItsOwnProcess(nameof(ChainOfOtherFilesNames));

    [Fact]
    public void ChainOfOtherFilesNames()
    {
        if (!IsChild)
        {
            return;
        }

        string formula = "of:=['" + string.Concat(Enumerable.Repeat("a'#'", 200_000)) + "a'#$Sheet1.A1]";

        Assert.Equal("#REF!", OpenFormula.ToExcel(formula, out bool exact, books: (_, _) => 1));
        Assert.False(exact);
    }

    [Fact]
    public Task ALongChainOfOperatorsIsSaved() => InItsOwnProcess(nameof(ChainOfOperators));

    [Fact]
    public void ChainOfOperators()
    {
        if (!IsChild)
        {
            return;
        }

        const int Terms = 8_000;
        StringBuilder formula = new("of:=1");
        StringBuilder percents = new("of:=1");
        for (int i = 1; i < Terms; i++)
        {
            formula.Append("+1");
            percents.Append('%');
        }

        string cells = $"<table:table-cell table:formula=\"{formula}\" office:value-type=\"float\" office:value=\"1\"/>"
            + $"<table:table-cell table:formula=\"{percents}\" office:value-type=\"float\" office:value=\"1\"/>";
        Workbook book = Load(Flat(Table("Sheet1", Row(cells))));

        XElement[] saved = [.. SavedFlat(book).Descendants(TableNs + "table-cell")];

        Assert.Equal(formula.ToString(), saved[0].Attribute(TableNs + "formula")?.Value);
        Assert.Equal(percents.ToString(), saved[1].Attribute(TableNs + "formula")?.Value);
    }
}
