using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Spreadsheets.Printing;

namespace Egap.Spreadsheets.Tests;

/// <summary>
/// What a refresh and a printout check in a pivot table: the source's size, the fields on the axes, the lines a layout
/// makes, what a table shows that Egap does not work out, and a definition that does not fit its cells.
/// </summary>
public sealed class PivotTableCheckTests
{
    private const string TablePart = "xl/pivotTables/pivotTable1.xml";

    [Fact]
    public void ASourceOfWholeColumnsGivesItsRowsAndOneBlankRecord()
    {
        Workbook book = Report("Data!A1:B50000", ["Region", "Units"], [["East", 1], ["West", 2]], "Region");
        Worksheet report = book.Worksheets["Report"];
        Assert.Equal("East|1\nWest|2\n(blank)|\nGrand Total|3", Cells(report, 1, 4, 2));

        using ZipArchive zip = new(new MemoryStream(Save(book)));
        Assert.Contains("recordCount=\"3\"", Text(zip, "xl/pivotCache/pivotCacheDefinition1.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public void AVeryLargeSourceWithAlmostNoDataIsRefused()
    {
        Workbook book = Workbook.Create();
        Worksheet data = book.Worksheets[0];
        data.Name = "Data";
        for (int c = 0; c < CellAddress.MaxColumns; c++)
        {
            data[0, c].Value = "F" + c;
        }

        data[300, 0].Value = 1;
        Worksheet report = book.Worksheets.Add("Report");
        Assert.Throws<InvalidOperationException>(() => report.PivotTables.Add(
            "A3", "Data!A1:XFD301", new PivotTableOptions { Rows = { "F0" } }));
        Assert.Empty(report.PivotTables);
    }

    [Theory]
    [InlineData("baseItem=\"0\" />", "baseItem=\"0\"><extLst><ext uri=\"{E15A36E0-9728-4e99-A89B-3F7291B0FE68}\"><x14:dataField xmlns:x14=\"http://schemas.microsoft.com/office/spreadsheetml/2009/9/main\" pivotShowAs=\"percentOfParentRow\" /></ext></extLst></dataField>")]
    [InlineData("<extLst>", "<filters count=\"1\"><filter fld=\"0\" type=\"count\" evalOrder=\"-1\" id=\"1\" iMeasureFld=\"0\" /></filters><extLst>")]
    [InlineData("axis=\"axisRow\"", "axis=\"axisRow\" autoShow=\"1\"")]
    [InlineData("<field x=\"0\" /></rowFields>", "<field x=\"0\" /><field x=\"0\" /></rowFields>")]
    [InlineData("axis=\"axisRow\" showAll=\"0\"><items count=\"3\"><item x=\"0\" /><item x=\"1\" /><item t=\"default\" /></items>",
        "axis=\"axisRow\" showAll=\"0\" sortType=\"descending\"><items count=\"3\"><item x=\"0\" /><item x=\"1\" /><item t=\"default\" /></items><autoSortScope><pivotArea><references count=\"2\"><reference field=\"4294967294\"><x v=\"0\" /></reference><reference field=\"0\"><x v=\"0\" /></reference></references></pivotArea></autoSortScope>")]
    public void ATableThatShowsWhatEgapDoesNotWorkOutIsNotRefreshed(string find, string put)
    {
        Workbook book = Change(Report("Data!A1:B3", ["Region", "Units"], [["East", 1], ["West", 2]], "Region"), find, put);
        Worksheet report = book.Worksheets["Report"];
        string before = Cells(report, 0, 6, 2);
        PivotTable table = report.PivotTables[0];
        Assert.False(table.CanRefresh);
        Assert.Throws<InvalidOperationException>(table.Refresh);
        Assert.Equal(0, book.RefreshPivotTables());
        Assert.Equal(before, Cells(report, 0, 6, 2));
    }

    [Fact]
    public void MoreFieldsOnTheRowsThanEgapLaysOutAreRefused()
    {
        string[] names = [.. Enumerable.Range(0, 257).Select(i => "F" + i)];
        Workbook book = Workbook.Create();
        Worksheet data = book.Worksheets[0];
        data.Name = "Data";
        for (int c = 0; c < names.Length; c++)
        {
            data[0, c].Value = names[c];
            data[1, c].Value = 1;
        }

        PivotTableOptions options = new();
        foreach (string name in names)
        {
            options.Rows.Add(name);
        }

        Worksheet report = book.Worksheets.Add("Report");
        Assert.Throws<InvalidOperationException>(() => report.PivotTables.Add("A3", "Data!A1:IW2", options));
    }

    // Every field shows every item: a few fields of two items each make more lines than a sheet has rows, and hiding the
    // last field's items leaves as many items to go through with no line at all.
    [Theory]
    [InlineData(22, false)]
    [InlineData(25, true)]
    public void FieldsThatShowItemsWithNoDataAreCountedAsTheyMultiply(int fields, bool hideLast)
    {
        string[] names = [.. Enumerable.Range(0, fields).Select(i => "F" + i)];
        object[][] rows = [[.. Enumerable.Repeat<object>("a", fields)], [.. Enumerable.Repeat<object>("b", fields)]];
        Workbook book = Report("Data!A1:" + CellAddress.ColumnName(fields - 1) + "3", names, rows, names);
        byte[] bytes = Rewrite(Save(book), TablePart, xml =>
        {
            xml = xml.Replace(" showAll=\"0\"", "", StringComparison.Ordinal);
            if (hideLast)
            {
                int at = xml.LastIndexOf("<items ", StringComparison.Ordinal);
                xml = xml[..at] + xml[at..].Replace("<item x=", "<item h=\"1\" x=", StringComparison.Ordinal);
            }

            return xml;
        });
        PivotTable table = Workbook.Load(new MemoryStream(bytes)).Worksheets["Report"].PivotTables[0];

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidOperationException>(table.Refresh);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 700_000_000);
    }

    [Theory]
    [InlineData("<field x=\"0\" />", "<field x=\"99\" />")]
    [InlineData("<i r=\"1\">", "<i r=\"-5\">")]
    [InlineData("firstDataRow=\"1\"", "firstDataRow=\"-9\"")]
    [InlineData("firstHeaderRow=\"1\"", "firstHeaderRow=\"-2000000\"")]
    [InlineData("firstDataCol=\"1\"", "firstDataCol=\"-7\"")]
    public void ATableWhoseDefinitionDoesNotFitItStillPrints(string find, string put)
    {
        Workbook book = Report("Data!A1:C3", ["Region", "Product", "Units"], [["East", "a", 1], ["West", "b", 2]], "Region", "Product");
        book = Change(book, find, put);

        using MemoryStream pdf = new();
        book.Worksheets["Report"].SaveAsPdf(pdf);
        Assert.NotEqual(0, pdf.Length);
    }

    [Fact]
    public void ALocationFarLargerThanItsCellsIsNotFilledInCellByCell()
    {
        Workbook book = Report("Data!A1:B3", ["Region", "Units"], [["East", 1], ["West", 2]], "Region");
        byte[] bytes = Rewrite(Save(book), TablePart, xml => xml
            .Replace("ref=\"A3:B6\"", "ref=\"A3:CV20000\"", StringComparison.Ordinal)
            .Replace("PivotStyleLight16", "PivotStyleMedium9", StringComparison.Ordinal));
        Worksheet report = Workbook.Load(new MemoryStream(bytes)).Worksheets["Report"];
        Assert.Equal(RangeAddress.Parse("A3:CV20000"), report.PivotTables[0].Range);
        _ = PivotFormats.For(report);

        long before = GC.GetAllocatedBytesForCurrentThread();
        PivotFormats formats = PivotFormats.For(report)!;
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 5_000_000);
        CellStyle plain = report["A1"].Style;
        Assert.NotEqual(plain, formats.Style(2, 0, plain));
        Assert.Equal(plain, formats.Style(0, 0, plain));
    }

    [Fact]
    public void FormatsOfDataFieldsFollowThemWhenAnEarlierOneGoes()
    {
        Workbook book = Workbook.Create();
        Worksheet data = book.Worksheets[0];
        data.Name = "Data";
        string[] names = ["Region", "Units", "Price", "Cost"];
        for (int c = 0; c < names.Length; c++)
        {
            data[0, c].Value = names[c];
            data[1, c].Value = c;
        }

        PivotTableOptions options = new() { Rows = { "Region" } };
        foreach (string name in names.Skip(1))
        {
            options.Values.Add(new PivotValueField(name));
        }

        book.Worksheets.Add("Report").PivotTables.Add("A3", "Data!A1:D2", options);
        string formats = string.Concat(Enumerable.Range(0, 3).Select(v =>
            $"<format action=\"blank\"><pivotArea outline=\"0\" fieldPosition=\"0\"><references count=\"1\"><reference field=\"4294967294\" count=\"1\"><x v=\"{v}\" /></reference></references></pivotArea></format>"));
        Workbook loaded = Change(book, "<pivotTableStyleInfo", "<formats count=\"3\">" + formats + "</formats><pivotTableStyleInfo");

        loaded.Worksheets["Data"].DeleteColumns(1);
        loaded.Worksheets["Report"].PivotTables[0].Refresh();

        using ZipArchive zip = new(new MemoryStream(Save(loaded)));
        XElement kept = XElement.Parse(Text(zip, TablePart)).Elements().Single(e => e.Name.LocalName == "formats");
        Assert.Equal(["0", "1"], kept.Descendants().Where(e => e.Name.LocalName == "x").Select(x => (string?)x.Attribute("v")));
        Assert.Equal("2", (string?)kept.Attribute("count"));
    }

    [Fact]
    public void DatesWithFractionsOfASecondAreTheSameItemsAfterASave()
    {
        Workbook book = Workbook.Create();
        Worksheet data = book.Worksheets[0];
        data.Name = "Data";
        data["A1"].Value = "When";
        data["B1"].Value = "Units";
        for (int r = 0; r < 2; r++)
        {
            data[r + 1, 0].Value = 43924.5204 + r;
            data[r + 1, 0].Style = CellStyle.Default with { NumberFormat = "yyyy-mm-dd hh:mm" };
            data[r + 1, 1].Value = 1;
        }

        book.Worksheets.Add("Report").PivotTables.Add("A3", "Data!A1:B3", new PivotTableOptions { Rows = { "When" }, Values = { new PivotValueField("Units") } });

        Workbook loaded = Workbook.Load(new MemoryStream(Save(book)));
        loaded.Worksheets["Report"].PivotTables[0].Refresh();

        using ZipArchive zip = new(new MemoryStream(Save(loaded)));
        XElement cache = XElement.Parse(Text(zip, "xl/pivotCache/pivotCacheDefinition1.xml"));
        Assert.Equal(2, cache.Descendants().Count(e => e.Name.LocalName == "d"));
    }

    [Fact]
    public void TwoRowFieldsOfManyItemsAreLaidOutByWhatTheRecordsHave()
    {
        object[][] rows = [.. Enumerable.Range(0, 5000).Select(i => new object[] { "o" + i, "r" + i, 1 })];
        Workbook book = Report("Data!A1:C5001", ["Order", "Reference", "Units"], rows, "Order", "Reference");
        PivotTable table = book.Worksheets["Report"].PivotTables[0];

        long before = GC.GetAllocatedBytesForCurrentThread();
        table.Refresh();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 60_000_000, $"Refreshing allocated {allocated:N0} bytes.");
    }

    /// <summary>A workbook with the data on one sheet and a pivot table of the fields on the rows at A3 of another.</summary>
    private static Workbook Report(string source, string[] names, object[][] rows, params string[] onRows)
    {
        Workbook book = Workbook.Create();
        Worksheet data = book.Worksheets[0];
        data.Name = "Data";
        for (int c = 0; c < names.Length; c++)
        {
            data[0, c].Value = names[c];
            for (int r = 0; r < rows.Length; r++)
            {
                data[r + 1, c].Value = rows[r][c] is int number ? number : (string)rows[r][c];
            }
        }

        PivotTableOptions options = new();
        foreach (string field in onRows)
        {
            options.Rows.Add(field);
        }

        if (names[^1] == "Units")
        {
            options.Values.Add(new PivotValueField("Units"));
        }

        book.Worksheets.Add("Report").PivotTables.Add("A3", source, options);
        return book;
    }

    /// <summary>The workbook saved, one text of its pivot table's definition replaced, and loaded again.</summary>
    private static Workbook Change(Workbook book, string find, string put) => Workbook.Load(new MemoryStream(Rewrite(Save(book), TablePart, xml =>
    {
        Assert.Contains(find, xml, StringComparison.Ordinal);
        return xml.Replace(find, put, StringComparison.Ordinal);
    })));

    private static byte[] Save(Workbook book)
    {
        using MemoryStream stream = new();
        book.Save(stream);
        return stream.ToArray();
    }

    private static string Cells(Worksheet sheet, int firstRow, int rows, int columns) => string.Join('\n', Enumerable.Range(firstRow + 2, rows)
        .Select(r => string.Join('|', Enumerable.Range(0, columns).Select(c => sheet[r, c].Value.ToString()))));

    private static string Text(ZipArchive zip, string name)
    {
        using StreamReader reader = new(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static byte[] Rewrite(byte[] package, string name, Func<string, string> change)
    {
        using MemoryStream stream = new();
        using (ZipArchive from = new(new MemoryStream(package)))
        using (ZipArchive to = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ZipArchiveEntry entry in from.Entries)
            {
                using Stream target = to.CreateEntry(entry.FullName).Open();
                if (entry.FullName == name)
                {
                    using StreamReader reader = new(entry.Open(), Encoding.UTF8);
                    target.Write(Encoding.UTF8.GetBytes(change(reader.ReadToEnd())));
                }
                else
                {
                    using Stream source = entry.Open();
                    source.CopyTo(target);
                }
            }
        }

        return stream.ToArray();
    }
}
