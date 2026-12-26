namespace Egap.Spreadsheets.Tests;

/// <summary>
/// Pivot fields sorted by a value: Excel made <c>Oracle/pivot-sorts.xlsx</c> (<c>tools/excel-pivot-sort-oracle.ps1</c>),
/// changed the source and saved its refresh as <c>Oracle/pivot-sorts-edited.xlsx</c>. A refresh must fill the same cells.
/// </summary>
public sealed class PivotTableSortTests
{
    private static readonly string Book = Path.Combine(AppContext.BaseDirectory, "Oracle", "pivot-sorts.xlsx");
    private static readonly string Edited = Path.Combine(AppContext.BaseDirectory, "Oracle", "pivot-sorts-edited.xlsx");
    private static readonly string Binary = Path.Combine(AppContext.BaseDirectory, "Oracle", "pivot-sorts.xls");

    public static TheoryData<string> Sheets() => ["Nested", "Across", "Second"];

    [Theory]
    [MemberData(nameof(Sheets))]
    public void ARefreshKeepsTheOrderExcelShows(string sheet)
    {
        Workbook book = Workbook.Load(Book);
        Assert.Equal(3, book.RefreshPivotTables());
        Assert.Equal(Cells(Workbook.Load(Book).Worksheets[sheet]), Cells(book.Worksheets[sheet]));
    }

    [Theory]
    [MemberData(nameof(Sheets))]
    public void ARefreshAfterAnEditSortsAsExcelDoes(string sheet)
    {
        Workbook book = Workbook.Load(Book);
        Edit(book);
        Assert.Equal(3, book.RefreshPivotTables());
        Assert.Equal(Cells(Workbook.Load(Edited).Worksheets[sheet]), Cells(book.Worksheets[sheet]));
    }

    [Theory]
    [MemberData(nameof(Sheets))]
    public void AnXlsFilesSortByAValueSortsTheSameWay(string sheet)
    {
        Workbook book = Workbook.Load(Binary);
        Edit(book);
        Assert.Equal(3, book.RefreshPivotTables());
        Assert.Equal(Cells(Workbook.Load(Edited).Worksheets[sheet]), Cells(book.Worksheets[sheet]));
    }

    [Fact]
    public void AnXlsFilesFilteredTableIsNotRefreshed()
    {
        Workbook book = Workbook.Load(Binary);
        PivotTable table = book.Worksheets["Labels"].PivotTables[0];
        Assert.False(table.CanRefresh);
        Assert.Throws<InvalidOperationException>(table.Refresh);
    }

    private static void Edit(Workbook book)
    {
        Worksheet data = book.Worksheets["Data"];
        data["C5"].Value = -100;
        data["C4"].Value = 50;
    }

    private static string Cells(Worksheet sheet) => string.Join('\n', Enumerable.Range(0, 20).Select(r =>
        string.Join('|', Enumerable.Range(0, 6).Select(c => sheet[r, c].Value.ToString()))));
}
