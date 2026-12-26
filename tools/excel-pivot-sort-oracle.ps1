# Has Excel sort pivot tables by their values, for PivotTableSortTests:
# tests/Egap.Spreadsheets.Tests/Oracle/pivot-sorts.xlsx as made, pivot-sorts-edited.xlsx after a change of the source and
# Excel's own refresh, and pivot-sorts.xls, the first as an Excel 97-2003 workbook with a label-filtered table added.
# Needs Excel. No values tie, as Excel's order among equal values is its own.
$ErrorActionPreference = 'Stop'
$oracle = Join-Path $PSScriptRoot '..\tests\Egap.Spreadsheets.Tests\Oracle' | Resolve-Path

$excel = New-Object -ComObject Excel.Application
$excel.DisplayAlerts = $false
try {
    $book = $excel.Workbooks.Add()
    $book.RemovePersonalInformation = $true
    $data = $book.Worksheets.Item(1)
    $data.Name = 'Data'
    $rows = @(
        @('Region', 'Product', 'V', 'W'),
        @('East', 'b', '10', '1'), @('North', 'a', '30', '2'), @('West', 'b', '20', '3'), @('East', 'a', '25', '4'),
        @('North', 'b', '-40', '5'), @('West', 'c', '22', '6'), @('South', 'a', '', '9'), @('West', 'a', '1', '8'))
    for ($r = 0; $r -lt $rows.Count; $r++) {
        for ($c = 0; $c -lt 4; $c++) { $data.Cells.Item($r + 1, $c + 1).Formula = $rows[$r][$c] }
    }

    function New-Table($name, $rowFields, $columnFields, $values) {
        $sheet = $book.Worksheets.Add([Type]::Missing, $book.Worksheets.Item($book.Worksheets.Count))
        $sheet.Name = $name
        $table = $book.PivotCaches().Create(1, 'Data!A1:D9', 6).CreatePivotTable($sheet.Range('A3'), $name, $true, 6)
        foreach ($field in $rowFields) { $table.PivotFields($field).Orientation = 1 }
        foreach ($field in $columnFields) { $table.PivotFields($field).Orientation = 2 }
        foreach ($value in $values) { $table.AddDataField($table.PivotFields($value), "Sum of $value", -4157) | Out-Null }
        return $table
    }

    $table = New-Table 'Nested' @('Region', 'Product') @() @('V')
    $table.PivotFields('Region').AutoSort(2, 'Sum of V')
    $table.PivotFields('Product').AutoSort(2, 'Sum of V')
    $table = New-Table 'Across' @('Region') @('Product') @('V')
    $table.PivotFields('Region').AutoSort(1, 'Sum of V')
    $table.PivotFields('Product').AutoSort(2, 'Sum of V')
    $table = New-Table 'Second' @('Region') @() @('V', 'W')
    $table.PivotFields('Region').AutoSort(2, 'Sum of W')

    $book.SaveAs((Join-Path $oracle 'pivot-sorts.xlsx'), 51)

    $filtered = New-Table 'Labels' @('Region') @() @('V')
    $filtered.PivotFields('Region').PivotFilters.Add2(17, [Type]::Missing, 'N') | Out-Null
    $book.CheckCompatibility = $false
    $book.SaveAs((Join-Path $oracle 'pivot-sorts.xls'), 56)
    $book.Worksheets.Item('Labels').Delete()

    $data.Cells.Item(5, 3).Formula = '-100'
    $data.Cells.Item(4, 3).Formula = '50'
    $book.RefreshAll()
    $book.SaveAs((Join-Path $oracle 'pivot-sorts-edited.xlsx'), 51)
    $book.Close($false)
}
finally {
    $excel.Quit()
}
