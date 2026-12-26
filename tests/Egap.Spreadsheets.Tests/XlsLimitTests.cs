using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;
using Egap.Documents.Office;

using static Egap.Spreadsheets.Tests.XlsBuilder;

namespace Egap.Spreadsheets.Tests;

/// <summary>
/// What the XLS reader checks and limits in what a file says: counts and lengths, XML and pictures kept compressed inside
/// records, text made from formulas and links, and records that share their data.
/// </summary>
public sealed class XlsLimitTests
{
    private const string Xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private const string Main = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private static Workbook Load(byte[] file, DocumentLimits? limits = null) =>
        Workbook.Load(new MemoryStream(file), new WorkbookLoadOptions { Limits = limits ?? new DocumentLimits() });

    [Fact]
    [Trait("Category", "Timing")]
    public void ReadsSharedStringsBeforeManyEmptyContinuationsQuickly()
    {
        const int strings = 100_000;
        XlsBuilder builder = new();
        builder.Global(0x00FC, U32(strings), U32(strings), new byte[2700 * 3]);
        for (int i = 2700; i < strings; i += 2700)
        {
            builder.Global(0x003C, new byte[Math.Min(2700, strings - i) * 3]);
        }

        for (int i = 0; i < 100_000; i++)
        {
            builder.Global(0x003C);
        }

        byte[] file = builder.Sheet("Sheet1").Cell(0x0203, At(0, 0), Double(1)).Build();

        Stopwatch watch = Stopwatch.StartNew();
        Workbook book = Load(file);

        Assert.Equal(1, book.Worksheets[0]["A1"].Value.Number);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Loading took {watch.Elapsed}.");
    }

    [Fact]
    public void ReadsNoMoreSeriesThanAChartHolds()
    {
        List<(int, byte[])> records = [(0x1014, new byte[20]), (0x1033, []), (0x1017, [0, 0, 150, 0, 0, 0]), (0x1034, [])];
        for (int i = 0; i < 300; i++)
        {
            records.AddRange([(0x1003, []), (0x1033, []), (0x1051, [1, 1, 0, 0, 0, 0, 0, 0]), (0x1034, [])]);
        }

        Chart chart = Assert.IsType<Chart>(Xls.XlsChart.Read(records, _ => null));

        Assert.Equal(255, Assert.Single(chart.Plots).Series.Count);
    }

    [Theory]
    [InlineData(100, 2L << 30)]
    [InlineData(10_000, 3L << 20)]
    public void HoldsCompressedPicturesToTheLoadsLimits(double ratio, long total)
    {
        byte[] file = new XlsBuilder()
            .Global(0x00EB, PictureStore(Metafile(2 << 20), Metafile(2 << 20)))
            .Sheet("Sheet1")
            .Build();

        Assert.Throws<DocumentLimitException>(() => Load(file, new DocumentLimits { MaxCompressionRatio = ratio, MaxTotalSize = total }));
    }

    [Fact]
    public void ReadsAShapeFromItsNewerXml()
    {
        SheetDrawing shape = Assert.Single(Load(Shapes(Metro())).Worksheets[0].Drawings);

        Assert.Equal("Newer", shape.Name);
    }

    [Theory]
    [InlineData("row=\"x\"")]
    [InlineData("row=\"99999999999999999999\"")]
    public void ReadsTheOlderShapeWhenTheNewerAnchorDoesNotRead(string row)
    {
        SheetDrawing shape = Assert.Single(Load(Shapes(Metro(fromRow: row))).Worksheets[0].Drawings);

        Assert.StartsWith("Rectangle", shape.Name);
    }

    [Fact]
    public void ReadsTheOlderShapeWhenTheNewerXmlNestsTooDeep()
    {
        string nest = string.Concat(Enumerable.Repeat("<a:x>", 2000)) + string.Concat(Enumerable.Repeat("</a:x>", 2000));

        SheetDrawing shape = Assert.Single(Load(Shapes(Metro(inside: nest))).Worksheets[0].Drawings);

        Assert.StartsWith("Rectangle", shape.Name);
    }

    [Fact]
    public void ReadsOlderShapesOnceTheNewerXmlAddsUpPastItsTotal()
    {
        byte[] blob = Metro(inside: "<!--" + new string('x', 40_000) + "-->");

        // The total is a 64th of MaxTotalSize: room for two of the three.
        Workbook book = Load(Shapes(blob, blob, blob), new DocumentLimits { MaxTotalSize = 64 * 100_000 });

        Assert.Equal(["Newer", "Newer", "Rectangle 3"], book.Worksheets[0].Drawings.Select(d => d.Name));
    }

    [Theory]
    [InlineData(0x08000041u, "window")]
    [InlineData(0x08000040u, "windowText")]
    [InlineData(0x08000009u, "FFFFFF")]
    [InlineData(0x0100000Au, "FF0000")]
    [InlineData(0x020000FFu, "FF0000")]
    [InlineData(0x08000050u, "window")]
    [InlineData(0xFF000000u, "window")]
    public void ReadsAShapesFillByTheColorItNames(uint color, string expected)
    {
        SheetDrawing shape = Assert.Single(Load(Shapes([(0x0181, color, null)])).Worksheets[0].Drawings);

        XNamespace a = Main;
        XElement fill = shape.Source!.Descendants(a + "solidFill").First().Elements().Single();
        Assert.Equal(expected, (string?)fill.Attribute("val"));
    }

    [Fact]
    public void LeavesAFormulaWithTooMuchTextAsItsValue()
    {
        byte[] name = [.. U16(0), 0, 255, .. U16(0), .. U16(0), .. U16(0), 0, 0, 0, 0, .. Characters(new string('n', 255))];
        byte[] token = [0x23, .. U32(1)];
        byte[] tokens = [.. token, .. Enumerable.Range(0, 300).SelectMany(_ => (byte[])[.. token, 0x03])];
        Workbook book = new XlsBuilder()
            .Global(0x0018, name)
            .Sheet("Sheet1")
            .Cell(0x0006, Formula(0, 0, 7, tokens))
            .Load();

        Cell cell = book.Worksheets[0]["A1"];
        Assert.Null(cell.Formula);
        Assert.Equal(7, cell.Value.Number);
    }

    [Fact]
    public void HoldsTheTextOfAllFormulasToTheLoadsLimits()
    {
        XlsBuilder builder = new XlsBuilder().Sheet("Sheet1");
        byte[] tokens = [0x17, 200, 0, .. Enumerable.Repeat((byte)'a', 200)];
        for (int row = 0; row < 100; row++)
        {
            builder.Cell(0x0006, Formula(row, 0, 1, tokens));
        }

        byte[] file = builder.Build();

        Assert.Throws<DocumentLimitException>(() => Load(file, new DocumentLimits { MaxTotalSize = 30_000 }));
    }

    [Fact]
    public void CutsALinkedSheetsNameToTheLengthExcelAllows()
    {
        // A linked file with one sheet, an EXTERNSHEET entry for it and a reference to its A1.
        Workbook book = new XlsBuilder()
            .Global(0x01AE, U16(1), String("book.xls"), String(new string('s', 100)))
            .Global(0x0017, U16(1), U16(0), U16(0), U16(0))
            .Sheet("Sheet1")
            .Cell(0x0006, Formula(0, 0, 1, [0x3A, .. U16(0), .. U16(0), .. U16(0xC000)]))
            .Load();

        Assert.Contains("]" + new string('s', 31) + "!", book.Worksheets[0]["A1"].Formula!);
    }

    [Fact]
    public void SkipsALinkWhoseAddressHoldsNoText()
    {
        byte[] url = [0x01, 0, 0, 0];
        Workbook book = new XlsBuilder()
            .Sheet("Sheet1")
            .Cell(0x01B8, Link(0x03, [.. new Guid("79EAC9E0-BAF9-11CE-8C82-00AA004BA90B").ToByteArray(), .. U32((uint)url.Length), .. url]))
            .Load();

        Assert.Empty(book.Worksheets[0].Hyperlinks);
    }

    [Theory]
    [InlineData(1, "..\\a.txt")]
    [InlineData(65535, null)]
    public void SkipsAFileLinkWithMoreParentFoldersThanAPathHolds(int parents, string? address)
    {
        byte[] path = "a.txt\0"u8.ToArray();
        byte[] moniker = [.. new Guid("00000303-0000-0000-C000-000000000046").ToByteArray(), .. U16(parents), .. U32((uint)path.Length), .. path, .. new byte[24], .. U32(0)];
        Workbook book = new XlsBuilder().Sheet("Sheet1").Cell(0x01B8, Link(0x01, moniker)).Load();

        Assert.Equal(address, book.Worksheets[0].Hyperlinks.SingleOrDefault()?.Address);
    }

    [Theory]
    [InlineData(true, 3, 2, true)]
    [InlineData(true, 3, 0, false)] // A record without its index.
    [InlineData(false, 3, 2, true)]
    [InlineData(false, 2000, 0, false)] // More cells than the cache's stream has bytes for.
    public void ReadsAPivotCacheOnlyWhenItsRecordsHoldIt(bool shared, int records, int recordBytes, bool read)
    {
        Workbook book = Load(Pivot(fields: 100, shared, records, recordBytes));

        Assert.Equal(read ? 1 : 0, book.Worksheets[0].PivotTables.Count);
    }

    [Fact]
    public void KeepsHowManyItemsAPivotFieldShowsAndWhatRanksThem()
    {
        // SXVDEx: sorted by a data field, showing its top 5 by the first data field.
        byte[] extra = [.. U32((5u << 24) | 0x1A00), .. U16(0), .. U16(0), .. U16(0)];
        Workbook book = Load(Pivot(fields: 1, shared: true, records: 1, recordBytes: 1, fieldExtra: extra));
        using MemoryStream saved = new();

        book.Save(saved, new WorkbookSaveOptions { Format = WorkbookFormat.Xlsx });

        using ZipArchive zip = new(new MemoryStream(saved.ToArray()), ZipArchiveMode.Read);
        XDocument table = XDocument.Load(zip.GetEntry("xl/pivotTables/pivotTable1.xml")!.Open());
        XElement field = table.Descendants().First(e => e.Name.LocalName == "pivotField");
        Assert.Equal("5", (string?)field.Attribute("itemPageCount"));
        Assert.Equal("0", (string?)field.Attribute("rankBy"));
    }

    [Fact]
    public void ReadsAPivotViewThatStartsPastTheLastColumn()
    {
        Workbook book = Load(Pivot(fields: 1, shared: true, records: 1, recordBytes: 1, column: 20_000));

        PivotTable pivot = Assert.Single(book.Worksheets[0].PivotTables);
        Assert.Equal("XFD1:XFD3", pivot.Range.ToString());
        book.Save(new MemoryStream());
    }

    [Fact]
    public void RefusesSheetsThatShareTheirRecordsManyTimesOver()
    {
        XlsBuilder builder = new();
        for (int i = 1; i <= 8; i++)
        {
            builder.Sheet("Sheet" + i);
            if (i == 1)
            {
                for (int row = 0; row < 500; row++)
                {
                    builder.Cell(0x0203, At(row, 0), Double(row));
                }
            }
        }

        // Every BOUNDSHEET points at the first sheet's substream.
        byte[] stream = builder.Stream();
        uint first = 0;
        for (int at = 0; at + 4 <= stream.Length; at += 4 + BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at + 2)))
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at)) == 0x0085)
            {
                first = first == 0 ? BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(at + 4)) : first;
                BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(at + 4), first);
            }
        }

        Assert.Throws<DocumentException>(() => Load(Compound(("Workbook", stream))));
    }

    private static byte[] Compound(params (string Path, byte[] Data)[] streams)
    {
        using var file = new MemoryStream();
        CompoundFileWriter.Write(file, streams);
        return file.ToArray();
    }

    /// <summary>An HLINK record's body for A1: the cells, the class id, the version, the flags and the moniker.</summary>
    private static byte[] Link(uint flags, byte[] moniker) => [.. new byte[8], .. new byte[16], .. U32(2), .. U32(flags), .. moniker];

    /// <summary>An OfficeArt record: a container when its version is 15.</summary>
    private static byte[] Art(int type, int instance, params byte[][] parts)
    {
        byte[] body = [.. parts.SelectMany(p => p)];
        bool container = type is 0xF000 or 0xF001 or 0xF002 or 0xF003 or 0xF004;
        return [.. U16((instance << 4) | (container ? 15 : 0)), .. U16(type), .. U32((uint)body.Length), .. body];
    }

    private static byte[] PictureStore(params byte[][] blips) =>
        Art(0xF000, 0, Art(0xF001, blips.Length, [.. blips.Select(b => Art(0xF007, 2, new byte[36], b))]));

    /// <summary>An EMF blip of <paramref name="length"/> zero bytes, deflated.</summary>
    private static byte[] Metafile(int length)
    {
        using var packed = new MemoryStream();
        using (var deflate = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            deflate.Write(new byte[length]);
        }

        byte[] header = [.. U32((uint)length), .. new byte[24], .. U32((uint)packed.Length), 0, 0xFE];
        return Art(0xF01A, 0x3D4, new byte[16], header, packed.ToArray());
    }

    /// <summary>A shape's newer XML for the cells B2 to D5, named "Newer".</summary>
    private static byte[] Metro(string fromRow = "row=\"1\"", string inside = "")
    {
        static string Marker(string name, int column, int row) => $"<xdr:{name}><xdr:col>{column}</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>{row}</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:{name}>";
        string shape = $"<xdr:wsDr xmlns:xdr=\"{Xdr}\" xmlns:a=\"{Main}\"><xdr:twoCellAnchor>{Marker("from", 1, 1)}{Marker("to", 3, 4)}"
            + $"<xdr:sp><xdr:nvSpPr><xdr:cNvPr id=\"2\" name=\"Newer\"/><xdr:cNvSpPr/></xdr:nvSpPr><xdr:spPr/>{inside}</xdr:sp><xdr:clientData/></xdr:twoCellAnchor></xdr:wsDr>";
        string anchor = $"<a:downRevStg xmlns:a=\"{Main}\"><a:xlAnchor><a:from {fromRow} col=\"1\" rowOffset=\"0\" colOffset=\"0\"/><a:to row=\"4\" col=\"3\" rowOffset=\"0\" colOffset=\"0\"/></a:xlAnchor></a:downRevStg>";
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string xml) in new[] { ("drs/shapexml.xml", shape), ("drs/downrev.xml", anchor) })
            {
                using Stream entry = zip.CreateEntry(name, CompressionLevel.SmallestSize).Open();
                entry.Write(Encoding.UTF8.GetBytes(xml));
            }
        }

        return output.ToArray();
    }

    private static byte[] Shapes(params byte[][] metro) => Shapes([.. metro.Select(m => (Id: 0x83A9, Value: (uint)m.Length, Complex: (byte[]?)m))], metro.Length);

    private static byte[] Shapes((int Id, uint Value, byte[]? Complex)[] properties) => Shapes(properties, 1);

    /// <summary>
    /// A workbook with rectangles on B2 to D5, each with its OBJ record: one with all the properties, or one for each when
    /// there are several.
    /// </summary>
    private static byte[] Shapes((int Id, uint Value, byte[]? Complex)[] properties, int count)
    {
        XlsBuilder builder = new XlsBuilder().Sheet("Sheet1");
        for (int i = 0; i < count; i++)
        {
            var own = count == 1 ? properties : [properties[i]];
            byte[] options = Art(
                0xF00B,
                own.Length,
                [.. own.SelectMany(p => (byte[])[.. U16(p.Id), .. U32(p.Value)])],
                [.. own.SelectMany(p => p.Complex ?? [])]);
            byte[] anchor = [.. U16(0), .. U16(1), .. U16(0), .. U16(1), .. U16(0), .. U16(3), .. U16(0), .. U16(4), .. U16(0)];
            byte[] shape = Art(0xF004, 0, Art(0xF00A, 1, U32((uint)(1025 + i)), U32(0xA00)), options, Art(0xF010, 0, anchor), Art(0xF011, 0));

            // The first record holds the drawing and group containers, whose lengths the reader cuts to what there is.
            byte[] start = i == 0
                ? [.. U16(15), .. U16(0xF002), .. U32(int.MaxValue), .. U16(15), .. U16(0xF003), .. U32(int.MaxValue), .. Art(0xF004, 0, Art(0xF00A, 0, U32(1024), U32(5)))]
                : [];
            builder.Cell(0x00EC, start, shape);
            builder.Cell(0x005D, U16(0x15), U16(0x12), U16(2), U16(i + 1), new byte[14], U32(0));
        }

        return builder.Build();
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ReadsManyValuesOutsideAPivotCachesRecordsQuickly()
    {
        // Fields that share their items but for the last one, then values that belong to no record.
        const int fields = 16_384;
        byte[] file = Pivot(fields, shared: false, records: 0, recordBytes: 0, cacheFields: i => i < fields - 1,
            values: Enumerable.Repeat(Record(0x00CF), 600_000));

        Stopwatch watch = Stopwatch.StartNew();
        Workbook book = Load(file);
        _ = book.Worksheets[0].PivotTables.Count;

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Took {watch.Elapsed}.");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ReadsManyNamesAndSheetsInLinearTime()
    {
        XlsBuilder builder = new();
        for (int i = 0; i < 60_000; i++)
        {
            string name = "N" + i.ToString(CultureInfo.InvariantCulture) + "_";
            builder.Global(0x0018, U16(0), [0, (byte)name.Length], U16(3), U16(0), U16(0), U32(0), Characters(name), [0x1E], U16(1));
        }

        for (int i = 0; i < 40_000; i++)
        {
            builder.Sheet("S" + i.ToString(CultureInfo.InvariantCulture));
        }

        byte[] file = builder.Build();

        Stopwatch watch = Stopwatch.StartNew();
        Workbook book = Load(file);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(25), $"Took {watch.Elapsed}.");
        Assert.Equal((40_000, 60_000), (book.Worksheets.Count, book.Names.Count));
    }

    /// <summary>A workbook with a pivot table of <paramref name="fields"/> fields over its first sheet.</summary>
    private static byte[] Pivot(int fields, bool shared, int records, int recordBytes, int column = 0, byte[]? fieldExtra = null,
        Func<int, bool>? cacheFields = null, IEnumerable<byte[]>? values = null)
    {
        XlsBuilder builder = new XlsBuilder()
            .Global(0x00D5, U16(1))
            .Global(0x00E3, U16(1))
            .Global(0x0051, U16(0), U16(1), [0, 0], U16(5), Characters("\u0002Data"))
            .Sheet("Data")
            .Cell(0x00B0, U16(0), U16(2), U16(column), U16(column), U16(0), U16(1), U16(column), U16(0), U16(0), U16(1), U16(0),
                U16(fields), U16(0), U16(0), U16(0), U16(0), U16(0), U16(0), U16(0), U16(1), U16(1), U16(4), Characters("P"), Characters("Data"));
        for (int i = 0; i < fields; i++)
        {
            builder.Cell(0x00B1, U16(0), U16(1), U16(1), U16(0), U16(0xFFFF));
            if (i == 0 && fieldExtra is not null)
            {
                builder.Cell(0x0100, fieldExtra);
            }
        }

        List<byte[]> cache = [Record(0x00C6, U32((uint)records), U16(1), U16(1), U16(0), U16(fields), U16(fields), U16(0), U16(0), U16(0xFFFF))];
        for (int i = 0; i < fields; i++)
        {
            // Only the first field of a shared cache keeps shared items; in the other cache none does.
            bool items = shared && i == 0;
            cache.Add(Record(0x00C7, U16(items || cacheFields?.Invoke(i) == true ? 1 : 0), U16(0), U16(0), U16(0), U16(0), U16(0), U16(items ? 1 : 0), U16(1), Characters("F")));
            if (items)
            {
                cache.Add(Record(0x00C9, Double(1)));
            }
        }

        for (int i = 0; i < records; i++)
        {
            cache.Add(Record(0x00C8, new byte[Math.Min(recordBytes, 1)]));
        }

        cache.AddRange(values ?? []);
        cache.Add(Record(0x000A));
        return Compound(("Workbook", builder.Stream()), ("_SX_DB_CUR/0001", [.. cache.SelectMany(r => r)]));
    }
}
