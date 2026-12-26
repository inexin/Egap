using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;

using static Egap.Spreadsheets.Tests.WorkbookPackages;

namespace Egap.Spreadsheets.Tests;

/// <summary>What loading XLS, XLSB and XLSX files does with records and parts shaped in unusual ways.</summary>
public sealed class BinaryLoadTests
{
    private const uint None = uint.MaxValue;
    private static readonly XNamespace Ns = XlsxSeed.Main;

    [Fact]
    public void LeavesOutAnXlsFilterTextThatHasNoCharacters()
    {
        // The hidden _FilterDatabase name gives the range, A1:D7.
        byte[] name = [.. XlsBuilder.U16(0x21), 0, 1, .. XlsBuilder.U16(11), .. XlsBuilder.U16(0), .. XlsBuilder.U16(1), .. XlsBuilder.U32(0), .. XlsBuilder.Characters("\u000D"), 0x3B, .. XlsBuilder.U16(0), .. XlsBuilder.U16(0), .. XlsBuilder.U16(6), .. XlsBuilder.U16(0), .. XlsBuilder.U16(3)];
        byte[] text = [6, 2, 0, 0, 0, 0, 1, 0, 0, 0];
        // AutoFilter12 of column B: one value, whose characters are missing too.
        byte[] header = [.. XlsBuilder.U16(0x087E), .. XlsBuilder.U16(1), .. XlsBuilder.U16(0), .. XlsBuilder.U16(6), .. XlsBuilder.U16(0), .. XlsBuilder.U16(3)];
        byte[] list = [.. header, .. XlsBuilder.U16(1), .. XlsBuilder.U32(0), .. XlsBuilder.U32(0), .. XlsBuilder.U32(0), .. XlsBuilder.U32(1), .. XlsBuilder.U32(0), .. XlsBuilder.U16(8), .. XlsBuilder.U32(0), .. XlsBuilder.U32(uint.MaxValue), .. new byte[16]];
        byte[] value = [.. XlsBuilder.U16(0x087F), .. new byte[10], 6, 2, 1, 1, 0, 0, 0, 0, 0, 0];

        Workbook book = new XlsBuilder()
            .Global(0x01AE, XlsBuilder.U16(1), XlsBuilder.U16(0x0401))
            .Global(0x0017, XlsBuilder.U16(1), XlsBuilder.U16(0), XlsBuilder.U16(0), XlsBuilder.U16(0))
            .Global(0x0018, name)
            .Sheet("Sheet1")
            .Cell(0x009B)
            .Cell(0x009D, XlsBuilder.U16(4))
            .Cell(0x009E, XlsBuilder.U16(0), XlsBuilder.U16(0x04), text, new byte[10])
            .Cell(0x087E, list)
            .Cell(0x087F, value)
            .Load();

        Assert.Empty(Saved(book, "xl/worksheets/sheet1.xml").Descendants(Ns + "filterColumn"));
    }

    [Fact]
    public void LoadsAnXlsbDrawingWhoseChoiceRequiresAReservedPrefix()
    {
        const string Xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
        string drawing = $"<xdr:wsDr xmlns:xdr=\"{Xdr}\"><xdr:twoCellAnchor>"
            + "<mc:AlternateContent xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"><mc:Choice Requires=\"xmlns xml\">"
            + "<xdr:sp><xdr:nvSpPr><xdr:cNvPr id=\"2\" name=\"Box\"/><xdr:cNvSpPr/></xdr:nvSpPr><xdr:spPr/></xdr:sp>"
            + "</mc:Choice></mc:AlternateContent><xdr:clientData/></xdr:twoCellAnchor></xdr:wsDr>";

        Workbook book = Workbook.Load(XlsbFile(
            after: Record(550, "rId1"),
            sheetRels: [("rId1", "drawing", "../drawings/drawing1.xml")],
            parts: [("xl/drawings/drawing1.xml", Bytes(drawing))]));

        Assert.Equal("Box", Assert.Single(book.Worksheets[0].Drawings).Name);
        using MemoryStream saved = new();
        book.Save(saved);
    }

    [Fact]
    public void KeepsAnXlsbFiltersValuesBeforeItsDateGroups()
    {
        byte[] group = Record(175, (ushort)2024, (ushort)1, 1, (ushort)0, (ushort)0, (ushort)0, new byte[6], 0);
        Workbook book = Workbook.Load(XlsbFile(after: Filter(Join(group, Record(167, "a"), group, Record(167, "b")))));

        XElement filters = Saved(book, "xl/worksheets/sheet1.xml").Descendants(Ns + "filters").Single();
        Assert.Equal("filter filter dateGroupItem dateGroupItem", string.Join(' ', filters.Elements().Select(e => e.Name.LocalName)));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void LoadsManyXlsbFilterValuesInLinearTime()
    {
        MemoryStream file = XlsbFile(after: Filter(Join([.. Enumerable.Repeat(Record(167, ""), 150_000)])));

        Stopwatch watch = Stopwatch.StartNew();
        Workbook.Load(file);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public void DoesNotCopyTheTextUnderEachRangeOperator()
    {
        const int Ranges = 200, Cells = 100;
        string name = new('A', 31);
        byte[] reference = Join((byte)0x3A, (ushort)0, 0, (ushort)0);
        byte[] tokens = Join([.. Enumerable.Repeat<object>(reference, Ranges), .. Enumerable.Repeat<object>((byte)0x11, Ranges - 1)]);
        byte[] exp = Join((byte)0x01, 0);
        byte[] cells = Join([.. Enumerable.Range(0, Cells).Select(i => (object)Join(Row(i), FormulaCell(1, 7, exp, Join(1))))]);
        byte[] self = Join(Record(353), Record(357), Record(362, 1, 0, 0, 0), Record(354));
        MemoryStream file = XlsbFile(Join(cells, Record(427, 0, Cells - 1, 1, 1, Formula(tokens))), workbook: self, sheets: Sheet("rId1", name));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Workbook book = Workbook.Load(file);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        string formula = book.Worksheets[0]["B1"].Formula!;
        Assert.StartsWith($"{name}!$A$1:'{name}'!$A$1", formula);
        Assert.Equal(Ranges - 1, formula.Split($":'{name}'!").Length - 1);
        Assert.True(allocated < 60_000_000, $"Allocated {allocated} bytes.");
    }

    [Theory]
    [InlineData("validation")]
    [InlineData("rule")]
    [InlineData("threshold")]
    public void CountsTheFormulasOfValidationsAndConditionalFormatsAgainstTheLimit(string kind)
    {
        // A defined name of 255 characters, which five bytes of a formula write out.
        byte[] name = Record(39, 0, (byte)0, -1, new string('x', 255), Formula(Join((byte)0x1E, (ushort)1)), -1);
        byte[] text = Join((byte)0x23, 1);
        byte[] one = kind switch
        {
            "validation" => Record(64, 0, 1, 0, 0, 0, 0, None, None, None, None, Formula(text), Formula([])),
            "rule" => Rule(text),
            _ => Record(471, 7, 0.0, 0, 0, text.Length, Formula(text)),
        };
        byte[] many = Join([.. Enumerable.Repeat<object>(one, 3000)]);
        byte[] after = kind switch
        {
            "validation" => Join(Record(573), many, Record(574)),
            "rule" => Conditional(many),
            _ => Conditional(Join(Rule([]), Record(469), many, Record(470), Record(464))),
        };
        WorkbookLoadOptions options = new() { Limits = new DocumentLimits { MaxTotalSize = 1 << 20 } };

        Assert.Throws<DocumentLimitException>(() => Workbook.Load(XlsbFile(after: after, workbook: name), options));
    }

    [Fact]
    public void CutsALinkedXlsbSheetNameToExcelsLength()
    {
        string relationships = Relationships(("rId1", "externalLinkPath", "Prices.xlsx"))
            .Replace("Target=\"Prices.xlsx\"", "Target=\"Prices.xlsx\" TargetMode=\"External\"", StringComparison.Ordinal);
        byte[] link = Join(Record(360, (ushort)0, "rId1", None), Record(359, 1, new string('S', 500)), Record(588));
        byte[] links = Join(Record(353), Record(355, "rId5"), Record(362, 1, 0, 0, 0), Record(354));
        byte[] tokens = Join((byte)0x3A, (ushort)0, 0, (ushort)0);

        Workbook book = Workbook.Load(XlsbFile(
            data: Join(Row(0), FormulaCell(0, 5, tokens)),
            workbook: links,
            workbookRels: [("rId5", "externalLink", "externalLinks/externalLink1.bin")],
            parts: [("xl/externalLinks/externalLink1.bin", link), ("xl/externalLinks/_rels/externalLink1.bin.rels", Bytes(relationships))]));

        Assert.Equal($"[1]{new string('S', 31)}!$A$1", book.Worksheets[0]["A1"].Formula);
    }

    [Fact]
    public void KeepsAsManyXlsbColorsAsARuleCanHave()
    {
        byte[] color = Record(564, (byte)5, (byte)0, (ushort)0, (byte)255, (byte)0, (byte)0, (byte)255);
        byte[] after = Conditional(Join(Rule([]), Record(469), Join([.. Enumerable.Repeat<object>(color, 1000)]), Record(470), Record(464)));

        Workbook book = Workbook.Load(XlsbFile(after: after));

        Assert.Equal(3, Saved(book, "xl/worksheets/sheet1.xml").Descendants(Ns + "color").Count());
    }

    [Theory]
    [InlineData(467, 468, 2)]
    [InlineData(469, 470, 3)]
    [InlineData(465, 466, 5)]
    public void KeepsAsManyXlsbThresholdsAsARuleCanHave(int begin, int end, int most)
    {
        byte[] threshold = Record(471, 1, 1.0, 0, 1, 0);
        byte[] scale = Record(begin, new byte[12]);
        byte[] after = Conditional(Join(Rule([]), scale, Join([.. Enumerable.Repeat<object>(threshold, 1000)]), Record(end), Record(464)));

        Workbook book = Workbook.Load(XlsbFile(after: after));

        Assert.Equal(most, Saved(book, "xl/worksheets/sheet1.xml").Descendants(Ns + "cfvo").Count());
    }

    [Fact]
    public void ReadsOneSetOfValuesForADdeItem()
    {
        byte[] start = Record(578, 3, 1);
        byte[] number = Record(580, 7.0);
        byte[] link = Join(Record(360, (ushort)1, "Server", "Topic"), Record(577, "Item"), start, number, start, number, start, number, Record(579), Record(588));
        byte[] links = Join(Record(353), Record(355, "rId5"), Record(354));

        Workbook book = Workbook.Load(XlsbFile(workbook: links,
            workbookRels: [("rId5", "externalLink", "externalLinks/externalLink1.bin")],
            parts: [("xl/externalLinks/externalLink1.bin", link)]));

        XElement values = Saved(book, "xl/externalLinks/externalLink1.xml").Descendants(Ns + "values").Single();
        Assert.Equal(3, values.Elements(Ns + "value").Count());
    }

    [Fact]
    public void SharesTheValuesOfALinkPartThatIsNamedOftener()
    {
        const int Times = 50;
        string link = $"<externalLink xmlns=\"{Main}\"><externalBook><sheetNames><sheetName val=\"S\"/></sheetNames>"
            + "<sheetDataSet><sheetData sheetId=\"0\"><row r=\"1\"><cell r=\"A1\"><v>7</v></cell></row></sheetData></sheetDataSet></externalBook></externalLink>";
        string formulas = string.Concat(Enumerable.Range(1, Times).Select(i => $"<row r=\"{i}\"><c r=\"A{i}\"><f>[{i}]S!A1</f></c></row>"));
        string references = string.Concat(Enumerable.Repeat("<externalReference r:id=\"rId5\"/>", Times));
        MemoryStream file = XlsxFile(formulas,
            sheets: $"<sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/></sheets><externalReferences>{references}</externalReferences><sheets>",
            workbookRels: [("rId5", "externalLink", "externalLinks/externalLink1.xml")],
            parts: [("xl/externalLinks/externalLink1.xml", link)]);

        Workbook book = Workbook.Load(file);
        book.CalculateFull();

        Assert.Equal(Times, book.ExternalBooks.Count);
        Assert.Same(book.ExternalBooks[0].Sheets[0], book.ExternalBooks[Times - 1].Sheets[0]);
        Assert.Equal(7, book.Worksheets[0][$"A{Times}"].Value.Number);
    }

    [Fact]
    public void SavesAnXlsWorkbookWhoseNamesHoldCharactersXmlCannot()
    {
        // A chart sheet and a defined name with a control character, and a name whose formula is a string with one.
        static byte[] Name(string name, byte[] tokens) => [.. XlsBuilder.U16(0), 0, (byte)name.Length, .. XlsBuilder.U16(tokens.Length), .. XlsBuilder.U16(0), .. XlsBuilder.U16(0), .. XlsBuilder.U32(0), .. XlsBuilder.Characters(name), .. tokens];
        byte[] bell = [0x17, 3, 0, (byte)'a', 7, (byte)'b'];
        byte[] one = [0x1E, 1, 0];
        XlsBuilder builder = new XlsBuilder()
            .Global(0x0018, Name("My\u0001Name", one))
            .Global(0x0018, Name("Bell", bell))
            .Sheet("Sheet1")
            .Sheet("Chart\u00011", type: 2)
            .Cell(0x1001, [0, 0])
            .Cell(0x1002, new byte[16])
            .Cell(0x1033)
            .Cell(0x1041, [0, 0], new byte[16])
            .Cell(0x1033)
            .Cell(0x1014, new byte[20])
            .Cell(0x1033)
            .Cell(0x1017, new byte[6])
            .Cell(0x1034)
            .Cell(0x1034)
            .Cell(0x1034)
            .Cell(0x1034);

        Workbook book = builder.Load();

        Assert.Equal("Chart1", Assert.Single(book.ChartSheets).Name);
        Assert.Equal(["MyName", "Bell"], book.Names.Select(n => n.Name));
        Assert.Equal("\"a\u0007b\"", book.Names["Bell"].Formula);
        Assert.Equal("\"a_x0007_b\"", Saved(book, "xl/workbook.xml").Descendants(Ns + "definedName").Last().Value);
    }

    [Fact]
    public void SavesAnXlsbWorkbookWhoseNamesAndCommentsHoldCharactersXmlCannot()
    {
        byte[] name = Record(39, 0, (byte)0, -1, "My\u0001Name", Formula(Join((byte)0x1E, (ushort)1)), "c\u0007d");

        Workbook book = Workbook.Load(XlsbFile(workbook: name));

        DefinedName read = Assert.Single(book.Names);
        Assert.Equal("MyName", read.Name);
        using MemoryStream saved = new();
        book.Save(saved);
        saved.Position = 0;
        Assert.Equal("c\u0007d", Assert.Single(Workbook.Load(saved).Names).Comment);
    }

    [Fact]
    public void KeepsTheDefaultWidthOfASpanToTheLastColumnOverTheStandardWidth()
    {
        // Columns F to IV are 20 wide, and the standard width, which comes after them, is 12.
        Worksheet sheet = new XlsBuilder().Sheet("Sheet1")
            .Cell(0x007D, XlsBuilder.U16(5), XlsBuilder.U16(255), XlsBuilder.U16(20 * 256), XlsBuilder.U16(15), XlsBuilder.U16(0), [0, 0])
            .Cell(0x0099, XlsBuilder.U16(12 * 256))
            .Load().Worksheets[0];

        Assert.Equal(20, sheet.DefaultColumnWidth!.Value, 0.2);
        Assert.Equal(12, sheet.Columns["A"].Width!.Value, 0.2);
        Assert.Null(sheet.Columns["F"].Width);
    }

    [Fact]
    public void ReadsSharedFormulasNamedByTheCellTheyFollow()
    {
        // Each range starts one row above the first cell that uses it, so no range starts where the cells point.
        const int Formulas = 5_000, Cells = 10;
        XlsBuilder builder = new XlsBuilder().Sheet("Sheet1");
        for (int i = 0; i < Formulas; i++)
        {
            int anchor = (i * Cells) + 1;
            byte[] pointer = [0x01, .. XlsBuilder.U16(anchor), .. XlsBuilder.U16(0)];
            byte[] range = [.. XlsBuilder.U16(anchor - 1), .. XlsBuilder.U16(anchor + Cells - 1), 0, 0, .. XlsBuilder.U16(1), .. XlsBuilder.U16(3), 0x1E, .. XlsBuilder.U16(1)];
            builder.Cell(0x0006, XlsBuilder.Formula(anchor, 0, 1, pointer)).Cell(0x04BC, range);
            for (int row = anchor + 1; row < anchor + Cells; row++)
            {
                builder.Cell(0x0006, XlsBuilder.Formula(row, 0, 1, pointer));
            }
        }

        Worksheet sheet = builder.Load().Worksheets[0];

        Assert.Equal("1", sheet[$"A{(Formulas * Cells) + 1}"].Formula);
    }

    [Fact]
    public void KeepsVisibleBlankRowsOfAnXlsSheetThatHidesTheRest()
    {
        // DEFAULTROWHEIGHT with fDyZero, and a ROW record of the default height for the blank row 3.
        byte[] row = [.. XlsBuilder.U16(2), .. XlsBuilder.U16(0), .. XlsBuilder.U16(1), .. XlsBuilder.U16(255), .. XlsBuilder.U32(0), .. XlsBuilder.U16(0x100), .. XlsBuilder.U16(15)];
        Workbook book = new XlsBuilder().Sheet("Sheet1")
            .Cell(0x0225, XlsBuilder.U16(2), XlsBuilder.U16(255))
            .Cell(0x0208, row)
            .Load();

        Assert.Equal("3", (string?)Saved(book, "xl/worksheets/sheet1.xml").Descendants(Ns + "row").Single().Attribute("r"));
    }

    [Fact]
    public void KeepsVisibleBlankRowsOfAnXlsbSheetThatHidesTheRest()
    {
        // BrtWsFmtInfo with fDyZero before the sheet data.
        MemoryStream file = XlsbFile(data: Record(0, 2, 0, (ushort)255, (byte)0, (byte)0, (byte)0, 0),
            before: Record(485, -1, (ushort)8, (ushort)255, (ushort)2, (byte)0, (byte)0));

        XElement saved = Saved(Workbook.Load(file), "xl/worksheets/sheet1.xml");

        Assert.Equal("3", (string?)saved.Descendants(Ns + "row").Single().Attribute("r"));
    }

    [Fact]
    public void KeepsVisibleBlankRowsOfAnXlsxSheetThatHidesTheRest()
    {
        Workbook book = Workbook.Load(XlsxFile("<row r=\"3\"/>", before: "<sheetFormatPr defaultRowHeight=\"15\" zeroHeight=\"1\"/>"));

        Assert.Equal("3", (string?)Saved(book, "xl/worksheets/sheet1.xml").Descendants(Ns + "row").Single().Attribute("r"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DoesNotCountRemovedChartsAgainstTheChartCellLimit(bool removeSheet)
    {
        // The limit lets the workbook's charts read 2,048 cells; each chart reads 400.
        Workbook book = Workbook.Create();
        for (int row = 0; row < 400; row++)
        {
            book.Worksheets[0].Cells[row, 0].Value = row;
        }

        using MemoryStream file = new();
        book.Save(file);
        file.Position = 0;
        book = Workbook.Load(file, new WorkbookLoadOptions { Limits = new DocumentLimits { MaxTotalSize = 2 << 20 } });
        RangeAddress data = RangeAddress.Parse("A1:A400");

        SheetDrawing? last = null;
        for (int i = 0; i < 8; i++)
        {
            Worksheet sheet = removeSheet ? book.Worksheets.Add() : book.Worksheets[0];
            if (removeSheet)
            {
                for (int row = 0; row < 400; row++)
                {
                    sheet.Cells[row, 0].Value = row;
                }
            }

            if (last is not null && !removeSheet)
            {
                sheet.Drawings.Remove(last);
            }

            last = sheet.Drawings.AddChart(RangeAddress.Parse("C1:H10"), ChartType.Line, data);
            IReadOnlyList<double?> numbers = last.Chart!.Plots[0].Series[0].Values.Numbers;
            Assert.Equal((400, (double?)399), (numbers.Count, numbers.Count > 0 ? numbers[^1] : null));
            if (removeSheet)
            {
                book.Worksheets.Remove(sheet);
                last = null;
            }
        }
    }

    // An AutoFilter of A1:A3 with one column of the listed values.
    private static byte[] Filter(byte[] values) =>
        Join(Record(161, 0, 2, 0, 0), Record(163, 0, (ushort)0), Record(165, 0, 0), values, Record(166), Record(164), Record(162));

    // BrtBeginConditionalFormatting of A1, around its rules.
    private static byte[] Conditional(byte[] rules) => Join(Record(461, 1, 0, 1, 0, 0, 0, 0), rules, Record(462));

    // BrtBeginCFRule: an expression with one formula, or none.
    private static byte[] Rule(byte[] tokens) => Record(463, 2, 1, -1, 1, 0, new byte[8], (ushort)0,
        tokens.Length > 0 ? tokens.Length : 0, 0, 0, None, tokens.Length > 0 ? Formula(tokens) : []);

    private static XElement Saved(Workbook book, string part)
    {
        using MemoryStream saved = new();
        book.Save(saved);
        using ZipArchive zip = new(saved, ZipArchiveMode.Read);
        using Stream stream = zip.GetEntry(part)!.Open();
        return XElement.Load(stream);
    }

    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    [Fact]
    public void SavesAnXlsbNotesPictureFillWithItsImage()
    {
        static string Shape(int row, string relid) =>
            $"<v:shape id=\"_x0000_s{1025 + row}\"><v:fill o:relid=\"{relid}\" type=\"frame\"/><x:ClientData ObjectType=\"Note\"><x:Row>{row}</x:Row><x:Column>0</x:Column></x:ClientData></v:shape>";
        static byte[] Note(int row) => [.. Record(635, 0, row, row, 0, 0), .. Record(637, (byte)0, "note"), .. Record(636)];
        string vml = "<xml xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:o=\"urn:schemas-microsoft-com:office:office\" xmlns:x=\"urn:schemas-microsoft-com:office:excel\">"
            + Shape(0, "rId1") + Shape(1, "rId9") + Shape(2, "rId1") + "</xml>";
        Workbook book = Workbook.Load(XlsbFile(after: Record(551, "rId2"),
            sheetRels: [("rId1", "comments", "../comments1.bin"), ("rId2", "vmlDrawing", "../drawings/vmlDrawing1.vml")],
            parts:
            [
                ("xl/comments1.bin", Join(Record(632, "a"), Note(0), Note(1), Note(2))),
                ("xl/drawings/vmlDrawing1.vml", Bytes(vml)),
                ("xl/drawings/_rels/vmlDrawing1.vml.rels", Bytes(Relationships(("rId1", "image", "../media/image1.png")))),
                ("xl/media/image1.png", Png),
            ]));
        using MemoryStream saved = new();
        book.Save(saved);

        Dictionary<string, byte[]> parts = XlsxSeed.Parts(saved);
        XElement rel = XlsxSeed.Xml(parts, "xl/drawings/_rels/vmlDrawing1.vml.rels").Root!.Elements().Single();
        Assert.Equal(Png, parts["xl/media/" + Path.GetFileName((string)rel.Attribute("Target")!)]);
        XNamespace v = "urn:schemas-microsoft-com:vml";
        XName relid = XName.Get("relid", "urn:schemas-microsoft-com:office:office");
        List<XElement> fills = [.. XlsxSeed.Xml(parts, "xl/drawings/vmlDrawing1.vml").Root!.Elements(v + "shape").Select(s => s.Element(v + "fill")!)];
        Assert.Equal([(string)rel.Attribute("Id")!, null, (string)rel.Attribute("Id")!], fills.Select(f => (string?)f.Attribute(relid)));
        Assert.Null(fills[1].Attribute("type"));
    }

    [Fact]
    public void WritesPicturesThatShareTheirDataOnce()
    {
        Workbook book = Workbook.Create();
        foreach (Worksheet sheet in (Worksheet[])[book.Worksheets.Add("a"), book.Worksheets.Add("b")])
        {
            sheet.Drawings.AddPicture(CellAddress.Parse("A1"), Png, 10, 10);
            sheet.Drawings.AddPicture(CellAddress.Parse("C1"), Png, 10, 10);
        }

        using MemoryStream saved = new();
        book.Save(saved);

        Dictionary<string, byte[]> parts = XlsxSeed.Parts(saved);
        Assert.Single(parts.Keys, k => k.StartsWith("xl/media/", StringComparison.Ordinal));
        foreach (string drawing in (string[])["xl/drawings/_rels/drawing1.xml.rels", "xl/drawings/_rels/drawing2.xml.rels"])
        {
            Assert.Single(XlsxSeed.Xml(parts, drawing).Root!.Elements());
        }
    }

    [Fact]
    public void KeepsAnXlsbCustomViewsPageSetupAndBreaksOffTheSheet()
    {
        byte[] view =
        [
            .. Record(422),
            .. Record(392), .. Record(396, 5, 0, 16383, 1), .. Record(393),
            .. Record(476, 2.0, 2.0, 2.0, 2.0, 1.0, 1.0),
            .. Record(479, (ushort)0, "view header", "view footer"), .. Record(480),
            .. Record(425),
        ];
        Workbook book = Workbook.Load(XlsbFile(after: view));

        PageSetup page = book.Worksheets[0].PageSetup;
        Assert.Empty(page.RowBreaks);
        Assert.Equal(0.7, page.LeftMargin);
        Assert.Null(page.Header);
        Assert.Null(page.Footer);
    }

    [Fact]
    public void OpensASavedWorkbookOnItsSelectedSheet()
    {
        Workbook book = Workbook.Create();
        book.Worksheets.Add("hidden").Visibility = SheetVisibility.Hidden;
        book.Worksheets.Add("first");
        book.Worksheets.Add("open").View.Selected = true;
        using MemoryStream saved = new();
        book.Save(saved);

        XElement view = XlsxSeed.Xml(XlsxSeed.Parts(saved), "xl/workbook.xml").Root!.Element(Ns + "bookViews")!.Element(Ns + "workbookView")!;
        Assert.Equal("3", (string?)view.Attribute("activeTab"));
    }
}
