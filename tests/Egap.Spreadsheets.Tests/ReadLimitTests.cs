using System.Diagnostics;
using System.IO.Compression;
using System.Text;

using Egap.Documents;

using static Egap.Spreadsheets.Tests.WorkbookPackages;

namespace Egap.Spreadsheets.Tests;

/// <summary>
/// What loading and saving XLSX and XLSB files is held to: how often a part is read, how long formulas and references may be,
/// how deep XML may nest, and places past the sheet's edge.
/// </summary>
public sealed class ReadLimitTests
{
    private const string Xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private const string Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private static WorkbookLoadOptions Total(long bytes) => new() { Limits = new DocumentLimits { MaxTotalSize = bytes } };

    private static string Filler(int elements) => string.Concat(Enumerable.Repeat("<x/>", elements));

    private static string Table(string name, int filler = 0) =>
        $"<table xmlns=\"{Main}\" id=\"1\" name=\"{name}\" displayName=\"{name}\" ref=\"A1:A3\"><tableColumns count=\"1\">"
        + $"<tableColumn id=\"1\" name=\"h\"/></tableColumns>{Filler(filler)}</table>";

    private static string Frame(string id = "rId1", string name = "Chart 1") =>
        $"<xdr:graphicFrame macro=\"\"><xdr:nvGraphicFramePr><xdr:cNvPr id=\"2\" name=\"{name}\"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr>"
        + $"<xdr:xfrm/><a:graphic><a:graphicData uri=\"{C}\"><c:chart xmlns:c=\"{C}\" r:id=\"{id}\"/></a:graphicData></a:graphic></xdr:graphicFrame>";

    private static string Anchor(string content) =>
        "<xdr:twoCellAnchor><xdr:from><xdr:col>1</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>1</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>"
        + "<xdr:to><xdr:col>5</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>9</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>"
        + content + "<xdr:clientData/></xdr:twoCellAnchor>";

    private static string Drawing(string anchors, string rootAttributes = "") =>
        $"<xdr:wsDr xmlns:xdr=\"{Xdr}\" xmlns:a=\"{A}\" xmlns:r=\"{Rel.TrimEnd('/')}\"{rootAttributes}>{anchors}</xdr:wsDr>";

    private static string Chart(string reference = "Sheet1!$A$1", string extra = "") =>
        $"<c:chartSpace xmlns:c=\"{C}\" xmlns:a=\"{A}\">{extra}<c:chart><c:plotArea><c:layout/><c:barChart><c:barDir val=\"col\"/>"
        + "<c:grouping val=\"clustered\"/><c:ser><c:idx val=\"0\"/><c:order val=\"0\"/>"
        + $"<c:val><c:numRef><c:f>{reference}</c:f></c:numRef></c:val></c:ser><c:axId val=\"1\"/><c:axId val=\"2\"/></c:barChart>"
        + "<c:catAx><c:axId val=\"1\"/><c:crossAx val=\"2\"/></c:catAx><c:valAx><c:axId val=\"2\"/><c:crossAx val=\"1\"/></c:valAx>"
        + "</c:plotArea></c:chart></c:chartSpace>";

    private static MemoryStream XlsbWithDrawing(string anchors, string chart, string rootAttributes = "") => XlsbFile(
        Join(Row(0), NumberCell(0, 7)),
        Record(550, "rId1"),
        sheetRels: [("rId1", "drawing", "../drawings/drawing1.xml")],
        parts:
        [
            ("xl/drawings/drawing1.xml", Bytes(Drawing(anchors, rootAttributes))),
            ("xl/drawings/_rels/drawing1.xml.rels", Bytes(Relationships(("rId1", "chart", "../charts/chart1.xml")))),
            ("xl/charts/chart1.xml", Bytes(chart)),
        ]);

    private static MemoryStream XlsxWithDrawing(string chart, string anchors, string after = "<drawing r:id=\"rId1\"/>") => XlsxFile(
        "<row r=\"1\"><c r=\"A1\"><v>7</v></c></row>",
        after,
        [("rId1", "drawing", "../drawings/drawing1.xml")],
        [
            ("xl/drawings/drawing1.xml", Drawing(anchors)),
            ("xl/drawings/_rels/drawing1.xml.rels", Relationships(("rId1", "chart", "../charts/chart1.xml"))),
            ("xl/charts/chart1.xml", chart),
        ]);

    private static string Part(MemoryStream package, string name)
    {
        package.Position = 0;
        using ZipArchive zip = new(package, ZipArchiveMode.Read, leaveOpen: true);
        using StreamReader reader = new(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static MemoryStream Saved(Workbook book)
    {
        MemoryStream saved = new();
        book.Save(saved);
        saved.Position = 0;
        return saved;
    }

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusesTwoSheetsOfOnePart(bool binary)
    {
        MemoryStream file = binary
            ? XlsbFile(Join(Row(0), NumberCell(0, 1)), sheets: Join(Sheet("rId1", "One"), Sheet("rId1", "Two")))
            : XlsxFile("<row r=\"1\"><c r=\"A1\"><v>1</v></c></row>", sheets: "<sheet name=\"One\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Two\" sheetId=\"2\" r:id=\"rId1\"/>");
        Assert.Throws<DocumentException>(() => Workbook.Load(file));
    }

    [Fact]
    public void ReadsATablePartNamedOftenOnce()
    {
        MemoryStream file = XlsxFile(
            "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>h</t></is></c></row>",
            "<tableParts>" + string.Concat(Enumerable.Repeat("<tablePart r:id=\"rId1\"/>", 500)) + "</tableParts>",
            [("rId1", "table", "../tables/table1.xml")],
            [("xl/tables/table1.xml", Table("Stock", 5000))]);

        Workbook? book = null;
        long allocated = Allocated(() => book = Workbook.Load(file));

        Assert.Equal("Stock", Assert.Single(book!.Worksheets[0].Tables).Name);
        Assert.True(allocated < 40_000_000, $"Allocated {allocated} bytes.");
    }

    [Fact]
    public void ReadsOneDrawingASheet()
    {
        MemoryStream file = XlsxWithDrawing(Chart(), Anchor(Frame()), "<drawing r:id=\"rId1\"/><drawing r:id=\"rId1\"/><drawing r:id=\"rId1\"/>");
        Workbook book = Workbook.Load(file);
        Assert.Single(book.Worksheets[0].Drawings);
        Assert.Single(Workbook.Load(Saved(book)).Worksheets[0].Drawings);
    }

    [Fact]
    public void CountsAChartPartReadAgainAgainstTheLimit()
    {
        // Each frame of an XLSB file gets its own copy of its chart, so each frame reads the part.
        string chart = Chart(extra: Filler(5000));
        Workbook two = Workbook.Load(XlsbWithDrawing(Anchor(Frame()) + Anchor(Frame(name: "Chart 2")), chart), Total(8 << 20));
        Assert.Equal(2, two.Worksheets[0].Drawings.Count);
        Assert.NotSame(two.Worksheets[0].Drawings[0].Chart, two.Worksheets[0].Drawings[1].Chart);

        MemoryStream often = XlsbWithDrawing(string.Concat(Enumerable.Repeat(Anchor(Frame()), 20)), chart);
        Assert.Throws<DocumentLimitException>(() => Workbook.Load(often, Total(8 << 20)));
    }

    [Fact]
    public void CountsAChartPartNamedByManyFramesAgainstTheLimit()
    {
        // Each frame gets its own copy of its chart, so each frame reads the part.
        string chart = Chart(extra: Filler(5000));
        Workbook two = Workbook.Load(XlsxWithDrawing(chart, Anchor(Frame()) + Anchor(Frame(name: "Chart 2"))), Total(8 << 20));
        Assert.NotSame(two.Worksheets[0].Drawings[0].Chart, two.Worksheets[0].Drawings[1].Chart);

        MemoryStream often = XlsxWithDrawing(chart, string.Concat(Enumerable.Repeat(Anchor(Frame()), 20)));
        Assert.Throws<DocumentLimitException>(() => Workbook.Load(often, Total(8 << 20)));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(20)]
    public void CountsAChartPartNamedByManyChartSheetsAgainstTheLimit(int count)
    {
        IEnumerable<int> pages = Enumerable.Range(1, count);
        MemoryStream file = XlsxFile(
            sheets: "<sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/>"
                + string.Concat(pages.Select(n => $"<sheet name=\"Page{n}\" sheetId=\"{n + 1}\" r:id=\"rId{n + 1}\"/>")),
            workbookRels: [.. pages.Select(n => ($"rId{n + 1}", "chartsheet", $"chartsheets/sheet{n}.xml"))],
            parts:
            [
                .. pages.Select(n => ($"xl/chartsheets/sheet{n}.xml", $"<chartsheet xmlns=\"{Main}\" xmlns:r=\"{Rel.TrimEnd('/')}\"><drawing r:id=\"rId1\"/></chartsheet>")),
                .. pages.Select(n => ($"xl/chartsheets/_rels/sheet{n}.xml.rels", Relationships(("rId1", "drawing", "../drawings/drawing1.xml")))),
                ("xl/drawings/drawing1.xml", Drawing(Anchor(Frame()))),
                ("xl/drawings/_rels/drawing1.xml.rels", Relationships(("rId1", "chart", "../charts/chart1.xml"))),
                ("xl/charts/chart1.xml", Chart(extra: Filler(5000))),
            ]);

        if (count == 2)
        {
            Assert.All(Workbook.Load(file, Total(8 << 20)).ChartSheets, page => Assert.NotNull(page.Chart));
        }
        else
        {
            Assert.Throws<DocumentLimitException>(() => Workbook.Load(file, Total(8 << 20)));
        }
    }

    [Fact]
    public void CountsALinkPartReadAgainAgainstTheLimit()
    {
        byte[] link = Join(Record(360, (ushort)0, "rId1", new byte[] { 255, 255, 255, 255 }), Record(359, 1, new string('s', 2000)), Record(588));
        MemoryStream file = XlsbFile(
            workbook: Join([.. Enumerable.Repeat(Record(355, "rId2"), 100)]),
            workbookRels: [("rId2", "externalLink", "externalLinks/externalLink1.bin")],
            parts: [("xl/externalLinks/externalLink1.bin", link)]);
        Assert.Throws<DocumentLimitException>(() => Workbook.Load(file, Total(8 << 20)));
    }

    [Fact]
    public void KeepsTheValueOfAFormulaPastExcelsLength()
    {
        byte[] tokens = Join((byte)0x1E, (ushort)1, Enumerable.Repeat((byte)0x12, 20_000).ToArray());
        Workbook book = Workbook.Load(XlsbFile(Join(Row(0), FormulaCell(0, 5, tokens))));
        Cell cell = book.Worksheets[0]["A1"];
        Assert.Null(cell.Formula);
        Assert.Equal(5, cell.Value.Number);
    }

    [Fact]
    public void WritesALongFormulaWithoutCopyingItAtEveryOperator()
    {
        byte[] tokens = Join((byte)0x1E, (ushort)1, Enumerable.Repeat((byte)0x13, 16_000).ToArray());
        MemoryStream file = XlsbFile(Join(Row(0), FormulaCell(0, 1, tokens)));

        Workbook? book = null;
        long allocated = Allocated(() => book = Workbook.Load(file));

        Assert.Equal(new string('-', 16_000) + "1", book!.Worksheets[0]["A1"].Formula);
        Assert.True(allocated < 40_000_000, $"Allocated {allocated} bytes.");
    }

    [Fact]
    public void LimitsTheTextASharedFormulaMakesOverItsCells()
    {
        // One shared formula, a text of 1,000 characters, in 1,000 cells.
        byte[] text = Join((byte)0x17, (ushort)1000, Encoding.Unicode.GetBytes(new string('t', 1000)));
        byte[] expression = Join((byte)0x01, 0);
        List<object> data = [Row(0), FormulaCell(0, 1, expression, Join(0)), Record(427, 0, 999, 0, 0, Formula(text))];
        for (int row = 1; row < 1000; row++)
        {
            data.Add(Row(row));
            data.Add(FormulaCell(0, 1, expression, Join(0)));
        }

        MemoryStream file = XlsbFile(Join([.. data]));
        Assert.Equal("\"" + new string('t', 1000) + "\"", Workbook.Load(file).Worksheets[0]["A1000"].Formula);

        file.Position = 0;
        Assert.Throws<DocumentLimitException>(() => Workbook.Load(file, Total(1 << 20)));
    }

    [Fact]
    public void KeepsTheLastOfAPropertyADifferentialFormatStatesTwice()
    {
        // Wrap text, diagonalUp, the fill's pattern and locked, each twice.
        static byte[] Twice(int type) => Join((ushort)type, (ushort)5, (byte)0, (ushort)type, (ushort)5, (byte)1);
        byte[] format = Record(507, (ushort)0, (ushort)0, (ushort)8, Twice(0x14), Twice(0x0D), Twice(0x00), Twice(0x2B));
        byte[] styles = Join(Record(278), format, Record(279));
        MemoryStream file = XlsbFile(
            Join(Row(0), NumberCell(0, 1)),
            workbookRels: [("rId2", "styles", "styles.bin")],
            parts: [("xl/styles.bin", styles)]);
        Assert.Single(Workbook.Load(file).Worksheets);

        Xlsb.XlsbStyles read = new();
        read.Read(styles);
        Assert.Contains("wrapText=\"1\"", read.Document!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ReadsTheBinaryWorkbooksTheme()
    {
        string theme = $"<a:theme xmlns:a=\"{A}\" name=\"House\"><a:themeElements><a:clrScheme name=\"House\">"
            + "<a:accent1><a:srgbClr val=\"FF0000\"/></a:accent1></a:clrScheme></a:themeElements></a:theme>";
        Workbook book = Workbook.Load(XlsbFile(
            Join(Row(0), NumberCell(0, 1)),
            workbookRels: [("rId2", "theme", "theme/theme1.xml")],
            parts: [("xl/theme/theme1.xml", Bytes(theme))]));

        Assert.Equal(0xFF0000u, Printing.SheetColors.ReadTheme(System.Xml.Linq.XDocument.Parse(theme))![4]);
        Assert.Equal(255, Printing.SheetColors.For(book).Resolve(CellColor.FromTheme(4), default).R);
        Assert.Equal(0, Printing.SheetColors.For(book).Resolve(CellColor.FromTheme(4), default).G);

        MemoryStream saved = Saved(book);
        Assert.Contains("FF0000", Part(saved, "xl/theme/theme1.xml"), StringComparison.Ordinal);
        Assert.Contains("theme/theme1.xml", Part(saved, "xl/_rels/workbook.xml.rels"), StringComparison.Ordinal);
        saved.Position = 0;
        Assert.Equal(255, Printing.SheetColors.For(Workbook.Load(saved)).Resolve(CellColor.FromTheme(4), default).R);
    }

    [Fact]
    public void ReadsObjectsInAMarkupCompatibilityBlockOfABinaryWorkbook()
    {
        const string a14 = "http://schemas.microsoft.com/office/drawing/2010/main";
        string shape = "<xdr:sp macro=\"\" textlink=\"\"><xdr:nvSpPr><xdr:cNvPr id=\"3\" name=\"Equation\"/><xdr:cNvSpPr/></xdr:nvSpPr>"
            + "<xdr:spPr/><xdr:txBody><a:bodyPr/><a:p><a:r><a:t>x</a:t></a:r></a:p></xdr:txBody></xdr:sp>";
        static string Wrapped(string requires, string content) =>
            $"<mc:AlternateContent xmlns:mc=\"{Mc}\"><mc:Choice Requires=\"{requires}\">{content}</mc:Choice><mc:Fallback/></mc:AlternateContent>";
        Workbook book = Workbook.Load(XlsbWithDrawing(
            Anchor(Wrapped("a14", Frame())) + Anchor(Wrapped("a14", shape)), Chart(), $" xmlns:a14=\"{a14}\""));

        Assert.Equal([SheetDrawingKind.Chart, SheetDrawingKind.Shape], book.Worksheets[0].Drawings.Select(d => d.Kind));
        Assert.Equal("Equation", book.Worksheets[0].Drawings[1].Name);
        Assert.Equal("x", book.Worksheets[0].Drawings[1].Text);

        MemoryStream saved = Saved(book);
        Assert.Contains($"xmlns:a14=\"{a14}\"", Part(saved, "xl/drawings/drawing1.xml"), StringComparison.Ordinal);
        saved.Position = 0;
        Assert.Equal([SheetDrawingKind.Chart, SheetDrawingKind.Shape], Workbook.Load(saved).Worksheets[0].Drawings.Select(d => d.Kind));
    }

    [Fact]
    public void ReadsAChartReferenceInManyParenthesesInOnePass()
    {
        string reference = new string('(', 10_000) + "Sheet1!$A$1" + new string(')', 10_000);
        Workbook book = Workbook.Load(XlsxWithDrawing(Chart(reference), Anchor(Frame())));
        SheetDrawing drawing = book.Worksheets[0].Drawings[0];
        Assert.NotNull(drawing.Chart);

        long allocated = Allocated(drawing.RefreshChart);

        Assert.Equal([7.0], drawing.Chart!.Series[0].Values.Numbers);
        Assert.True(allocated < 20_000_000, $"Allocated {allocated} bytes.");
    }

    [Theory]
    [InlineData("<dataValidations count=\"1\"><dataValidation sqref=\"A1\">{0}</dataValidation></dataValidations>")]
    [InlineData("<extLst><ext uri=\"x\">{0}</ext></extLst>")]
    public void RefusesAWorksheetThatNestsTooDeep(string element)
    {
        MemoryStream file = XlsxFile("", element.Replace("{0}", Nested(2000), StringComparison.Ordinal));
        Assert.Throws<DocumentLimitException>(() => Workbook.Load(file));
    }

    [Theory]
    [InlineData("<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is>{0}</is></c></row>")]
    [InlineData("<row r=\"1\"><c r=\"A1\">{0}</c></row>")]
    public void RefusesACellThatNestsTooDeep(string data)
    {
        MemoryStream file = XlsxFile(data.Replace("{0}", Nested(2000), StringComparison.Ordinal));
        Assert.Throws<DocumentLimitException>(() => Workbook.Load(file));
    }

    [Fact]
    public void RefusesAStringThatNestsTooDeepWhenStreaming()
    {
        MemoryStream file = XlsxFile("<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is>" + Nested(2000) + "</is></c></row>");
        Assert.Throws<DocumentLimitException>(() =>
        {
            using SheetReader reader = SheetReader.Open(file);
            while (reader.Read())
            {
            }
        });
    }

    private static string Nested(int depth) => string.Concat(Enumerable.Repeat("<a>", depth)) + string.Concat(Enumerable.Repeat("</a>", depth));

    [Fact]
    public void LeavesOutWhatIsCountedPastTheSheetsEdge()
    {
        string data = "<row r=\"1\"><c r=\"A1\"><v>3</v></c><c r=\"XFD1\"><v>1</v></c><c><v>2</v></c></row>"
            + "<row r=\"1048576\"><c><v>4</v></c></row><row><c><v>5</v></c><c r=\"B7\"><v>6</v></c></row><row><c><v>8</v></c></row>";
        Worksheet sheet = Workbook.Load(XlsxFile(data)).Worksheets[0];
        Assert.Equal(3, sheet["A1"].Value.Number);
        Assert.Equal(1, sheet["XFD1"].Value.Number);
        Assert.Equal(4, sheet["A1048576"].Value.Number);
        Assert.Equal(6, sheet["B7"].Value.Number);
        Assert.Equal(4, sheet.Cells.Count);

        using SheetReader reader = SheetReader.Open(XlsxFile(data));
        List<int> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.Row);
            if (reader.Row == 0)
            {
                Assert.Equal(1, reader[CellAddress.MaxColumns - 1].Number);
            }
        }

        Assert.Equal([0, CellAddress.MaxRows - 1], rows);
    }

    [Fact]
    public void ReadsAFormulaThatDeclaresItsNamespace()
    {
        Workbook book = Workbook.Load(XlsxFile($"<row r=\"1\"><c r=\"A1\"><f xmlns=\"{Main}\">1+1</f><v>2</v></c></row>"));
        Assert.Equal("1+1", book.Worksheets[0]["A1"].Formula);
        Assert.Equal("1+1", Workbook.Load(Saved(book)).Worksheets[0]["A1"].Formula);
    }

    [Fact]
    public void SavesManyNewHyperlinksWithAnIdEachInOnePass()
    {
        Workbook book = Workbook.CreateEmpty();
        Worksheet sheet = book.Worksheets.Add("Links");
        for (int i = 0; i < 4000; i++)
        {
            sheet.Hyperlinks.Add(new CellAddress(i, 0).ToString(), "https://example.com/" + i);
        }

        MemoryStream? saved = null;
        long allocated = Allocated(() => saved = Saved(book));

        Assert.Equal(4000, Workbook.Load(saved!).Worksheets[0].Hyperlinks.Count);
        Assert.True(allocated < 80_000_000, $"Allocated {allocated} bytes.");
    }

    private static void Within(int seconds, Action action)
    {
        Stopwatch watch = Stopwatch.StartNew();
        action();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(seconds), $"Took {watch.Elapsed}.");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void LoadsManyNotesInLinearTime()
    {
        string notes = string.Concat(Enumerable.Range(1, 80_000).Select(i => $"<comment ref=\"A{i}\" authorId=\"0\"><text><t>n</t></text></comment>"));
        MemoryStream file = XlsxFile("", "", [("rId1", "comments", "../comments1.xml")],
            [("xl/comments1.xml", $"<comments xmlns=\"{Main}\"><authors><author>a</author></authors><commentList>{notes}</commentList></comments>")]);
        Within(8, () => Assert.Equal(80_000, Workbook.Load(file).Worksheets[0].Comments.Count));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void LoadsManyDefinedNamesInLinearTime()
    {
        byte[] names = Join([.. Enumerable.Range(0, 40_000).Select(i => Record(39, 0, (byte)0, -1, "N" + i + "_", Formula(Join((byte)0x1E, (ushort)1)), -1))]);
        MemoryStream file = XlsbFile(workbook: names);
        Within(5, () => Assert.Equal(40_000, Workbook.Load(file).Names.Count));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void LoadsManyMergedRangesInLinearTime()
    {
        string merges = string.Concat(Enumerable.Range(1, 100_000).Select(i => $"<mergeCell ref=\"A{i}:B{i}\"/>"));
        MemoryStream file = XlsxFile("", "<mergeCells>" + merges + "</mergeCells>");
        Within(5, () => Assert.Equal(100_000, Workbook.Load(file).Worksheets[0].MergedCells.Count));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SavesManyConditionalFormatRulesInLinearTime()
    {
        string rules = string.Concat(Enumerable.Repeat("<cfRule type=\"expression\" priority=\"1\"><formula>TRUE</formula></cfRule>", 60_000));
        Workbook book = Workbook.Load(XlsxFile("", "<conditionalFormatting sqref=\"A1\">" + rules + "</conditionalFormatting>"));
        Within(8, () => Saved(book));
    }
}
