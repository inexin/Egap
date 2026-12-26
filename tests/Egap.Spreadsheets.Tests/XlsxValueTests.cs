using System.Xml.Linq;

namespace Egap.Spreadsheets.Tests;

/// <summary>Values and settings of an XLSX file that are read and written as the file means them.</summary>
public sealed class XlsxValueTests
{
    private static readonly XNamespace Ns = XlsxSeed.Main;

    [Fact]
    public void ValidationMessagesAndTotalsLabelsKeepTheCharactersTheyEscape()
    {
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile(after: "<dataValidations count=\"1\"><dataValidation type=\"whole\" sqref=\"A1\" "
            + "promptTitle=\"Pick_x000a_one\" prompt=\"a_x0001_b\" errorTitle=\"_x005F_x0041_\" error=\"code _x005F_x0042_\"><formula1>1</formula1></dataValidation></dataValidations>"));
        DataValidation rule = book.Worksheets[0].DataValidations[0];

        Assert.Equal("Pick\none", rule.PromptTitle);
        Assert.Equal("a\u0001b", rule.Prompt);
        Assert.Equal("_x0041_", rule.ErrorTitle);
        Assert.Equal("code _x0042_", rule.Error);

        rule = XlsxSeed.RoundTrip(book).Book.Worksheets[0].DataValidations[0];

        Assert.Equal("a\u0001b", rule.Prompt);
        Assert.Equal("_x0041_", rule.ErrorTitle);
    }

    [Fact]
    public void AColumnOfExcelsGreatestWidthKeepsIt()
    {
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile(before: "<sheetFormatPr defaultRowHeight=\"15\" defaultColWidth=\"255.7109375\"/>"
            + "<cols><col min=\"1\" max=\"1\" width=\"255.7109375\" customWidth=\"1\"/></cols>"));
        Worksheet sheet = book.Worksheets[0];

        Assert.Equal(255, sheet.Columns[0].Width);
        Assert.Equal(255, sheet.DefaultColumnWidth);

        // What is read can be set on another column.
        sheet.Columns[1].Width = sheet.Columns[0].Width;

        XDocument saved = XlsxSeed.Xml(XlsxSeed.Parts(XlsxSeed.RoundTrip(book).Package), "xl/worksheets/sheet1.xml");
        Assert.Equal("255.7109375", (string?)saved.Descendants(Ns + "col").First().Attribute("width"));
    }

    [Theory]
    [InlineData("1900-01-15", 15)]
    [InlineData("1900-02-28", 59)]
    [InlineData("1900-03-01", 61)]
    [InlineData("12:30:00", 0.5208333333333334)]
    [InlineData("2024-01-01T00:00:00+02:00", 45292)]
    [InlineData("2024-01-01T12:00:00Z", 45292.5)]
    [InlineData("2024-01-01T12:00:00-05:00", 45292.5)]
    public void AnIsoDateCellIsTheSerialNumberOfWhatItSays(string text, double serial)
    {
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile($"<row r=\"1\"><c r=\"A1\" t=\"d\"><v>{text}</v></c></row>"));

        Assert.Equal(serial, book.Worksheets[0]["A1"].Value.Number, 9);
    }

    [Fact]
    public void TheMetadataPartOfAStrictWorkbookTakesTheDynamicFormulaMarkOnce()
    {
        const string strict = "http://purl.oclc.org/ooxml/spreadsheetml/main";
        byte[] part = WorkbookPackages.Bytes($"<metadata xmlns=\"{strict}\"><metadataTypes count=\"1\"><metadataType name=\"XLDAPR\"/></metadataTypes>"
            + "<futureMetadata name=\"XLDAPR\" count=\"0\"/><cellMetadata count=\"0\"/></metadata>");

        (byte[] marked, int mark) = Spreadsheets.Xlsx.SpillMetadata.Mark(part);

        XElement root = XDocument.Load(new MemoryStream(marked)).Root!;
        Assert.Equal(1, mark);
        Assert.Equal(["metadataTypes", "futureMetadata", "cellMetadata"], root.Elements().Select(e => e.Name.LocalName));
        Assert.All(root.Elements(), e => Assert.Equal(root.Name.Namespace, e.Name.Namespace));
    }
}
