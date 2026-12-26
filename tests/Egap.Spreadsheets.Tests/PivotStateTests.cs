using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

using Egap.Spreadsheets.Pivots;

namespace Egap.Spreadsheets.Tests;

/// <summary>
/// What a refresh and a save keep of pivot tables and slicers: collapsed items, times and dates, the slicer parts of pivot
/// tables and of tables, and a slicer's selection. The books in <c>Oracle</c> are Excel's, made by
/// <c>tools/excel-pivot-state-oracle.ps1</c>.
/// </summary>
public sealed class PivotStateTests
{
    private static readonly string State = Path.Combine(AppContext.BaseDirectory, "Oracle", "pivots-state.xlsx");

    private static readonly string TableSlicers = Path.Combine(AppContext.BaseDirectory, "Oracle", "slicers-table.xlsx");

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static readonly XNamespace X14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";

    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    [Theory]
    [InlineData("Compact")]
    [InlineData("Tabular")]
    [InlineData("Columns")]
    [InlineData("Values")]
    [InlineData("TabularValues")]
    [InlineData("ValuesBetween")]
    [InlineData("ColumnValues")]
    [InlineData("Times")]
    [InlineData("Days")]
    public void ARefreshKeepsWhatExcelShows(string name)
    {
        Workbook excel = Workbook.Load(State);
        Workbook book = Workbook.Load(State);
        PivotTable table = book.Worksheets[name].PivotTables.Single();
        table.Refresh();

        // The header row is left out where the data fields are not one: the labels beside the table's name differ there.
        if (name != "ColumnValues")
        {
            Assert.Equal(Cells(excel.Worksheets[name], name.Contains("Values", StringComparison.Ordinal) ? 3 : 0), Cells(book.Worksheets[name], name.Contains("Values", StringComparison.Ordinal) ? 3 : 0));
        }

        using MemoryStream saved = new();
        book.Save(saved);
        Assert.Equal(Items(File.ReadAllBytes(State), name), Items(saved.ToArray(), name));
    }

    [Theory]
    [InlineData(2958465, false)]
    [InlineData(2958466, false)]
    [InlineData(2957003, true)]
    [InlineData(2957004, true)]
    public void TheLastDaysAreWrittenWithinTheCalendar(double serial, bool date1904) =>
        Assert.Equal("9999-12-31T00:00:00", PivotValue.DateText(serial, date1904));

    [Fact]
    public void EachSlicersPartKeepsItsOwnSlicers()
    {
        Workbook book = Workbook.Load(TableSlicers);
        book.Worksheets["Data"].Drawings.Single(d => d.Name == "Region").Slicer!.Caption = "Area";

        Dictionary<string, XDocument> parts = Saved(book);

        Assert.Equal(["Product", "Region"], SlicerNames(parts).Order());
        Assert.All(SlicerLists(parts), list => Assert.Single(list.Elements()));
        Assert.Equal(2, SlicerLists(parts).Count);
    }

    [Theory]
    [InlineData("Product", "Region")]
    [InlineData("Region", "Product")]
    public void ARemovedSlicerLeavesNoReferenceBehind(string removed, string kept)
    {
        Workbook book = Workbook.Load(TableSlicers);
        Worksheet sheet = book.Worksheets["Data"];
        Assert.True(sheet.Drawings.Remove(sheet.Drawings.Single(d => d.Name == removed)));

        Dictionary<string, XDocument> parts = Saved(book);

        Assert.Equal([kept], SlicerNames(parts));
        Assert.Single(SlicerLists(parts));
        Assert.Single(parts["xl/workbook.xml"].Descendants(X14 + "slicerCache"));
        AssertReferencesResolve(parts, "xl/workbook.xml", "xl/_rels/workbook.xml.rels");
        AssertReferencesResolve(parts, "xl/worksheets/sheet1.xml", "xl/worksheets/_rels/sheet1.xml.rels");
    }

    [Fact]
    public void ANewSlicerGoesWithThoseOfPivotTables()
    {
        Workbook book = Workbook.Load(TableSlicers);
        PivotTable table = book.Worksheets["Report"].PivotTables.Single();
        book.Worksheets["Data"].Drawings.AddSlicer(RangeAddress.Parse("K2:M12"), table, "Product");

        Dictionary<string, XDocument> parts = Saved(book);

        Assert.Equal(3, SlicerNames(parts).Count);
        Assert.Equal(2, SlicerLists(parts).Count);
        Assert.All(SlicerLists(parts), list => Assert.Single(list.Elements()));
    }

    [Fact]
    public void ATableThatDidNotUseTheFieldTakesTheSlicersSelection()
    {
        // Excel's two tables of one cache; the second is left with no items of the field, as one that never used it is.
        Workbook book = Workbook.Load(Path.Combine(AppContext.BaseDirectory, "Oracle", "slicers.xlsx"));
        Slicer region = book.Worksheets["Compact"].Drawings.Single(d => d.Name == "Region").Slicer!;
        PivotTable outline = book.Worksheets["Outline"].PivotTables.Single();
        region.Select(["East"]);
        int field = outline.Cache!.Fields.FindIndex(f => f.Name == "Region");
        XDocument definition = new(outline.Definition.Document);
        definition.Root!.Element(Main + "pivotFields")!.Elements().ElementAt(field).Element(Main + "items")?.Remove();
        outline.Definition = new PivotDefinition(definition);

        region.Connect(outline);

        string shown = Cells(book.Worksheets["Outline"]);
        Assert.Contains("East", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("North", shown, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectingEveryItemHidesNoneSoNewOnesShow()
    {
        Workbook book = SalesBook(out PivotTable table);
        Worksheet data = book.Worksheets["Data"];
        Slicer slicer = book.Worksheets["Report"].Drawings.AddSlicer(RangeAddress.Parse("E2:G12"), table, "Region").Slicer!;

        // East leaves the source, and stays an item of the field with nothing under it.
        data["A5"].Value = "South";
        book.RefreshPivotTables();
        slicer.SelectAll();

        data["A5"].Value = "West";
        book.RefreshPivotTables();

        Assert.Contains("=West\n", Cells(book.Worksheets["Report"]), StringComparison.Ordinal);
    }

    private static Workbook SalesBook(out PivotTable table)
    {
        Workbook book = Workbook.Create();
        Worksheet data = book.Worksheets[0];
        data.Name = "Data";
        (string Region, string Month, int Units)[] rows = [("North", "Jan", 1), ("South", "Feb", 2), ("North", "Feb", 3), ("East", "Jan", 4)];
        data[0, 0].Value = "Region";
        data[0, 1].Value = "Month";
        data[0, 2].Value = "Units";
        for (int r = 0; r < rows.Length; r++)
        {
            data[r + 1, 0].Value = rows[r].Region;
            data[r + 1, 1].Value = rows[r].Month;
            data[r + 1, 2].Value = rows[r].Units;
        }

        Worksheet report = book.Worksheets.Add("Report");
        table = report.PivotTables.Add(new CellAddress(0, 0), data.Range("A1:C5"), new PivotTableOptions { Rows = { "Region" }, Values = { new PivotValueField("Units") } });
        return book;
    }

    private static string Cells(Worksheet sheet, int first = 0) => string.Concat(
        from row in Enumerable.Range(first, 40)
        from column in Enumerable.Range(0, 12)
        let value = sheet[row, column].Value
        where !value.IsEmpty
        select $"{new CellAddress(row, column)}={(value.Kind == CellValueKind.Number ? value.Number.ToString("G12", CultureInfo.InvariantCulture) : value.ToString())}\n");

    /// <summary>The row and column items of a sheet's pivot table and its cache's shared items, as the file has them.</summary>
    private static string Items(byte[] package, string name)
    {
        Dictionary<string, XDocument> parts = Parts(package);
        XDocument table = parts.Where(p => p.Key.StartsWith("xl/pivotTables/pivot", StringComparison.Ordinal))
            .Single(p => (string?)p.Value.Root!.Attribute("name") == "PT" + name).Value;
        string items = string.Concat(table.Root!.Elements().Where(e => e.Name.LocalName is "rowItems" or "colItems").Select(e => e.ToString()));
        if (name is "Times" or "Days")
        {
            items += string.Concat(parts.Where(p => p.Key.StartsWith("xl/pivotCache/pivotCacheDefinition", StringComparison.Ordinal))
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .SelectMany(p => p.Value.Descendants(Main + "d")).Select(d => (string?)d.Attribute("v")));
        }

        return items;
    }

    private static Dictionary<string, XDocument> Saved(Workbook book)
    {
        using MemoryStream stream = new();
        book.Save(stream);
        return Parts(stream.ToArray());
    }

    private static Dictionary<string, XDocument> Parts(byte[] package)
    {
        using ZipArchive zip = new(new MemoryStream(package));
        return zip.Entries.Where(e => e.Name.EndsWith(".xml", StringComparison.Ordinal) || e.Name.EndsWith(".rels", StringComparison.Ordinal))
            .ToDictionary(e => e.FullName, e =>
            {
                using Stream part = e.Open();
                return XDocument.Load(part);
            });
    }

    private static List<string> SlicerNames(Dictionary<string, XDocument> parts) =>
        [.. parts.Where(p => p.Key.StartsWith("xl/slicers/", StringComparison.Ordinal) && p.Key.EndsWith(".xml", StringComparison.Ordinal))
            .SelectMany(p => p.Value.Root!.Elements(X14 + "slicer")).Select(s => (string)s.Attribute("name")!)];

    private static List<XElement> SlicerLists(Dictionary<string, XDocument> parts) =>
        [.. parts["xl/worksheets/sheet1.xml"].Descendants(X14 + "slicerList")];

    private static void AssertReferencesResolve(Dictionary<string, XDocument> parts, string part, string relationships)
    {
        HashSet<string> ids = [.. parts[relationships].Root!.Elements().Select(r => (string)r.Attribute("Id")!)];
        Assert.All(parts[part].Descendants().Attributes(R + "id"), id => Assert.Contains(id.Value, ids));
    }
}
