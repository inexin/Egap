<#
.SYNOPSIS
Makes pivot tables with collapsed items, times and dates, and slicers of a pivot table and of a table, in Excel.

.DESCRIPTION
Writes pivots-state.xlsx: a Data sheet, a sheet of pivot tables in each layout with the region East collapsed, one of
times of day with an item cleared, and one of dates from 1900-01-01 to 9999-12-31. It writes slicers-table.xlsx: a table
with a slicer and a pivot table of it with a slicer, on one sheet. Both files are saved without personal information.

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File tools/excel-pivot-state-oracle.ps1 -Output tests/Egap.Spreadsheets.Tests/Oracle
#>
param([Parameter(Mandatory = $true)][string]$Output)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Force -Path $Output | Out-Null
$outputPath = (Resolve-Path $Output).Path

# Leaves out the folder the file was saved in, which Excel writes into the workbook part.
function Remove-Folder([string]$path) {
    $zip = [IO.Compression.ZipFile]::Open($path, 'Update')
    try {
        $reader = New-Object IO.StreamReader($zip.GetEntry('xl/workbook.xml').Open())
        $xml = $reader.ReadToEnd()
        $reader.Dispose()
        $xml = [regex]::Replace($xml, '<mc:AlternateContent[^>]*>(?:(?!</mc:AlternateContent>).)*?absPath.*?</mc:AlternateContent>', '')
        $zip.GetEntry('xl/workbook.xml').Delete()
        $writer = New-Object IO.StreamWriter($zip.CreateEntry('xl/workbook.xml').Open(), (New-Object Text.UTF8Encoding($false)))
        $writer.Write($xml)
        $writer.Dispose()
    }
    finally {
        $zip.Dispose()
    }
}

function Set-Sales($sheet) {
    $rows = @(@('Region', 'Product', 'Amount'), @('East', 'A', 1), @('East', 'B', 2), @('West', 'A', 3), @('West', 'B', 4))
    for ($r = 0; $r -lt $rows.Count; $r++) {
        for ($c = 0; $c -lt 3; $c++) { $sheet.Cells.Item($r + 1, $c + 1) = $rows[$r][$c] }
    }
}

function Add-Sheet($workbook, [string]$name) {
    $sheet = $workbook.Worksheets.Add([Type]::Missing, $workbook.Worksheets.Item($workbook.Worksheets.Count))
    $sheet.Name = $name
    $sheet
}

function Add-Pivot($workbook, [string]$source, [string]$name) {
    $null = Add-Sheet $workbook $name
    $workbook.PivotCaches().Create(1, $source, 6).CreatePivotTable("$name!R3C1", "PT$name", 6, 6)
}

$excel = New-Object -ComObject Excel.Application
$excel.Visible = $false
$excel.DisplayAlerts = $false
try {
    $workbook = $excel.Workbooks.Add()
    $data = $workbook.Worksheets.Item(1)
    $data.Name = 'Data'
    Set-Sales $data

    foreach ($case in 'Compact', 'Tabular', 'Columns', 'Values', 'TabularValues', 'ValuesBetween', 'ColumnValues') {
        $table = Add-Pivot $workbook 'Data!R1C1:R5C3' $case
        $axis = 1
        if ($case -like 'Column*') { $axis = 2 }
        $field = $table.PivotFields('Region'); $field.Orientation = $axis; $field.Position = 1
        $field = $table.PivotFields('Product'); $field.Orientation = $axis; $field.Position = 2
        $null = $table.AddDataField($table.PivotFields('Amount'), 'Sum', -4157)
        if ($case -like '*Values*') {
            $null = $table.AddDataField($table.PivotFields('Amount'), 'Count', -4112)
            if ($case -ne 'ColumnValues') { $table.DataPivotField.Orientation = 1 }
            if ($case -eq 'ValuesBetween') { $table.DataPivotField.Position = 2 }
        }
        if ($case -like 'Tabular*') { $table.RowAxisLayout(1) }
        $table.PivotFields('Region').PivotItems('East').ShowDetail = $false
    }

    $times = Add-Sheet $workbook 'TimeData'
    $times.Cells.Item(1, 1) = 'Time'
    $times.Cells.Item(1, 2) = 'Day'
    $times.Cells.Item(1, 3) = 'Amount'
    $row = 2
    foreach ($pair in @(@(0.25, 1), @(0.5, 30), @(1.25, 61), @(0.75, 2958465))) {
        $times.Cells.Item($row, 1).Value2 = [double]$pair[0]
        $times.Cells.Item($row, 1).NumberFormat = 'h:mm'
        $times.Cells.Item($row, 2).Value2 = [double]$pair[1]
        $times.Cells.Item($row, 2).NumberFormat = 'yyyy-mm-dd'
        $times.Cells.Item($row, 3).Value2 = [double]$row
        $row++
    }

    $table = Add-Pivot $workbook 'TimeData!R1C1:R5C3' 'Times'
    $table.PivotFields('Time').Orientation = 1
    $null = $table.AddDataField($table.PivotFields('Amount'), 'Sum', -4157)
    $table.PivotFields('Time').PivotItems(2).Visible = $false

    $table = Add-Pivot $workbook 'TimeData!R1C1:R5C3' 'Days'
    $table.PivotFields('Day').Orientation = 1
    $null = $table.AddDataField($table.PivotFields('Amount'), 'Sum', -4157)

    $workbook.RemovePersonalInformation = $true
    $path = Join-Path $outputPath 'pivots-state.xlsx'
    $workbook.SaveAs($path, 51)
    $workbook.Close($false)
    Remove-Folder $path

    $workbook = $excel.Workbooks.Add()
    $data = $workbook.Worksheets.Item(1)
    $data.Name = 'Data'
    Set-Sales $data
    $list = $data.ListObjects.Add(1, $data.Range('A1:C5'), [Type]::Missing, 1)
    $list.Name = 'Sales'
    $table = Add-Pivot $workbook 'Sales' 'Report'
    $table.PivotFields('Region').Orientation = 1
    $null = $table.AddDataField($table.PivotFields('Amount'), 'Sum', -4157)
    $cache = $workbook.SlicerCaches.Add2($table, 'Region')
    $null = $cache.Slicers.Add($data, [Type]::Missing, 'Region', 'Region', 10, 220, 120, 150)
    $cache = $workbook.SlicerCaches.Add2($list, 'Product')
    $null = $cache.Slicers.Add($data, [Type]::Missing, 'Product', 'Product', 10, 360, 120, 150)
    $workbook.RemovePersonalInformation = $true
    $path = Join-Path $outputPath 'slicers-table.xlsx'
    $workbook.SaveAs($path, 51)
    $workbook.Close($false)
    Remove-Folder $path
    'done'
}
finally {
    $excel.Quit()
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($excel)
}
