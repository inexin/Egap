using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Charts;

using static Egap.Spreadsheets.Tests.XlsBuilder;

namespace Egap.Spreadsheets.Tests;

/// <summary>What the XLS reader keeps of links, names, rows, columns, charts and drawings.</summary>
public class XlsKeptContentTests
{
    private static readonly XNamespace Xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Theory]
    [InlineData("http://server/book.xls")]
    [InlineData("https://server.example/a/longer/path/book.xls")]
    public void ReadsTheAddressOfALinkedFileOnTheWeb(string url)
    {
        // VirtualPath: a transfer protocol, whose length comes before it.
        string path = "\u0001\u0005" + (char)url.Length + url;
        Workbook book = new XlsBuilder()
            .Global(0x01AE, U16(1), String(path), String("Sheet1"))
            .Sheet("Sheet1")
            .Load();

        Assert.Equal(url, Assert.Single(book.ExternalBooks).Target);
    }

    [Fact]
    public void KeepsTheSheetOfAnotherSheetsName()
    {
        byte[] name = [.. U16(0), 0, 4, .. U16(3), .. U16(0), .. U16(2), .. U32(0), .. Characters("Rate"), 0x1E, .. U16(7)];
        Workbook book = new XlsBuilder()
            .Global(0x01AE, U16(2), U16(0x0401))
            .Global(0x0017, U16(1), U16(0), U16(0xFFFE), U16(0xFFFE))
            .Global(0x0018, name)
            .Sheet("Sheet1")
            .Cell(0x0006, Formula(0, 0, 7, [0x39, .. U16(0), .. U16(1), .. U16(0)]))
            .Sheet("Other sheet")
            .Load();

        Assert.Equal("'Other sheet'!Rate", book.Worksheets[0]["A1"].Formula);
    }

    [Fact]
    public void KeepsRowsHiddenUnlessARecordShowsThem()
    {
        // DEFAULTROWHEIGHT with fDyZero.
        Workbook book = new XlsBuilder().Sheet("Sheet1").Cell(0x0225, U16(0x02), U16(300)).Cell(0x0203, At(0, 0), Double(1)).Load();

        XElement format = Part(Save(book), "xl/worksheets/sheet1.xml").Element(Main + "sheetFormatPr")!;

        Assert.Equal("1", (string?)format.Attribute("zeroHeight"));
    }

    [Theory]
    [InlineData(255)]
    [InlineData(256)]
    public void KeepsTheSheetsWidthBeforeColumnsSetToItsEnd(int last)
    {
        Workbook book = new XlsBuilder()
            .Sheet("Sheet1")
            .Cell(0x007D, U16(5), U16(last), U16(20 * 256), U16(15), U16(0), U16(0))
            .Load();
        Worksheet sheet = book.Worksheets[0];

        Assert.Equal(20, sheet.DefaultColumnWidth!.Value, 0.5);
        Assert.Equal(9.140625, sheet.Columns[0].Width);
        Assert.Equal(9.140625, sheet.Columns[4].Width);
        Assert.Null(sheet.Columns[5].Width);
    }

    [Fact]
    public void FillsOnlyTheColumnsWithNoWidthOfTheirOwn()
    {
        Workbook book = new XlsBuilder()
            .Sheet("Sheet1")
            .Cell(0x007D, U16(2), U16(2), U16(5 * 256), U16(15), U16(0), U16(0))
            .Cell(0x007D, U16(5), U16(256), U16(20 * 256), U16(15), U16(0), U16(0))
            .Load();
        Worksheet sheet = book.Worksheets[0];

        Assert.Equal([9.140625, 9.140625, 5, 9.140625, 9.140625], Enumerable.Range(0, 5).Select(i => Math.Round(sheet.Columns[i].Width!.Value, 6)));
    }

    [Fact]
    public void ReadsThePrintSettings()
    {
        // SETUP: A3, pages 1 wide and 2 high numbered from 3, over then down, landscape.
        byte[] setup = [.. U16(8), .. U16(100), .. U16(3), .. U16(1), .. U16(2), .. U16(0x81), .. U32(0), .. Double(0.25), .. Double(0.125), .. U16(1)];
        // HeaderFooter: an even footer and a first header, not scaled with the sheet.
        byte[] extra = [.. U16(0x089C), .. new byte[26], .. U16(0x0B), .. U16(0), .. U16(6), .. U16(7), .. U16(0), .. String("&CEven"), .. String("&CCover")];
        XlsBuilder builder = new XlsBuilder().Sheet("Sheet1")
            .Cell(0x002A, U16(1)).Cell(0x002B, U16(1)).Cell(0x0081, U16(0x05C1)).Cell(0x001B, U16(1), U16(9), U16(0), U16(255))
            .Cell(0x001A, U16(1), U16(4), U16(0), U16(65535))
            .Cell(0x0014, String("&CReport")).Cell(0x0015, String("&R&P"))
            .Cell(0x0083, U16(1)).Cell(0x0084, U16(1))
            .Cell(0x0026, Double(0.5)).Cell(0x0027, Double(0.25)).Cell(0x0028, Double(1.25)).Cell(0x0029, Double(1))
            .Cell(0x00A1, setup).Cell(0x089C, extra)
            // A custom view's own settings, which are not the sheet's.
            .Cell(0x01AA, new byte[64]).Cell(0x0014, String("&CView")).Cell(0x0026, Double(3)).Cell(0x01AB, U16(1));

        Workbook book = builder.Load();

        PageSetup page = book.Worksheets[0].PageSetup;
        Assert.Equal((8, PrintOrientation.Landscape, PrintPageOrder.OverThenDown, 3), (page.PaperSize, page.Orientation, page.PageOrder, page.FirstPageNumber));
        Assert.Equal((true, 1, 2, (int?)null), (page.FitToPage, page.FitToWidth, page.FitToHeight, page.Scale));
        Assert.Equal((0.5, 0.25, 1.25, 1.0, 0.25, 0.125), (page.LeftMargin, page.RightMargin, page.TopMargin, page.BottomMargin, page.HeaderMargin, page.FooterMargin));
        Assert.Equal((true, true, true, true), (page.CenterHorizontally, page.CenterVertically, page.PrintGridLines, page.PrintHeadings));
        Assert.Equal(("&CReport", "&R&P"), (page.Header, page.Footer));
        Assert.Equal([9], page.RowBreaks);
        Assert.Equal([4], page.ColumnBreaks);
        XElement headerFooter = Part(Save(book), "xl/worksheets/sheet1.xml").Element(Main + "headerFooter")!;
        Assert.Equal(("1", "1", "0"), ((string?)headerFooter.Attribute("differentOddEven"), (string?)headerFooter.Attribute("differentFirst"), (string?)headerFooter.Attribute("scaleWithDoc")));
        Assert.Equal(["&CReport", "&R&P", "&CEven", "&CCover"], headerFooter.Elements().Select(e => e.Value));
    }

    [Fact]
    public void LeavesThePaperOfAPrinterThatWasNotSetUp()
    {
        // fNoPls: the paper size, the scale and the orientation mean nothing.
        byte[] setup = [.. U16(5), .. U16(300), .. U16(1), .. U16(1), .. U16(1), .. U16(0x04), .. U32(0), .. Double(0.3), .. Double(0.3), .. U16(1)];
        PageSetup page = new XlsBuilder().Sheet("Sheet1").Cell(0x00A1, setup).Load().Worksheets[0].PageSetup;

        Assert.Equal(((int?)null, (int?)null, PrintOrientation.Default), (page.PaperSize, page.Scale, page.Orientation));
    }

    [Fact]
    public void ReadsTheViewAndFrozenPanes()
    {
        // WINDOW2: frozen, selected, right to left, no gridlines; SCL 4/5; PANE with one column and two rows.
        SheetView view = new XlsBuilder().Sheet("Sheet1")
            .Cell(0x023E, U16(0x02DC), U16(0), U16(0), U16(64), U16(0), U16(0), U16(0), U32(0))
            .Cell(0x00A0, U16(4), U16(5))
            .Cell(0x0041, U16(1), U16(2), U16(2), U16(1), [0, 0])
            .Load().Worksheets[0].View;

        Assert.Equal((2, 1, 80), (view.FrozenRows, view.FrozenColumns, view.ZoomScale));
        Assert.Equal((false, true, true, true, true), (view.ShowGridLines, view.ShowHeadings, view.ShowZeros, view.RightToLeft, view.Selected));
    }

    [Fact]
    public void ReadsAnAutoFilter()
    {
        // The hidden _FilterDatabase name gives the range, A1:D7.
        byte[] name = [.. U16(0x21), 0, 1, .. U16(11), .. U16(0), .. U16(1), .. U32(0), .. Characters("\u000D"), 0x3B, .. U16(0), .. U16(0), .. U16(6), .. U16(0), .. U16(3)];
        static byte[] Number(int sign, double value) => [4, (byte)sign, .. Double(value)];
        static byte[] Words(int length) => [6, 2, 0, 0, 0, 0, (byte)length, 0, 0, 0];
        byte[] none = new byte[10];
        // AutoFilter12: a list of values, in ContinueFrt12 records.
        byte[] header = [.. U16(0x087E), .. U16(1), .. U16(0), .. U16(6), .. U16(0), .. U16(3)];
        byte[] list = [.. header, .. U16(3), .. U32(0), .. U32(0), .. U32(0), .. U32(2), .. U32(0), .. U16(8), .. U32(0), .. U32(uint.MaxValue), .. new byte[16]];
        static byte[] Listed(string value) => [.. U16(0x087F), .. new byte[10], 6, 2, (byte)value.Length, 1, 0, 0, 0, 0, 0, 0, .. Characters(value)];
        Workbook book = new XlsBuilder()
            .Global(0x01AE, U16(1), U16(0x0401))
            .Global(0x0017, U16(1), U16(0), U16(0), U16(0))
            .Global(0x0018, name)
            .Sheet("Sheet1")
            .Cell(0x009B)
            .Cell(0x009D, U16(4))
            // Column A is one of two texts, B between 1 and 6, C the top 3, D a list.
            .Cell(0x009E, U16(0), U16(0x0D), Words(1), Words(1), Characters("x"), Characters("y"))
            .Cell(0x009E, U16(1), U16(0), Number(4, 1), Number(1, 6))
            .Cell(0x009E, U16(2), U16(0x30 | (3 << 7)), Number(6, 4), none)
            .Cell(0x087E, list)
            .Cell(0x087F, Listed("a"))
            .Cell(0x087F, Listed("b"))
            .Load();

        Worksheet sheet = book.Worksheets[0];
        Assert.NotNull(sheet.AutoFilter);
        Assert.True(sheet.AutoFilter.HasCriteria);
        XElement filter = Part(Save(book), "xl/worksheets/sheet1.xml").Element(Main + "autoFilter")!;
        Assert.Equal("A1:D7", (string?)filter.Attribute("ref"));
        Assert.Equal(
            "0 filters x y|1 customFilters greaterThan 1 lessThan 6|2 top10 3 4|3 filters a b",
            string.Join('|', filter.Elements().Select(c => (string)c.Attribute("colId")! + " " + c.Elements().Single().Name.LocalName + " "
                + string.Join(' ', c.Elements().Single().DescendantsAndSelf().SelectMany(e => e.Attributes()).Where(a => a.Name.LocalName is "val" or "operator" or "filterVal").Select(a => a.Value)))));
    }

    [Fact]
    public void LooksThroughManySharedFormulasOnlySoFar()
    {
        // Thousands of shared formulas, and as many cells whose first cell starts none of them.
        XlsBuilder builder = new XlsBuilder().Sheet("Sheet1");
        static byte[] shared(int firstRow, int lastRow, int column) => [.. U16(firstRow), .. U16(lastRow), (byte)column, (byte)column, .. U16(1), .. U16(3), 0x1E, .. U16(1)];
        for (int i = 0; i < 3000; i++)
        {
            builder.Cell(0x04BC, shared(1, 1, 1));
            builder.Cell(0x0006, Formula(i, 5, 4, [0x01, .. U16(0), .. U16(0)]));
        }

        // The last cell's first cell is inside a range but does not start it, so only a search of them all finds it.
        builder.Cell(0x04BC, shared(0, 4, 3)).Cell(0x0006, Formula(1, 3, 9, [0x01, .. U16(1), .. U16(3)]));

        Cell cell = builder.Load().Worksheets[0]["D2"];

        Assert.Null(cell.Formula);
        Assert.Equal(9, cell.Value.Number);
    }

    [Fact]
    public void DrawsAHighLowGroupOverColumnsAsAStockPlot()
    {
        List<(int, byte[])> records =
        [
            (0x1041, [0, 0]), (0x1014, Format(0)), (0x1033, []), (0x1017, [0, 0, 150, 0, 0, 0]), (0x1034, []),
            (0x1041, [1, 0]), (0x1014, Format(1)), (0x1033, []), (0x1018, [0, 0]), (0x101C, [1, 0]), (0x1034, []),
            .. Series(0), .. Series(1), .. Series(1), .. Series(1),
        ];

        Chart chart = Assert.IsType<Chart>(Xls.XlsChart.Read(records, _ => null));

        Assert.Equal([ChartType.Column, ChartType.Stock], chart.Plots.Select(p => p.Type));
        Assert.True(chart.Plots[1].HasHighLowLines);
        Assert.Equal(3, chart.Plots[1].Series.Count);
        Assert.Equal(4, chart.Axes.Count);
    }

    [Fact]
    public void GivesTheChartsOfTheSecondaryAxesOnePairOfThem()
    {
        List<(int, byte[])> records =
        [
            (0x1041, [0, 0]), (0x1014, Format(0)), (0x1033, []), (0x1017, [0, 0, 150, 0, 0, 0]), (0x1034, []),
            (0x1041, [1, 0]), (0x1014, Format(1)), (0x1033, []), (0x101A, [0, 0]), (0x1034, []),
            (0x1014, Format(2)), (0x1033, []), (0x1018, [0, 0]), (0x1034, []),
            .. Series(0), .. Series(1), .. Series(2),
        ];

        Chart chart = Assert.IsType<Chart>(Xls.XlsChart.Read(records, _ => null));

        Assert.Equal(3, chart.Plots.Count);
        Assert.Equal(4, chart.Axes.Count);
        static string Axes(ChartPlot plot) => string.Join(" ", plot.Element.Elements().Where(e => e.Name.LocalName == "axId").Select(e => (string?)e.Attribute("val")));
        Assert.Equal(Axes(chart.Plots[1]), Axes(chart.Plots[2]));
        Assert.NotEqual(Axes(chart.Plots[0]), Axes(chart.Plots[1]));
    }

    [Fact]
    public void ReadsACmykJpegWithOneId()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, .. Enumerable.Range(1, 40).Select(i => (byte)i)];
        byte[] blip = Art(0xF01D, 0x6E2, new byte[16], [0xFF], jpeg);
        byte[] shape = Shape(1025, 0xA00, [(0x0104, 1u)], Anchor(), 75);

        SheetDrawing picture = Assert.Single(Drawn(Store(blip), [shape], [8]).Worksheets[0].Drawings);

        Assert.Equal(jpeg, picture.ImageData);
    }

    [Theory]
    [InlineData(0xA80u, 0, null, "1", null)]
    [InlineData(0xA40u, 0, "1", null, null)]
    [InlineData(0xA00u, 30, null, null, "1800000")]
    [InlineData(0xAC0u, -90, "1", "1", "16200000")]
    public void KeepsAShapesFlipsAndRotation(uint flags, int degrees, string? flipH, string? flipV, string? rotation)
    {
        byte[] shape = Shape(1025, flags, [(0x0004, (uint)(degrees << 16))], Anchor(), 1);

        SheetDrawing made = Assert.Single(Drawn(null, [shape], [2]).Worksheets[0].Drawings);

        XElement transform = made.Source!.Descendants(A + "xfrm").Single();
        Assert.Equal((flipH, flipV, rotation), ((string?)transform.Attribute("flipH"), (string?)transform.Attribute("flipV"), (string?)transform.Attribute("rot")));
        XElement size = transform.Element(A + "ext")!;
        bool sideways = degrees is -90;
        Assert.Equal(sideways, (long)size.Attribute("cx")! < (long)size.Attribute("cy")!);
    }

    [Fact]
    public void KeepsEveryPictureAndChartOfAGroup()
    {
        byte[] Picture(byte mark) => Art(0xF01E, 0x6E0, new byte[16], [0xFF], [0x89, 0x50, 0x4E, 0x47, mark]);
        byte[] Child(int id, int pib) => Art(
            0xF004, 0, Art(0xF00A, 75, U32((uint)id), U32(0xA02)), Art(0xF00B, 1, U16(0x0104), U32((uint)pib)), Art(0xF00F, 0, U32(0), U32(0), U32(100), U32(100)), Art(0xF011, 0));
        byte[] owner = Art(0xF004, 0, Art(0xF009, 1, U32(0), U32(0), U32(100), U32(100)), Art(0xF00A, 0, U32(1025), U32(0x201)), Art(0xF010, 0, Anchor()), Art(0xF011, 0));
        byte[] group = Art(0xF003, 0, owner, Child(1026, 1), Child(1027, 2), Child(1028, 0));
        XlsBuilder builder = new XlsBuilder().Global(0x00EB, Store(Picture(1), Picture(2))).Sheet("Sheet1");
        builder.Cell(0x00EC, Container(group));
        builder.Cell(0x005D, Obj(0, 1)).Cell(0x005D, Obj(8, 2)).Cell(0x005D, Obj(8, 3)).Cell(0x005D, Obj(5, 4));
        builder.Cell(0x0809, Bof(0x0020)).Cell(0x1014, Format(0)).Cell(0x1033).Cell(0x1017, [0, 0, 150, 0, 0, 0]).Cell(0x1034);
        foreach ((int type, byte[] data) in Series(0))
        {
            builder.Cell(type, data);
        }

        Workbook book = builder.Cell(0x000A).Load();
        MemoryStream saved = Save(book);

        SheetDrawing drawing = Assert.Single(book.Worksheets[0].Drawings);
        Assert.Equal(SheetDrawingKind.Group, drawing.Kind);
        XElement xml = Part(saved, "xl/drawings/drawing1.xml");
        Assert.Equal(2, xml.Descendants(Xdr + "pic").Count());
        Assert.Single(xml.Descendants(Xdr + "graphicFrame"));
        using ZipArchive zip = new(new MemoryStream(saved.ToArray()), ZipArchiveMode.Read);
        Assert.Equal(2, zip.Entries.Count(e => e.FullName.StartsWith("xl/media/", StringComparison.Ordinal)));
        Assert.Single(zip.Entries, e => e.FullName.StartsWith("xl/charts/chart", StringComparison.Ordinal));
        Assert.Equal(3, Part(saved, "xl/drawings/_rels/drawing1.xml.rels").Elements().Count());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void PlacesManyGroupsFarDownASheetQuickly()
    {
        XlsBuilder builder = new XlsBuilder().Sheet("Sheet1");
        byte[] child = Art(0xF004, 0, Art(0xF00A, 1, U32(2000), U32(0xA02)), Art(0xF00F, 0, U32(0), U32(0), U32(100), U32(100)), Art(0xF011, 0));
        byte[] anchor = [.. U16(0), .. U16(1), .. U16(0), .. U16(65_530), .. U16(0), .. U16(3), .. U16(0), .. U16(65_534), .. U16(0)];
        const int groups = 4000;
        for (int i = 0; i < groups; i++)
        {
            byte[] owner = Art(0xF004, 0, Art(0xF009, 1, U32(0), U32(0), U32(100), U32(100)), Art(0xF00A, 0, U32((uint)(1025 + i)), U32(0x201)), Art(0xF010, 0, anchor), Art(0xF011, 0));
            byte[] group = Art(0xF003, 0, owner, child);
            builder.Cell(0x00EC, i == 0 ? Container(group, open: true) : group);
            builder.Cell(0x005D, Obj(0, (2 * i) + 1)).Cell(0x005D, Obj(2, (2 * i) + 2));
        }

        byte[] file = builder.Build();
        Stopwatch watch = Stopwatch.StartNew();

        Workbook book = Workbook.Load(new MemoryStream(file));

        Assert.Equal(groups, book.Worksheets[0].Drawings.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Loading took {watch.Elapsed}.");
    }

    // A ChartFormat: its drawing order.
    private static byte[] Format(int order) => [.. new byte[18], (byte)order, 0];

    // A series of the chart group drawn in this order, with its values kept in the chart.
    private static List<(int, byte[])> Series(int group) =>
        [(0x1003, []), (0x1033, []), (0x1051, [1, 1, 0, 0, 0, 0, 0, 0]), (0x1045, [(byte)group, 0]), (0x1034, [])];

    private static byte[] Art(int type, int instance, params byte[][] parts)
    {
        byte[] body = [.. parts.SelectMany(p => p)];
        bool container = type is 0xF000 or 0xF001 or 0xF002 or 0xF003 or 0xF004;
        return [.. U16((instance << 4) | (container ? 15 : 0)), .. U16(type), .. U32((uint)body.Length), .. body];
    }

    private static byte[] Store(params byte[][] blips) =>
        Art(0xF000, 0, Art(0xF001, blips.Length, [.. blips.Select(b => Art(0xF007, 2, new byte[36], b))]));

    // The sheet's drawing: its containers, then the patriarch and the shapes. Open containers take the records after too.
    private static byte[] Container(byte[] shapes, bool open = false)
    {
        byte[] patriarch = Art(0xF004, 0, Art(0xF00A, 0, U32(1024), U32(5)));
        uint length = open ? int.MaxValue : (uint)(patriarch.Length + shapes.Length);
        return [.. U16(15), .. U16(0xF002), .. U32(open ? int.MaxValue : length + 8), .. U16(15), .. U16(0xF003), .. U32(length), .. patriarch, .. shapes];
    }

    // Columns B to D, rows 2 to 3: wider than high.
    private static byte[] Anchor() => [.. U16(0), .. U16(1), .. U16(0), .. U16(1), .. U16(0), .. U16(4), .. U16(0), .. U16(3), .. U16(0)];

    private static byte[] Shape(int id, uint flags, (int Id, uint Value)[] properties, byte[] anchor, int type) => Art(
        0xF004, 0,
        Art(0xF00A, type, U32((uint)id), U32(flags)),
        Art(0xF00B, properties.Length, [.. properties.SelectMany(p => (byte[])[.. U16(p.Id), .. U32(p.Value)])]),
        Art(0xF010, 0, anchor),
        Art(0xF011, 0));

    private static byte[] Obj(int type, int id) => [.. U16(0x15), .. U16(0x12), .. U16(type), .. U16(id), .. new byte[14], .. U32(0)];

    private static Workbook Drawn(byte[]? store, byte[][] shapes, int[] types)
    {
        XlsBuilder builder = new();
        if (store is not null)
        {
            builder.Global(0x00EB, store);
        }

        builder.Sheet("Sheet1").Cell(0x00EC, Container([.. shapes.SelectMany(s => s)]));
        for (int i = 0; i < types.Length; i++)
        {
            builder.Cell(0x005D, Obj(types[i], i + 1));
        }

        return builder.Load();
    }

    private static MemoryStream Save(Workbook book)
    {
        MemoryStream stream = new();
        book.Save(stream, new WorkbookSaveOptions { Format = WorkbookFormat.Xlsx });
        return stream;
    }

    private static XElement Part(MemoryStream package, string name)
    {
        using ZipArchive zip = new(new MemoryStream(package.ToArray()), ZipArchiveMode.Read);
        using Stream part = zip.GetEntry(name)!.Open();
        return XElement.Load(part);
    }
}
