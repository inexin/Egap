using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;

using Egap.Documents;
using Egap.Spreadsheets.Ods;

namespace Egap.Spreadsheets.Tests;

/// <summary>What an OpenDocument spreadsheet keeps as it is read and saved: styles, number formats, values, merges and names.</summary>
public sealed class OdsFidelityTests
{
    [Fact]
    public void ADefaultCellStyleElementGivesCellsTheirFont()
    {
        Workbook book = Load(Flat(
            Row(Cell("float", "office:value=\"1\"")),
            "<style:default-style style:family=\"table-cell\"><style:text-properties style:font-name=\"Liberation Sans\" fo:font-size=\"10pt\"/></style:default-style>"
            + "<style:style style:name=\"Default\" style:family=\"table-cell\"/>"));

        Assert.Equal("Liberation Sans", book.Worksheets[0]["A1"].Style.Font.Name);
        Assert.Equal(10, book.Worksheets[0]["A1"].Style.Font.Size);
    }

    [Fact]
    public void AFontFaceGivesTheFamilyItDeclares()
    {
        Workbook book = Load(Flat(
            Row(Styled("ce1")),
            "<style:style style:name=\"ce1\" style:family=\"table-cell\"><style:text-properties style:font-name=\"Liberation Sans1\"/></style:style>",
            fonts: "<style:font-face style:name=\"Liberation Sans1\" svg:font-family=\"'Liberation Sans'\"/>"));

        Assert.Equal("Liberation Sans", book.Worksheets[0]["A1"].Style.Font.Name);
    }

    [Theory]
    [InlineData("0% 100%", CellVerticalTextPosition.Baseline)]
    [InlineData("33% 58%", CellVerticalTextPosition.Superscript)]
    [InlineData("-33% 58%", CellVerticalTextPosition.Subscript)]
    [InlineData("super 58%", CellVerticalTextPosition.Superscript)]
    [InlineData("sub 58%", CellVerticalTextPosition.Subscript)]
    public void ReadsTextPosition(string position, CellVerticalTextPosition expected)
    {
        Workbook book = Load(Flat(
            Row(Styled("ce1")),
            $"<style:style style:name=\"ce1\" style:family=\"table-cell\"><style:text-properties style:text-position=\"{position}\"/></style:style>"));

        Assert.Equal(expected, book.Worksheets[0]["A1"].Style.Font.VerticalPosition);
    }

    [Fact]
    public void AStylesBorderShorthandReplacesItsParentsSides()
    {
        Workbook book = Load(Flat(
            Row(Styled("ce1")),
            "<style:style style:name=\"lined\" style:family=\"table-cell\"><style:table-cell-properties fo:border-bottom=\"0.74pt solid #000000\"/></style:style>"
            + "<style:style style:name=\"ce1\" style:family=\"table-cell\" style:parent-style-name=\"lined\"><style:table-cell-properties fo:border=\"none\"/></style:style>"));

        Assert.Equal(CellBorderStyle.None, book.Worksheets[0]["A1"].Style.Borders.Bottom.Style);
    }

    [Fact]
    public void IndentAndStackedTextRoundTrip()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = "in";
        sheet["A1"].Style = sheet["A1"].Style with { Alignment = sheet["A1"].Style.Alignment with { Horizontal = CellHorizontalAlignment.Left, Indent = 2 } };
        sheet["B1"].Value = "up";
        sheet["B1"].Style = sheet["B1"].Style with { Alignment = sheet["B1"].Style.Alignment with { TextRotation = 255 } };

        Worksheet again = RoundTrip(book).Worksheets[0];

        Assert.Equal(2, again["A1"].Style.Alignment.Indent);
        Assert.Equal(255, again["B1"].Style.Alignment.TextRotation);
    }

    [Theory]
    [InlineData("<number:minutes number:style=\"long\"/><number:text>:</number:text><number:seconds number:style=\"long\"/>", "[mm]:ss", "90:00")]
    [InlineData("<number:seconds number:style=\"long\"/>", "[ss]", "5400")]
    public void ATimeThatDoesNotWrapCountsItsLargestPartOn(string parts, string code, string shown)
    {
        Cell cell = Formatted($"<number:time-style style:name=\"N0\" number:truncate-on-overflow=\"false\">{parts}</number:time-style>", "0.0625");

        Assert.Equal(code, cell.NumberFormat);
        Assert.Equal(shown, cell.Text);
    }

    [Fact]
    public void EmbeddedTextStaysInItsPlace()
    {
        Cell cell = Formatted("<number:number-style style:name=\"N0\"><number:number number:decimal-places=\"0\" number:min-integer-digits=\"9\">"
            + "<number:embedded-text number:position=\"4\">-</number:embedded-text><number:embedded-text number:position=\"6\">-</number:embedded-text>"
            + "</number:number></number:number-style>", "123456789");

        Assert.Equal("123-45-6789", cell.Text);
    }

    [Theory]
    [InlineData(", ", "5000, ")]
    [InlineData(",", "5000,")]
    [InlineData(",-", "5000,-")]
    [InlineData("/", "5000/")]
    [InlineData("\"", "5000\"")]
    [InlineData(" \" x", "5000 \" x")]
    public void TextAfterANumberShowsAsWritten(string text, string shown)
    {
        Cell cell = Formatted("<number:number-style style:name=\"N0\"><number:number number:decimal-places=\"0\" number:min-integer-digits=\"1\"/>"
            + $"<number:text>{text.Replace("\"", "&quot;", StringComparison.Ordinal)}</number:text></number:number-style>", "5000");

        Assert.Equal(shown, cell.Text);
    }

    [Theory]
    [InlineData(";;;")]
    [InlineData("0;-0;0;")]
    [InlineData("# ?/10")]
    [InlineData("# ??/100")]
    [InlineData("# ?/50")]
    public void ANumberFormatRoundTrips(string format)
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = 0.3;
        sheet["A1"].Style = sheet["A1"].Style with { NumberFormat = format };
        sheet["B1"].Value = "secret";
        sheet["B1"].Style = sheet["B1"].Style with { NumberFormat = format };

        Worksheet again = RoundTrip(book).Worksheets[0];

        Assert.Equal(sheet["A1"].Text, again["A1"].Text);
        Assert.Equal(sheet["B1"].Text, again["B1"].Text);
    }

    [Fact]
    public void DatesAreCountedFromTheWorkbooksFirstDayWhateverTheFilesNullDate()
    {
        Workbook book = Load(Flat(
            Row(Cell("date", "office:date-value=\"2024-03-01\"")),
            calculation: "<table:calculation-settings><table:null-date table:date-value=\"1900-01-01\"/></table:calculation-settings>"));

        Assert.False(book.Date1904);
        Assert.Equal(45352, book.Worksheets[0]["A1"].Value.Number);
    }

    [Theory]
    [InlineData("1900-01-01", 1)]
    [InlineData("1900-01-15", 15)]
    [InlineData("1900-02-28", 59)]
    [InlineData("1900-03-01", 61)]
    public void DatesOfEarly1900AreTheDaysExcelGivesThem(string date, int serial)
    {
        Workbook book = Load(Flat(Row(Cell("date", $"office:date-value=\"{date}\""))));

        Assert.Equal(serial, book.Worksheets[0]["A1"].Value.Number);
        book.Worksheets[0]["A1"].Style = book.Worksheets[0]["A1"].Style with { NumberFormat = "yyyy-mm-dd" };

        using MemoryStream saved = new();
        book.Save(saved, new WorkbookSaveOptions { Format = WorkbookFormat.Ods });
        using ZipArchive zip = new(new MemoryStream(saved.ToArray()));
        using StreamReader reader = new(zip.GetEntry("content.xml")!.Open());

        Assert.Contains($"office:date-value=\"{date}\"", reader.ReadToEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void RepeatedRowsKeepTheirMergedCells()
    {
        Workbook book = Load(Flat("<table:table-row table:number-rows-repeated=\"3\"><table:table-cell table:number-columns-spanned=\"2\" table:number-rows-spanned=\"1\"/><table:covered-table-cell/></table:table-row>"));

        Assert.Equal(["A1:B1", "A2:B2", "A3:B3"], book.Worksheets[0].MergedCells.Select(m => m.ToString()).Order());
    }

    [Fact]
    public void RepeatedMergedCellsAreCountedAgainstTheLimit()
    {
        string flat = Flat("<table:table-row table:number-rows-repeated=\"200\"><table:table-cell table:number-columns-spanned=\"2\"/><table:covered-table-cell/></table:table-row>");
        Workbook book = Workbook.CreateEmpty();

        Assert.Throws<DocumentLimitException>(() => OdsReader.Read(book, Encoding.UTF8.GetBytes(flat), new DocumentLimits(), maxRepeats: 100));
    }

    [Fact]
    public void ParagraphWhiteSpaceCollapses()
    {
        Workbook book = Load(Flat(Row("<table:table-cell office:value-type=\"string\"><text:p>  Total\n        for\t <text:span> 2024 </text:span>  </text:p></table:table-cell>")));

        Assert.Equal("Total for 2024", book.Worksheets[0]["A1"].Value.Text);
    }

    [Theory]
    [InlineData("$Sheet1.$B$5", "of:=[.A5]")]
    [InlineData("$Sheet1.$A$1", "of:=[.A1]")]
    [InlineData("$Sheet1.$C$7", "of:=[.B7]")]
    public void ARelativeNameRefersFromItsBaseCell(string baseCell, string expression)
    {
        // Used in B5, each name reads the cell as far from B5 as its reference is from its base cell.
        string used = baseCell.EndsWith("$A$1", StringComparison.Ordinal) ? "B5" : "A5";
        Workbook book = Load(Flat(
            string.Concat(Enumerable.Repeat(Row("<table:table-cell/>"), 4))
            + Row(Cell("float", "office:value=\"7\""), "<table:table-cell table:formula=\"of:=Left\" office:value-type=\"float\" office:value=\"0\"/>"),
            names: $"<table:named-expressions><table:named-expression table:name=\"Left\" table:base-cell-address=\"{baseCell}\" table:expression=\"{expression}\"/></table:named-expressions>"));
        book.CalculateFull();

        Assert.Equal(used == "B5" ? 0 : 7, book.Worksheets[0]["B5"].Value.Number);
        Assert.StartsWith("Sheet1!", book.Names.Single(n => n.Name == "Left").Formula, StringComparison.Ordinal);
    }

    [Fact]
    public void ADefaultStylesNumberFormatRoundTrips()
    {
        Workbook book = Load(Flat(
            Row(Cell("float", "office:value=\"1.5\""), Styled("ce1")),
            "<number:number-style style:name=\"N2\"><number:number number:decimal-places=\"2\" number:min-integer-digits=\"1\"/></number:number-style>"
            + "<style:style style:name=\"Default\" style:family=\"table-cell\" style:data-style-name=\"N2\"/>"
            + "<style:style style:name=\"ce1\" style:family=\"table-cell\" style:data-style-name=\"N0\"/>"
            + "<number:number-style style:name=\"N0\"><number:number number:min-integer-digits=\"1\"/></number:number-style>"));
        Assert.Equal("0.00", book.Worksheets[0]["A1"].Style.NumberFormat);
        Assert.Equal("General", book.Worksheets[0]["B1"].Style.NumberFormat);

        Worksheet again = RoundTrip(book).Worksheets[0];

        Assert.Equal("0.00", again["A1"].Style.NumberFormat);
        Assert.Equal("General", again["B1"].Style.NumberFormat);
        Assert.Equal("0.00", again["C9"].Style.NumberFormat);
    }

    [Fact]
    public void AStyleTakesNothingItDoesNotHaveFromTheDefaultStyle()
    {
        Workbook book = Load(Flat(
            Row(Styled("ce1")),
            "<style:style style:name=\"Default\" style:family=\"table-cell\">"
            + "<style:table-cell-properties fo:border=\"0.74pt solid #000000\" fo:background-color=\"#ff0000\" fo:wrap-option=\"wrap\" style:shrink-to-fit=\"true\" style:rotation-angle=\"45\" style:diagonal-bl-tr=\"0.74pt solid #000000\"/>"
            + "<style:text-properties style:text-underline-style=\"solid\" style:text-line-through-style=\"solid\" fo:color=\"#0000ff\" style:text-position=\"super 58%\"/></style:style>"
            + "<style:style style:name=\"ce1\" style:family=\"table-cell\"><style:table-cell-properties fo:border=\"none\" fo:background-color=\"transparent\" fo:wrap-option=\"no-wrap\" style:shrink-to-fit=\"false\" style:rotation-angle=\"0\" style:diagonal-bl-tr=\"none\"/>"
            + "<style:text-properties style:text-underline-style=\"none\" style:text-line-through-style=\"none\" style:use-window-font-color=\"true\" style:text-position=\"0% 100%\"/></style:style>"));
        CellStyle plain = book.Worksheets[0]["A1"].Style;

        CellStyle again = RoundTrip(book).Worksheets[0]["A1"].Style;

        Assert.Equal(plain.Borders, again.Borders);
        Assert.Equal(plain.Fill, again.Fill);
        Assert.Equal(plain.Alignment, again.Alignment);
        Assert.Equal(CellUnderline.None, again.Font.Underline);
        Assert.False(again.Font.Strikethrough);
        Assert.Equal(CellVerticalTextPosition.Baseline, again.Font.VerticalPosition);
    }

    [Fact]
    public void ColumnsPastTheLastUsedOneKeepTheirSettings()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["C1"].Value = 1;
        sheet.Columns["J"].Width = 30;
        for (int column = 20; column < 200; column++)
        {
            sheet.Columns[column].Hidden = true;
        }

        Worksheet again = RoundTrip(book).Worksheets[0];

        Assert.Equal(30, again.Columns["J"].Width!.Value, 1);
        Assert.True(again.Columns[199].Hidden);
        Assert.False(again.Columns[200].Hidden);
    }

    [Fact]
    public void ACellOfTheDefaultStyleInAStyledColumnStaysSo()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        CellStyle plain = sheet["A3"].Style;
        sheet.Columns["A"].Style = plain with { NumberFormat = "0.00" };
        sheet["A3"].Value = 1;
        sheet["A3"].Style = plain;

        Worksheet again = RoundTrip(book).Worksheets[0];

        Assert.Equal("General", again["A3"].Style.NumberFormat);
        Assert.Equal("0.00", again.Columns["A"].Style!.NumberFormat);
    }

    [Fact]
    public void TextThatXmlCannotHoldSavesWithoutThatPart()
    {
        // Half a surrogate pair and U+FFFF are left out; a whole pair stays.
        Workbook book = Workbook.Create();
        Worksheet first = book.Worksheets[0];
        first["A1"].Value = "a" + (char)0xD800 + "b";
        first["A2"].Value = "a" + (char)0xFFFF + "b";
        first["A3"].Value = "cut " + (char)0xD83D;
        first["A4"].Value = "whole " + char.ConvertFromUtf32(0x1F600);
        first["B1"].Formula = "LEN(\"x" + (char)1 + "y" + (char)0xFFFF + "\")";

        Worksheet again = RoundTrip(book).Worksheets[0];

        Assert.Equal("ab", again["A1"].Value.Text);
        Assert.Equal("ab", again["A2"].Value.Text);
        Assert.Equal("cut ", again["A3"].Value.Text);
        Assert.Equal("whole " + char.ConvertFromUtf32(0x1F600), again["A4"].Value.Text);
        Assert.True(again["B1"].HasFormula);
    }

    [Theory]
    [InlineData("Areas", "Sheet1!$A$1:$A$3,Sheet1!$C$1:$C$3")]
    [InlineData("_xlnm.Print_Titles", "Sheet1!$A:$B,Sheet1!$1:$2")]
    public void ANameOfSeveralAreasRoundTrips(string name, string formula)
    {
        Workbook book = Workbook.Create();
        book.Worksheets[0]["A1"].Value = 1;
        book.Names.Add(name, formula, name.StartsWith('_') ? book.Worksheets[0] : null);

        Workbook again = RoundTrip(book);

        if (name.StartsWith('_'))
        {
            Assert.Equal("A:B", again.Worksheets[0].PageSetup.PrintTitleColumns!.Value.ToString());
            Assert.Equal("1:2", again.Worksheets[0].PageSetup.PrintTitleRows!.Value.ToString());
        }
        else
        {
            Assert.Equal(formula, again.Names.Single(n => n.Name == name).Formula);
        }
    }

    [Theory]
    [InlineData("Sheet1!$A:$F")]
    [InlineData("Sheet1!$1:$40")]
    public void APrintAreaOfWholeColumnsOrRowsRoundTrips(string area)
    {
        Workbook book = Workbook.Create();
        book.Worksheets[0]["A1"].Value = 1;
        book.Names.Add("_xlnm.Print_Area", area, book.Worksheets[0]);

        Workbook again = RoundTrip(book);

        Assert.Equal(area, again.Names.Single(n => n.Name == "_xlnm.Print_Area").Formula);
    }

    [Fact]
    public void AWhatIfTableWhoseFormulaIsElsewhereKeepsItsFormulas()
    {
        // The formula is in B1, not above the results in C2:C3, where Excel's data table would look for it.
        static string Result(int row) =>
            $"<table:table-cell table:formula=\"of:=MULTIPLE.OPERATIONS([.B$1];[.$A$1];[.$B{row}])\" office:value-type=\"float\" office:value=\"{row}\"/>";
        Workbook book = Load(Flat(
            Row(Cell("float", "office:value=\"1\""), "<table:table-cell table:formula=\"of:=[.A1]*2\" office:value-type=\"float\" office:value=\"2\"/>")
            + Row("<table:table-cell/>", Cell("float", "office:value=\"2\""), Result(2))
            + Row("<table:table-cell/>", Cell("float", "office:value=\"3\""), Result(3))));
        using MemoryStream saved = new();
        book.Save(saved, new WorkbookSaveOptions { Format = WorkbookFormat.Xlsx });
        using ZipArchive zip = new(new MemoryStream(saved.ToArray()));
        using StreamReader reader = new(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());

        Assert.DoesNotContain("dataTable", reader.ReadToEnd(), StringComparison.Ordinal);
        Assert.StartsWith("MULTIPLE.OPERATIONS(B$1,", book.Worksheets[0]["C2"].Formula, StringComparison.Ordinal);
        Assert.StartsWith("MULTIPLE.OPERATIONS(B$1,", book.Worksheets[0]["C3"].Formula, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("of:=CHISQDIST([.A1];3;TRUE())", "_xlfn.CHISQ.DIST(A1,3,TRUE)")]
    [InlineData("of:=CHISQDIST([.A1];3)", "_xlfn.CHISQ.DIST(A1,3,TRUE)")]
    [InlineData("of:=CHISQINV(0.95;3)", "_xlfn.CHISQ.INV(0.95,3)")]
    [InlineData("of:=FDIST([.A1];2;3)", "_xlfn.F.DIST(A1,2,3,TRUE)")]
    [InlineData("of:=LARGE([.A1:.A5]~[.C1:.C5];2)", "LARGE((A1:A5,C1:C5),2)")]
    [InlineData("of:=RANK([.A1];[.A1:.A5]~[.C1:.C5])", "RANK(A1,(A1:A5,C1:C5))")]
    [InlineData("of:=LARGE(([.A1:.A5]~[.C1:.C5]);2)", "LARGE((A1:A5,C1:C5),2)")]
    [InlineData("of:=SUM($$Rate)", "SUM(Rate)")]
    [InlineData("of:=$$'Rate'*2", "Rate*2")]
    public void TranslatesFormulaForms(string formula, string excel) => Assert.Equal(excel, OpenFormula.ToExcel(formula, out _));

    [Theory]
    [InlineData("CHISQ.DIST(A2,3,TRUE)", "CHISQDIST(")]
    [InlineData("CHISQ.INV(0.95,3)", "CHISQINV(")]
    public void AFunctionWithAnOdfNameIsSavedUnderIt(string formula, string odf)
    {
        Workbook book = Workbook.Create();
        book.Worksheets[0]["A1"].Formula = formula;
        using MemoryStream saved = new();
        book.Save(saved, new WorkbookSaveOptions { Format = WorkbookFormat.Ods });
        using ZipArchive zip = new(new MemoryStream(saved.ToArray()));
        using StreamReader reader = new(zip.GetEntry("content.xml")!.Open());

        Assert.Contains("of:=" + odf, reader.ReadToEnd(), StringComparison.Ordinal);
        Assert.Equal("_xlfn." + formula, RoundTrip(book).Worksheets[0]["A1"].Formula);
    }

    [Theory]
    [InlineData("<number:text>% of total</number:text>", "0%\" of total\"", "50% of total")]
    [InlineData("<number:text>&#160;%</number:text>", "0\"\u00a0\"%", "50\u00a0%")]
    [InlineData("<number:text> of which %</number:text>", "0\" of which \"%", "50 of which %")]
    public void APercentSignAmongOtherTextStillScales(string text, string code, string shown)
    {
        Cell cell = Formatted(
            $"<number:percentage-style style:name=\"N0\"><number:number number:decimal-places=\"0\" number:min-integer-digits=\"1\"/>{text}</number:percentage-style>",
            "0.5");

        Assert.Equal(code, cell.NumberFormat);
        Assert.Equal(shown, cell.Text);
    }

    [Fact]
    public void ARowsStatedDefaultStyleWinsOverItsColumns()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet.Columns[1].Style = CellStyle.Default with { Fill = CellFill.Solid(CellColor.FromRgb(255, 255, 0)) };
        sheet.Rows[2].Style = CellStyle.Default;
        sheet["B3"].Value = 5;

        Worksheet loaded = RoundTrip(book).Worksheets[0];

        Assert.Equal(CellStyle.Default.Fill, loaded["B3"].Style.Fill);
        Assert.Equal(CellStyle.Default.Fill, loaded.Rows[2].Style?.Fill);
    }

    [Fact]
    public void AnEmptyCellStatingTheDefaultStyleKeepsItInAStyledColumn()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet.Columns[1].Style = CellStyle.Default with { Fill = CellFill.Solid(CellColor.FromRgb(255, 255, 0)) };
        sheet["B5"].Style = CellStyle.Default;

        using MemoryStream saved = new();
        RoundTrip(book).Save(saved, new WorkbookSaveOptions { Format = WorkbookFormat.Xlsx });

        using ZipArchive zip = new(new MemoryStream(saved.ToArray()));
        using StreamReader reader = new(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        Assert.Contains("r=\"B5\"", reader.ReadToEnd(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyNamedRangesLoadWithoutComparingEachWithAll()
    {
        StringBuilder names = new("<table:named-expressions>");
        for (int i = 0; i < 30_000; i++)
        {
            names.Append(CultureInfo.InvariantCulture, $"<table:named-range table:name=\"item_{i:000000}\" table:cell-range-address=\"$Sheet1.$A$1\"/>");
        }

        string flat = Flat(Row(Cell("float", "office:value=\"1\"")), names: names.Append("</table:named-expressions>").ToString());

        Stopwatch watch = Stopwatch.StartNew();
        Workbook book = Load(flat);

        Assert.Equal(30_000, book.Names.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Loading took {watch.Elapsed}.");
    }

    private static Cell Formatted(string dataStyle, string value) => Load(Flat(
        Row($"<table:table-cell table:style-name=\"ce1\" office:value-type=\"float\" office:value=\"{value}\"/>"),
        dataStyle + "<style:style style:name=\"ce1\" style:family=\"table-cell\" style:data-style-name=\"N0\"/>")).Worksheets[0]["A1"];

    private static string Styled(string style) => $"<table:table-cell table:style-name=\"{style}\" office:value-type=\"float\" office:value=\"1\"/>";

    private static Workbook Load(string flat) => Workbook.Load(new MemoryStream(Encoding.UTF8.GetBytes(flat)));

    private static Workbook RoundTrip(Workbook book)
    {
        using MemoryStream stream = new();
        book.Save(stream, new WorkbookSaveOptions { Format = WorkbookFormat.Ods });
        stream.Position = 0;
        return Workbook.Load(stream);
    }

    private static string Cell(string type, string attributes) => $"<table:table-cell office:value-type=\"{type}\" {attributes}/>";

    private static string Row(params string[] cells) => "<table:table-row>" + string.Concat(cells) + "</table:table-row>";

    private static string Flat(string rows, string styles = "", string calculation = "", string fonts = "", string names = "") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0"
          xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
          xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" xmlns:number="urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0"
          xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"
          office:version="1.3" office:mimetype="application/vnd.oasis.opendocument.spreadsheet">
          <office:font-face-decls>{fonts}</office:font-face-decls>
          <office:styles>{styles}</office:styles>
          <office:body><office:spreadsheet>{calculation}<table:table table:name="Sheet1">{rows}</table:table>{names}</office:spreadsheet></office:body>
        </office:document>
        """;
}
