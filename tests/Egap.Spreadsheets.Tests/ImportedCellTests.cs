using System.Text;
using System.Xml.Linq;

using static Egap.Spreadsheets.Tests.XlsBuilder;

namespace Egap.Spreadsheets.Tests;

/// <summary>What the readers keep of single cells: their own default style, and the number formats a file leaves unwritten.</summary>
public sealed class ImportedCellTests
{
    private static readonly XNamespace Ns = XlsxSeed.Main;

    private const string Styles = "<styleSheet xmlns=\"" + XlsxSeed.Main + "\"><fonts count=\"1\"><font/></fonts>"
        + "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>"
        + "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFFFF00\"/></patternFill></fill></fills>"
        + "<borders count=\"1\"><border/></borders><cellXfs count=\"4\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/>"
        + "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"2\" borderId=\"0\"/><xf numFmtId=\"57\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/>"
        + "<xf numFmtId=\"44\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellXfs></styleSheet>";

    private static Workbook LoadXlsx(string sheetData, string before = "") => Workbook.Load(WorkbookPackages.XlsxFile(sheetData, before: before,
        parts: [("xl/styles.xml", Styles)], workbookRels: [("rId2", "styles", "styles.xml")]));

    private static Dictionary<string, XElement> Cells(Workbook book)
    {
        (_, MemoryStream package) = XlsxSeed.RoundTrip(book);
        XDocument sheet = XlsxSeed.Xml(XlsxSeed.Parts(package), "xl/worksheets/sheet1.xml");
        return sheet.Descendants(Ns + "c").ToDictionary(c => (string)c.Attribute("r")!);
    }

    [Fact]
    public void ABlankInTheDefaultStyleInAFormattedColumnOrRowStays()
    {
        Workbook book = LoadXlsx("<row r=\"2\" s=\"1\" customFormat=\"1\"><c r=\"C2\"/></row><row r=\"5\"><c r=\"A5\"/><c r=\"B5\"/></row>",
            "<cols><col min=\"1\" max=\"1\" width=\"9\" style=\"1\"/></cols>");

        Dictionary<string, XElement> cells = Cells(book);

        Assert.Equal(["A5", "C2"], cells.Keys.Order());
        Assert.All(cells.Values, c => Assert.Null(c.Attribute("s")));
    }

    [Fact]
    public void TheDefaultStyleSetInAFormattedColumnIsSavedAndSoIsAnEmptiedCell()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        CellStyle yellow = CellStyle.Default with { Fill = CellFill.Solid(CellColor.FromRgb(255, 255, 0)) };
        sheet.Columns[0].Style = yellow;
        sheet["A1"].Style = yellow;

        sheet["A2"].Style = CellStyle.Default;
        sheet["A1"].Style = CellStyle.Default;
        sheet["A3"].Value = 1;
        sheet["A3"].Value = CellValue.Empty;
        sheet["B4"].Style = CellStyle.Default;

        Assert.Equal(["A1", "A2", "A3"], Cells(book).Keys.Order());
    }

    [Fact]
    public void ABlankInTheDefaultStyleInAFormattedColumnOfAnXlsStays()
    {
        XlsBuilder file = new XlsBuilder().Styles([], Xf(0, 0, pattern: 1, foreground: 10)).Sheet("One")
            .Cell(0x007D, U16(0), U16(0), U16(2560), U16(16), U16(0), U16(0))
            .Cell(0x0201, U16(4), U16(0), U16(15));

        Assert.Equal(["A5"], Cells(file.Load()).Keys);
    }

    [Theory]
    [InlineData("2", "2023/3/15", "yyyy/m/d")]
    [InlineData("3", " $45,000.00 ", "_(\"$\"* #,##0.00_);_(\"$\"* \\(#,##0.00\\);_(\"$\"* \"-\"??_);_(@_)")]
    public void ANumberFormatAFileDoesNotWriteShowsAndSavesAsOne(string style, string text, string code)
    {
        Workbook book = LoadXlsx($"<row r=\"1\"><c r=\"A1\" s=\"{style}\"><v>45000</v></c></row>");
        Cell cell = book.Worksheets[0]["A1"];

        Assert.Equal(code, cell.NumberFormat);
        Assert.Equal(text, cell.Text);

        // The code set on another cell is written out, so it does not depend on the language of the Excel that opens it.
        book.Worksheets[0]["B1"].NumberFormat = code;
        (_, MemoryStream package) = XlsxSeed.RoundTrip(book);
        Assert.Contains(XlsxSeed.Xml(XlsxSeed.Parts(package), "xl/styles.xml").Descendants(Ns + "numFmt"),
            f => (string)f.Attribute("formatCode")! == code);
    }
    [Fact]
    public void ChangingOnePartOfAStyleKeepsWhatElseTheFileGaveIt()
    {
        string styles = "<styleSheet xmlns=\"" + XlsxSeed.Main + "\"><fonts count=\"2\"><font/><font><outline/><shadow/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>"
            + "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>"
            + "<fill><gradientFill degree=\"90\"><stop position=\"0\"><color rgb=\"FFFF0000\"/></stop><stop position=\"1\"><color rgb=\"FF0000FF\"/></stop></gradientFill></fill></fills>"
            + "<borders count=\"1\"><border/></borders><cellStyleXfs count=\"2\"><xf/><xf/></cellStyleXfs>"
            + "<cellXfs count=\"2\"><xf/><xf fontId=\"1\" fillId=\"2\" xfId=\"1\" quotePrefix=\"1\"/></cellXfs></styleSheet>";
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile("<row r=\"1\"><c r=\"A1\" s=\"1\"/></row>",
            parts: [("xl/styles.xml", styles)], workbookRels: [("rId2", "styles", "styles.xml")]));
        Cell cell = book.Worksheets[0]["A1"];

        cell.UpdateStyle(s => s with { Font = s.Font with { Bold = true } });
        XElement root = XlsxSeed.Xml(XlsxSeed.Parts(XlsxSeed.RoundTrip(book).Package), "xl/styles.xml").Root!;

        XElement used = root.Element(Ns + "cellXfs")!.Elements().ElementAt(2);
        XElement Entry(string table, string attribute) => root.Element(Ns + table)!.Elements().ElementAt((int)used.Attribute(attribute)!);
        Assert.Equal("1", (string?)used.Attribute("xfId"));
        Assert.Equal("1", (string?)used.Attribute("quotePrefix"));
        Assert.NotNull(Entry("fills", "fillId").Element(Ns + "gradientFill"));
        Assert.Equal(["b", "name", "outline", "shadow", "sz"], Entry("fonts", "fontId").Elements().Select(e => e.Name.LocalName).Where(n => n is "b" or "name" or "outline" or "shadow" or "sz").Order());

        // A fill set by code replaces the gradient.
        cell.UpdateStyle(s => s with { Fill = CellFill.Solid(CellColor.FromRgb(0, 255, 0)) });
        root = XlsxSeed.Xml(XlsxSeed.Parts(XlsxSeed.RoundTrip(book).Package), "xl/styles.xml").Root!;
        used = root.Element(Ns + "cellXfs")!.Elements().Last();
        Assert.NotNull(Entry("fills", "fillId").Element(Ns + "patternFill"));
        Assert.Equal("1", (string?)used.Attribute("xfId"));
    }
}
