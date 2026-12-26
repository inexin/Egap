using System.IO.Compression;
using System.Xml.Linq;

using static Egap.Spreadsheets.Tests.WorkbookPackages;

namespace Egap.Spreadsheets.Tests;

/// <summary>What an XLSB file holds is in the workbook loaded from it, and in the XLSX saved from that.</summary>
public sealed class XlsbKeptContentTests
{
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private const uint None = 0xFFFFFFFF;

    [Fact]
    public void AFunctionTakesMoreThan127Arguments()
    {
        // =SUM(A2, A2, ...) with 130 arguments.
        byte[] reference = Join((byte)0x44, 1, (ushort)0xC000);
        byte[] tokens = Join([.. Enumerable.Repeat<object>(reference, 130), (byte)0x42, (byte)130, (ushort)4]);

        Worksheet sheet = Load(data: Join(Row(0), FormulaCell(1, 0, tokens)));

        Assert.Equal(130, sheet["B1"].Formula!.Split(',').Length);
    }

    [Fact]
    public void AnAutoFilterAndItsCriteriaAreRead()
    {
        byte[] filter = Join(
            Record(161, 0, 5, 0, 3),
            Record(163, 0, (ushort)0),
            Record(165, 1, 0),
            Record(167, "a"),
            Record(175, (ushort)2024, (ushort)3, 0, (ushort)0, (ushort)0, (ushort)0, (ushort)0, 0, 1),
            Record(166),
            Record(164),
            Record(163, 1, (ushort)0),
            Record(172, 1),
            Record(174, (byte)4, (byte)1, 2.0),
            Record(174, (byte)6, (byte)2, 0.0, "x*"),
            Record(173),
            Record(164),
            Record(163, 2, (ushort)0),
            Record(170, (byte)0x07, 4.0, 20.0),
            Record(164),
            Record(163, 3, (ushort)0),
            Record(171, 1, (byte)0, 25.0, 0.0),
            Record(164),
            Record(162));

        (Worksheet sheet, XElement saved) = LoadAndSave(after: filter);

        Assert.NotNull(sheet.AutoFilter);
        XElement element = saved.Element(Ns + "autoFilter")!;
        Assert.Equal("A1:D6", (string?)element.Attribute("ref"));
        XElement[] columns = [.. element.Elements(Ns + "filterColumn")];
        Assert.Equal("1", (string?)columns[0].Element(Ns + "filters")!.Attribute("blank"));
        Assert.Equal("a", (string?)columns[0].Descendants(Ns + "filter").Single().Attribute("val"));
        Assert.Equal("month", (string?)columns[0].Descendants(Ns + "dateGroupItem").Single().Attribute("dateTimeGrouping"));
        XElement[] custom = [.. columns[1].Descendants(Ns + "customFilter")];
        Assert.Null(columns[1].Element(Ns + "customFilters")!.Attribute("and"));
        Assert.Equal(["lessThan", null], custom.Select(c => (string?)c.Attribute("operator")));
        Assert.Equal(["2", "x*"], custom.Select(c => (string)c.Attribute("val")!));
        Assert.Equal("20", (string?)columns[2].Element(Ns + "top10")!.Attribute("filterVal"));
        Assert.Equal("aboveAverage", (string?)columns[3].Element(Ns + "dynamicFilter")!.Attribute("type"));
    }

    [Theory]
    [InlineData(0x04, false, true)]
    [InlineData(0x08, true, false)]
    public void PrintGridLinesAndHeadingsAreTheirOwnBits(int flags, bool gridLines, bool headings)
    {
        Worksheet sheet = Load(after: Record(477, (ushort)flags));

        Assert.Equal((gridLines, headings), (sheet.PageSetup.PrintGridLines, sheet.PageSetup.PrintHeadings));
    }

    [Fact]
    public void FirstAndEvenPageHeadersAreKept()
    {
        byte[] headers = Record(479, (ushort)0x0B, "&COdd", None, None, "&CEven", "&CCover", None);

        (Worksheet sheet, XElement saved) = LoadAndSave(after: headers);

        Assert.Equal("&COdd", sheet.PageSetup.Header);
        XElement element = saved.Element(Ns + "headerFooter")!;
        Assert.Equal("1", (string?)element.Attribute("differentOddEven"));
        Assert.Equal("1", (string?)element.Attribute("differentFirst"));
        Assert.Equal("0", (string?)element.Attribute("scaleWithDoc"));
        Assert.Null(element.Attribute("alignWithMargins"));
        Assert.Equal("&CEven", (string?)element.Element(Ns + "evenFooter"));
        Assert.Equal("&CCover", (string?)element.Element(Ns + "firstHeader"));
    }

    [Fact]
    public void ADynamicArrayFormulaStaysOneWhenItAlsoHasValueMetadata()
    {
        // =B1:B2 in A1, as a dynamic array that shows an error with details.
        byte[] exp = Join((byte)0x01, 0);
        byte[] area = Join((byte)0x25, 0, 1, (ushort)0xC001, (ushort)0xC001);
        byte[] data = Join(Row(0), Record(49, 1), Record(50, 0), FormulaCell(0, 0, exp, Join(0)), Record(426, 0, 0, 0, 0, (byte)0, Formula(area)));

        using MemoryStream saved = Save(Workbook.Load(XlsbFile(data: data)));

        XElement cell = Part(saved, "xl/worksheets/sheet1.xml").Descendants(Ns + "c").Single(c => (string?)c.Attribute("r") == "A1");
        Assert.Equal("1", (string?)cell.Attribute("cm"));
        Assert.NotNull(Part(saved, "xl/metadata.xml").Element(Ns + "cellMetadata"));
    }

    [Fact]
    public void RowsHiddenByDefaultAndSummariesAboveStaySo()
    {
        byte[] properties = Record(147, (ushort)0, (byte)0, new byte[8], 0, 0, "");
        byte[] format = Record(485, None, (ushort)8, (ushort)300, (ushort)0x02, (ushort)0);

        using MemoryStream saved = Save(Workbook.Load(XlsbFile(data: Row(0), after: Join(properties, format))));

        XElement sheet = Part(saved, "xl/worksheets/sheet1.xml");
        Assert.Equal("1", (string?)sheet.Element(Ns + "sheetFormatPr")!.Attribute("zeroHeight"));
        XElement outline = sheet.Element(Ns + "sheetPr")!.Element(Ns + "outlinePr")!;
        Assert.Equal(("0", "0"), ((string?)outline.Attribute("summaryBelow"), (string?)outline.Attribute("summaryRight")));
    }

    [Fact]
    public void AStrongSheetPasswordAndEditableRangesAreKept()
    {
        byte[] hash = Join(4, new byte[] { 1, 2, 3, 4 }), salt = Join(2, new byte[] { 5, 6 });
        byte[] flags = Join(1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1);
        byte[] after = Join(
            Record(678, 100000, flags, hash, salt, "SHA-512"),
            Record(535, (ushort)0, flags),
            Record(680, 100000, 1, 1, 2, 1, 2, "Entry", 0, hash, salt, "SHA-512"),
            Record(536, (ushort)0, 1, 1, 2, 1, 2, "Entry", 0),
            Record(536, (ushort)0x1234, 1, 4, 4, 4, 4, "Open", 0));

        (Worksheet sheet, XElement saved) = LoadAndSave(after: after);

        XElement protection = saved.Element(Ns + "sheetProtection")!;
        Assert.Equal("SHA-512", (string?)protection.Attribute("algorithmName"));
        Assert.Equal(Convert.ToBase64String([1, 2, 3, 4]), (string?)protection.Attribute("hashValue"));
        Assert.Equal("100000", (string?)protection.Attribute("spinCount"));
        Assert.Equal(["Entry", "Open"], sheet.Protection.EditableRanges.Select(r => r.Name));
        XElement[] ranges = [.. saved.Element(Ns + "protectedRanges")!.Elements()];
        Assert.Equal("SHA-512", (string?)ranges[0].Attribute("algorithmName"));
        Assert.Equal("1234", (string?)ranges[1].Attribute("password"));
    }

    [Fact]
    public void AThresholdThatIsAFormulaStaysOne()
    {
        byte[] number = Join((byte)0x1E, (ushort)3);
        byte[] rules = Join(
            Record(461, 1, 0, 1, 0, 9, 0, 0),
            Record(463, 3, 2, -1, 1, 0, 0, 0, (ushort)0, 0, 0, 0, None),
            Record(469),
            Record(471, 7, 0.0, 1, 1, number.Length, Formula(number)),
            Record(471, 3, 0.0, 1, 1, 0),
            Record(470),
            Record(464),
            Record(462));

        (_, XElement saved) = LoadAndSave(after: rules);

        XElement first = saved.Descendants(Ns + "cfvo").First();
        Assert.Equal(("formula", "3"), ((string?)first.Attribute("type"), (string?)first.Attribute("val")));
    }

    [Fact]
    public void CustomTableStylesAreRead()
    {
        byte[] styles = Join(
            Record(278),
            Record(43, (ushort)220, (ushort)0, (ushort)400, (ushort)0, (byte)0, (byte)0, (byte)0, (byte)0, new byte[8], (byte)0, "Calibri"),
            Record(45, new byte[68]),
            Record(46, new byte[51]),
            Record(508, 1, None, None),
            Record(510, (ushort)0x04, 1, "House"),
            Record(512, 1, 0, 0),
            Record(511),
            Record(509),
            Record(279));

        using MemoryStream saved = Save(Workbook.Load(XlsbFile(
            workbookRels: [("rId8", "styles", "styles.bin")], parts: [("xl/styles.bin", styles)])));

        XElement tableStyles = Part(saved, "xl/styles.xml").Element(Ns + "tableStyles")!;
        XElement style = tableStyles.Element(Ns + "tableStyle")!;
        Assert.Equal(("House", "0", "1"), ((string)style.Attribute("name")!, (string)style.Attribute("pivot")!, (string)style.Attribute("count")!));
        Assert.Equal("headerRow", (string?)style.Element(Ns + "tableStyleElement")!.Attribute("type"));
    }

    [Fact]
    public void ATablesColumnFormulasAndFilterAreRead()
    {
        byte[] number = Join((byte)0x1E, (ushort)2);
        byte[] table = Join(
            Record(343, 0, 3, 0, 1, 0, 1, 1, 1, new byte[32], "T", "T"),
            Record(161, 0, 2, 0, 1),
            Record(163, 0, (ushort)0),
            Record(165, 0, 0),
            Record(167, "1"),
            Record(166),
            Record(164),
            Record(162),
            Record(347, 1, 0, new byte[16], None, "Qty", None),
            Record(348),
            Record(347, 2, 9, new byte[16], None, "Twice", None),
            Record(351, (byte)0, Formula(number)),
            Record(352, (byte)0, Formula(number)),
            Record(348),
            Record(344));

        Worksheet sheet = Workbook.Load(XlsbFile(
            sheetRels: [("rId2", "table", "../tables/table1.bin")], parts: [("xl/tables/table1.bin", table)])).Worksheets[0];

        SheetTable made = Assert.Single(sheet.Tables);
        Assert.Equal("2", made.Columns[1].CalculatedFormula);
        Assert.Equal("2", made.Columns[1].TotalsRowFormula);
        Assert.NotNull(made.AutoFilter);
        using MemoryStream saved = Save(sheet.Workbook);
        XElement xml = Part(saved, "xl/tables/table1.xml");
        Assert.Equal("1", (string?)xml.Descendants(Ns + "filter").Single().Attribute("val"));
    }

    [Fact]
    public void ADdeLinkKeepsItsNumberAndALinkedFilesNamesAreKept()
    {
        byte[] dde = Join(Record(360, (ushort)1, "Server", "Topic"), Record(577, "Item"), Record(578, 1, 1), Record(580, 7.0), Record(579), Record(587), Record(588));
        byte[] linked = Join(
            Record(360, (ushort)0, "rId1", None),
            Record(359, 1, "Sheet1"),
            Record(577, "Rate"),
            Record(585, 9, (byte)0x3A, (ushort)0, (ushort)0, (ushort)0, (ushort)0),
            Record(586, (ushort)0, 0, (byte)0),
            Record(587),
            Record(363, 0),
            Record(366, 0),
            Record(368, 0, 2.5),
            Record(364),
            Record(588));
        byte[] links = Join(Record(353), Record(355, "rId5"), Record(355, "rId6"), Record(362, 1, 1, -2, -2), Record(354));

        // =Rate*2 of the second link.
        byte[] tokens = Join((byte)0x39, (ushort)0, 1, (byte)0x1E, (ushort)2, (byte)0x05);
        string relationships = Relationships(("rId1", "externalLinkPath", "Prices.xlsx"))
            .Replace("Target=\"Prices.xlsx\"", "Target=\"Prices.xlsx\" TargetMode=\"External\"", StringComparison.Ordinal);

        Workbook book = Workbook.Load(XlsbFile(data: Join(Row(0), FormulaCell(0, 5, tokens)), workbook: links,
            workbookRels: [("rId5", "externalLink", "externalLinks/externalLink1.bin"), ("rId6", "externalLink", "externalLinks/externalLink2.bin")],
            parts:
            [
                ("xl/externalLinks/externalLink1.bin", dde),
                ("xl/externalLinks/externalLink2.bin", linked),
                ("xl/externalLinks/_rels/externalLink2.bin.rels", Bytes(relationships)),
            ]));

        // [2] is the file, after the DDE link.
        Assert.Equal("[2]!Rate*2", book.Worksheets[0]["A1"].Formula);
        book.Calculate();
        Assert.Equal(5.0, book.Worksheets[0]["A1"].Value.Number);
        using MemoryStream saved = Save(book);
        XElement link = Part(saved, "xl/externalLinks/externalLink1.xml").Element(Ns + "ddeLink")!;
        Assert.Equal(("Server", "Topic"), ((string)link.Attribute("ddeService")!, (string)link.Attribute("ddeTopic")!));
        Assert.Equal("7", link.Descendants(Ns + "val").Single().Value);
        XElement name = Part(saved, "xl/externalLinks/externalLink2.xml").Descendants(Ns + "definedName").Single();
        Assert.Equal(("Rate", "='Sheet1'!$A$1"), ((string)name.Attribute("name")!, (string)name.Attribute("refersTo")!));
    }

    [Fact]
    public void ManySharedFormulasForOneCellAreLookedThroughOnlySoFar()
    {
        // Ranges that all start at A1 and grow down column A, and formulas in column B that none of them holds.
        const int Count = 3000;
        byte[] number = Join((byte)0x1E, (ushort)1);
        byte[] shared = Join([.. Enumerable.Range(0, Count).Select(i => (object)Record(427, 0, i, 0, 0, Formula(number)))]);
        byte[] exp = Join((byte)0x01, 0);
        byte[] cells = Join([.. Enumerable.Range(0, Count).Select(i => (object)Join(Row(i), FormulaCell(1, 7, exp, Join(0))))]);

        Worksheet sheet = Load(data: Join(cells, shared));

        Assert.Equal("1", sheet["B1"].Formula);
        Assert.Null(sheet[$"B{Count}"].Formula);
        Assert.Equal(7.0, sheet[$"B{Count}"].Value.Number);
    }

    private static Worksheet Load(byte[]? data = null, byte[]? after = null) => Workbook.Load(XlsbFile(data: data, after: after)).Worksheets[0];

    private static (Worksheet Sheet, XElement Saved) LoadAndSave(byte[]? after = null)
    {
        Workbook book = Workbook.Load(XlsbFile(after: after));
        using MemoryStream saved = Save(book);
        return (book.Worksheets[0], Part(saved, "xl/worksheets/sheet1.xml"));
    }

    private static MemoryStream Save(Workbook book)
    {
        MemoryStream saved = new();
        book.Save(saved);
        return saved;
    }

    private static XElement Part(MemoryStream package, string name)
    {
        using ZipArchive zip = new(new MemoryStream(package.ToArray()), ZipArchiveMode.Read);
        using Stream part = zip.GetEntry(name)!.Open();
        return XElement.Load(part);
    }
}
