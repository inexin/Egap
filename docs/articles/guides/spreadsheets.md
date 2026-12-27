# Spreadsheets

Egap.Spreadsheets holds workbooks in memory and lets you build and edit them from code: sheets, cells, values, formulas,
cell styles, rows and columns, names and print settings, as Excel keeps them. It loads and saves Excel's XLSX, XLSM, XLTX and
XLTM files and OpenDocument spreadsheets (ODS, OTS and flat FODS), and reads Excel binary workbooks (XLSB) and Excel 97-2003
workbooks (XLS). The types are in
`Egap.Spreadsheets`.

> [!NOTE]
> [Known limits](#known-limits) lists what Egap.Spreadsheets does not do yet.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();                   // one empty sheet, Sheet1
Worksheet sheet = book.Worksheets[0];
sheet.Name = "Sales";

sheet["A1"].Value = "Region";
sheet["B1"].Value = "Amount";
sheet["A2"].Value = "North";
sheet["B2"].Value = 1250.5;
sheet["A3"].Value = "South";
sheet["B3"].Value = 980;
sheet["B4"].Formula = "SUM(B2:B3)";

sheet.Range("A1:B1").UpdateStyle(s => s with { Font = s.Font with { Bold = true } });
sheet.Range("B2:B4").UpdateStyle(s => s with { NumberFormat = "#,##0.00" });
```

## Loading and saving

`Workbook.Load` reads an Excel workbook or template, with or without macros, from a path or a stream. `Save` writes one; a
path's extension (`.xlsx`, `.xlsm`, `.xltx`, `.xltm`, `.ods`, `.ots` or `.fods`) says which kind, and `WorkbookSaveOptions.Format` names it for a
stream or another extension.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("sales.xlsx");
Worksheet sheet = book.Worksheets["Sales"];
sheet["C2"].Value = 1300;
book.Save("sales.xlsx");

using MemoryStream stream = new();
book.Save(stream, new WorkbookSaveOptions { Format = WorkbookFormat.Xltx });
```

A loaded workbook saves with what it held: the parts and settings this package does not model, such as charts, pictures,
comments, tables, conditional formats, data validation, hyperlinks, themes, document properties and macros, are written
back as they were, and so are the parts of a cell style the model does not hold. Shared formulas stay shared, rich text
keeps its runs, and chart sheets keep their place among the worksheets. A removed sheet takes its own parts with it.

What Egap cannot keep up to date is left for Excel: when cells changed and the workbook has formulas, the file asks Excel
to calculate on open, and the calculation chain is left out for Excel to build again. A cell that shared the formula of a
cell you changed gets the formula as its own, as in Excel. Saving a workbook with macros as `.xlsx` or `.xltx` leaves the macros
out, as Excel does.

### Encrypted workbooks

`WorkbookLoadOptions.Password` opens an encrypted XLSX, XLSM, XLTX or XLTM file, with agile encryption (Excel 2010 and
later) or standard encryption (Excel 2007), and `WorkbookSaveOptions.Password` encrypts one when saved. Egap writes
agile encryption, AES-256 with SHA-512 and 100,000 spins as Excel writes it, unless `WorkbookSaveOptions.Encryption`
asks for `WorkbookEncryption.Standard`. Excel opens Egap's encrypted files with the password. CSV and TSV files cannot be
encrypted: saving one with a password throws `NotSupportedException`.

An agile-encrypted XLSX or XLSB may hold no integrity record. It opens, and `IntegrityNotChecked` on the `Workbook` or the
`SheetReader` is true: refuse the file when its content has to be checked. `ToDocument`, `Document.Load` and PDF saving
then report `ConversionWarningKind.IntegrityNotChecked`. A record that is there is always checked, and loading fails when
the content does not match it. Standard encryption (Excel 2007) and XLS encryption have no such record, and the property
is false for them.

`Document.Load`, after `SpreadsheetFormat.Register()`, opens an encrypted XLSX or XLSB with
`DocumentLoadOptions.Password` or `PasswordCallback`, and needs neither for Excel's default password. It goes by the
file's extension to tell such a file from an encrypted Word file, so give it a path, not a stream.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("salaries.xlsx", new WorkbookLoadOptions { Password = "secret" });
book.Worksheets[0]["B2"].Value = 52000;
book.Save("salaries.xlsx", new WorkbookSaveOptions { Password = "secret" });
book.Save("salaries-2007.xlsx", new WorkbookSaveOptions { Password = "secret", Encryption = WorkbookEncryption.Standard });
```

### Excel 97-2003 workbooks

`Workbook.Load` also reads the binary workbooks of Excel 97 to 2003 (`.xls`, BIFF8), told apart by their first bytes. Each
formula is read from the tokens Excel keeps it as and written in Excel's syntax, the way Excel shows it, shared and array
formulas included, with the result Excel last calculated. Cell values, shared strings, cell styles and number formats, the
palette, merged cells, column widths, row heights, hidden and grouped rows and columns, hidden sheets, named ranges, print
ranges and links to other files with the values the workbook keeps for them are read too, and so are print settings with
headers and footers, margins and page breaks, each sheet's view with its zoom and frozen panes, AutoFilters (not filters by
color), notes, hyperlinks with their tooltips, pictures, shapes and groups with their flips and rotation, embedded charts,
chart sheets and pivot tables. A workbook read from XLS saves as XLSX, objects included; Egap does not write XLS.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("report.xls");
string? formula = book.Worksheets[0]["C4"].Formula;  // "SUM(C1:C3)"
book.Save("report.xlsx");
```

Some things change on the way as Excel changes them when it saves an XLS as XLSX: a name that starts with a digit, which
XLSX does not allow, gets `_1_` in front of it, and an Excel 4.0 macro sheet becomes a worksheet with its constants and
without its macro formulas. Column widths are snapped to whole pixels of the workbook's font. A pivot table comes with
its cache and records, so it refreshes as one read from XLSX does; one whose cache has calculated or grouped fields, or
reads a database or a cube, is left out, and so are the pivot tables of an encrypted XLS. Form controls, OLE
objects, conditional formats, data validation, sheet protection and VBA projects are not read yet.

An XLS encrypted with RC4 or RC4 CryptoAPI opens with `WorkbookLoadOptions.Password`, or without one when Excel encrypted
it with its default password, as it does for a workbook protected only against writing. A wrong or missing password
throws a `DocumentPasswordException`, and a workbook from Excel 5.0 or 95 (BIFF5) a `DocumentException`.

### Excel binary workbooks

`Workbook.Load` reads Excel's binary workbooks (`.xlsb`) too: the package of an XLSX file with its workbook, sheets, shared
strings and styles kept as BIFF12 records in place of XML. Each formula is read from its tokens and written in Excel's
syntax, the way Excel writes it in an XLSX file, shared, array and dynamic array formulas and structured references to
tables included, with the result Excel last calculated. A formula longer than Excel allows keeps that result and no
formula. Cell values and rich text, cell styles, differential formats and
number formats, merged cells, column widths, row heights, hidden and grouped rows and columns, sheet views, hidden sheets,
defined names, links to other files with the values and names the workbook keeps for them, DDE and OLE links,
hyperlinks, notes, data validation, conditional formats, AutoFilters, tables and custom table styles, sheet protection and
editable ranges, print settings with headers and footers, and the theme are read, and so are pictures, shapes and
charts, which an XLSB keeps as DrawingML parts as an XLSX does. An encrypted XLSB opens with `WorkbookLoadOptions.Password`.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("forecast.xlsb");
string? formula = book.Worksheets[0]["D9"].Formula;  // "SUM(D2:D8)"
book.Save("forecast.xlsx");
```

A workbook read from XLSB saves as XLSX, as Excel's own XLSX of it would hold it; Egap does not write XLSB. Pivot tables
and their caches, which an XLSB keeps as binary parts, are not read yet, nor are slicers, form controls, OLE objects or VBA
projects. A grouped picture or a picture fill in a shape keeps its place but not its image, and a shape's hyperlink keeps
no target.

### OpenDocument spreadsheets

`Workbook.Load` also reads OpenDocument spreadsheets, as LibreOffice Calc and other office suites save them: ODS, OTS
templates and flat FODS files, from a path or a stream. The kind is told from the file's first bytes, not its extension.
Formulas come in OpenFormula, the ODF formula language, and are translated to Excel's: `[.A1:.B2]` becomes `A1:B2`,
`[$'My sheet'.A1]` becomes `'My sheet'!A1`, semicolons between arguments become commas, and functions take Excel's names.
What-if tables, which ODS keeps as `MULTIPLE.OPERATIONS` in each cell, become Excel data tables where their formulas and
input values are in the row above and the column left of the results, as Excel needs them; elsewhere the cells keep
`MULTIPLE.OPERATIONS` as their formula, which Excel does not calculate. Dates keep their day whatever null date the file
sets. A reference to another
file, `['file:///c:/rates.ods'#$Sheet1.A1]`, becomes Excel's `[1]Sheet1!A1`, and the values the file keeps for that
file's sheets become the linked book's, which formulas calculate from and which save with the workbook. A sheet whose
name Excel does not allow, such as one longer than 31 characters, takes the next free `SheetN`, and the formulas, names and
print ranges that refer to it follow.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("budget.ods");
Worksheet sheet = book.Worksheets[0];
string? formula = sheet["B10"].Formula;              // "SUM(B2:B9)", as Excel writes it
book.Save("budget.xlsx");
```

Cell values of every type, formulas with their last results, array formulas, merged cells, cell styles and number formats,
column widths, row heights, hidden and grouped rows and columns, hidden sheets and tab colours, named ranges and
expressions, and print ranges are read. Cells take the file's default cell style, white space in a paragraph collapses as
ODF says, and merged cells in repeated rows are merged in each. A data style whose format code would be longer than Excel's 255 characters shows
as General. Charts, pictures, notes, conditional
formats, data validation and sheet protection are not read yet; ODF hashes its passwords differently from Excel, so a
protected ODS sheet loads unprotected.

`Save` writes ODS 1.3 too: `.ods`, `.ots` and `.fods` by extension, or `WorkbookFormat.Ods`, `Ots` and `Fods` for a stream. A
workbook read from ODS saves as ODS unless you name another format. Formulas are translated the other way, to OpenFormula,
with functions under the names LibreOffice gives them (`COM.MICROSOFT.` for Excel's newer ones, `LEGACY.` for the old
statistics functions); a formula Egap cannot parse is kept in Excel's syntax as `msoxl:`. Values with their types, the
cached results of formulas, cell styles, number formats as ODF data styles, merged cells, array formulas, column widths and
row heights, hidden and grouped rows and columns, hidden sheets and tab colours, names, print ranges, data tables (as
`MULTIPLE.OPERATIONS`) and links to other files with their kept values are written; an error typed into a cell, which
ODF has no value type for, is written as LibreOffice writes it. Charts, pictures, notes, conditional formats, data
validation, protection and view settings such as frozen panes are not written yet; a chart sheet becomes an empty sheet in
its place, so the tab order and sheet names stay.

`WorkbookSaveOptions.Password` encrypts an ODS or OTS as ODF 1.2 and later do: AES-256 in CBC mode with a key derived by
PBKDF2 from the SHA-256 of the password. `WorkbookLoadOptions.Password` opens one, including the AES-256-GCM and Argon2id
encryption that recent LibreOffice writes; a wrong or missing password throws a `DocumentPasswordException`.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("budget.xlsx");
book.Save("budget.ods", new WorkbookSaveOptions { Password = "secret" });
Workbook again = Workbook.Load("budget.ods", new WorkbookLoadOptions { Password = "secret" });
```

`Workbook.Format` is the kind of file a workbook came from. `WorkbookLoadOptions.Limits` bounds what a file may hold (part
count, part and total size, compression ratio, XML depth) so a hostile file cannot use up memory; a file that goes past a
limit throws a `DocumentLimitException`, and one that is not a workbook a `DocumentException`, both from Egap.Documents.
`MaxTotalSize` also bounds the work of XLSX and XLSB files that name one part many times, and the formula text an XLSB
or XLS may hold. It bounds the pictures an XLS keeps compressed too, as `MaxPartSize` and `MaxCompressionRatio` do, and how many
cells the charts read between them when they are filled, one for every 1,024 bytes (2,097,152 by default); past that a chart
keeps the values it has. A file
in which two sheets name the same part, or an XLS whose sheets share more records than twice its size, is not a workbook.
Rows and cells past Excel's last row and column are left out.
An ODS file's groups and header sections of rows and columns may nest as deep as XML may, and it may repeat hidden,
grouped or styled rows, merged cells and formulas, up to 8,388,608 times each.

From a damaged or oversized XLS, a formula whose text passes 65,536 characters keeps its value only, and a chart keeps its
first 255 series. A shape is read from its older records when its newer XML does not read, or when that XML adds up to more
than a 64th of `MaxTotalSize` (32 MiB by default) over all shapes.

## Workbooks and sheets

`Workbook.Create()` starts a workbook with one empty sheet named `Sheet1`, as Excel does; `Workbook.CreateEmpty()` starts
one with none. `book.Worksheets` holds the sheets in tab order: `Add` and `Insert` make a sheet (named `SheetN` when you
give no name), `Remove` takes one out, `Move` changes its position, and the indexers find a sheet by position or by name.
What referred to a removed sheet reads `#REF!`, as in Excel.

Sheet names follow Excel's rules: 1 to 31 characters, none of `: \ / ? * [ ]` and no control characters, no apostrophe at
the start or end, and no two sheets with the same name, case ignored, chart sheets among them. A name that breaks a rule
throws an `ArgumentException`.

`sheet.Visibility` hides a sheet's tab (`Hidden`) or hides it so that only code can show it again (`VeryHidden`), and
`sheet.TabColor` colours the tab. `book.Date1904` says whether dates count from 1904, as old Mac workbooks do.

## Cells

A sheet has 1,048,576 rows and 16,384 columns (A to XFD). Reach a cell by its A1 address or by zero-based row and column:

```csharp
using Egap.Spreadsheets;

Worksheet sheet = Workbook.Create().Worksheets[0];
Cell b4 = sheet["B4"];
Cell same = sheet.Cells[3, 1];                       // row 3, column 1: also B4
CellAddress address = CellAddress.Parse("$C$10");    // row 9, column 2
string column = CellAddress.ColumnName(27);          // "AB"
```

`cell.Value` is a `CellValue`: a number, text, `true` or `false`, an error such as `CellError.DivisionByZero`, or empty.
Numbers, strings, booleans and errors convert to it, so `cell.Value = 42` and `cell.Value = "Total"` work. Dates are
numbers that a date number format shows as dates. Excel's limits hold: numbers are finite, and text is at most 32,767
characters.

`cell.Formula` holds a formula in Excel's stored form, with English function names and commas, without the `=` (a
leading `=` you give is dropped). A formula that does not follow Excel's grammar throws a `FormulaException` that says
where the problem is. A formula's result is empty until the workbook is calculated (`book.Calculate()`). Setting `Value` removes a formula;
setting `Formula` to null removes it and its result. [Formulas](#formulas) has more.

`cell.Clear()` removes the value, formula and style. `sheet.Cells` enumerates the cells that hold something, row by row,
and `sheet.UsedRange` is the smallest range that holds them all.

For many cells at once, `sheet.Cells.GetValue(row, column)` and `sheet.Cells.SetValue(row, column, value)` read and write
values without making a `Cell` for each.

## Ranges

`sheet.Range("A1:D20")` is a `CellRange`, a cheap value for a rectangle of cells. Whole columns (`"A:C"`) and whole rows
(`"2:5"`) work too.

```csharp
using Egap.Spreadsheets;

Worksheet sheet = Workbook.Create().Worksheets[0];
CellRange table = sheet.Range("A1:C2");
table.SetValues(new CellValue[,] { { "Item", "Qty", "Price" }, { "Paper", 2, 40 } });
CellValue[,] values = table.GetValues();
table.SetStyle(CellStyle.Default with { Borders = CellBorders.Box(CellBorder.Thin) });
foreach (Cell cell in sheet.Range("A:C").UsedCells)
{
    Console.WriteLine(cell);                         // A1: Item, B1: Qty, ...
}
```

Enumerating a range gives every cell in it, empty ones too; `UsedCells` gives only the cells that hold something.
`Clear` removes values, formulas and styles, and `ClearContents` keeps the styles.

## Styles

A `CellStyle` is an immutable value with a `Font`, `Fill`, `Borders`, `Alignment`, `Protection` and `NumberFormat`. New
cells use `CellStyle.Default`: Calibri 11 in the theme's text colour, no fill or borders, general alignment, locked, and
the `General` number format. Change a style with `with`, for one cell or for a range:

```csharp
using Egap.Spreadsheets;

Worksheet sheet = Workbook.Create().Worksheets[0];
sheet["A1"].Style = CellStyle.Default with
{
    Font = CellFont.Default with { Bold = true, Color = CellColor.FromRgb(0x1F, 0x4E, 0x79) },
    Fill = CellFill.Solid(CellColor.FromTheme(4, 0.8)),
    Alignment = CellAlignment.Default with { Horizontal = CellHorizontalAlignment.Center, WrapText = true },
};
sheet["B1"].NumberFormat = "yyyy-mm-dd";
sheet.Range("A2:A100").UpdateStyle(s => s with { Font = s.Font with { Italic = true } });
```

`UpdateStyle` calls its function once for each distinct style in the range, so a large range of a few styles is quick.

A workbook keeps each distinct style once, however many cells use it, and its fonts, fills, borders and number formats
once each, as Excel's style table does. Text values are kept once per workbook too, in a shared string table. Colours are
automatic, ARGB (`CellColor.FromRgb`, `FromArgb`), a theme colour with a tint (`FromTheme`) or a legacy palette entry
(`FromIndex`).

## Rows, columns and layout

`sheet.Rows[index]` and `sheet.Columns[index]` (or `sheet.Columns["C"]`) set heights and widths, hide rows and columns,
group them with outline levels and give their empty cells a style. Heights are in points and widths in characters of the
default font, as Excel shows them; null means the sheet's default, which `DefaultRowHeight` and `DefaultColumnWidth` set.
Enumerating `Rows` or `Columns` gives those that have any of these settings.

```csharp
using Egap.Spreadsheets;

Worksheet sheet = Workbook.Create().Worksheets[0];
sheet.Columns["A"].Width = 24;
sheet.Columns["D"].Hidden = true;
sheet.Rows[0].Height = 30;
sheet.Rows[5].OutlineLevel = 1;
sheet.MergedCells.Add(RangeAddress.Parse("A1:C1"));
sheet.View.FreezePanes(CellAddress.Parse("B2"));    // row 1 and column A stay in place
sheet.View.ZoomScale = 125;
```

`sheet.MergedCells` holds the merged ranges; adding one that overlaps another throws. `sheet.View` holds what the sheet
shows on screen: gridlines, headings, zeros, direction, zoom, frozen rows and columns, and whether its tab is selected.

### AutoFit

`AutoFit` sizes a column to its widest text and a row to its tallest, as Excel's AutoFit does. `SheetColumn.AutoFit()`
fits a column to all its cells and gives its new width, or null when it has no text and keeps its width;
`CellRange.AutoFitColumns()` fits each of a range's columns to the cells in the range only. `SheetRow.AutoFit()` and
`CellRange.AutoFitRows()` fit rows to the fonts, wrapped lines and turned text of their cells; a row of only the normal
font goes back to the sheet's default height.

```csharp
using Egap.Spreadsheets;

Worksheet sheet = Workbook.Create().Worksheets[0];
sheet["A1"].Value = CellValue.FromText("Quarterly revenue by region");
sheet["B1"].Value = CellValue.FromNumber(1234567.89);
sheet.Range("A1:B1").AutoFitColumns();
double? width = sheet.Columns["A"].AutoFit();      // the same width: A has no other text
double height = sheet.Rows[0].AutoFit();           // 15 points, the Calibri 11 row
```

Widths are measured as Excel measures text on screen at 96 dpi, at the sheet's zoom as Excel does. For the fonts and
sizes sheets use most, Egap carries the widths Excel gives each character and the height it gives each font's line;
other fonts are measured from the font, and can come out a few pixels off. Numbers in the General format take the
widest digit for each digit and the decimal separator, so the column holds any number of that length. Text shows as
`Workbook.Culture` formats it. A merge across columns is left out of a column's fit and one down a single column counts
by its first cell; for rows it is the other way round. A row's empty cells hold it to the font of the row's or the
columns' style, and every cell's font counts, empty or not. A medium, thick or double border between rows adds a pixel
to the rows beside it, as Excel draws it.

Wrapped text breaks as Excel breaks it: at spaces and after hyphens, with a word too long for the line cut between its
characters. A wrapped column widens until its text fits the lines its row shows. A header with a filter button, of the
sheet's filter or of a table, makes room for the button. Italic text takes the pixels its last character leans past
its width. Rich text is measured in the cell's own font, where Excel measures each run in its own.

### Inserting and deleting rows and columns

`InsertRows`, `DeleteRows`, `InsertColumns` and `DeleteColumns` edit a sheet as Excel's Insert and Delete do. Rows and
columns are zero-based, as `Cells[row, column]` counts them, and a column can also be given by name. The cells after the
edit move, and whatever in the workbook refers to them follows: formulas on every sheet, names, data validation,
conditional formatting, tables, merges, hyperlinks, notes, pictures and charts. A range that the new rows fall inside
grows; a range that loses rows shrinks; a reference to a cell that is taken out becomes `#REF!`.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
sheet["A1"].Value = 10;
sheet["A2"].Value = 20;
sheet["A3"].Formula = "SUM(A1:A2)";

sheet.InsertRows(1);               // a row before row 2: A3 moves to A4, which reads SUM(A1:A3)
sheet.DeleteRows(0);               // row 1 goes: the sum is in A3 and reads SUM(A1:A2)
sheet.InsertColumns("A", 2);       // two columns before A: the sum is in C3 and reads SUM(C1:C2)
sheet.DeleteColumns(2);            // column C goes, with the numbers and the sum; a formula naming them would show #REF!
```

New rows take the formatting of the row above, and new columns that of the column to the left, as Excel's default does. A data validation or conditional format that ends just before the new rows or columns grows over them, as in Excel.
Columns put in inside a table become columns of the table named `Column1`, `Column2` and so on, and a structured reference
to a table column that is taken out becomes `#REF!`. The edits refuse what Excel refuses: pushing cells with a value or a
style off the end of the sheet, changing part of an array formula, and taking a table's header row without the rest of it.
Deleting all of a table's data rows but not its header keeps the first of them, emptied, as a table needs a data row.
An edit that would move or change a pivot table is refused too, while a pivot table's source follows the edit. Sheet protection does not block the edits, as it does not block writing cells: it guards what a person does in Excel. References from other
workbooks, references across several sheets (`Sheet1:Sheet3!A1`) and the anchors of form controls stay as they were.

### Copying and moving ranges

`CopyTo` and `MoveTo` paste a range at a cell of the same workbook, as Excel's Copy, Cut and Paste do. Both take the
cells' values, formulas and styles, and the merges, notes, hyperlinks, data validation and conditional formats on them;
what was in the cells written over goes. A copy's formulas move their relative references with them, as filling does: a
reference that would move off the sheet becomes `#REF!`, and absolute ones stay. The range and the place may overlap; as
in Excel, a copy onto part of itself keeps the conditional formats of the cells written over, and, when it takes no
links, their links. A copy takes the
part of a link it cuts, and the part of a merge it cuts when the merge's first cell is in the range. On a sheet whose
filter hides rows, a copy takes only the rows that show and pastes them one under another; when they come in more than
one run, it pastes the formulas' results, as Excel does.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
sheet["A1"].Value = 10;
sheet["A2"].Value = 20;
sheet["B1"].Formula = "A1*2";
sheet["C1"].Formula = "B1+$A$2";

sheet.Range("B1").CopyTo(sheet["B2"]);         // B2 reads A2*2
sheet.Range("A1:A2").MoveTo(sheet["E5"]);      // B1 reads E5*2, B2 E6*2 and C1 B1+$E$6
sheet.Range("C1").MoveTo(book.Worksheets.Add("Totals")["A1"]);  // Totals!A1 reads Sheet1!B1+Sheet1!$E$6
```

A move keeps the text of the formulas that move, and every formula, name, rule, link and chart of the workbook that
refers to the cells that move follows them; a reference to a cell written over becomes `#REF!`. Formulas that go to
another sheet name the sheet they left. A range with only a strip along one edge in the cells that move, or in the cells
written over, changes as in Excel: moved to another sheet, it loses the strip; moved straight along its rows or columns on
the sheet, its ends follow the cells that move and pull back from the cells written over; a range wider than the cells
that move loses a strip they are written over. Merges the cells land on are unmerged. A table moves with the cells when all of it is in them, on its own sheet, and not onto another table.

The pastes refuse what Excel refuses: taking or writing over part of an array formula, a move that takes part of a
merged cell or table, a copy that writes over part of a merged cell, a copy onto its own cells that cuts a merge, and a
copy onto its own cells of rows a filter shows in more than one run. Egap also refuses moving a table to another sheet,
and a paste that would change a pivot table. Pictures and charts stay where they are.

### Sorting, filtering and finding

`CellRange.Sort` sorts a range's rows by key columns, or its columns by key rows, as Excel's Sort does. Numbers come
first, then text, then FALSE and TRUE, then errors; empty cells come last either way, and rows with equal keys keep their
order. Text follows the word sort Windows gives Excel: spaces and symbols before digits and letters, hyphens and
apostrophes left out but for breaking a tie, and letters by `Workbook.Culture`, ignoring case unless `MatchCase` is set.
Each row moves as if copied, with its values, styles, notes and links, and its formulas' relative references move with it,
except those with a sheet name, which Excel leaves alone; formulas elsewhere that refer to the sorted cells don't change.
Hidden rows stay where they are. Merged cells below the header, or part of an array formula, are refused, as Excel refuses
them, and so is a range that holds cells of a spilled array. Keys sort by formulas' last results, so calculate first when
they have changed.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("prices.xlsx");
Worksheet sheet = book.Worksheets[0];

// Header row stays; sort by the second column, largest first, then by the first.
sheet.Range("A1:C40").Sort(new SortOptions { HasHeader = true }, new SortField(1, Descending: true), new SortField(0));
```

`Worksheet.AutoFilter` and `SheetTable.AutoFilter` give the filter a file holds. Excel hides a filter's rows only when the
filter is set or reapplied; `Apply` does the reapplying, hiding the data rows that fail the criteria and showing the rest,
and `ShowAll` clears the criteria. Value lists match the text a cell shows; custom criteria compare numbers with numbers
and text with text, with wildcards for text; top and bottom items, above and below average and date periods (counted
from today) are evaluated too. Colour and icon criteria are not: rows pass them.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("orders.xlsx");
Worksheet sheet = book.Worksheets[0];
if (sheet.AutoFilter is { } filter)
{
    book.Calculate();
    int shown = filter.Apply();
}
```

`Worksheet.Find` and `CellRange.Find` give the cells whose text matches, and `Replace` changes the matches, as Excel's
Find All and Replace All do, with `*`, `?` and `~` as Excel's wildcards. `FindOptions` sets match case, whole cell, the
order, and where to look: in what the formula bar shows (formulas with `=`, in Excel's English form, and values as typed,
in the workbook's culture), in what cells show, or in notes. Replacing works in the formula bar's text: every match is
replaced, and the result is entered as if typed, so a formula stays a formula and `12` becomes a number, and a General cell
takes the number format of what is typed, such as a date's. The cells a formula spills into are left alone, and part of an
array formula is refused. When a replacement makes a formula Excel refuses, the replace stops there, as Excel's does.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("budget.xlsx");
Worksheet sheet = book.Worksheets[0];
IReadOnlyList<Cell> totals = sheet.FindAll("total*", new FindOptions { MatchEntireCell = true, LookIn = FindLookIn.Values });
int changed = sheet.Replace("Sheet1!", "Budget!");
```

## Names and printing

`book.Names` holds the defined names. A name belongs to the workbook, or to one sheet when you give one:

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
book.Names.Add("TaxRate", "Sheet1!$B$1");
book.Names.Add("_xlnm.Print_Area", "Sheet1!$A$1:$F$40", sheet);
sheet.PageSetup.Orientation = PrintOrientation.Landscape;
sheet.PageSetup.PaperSize = 9;                       // A4
sheet.PageSetup.FitToPage = true;
sheet.PageSetup.FitToHeight = 0;                     // one page wide, as many tall as it needs
sheet.PageSetup.Header = "&CQuarterly report";
sheet.PageSetup.Footer = "&RPage &P of &N";
```

Excel's print area and print titles are names local to their sheet: `_xlnm.Print_Area` and `_xlnm.Print_Titles`.
`PageSetup.PrintArea`, `PrintTitleRows` and `PrintTitleColumns` read and write those names for you, and `RowBreaks` and
`ColumnBreaks` hold the manual page breaks. `sheet.PageSetup` holds the rest of what Excel's Page Setup dialog sets:
paper, orientation, scale or fit, margins in inches, centring, gridlines, headings, page order and the header and footer
in Excel's header codes.

### Printing to PDF and images

`SaveAsPdf` prints a sheet, or every visible sheet of a workbook, as Excel prints it: the print area (or the cells in use,
from A1), page order, manual breaks, scale or fit to pages, print titles on every page, gridlines and headings, and the
header and footer with their fields filled in. Cells draw with their fills, borders, fonts, alignment, wrapping,
rotation, shrinking and overflow into empty neighbours, number formats (`###` where a number does not fit), colour
scales, data bars (with the lengths, ends and axis Excel 2010 and later give them), icon sets and pictures. Text centred across a selection is centred over the empty cells that share the
setting, and text turned at an angle runs on past its column within its row's height. Pictures print cropped, turned and
mirrored as set, metafiles (EMF, WMF) included, and a shape or text box prints as its text. Hidden drawings and those set
not to print stay off paper. `SheetPdfOptions.OnWarning` hears of a drawing left out or printed only in part. A print of
more than 200,000 pages throws a `DocumentLimitException`.

```csharp
using Egami;
using Egami.Pixels;
using Egap.Pdf;
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
for (int row = 0; row < 200; row++)
{
    sheet[row, 0].Value = $"Item {row + 1}";
    sheet[row, 1].Value = row * 1.5;
}

sheet.PageSetup.PrintTitleRows = RangeAddress.Parse("1:1");
sheet.PageSetup.RowBreaks.Add(100);                  // row 101 starts a page
sheet.PageSetup.Footer = "&CPage &P of &N";

SheetPrintLayout layout = sheet.Paginate();
int pages = layout.Pages.Count;                      // 6 on Letter: rows 1-44, 45-87, 88-100, 101-143, ...
sheet.SaveAsPdf("items.pdf");
sheet.SaveAsPdf("items-a.pdf", new SheetPdfOptions { Conformance = PdfAConformance.PdfA2a, Language = "en-US" });
Raster<Rgba8> firstPage = layout.Pages[0].Render(150);
```

`Paginate` lays the pages out without drawing them: each `SheetPage` tells the cells it prints, its size in points and
its scale, and draws itself on any Egami canvas (`Draw`) or renders to a raster (`Render`). `book.SaveAsPdf` prints every
visible sheet in tab order, numbered as Excel numbers a whole workbook: `&P` carries on from sheet to sheet, a sheet with
its own `FirstPageNumber` starts there, and `&N` counts all the pages.

Excel lays a print out for its printer, and Egap follows its PDF export at 600 dpi: a column prints in whole dots of the
normal font's digit width (Calibri 11: 47 dots, so a default column is 51.6 points on paper against 48 on screen), and a
row's height scales by the normal font's printed row height over its height on screen, which Excel measures per font
and size (a 15 point row prints 14.52 points in Calibri 11 or Arial 10, 15.24 in Aptos Narrow 11). Page breaks then fall
where Excel's fall.

`SheetPdfOptions.Tagged` tags the PDF for accessibility: a table per print area, a row per sheet row, a cell for each column
the table uses,
header cells for the print titles, merged cells spanning, pictures as figures, and gridlines, fills and repeated titles
as artifacts. `Conformance` makes a PDF/A file (the a levels are tagged) and `UniversalAccessibility` a PDF/UA one. Fonts come through
Egap.Documents' font chain; `SheetPrintOptions.Fonts` chooses it, and `layout.FontSubstitutions` lists the fonts used in
place of ones a sheet asks for, such as Carlito for Calibri.

`SheetPdfOptions.Pages` writes only some printed pages (`PdfPageRange.Parse("2-z")`), counted in print order with the chart
sheets' pages last; the PDF's page labels then give each page its place in the whole print. `SheetPdfOptions.Stamps` draws
stamps, such as `PdfStamp.Watermark("DRAFT")`, on every page of the new PDF, as page furniture that keeps tagged and PDF/UA
files valid. PDF/A-1 has no transparency, so a see-through stamp is drawn opaque in a lighter colour there, and
`SheetPdfOptions.OnWarning` hears of it.

`SheetPdfOptions.Optimize` makes the PDF smaller with a preset of `PdfOptimizeOptions` as a document's export does (see
[PDF export](pdf-export-and-conversion.md#images-and-file-size)): each picture is written once, at the size its largest
placement on the printed pages needs, a sheet fitted to a page counting at its scale. `Workbook.ToPdf` and
`Worksheet.ToPdf` return the PDF instead of saving it, with the report in `LastOptimizeReport`.

```csharp
using Egap.Pdf;
using Egap.Spreadsheets;

Workbook catalog = Workbook.Load("catalog.xlsx");
catalog.SaveAsPdf("catalog.pdf", new SheetPdfOptions { Optimize = PdfOptimizeOptions.Ebook });
```

## Formulas

Formulas follow Excel's grammar: A1 references with `$` (`$B$4`, `A:C`, `2:5`), sheet, 3D and external references
(`'Q 1'!A1`, `Jan:Mar!B2`, `[1]Prices!A1`), structured references to tables (`Sales[Amount]`, `Sales[[#Headers],[Region]]`,
`[@Amount]`), array constants (`{1,2;3,4}`), the reference operators (`:`, a space for an intersection, a comma in
parentheses for a union), `@` and the spill operator `#`. `cell.FormulaR1C1` gives and takes the same formula with R1C1
references, relative ones counted from the cell:

```csharp
using Egap.Spreadsheets;

Worksheet sheet = Workbook.Create().Worksheets[0];
sheet["B4"].Formula = "SUM($A$1:B3)";
string r1c1 = sheet["B4"].FormulaR1C1!;              // "SUM(R1C1:R[-1]C)"
sheet["C4"].FormulaR1C1 = "R[-1]C*2";                // C4's formula is "C3*2"

try
{
    sheet["D4"].Formula = "SUM(A1";
}
catch (FormulaException e)
{
    Console.WriteLine(e.Position);                   // 6, where the ) should be
}
```

`sheet.Evaluate` evaluates a formula as if it were in a cell of the sheet and gives the value that cell would show, with
Excel's rules: errors are values that flow through (`#DIV/0!`, `#N/A`), text meets arithmetic as a number when it reads as
one, a range meets the formula's row or column where one value is needed (implicit intersection), and arrays combine
element by element:

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
sheet["A1"].Value = 10;
sheet["A2"].Value = 20;
sheet["A3"].Value = 30;
book.Names.Add("Rate", "Sheet1!$A$1");

CellValue total = sheet.Evaluate("SUM(A1:A3)*Rate");                         // 600
CellValue row = sheet.Evaluate("A1:A3*2", CellAddress.Parse("C2"));          // 40: A2 meets row 2
CellValue safe = sheet.Evaluate("IFERROR(1/0,\"none\")");                     // "none"
CellValue date = sheet.Evaluate("DATE(2024,3,15)");                           // 45366
```

Other cells give the values they hold; a formula cell gives its last result, so `Evaluate` does not recalculate the
workbook. Dates follow the workbook's date system, 1900 (with the 29 February 1900 Excel keeps) or 1904. A function Egap
does not know gives `#NAME?`.

### Calculating a workbook

`book.Calculate()` calculates the formulas whose results are out of date, as Excel does when you press F9: those reading a
cell changed since the last calculation, those reading their results, and the volatile ones (`NOW`, `TODAY`, `RAND`,
`OFFSET`, `INDIRECT` and the like) every time. `book.CalculateFull()` calculates every formula. Egap keeps a dependency
graph of what each formula reads, through references, names, tables and other sheets, and calculates a formula after
the formulas it reads; large sets of formulas that read none of each other are spread over threads. A workbook as
loaded keeps the results saved with it until something changes, and a change to the sheets, names or tables makes the
next calculation a full one.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
sheet["A1"].Value = 2;
sheet["B1"].Formula = "A1*3";
sheet["C1"].Formula = "B1+1";
book.Calculate();                                    // B1 is 6, C1 is 7

sheet["A1"].Value = 5;
CalculationResult result = book.Calculate();         // only B1 and C1 again
long count = result.Calculated;                      // 2

sheet.Range("D1:D3").SetArrayFormula("A1*{1;2;3}");  // D1:D3 are 5, 10, 15 after Calculate
CellRange? array = sheet["D2"].ArrayRange;           // D1:D3
```

`range.SetArrayFormula` makes an array formula, as Ctrl+Shift+Enter does: one formula, kept in the range's first cell,
whose result fills the range; a single row or column is repeated across it and cells past the result's end get `#N/A`.
Cells sharing a formula in an XLSX file are calculated from the first cell's formula, and `cell.Formula` gives each the
formula moved to it.

What `INDIRECT` and `OFFSET` refer to is only known as they run; a formula that turns out to have read another too soon is
calculated again. `ROW`, `ROWS`, `COLUMN`, `COLUMNS`, `AREAS`, `ISREF` and `ISFORMULA` only ask where a reference is, so
`=ROW(A1)` in A1 is not circular. Where INDEX's numbers come from constants, `ROW` and `COLUMN`, only the cells they give
are read, so a running total such as `=SUM(C1:INDEX(C:C,ROW()-1))` can appear many times in column C. In an array formula, `ROW` of several rows gives each row's number, and `COLUMN` of several
columns each column's: `=SUM(ROW(A1:A3))` typed is 6. An ordinary formula from a file takes the first, as Excel does.

One calculation keeps within these limits, well above what Excel's own are:

- A formula may have 8,192 operators; one with more is not read, and keeps the result it was saved with.
- The text in the arrays one cell's formula makes may be 134,217,728 characters; past that the formula gives `#VALUE!`.
- The arrays of 65,536 cells or more that one cell's formula holds at once may have 16,777,216 cells together; past that
  the formula gives `#VALUE!`.
- The array formulas and spills of a workbook may fill 16,777,216 cells together. Past that an array formula leaves its
  cells as they are, and a spill gives `#SPILL!`.

Formulas that read each other in a ring are circular references. With `book.Calculation.Iterate` off, as Excel starts,
`result.CircularReferences` lists them and their cells keep their values. With it on, each ring is calculated over and
over until no value moves by more than `Calculation.MaxChange` or `Calculation.MaxIterations` passes have run;
`result.Converged` says which. `book.Calculation` also holds the calculation mode and the other settings of the file's
`calcPr`, read and written with it:

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
book.Calculation.Iterate = true;
book.Calculation.MaxIterations = 100;
book.Calculation.MaxChange = 0.0001;
sheet["A1"].Formula = "B1+1";
sheet["B1"].Formula = "A1/2";

CalculationResult result = book.Calculate();         // A1 near 2, B1 near 1
bool settled = result.Converged;                     // true
```

### Dynamic arrays

A formula set through `cell.Formula` means what it means typed in Excel today: one that can give more than one value is a
dynamic array formula, and when the workbook is calculated its result spills over the cells beside and below it.
`cell.SpillRange` is the range it fills, and `A1#` stands for that range in another formula:

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
sheet["A1"].Value = "pear";
sheet["A2"].Value = "apple";
sheet["A3"].Value = "pear";

sheet["C1"].Formula = "=SORT(UNIQUE(A1:A3))";
sheet["E1"].Formula = "=COUNTA(C1#)";
book.Calculate();

string first = sheet["C1"].Value.Text;                      // apple
string second = sheet["C2"].Value.Text;                     // pear
string filled = sheet["C1"].SpillRange!.Value.Address.ToString(); // C1:C2
double count = sheet["E1"].Value.Number;                    // 2
```

Something in the way, a merged cell or a table gives `#SPILL!` in the formula's cell until there is room; writing over a
spilled cell does the same. `=@A1:A3` meets the formula's cell by implicit intersection, as every formula in Excel before
dynamic arrays did. Formulas read from a file stay what the file made them: Excel marks the dynamic ones, and the others
keep implicit intersection.

### LET and LAMBDA

`LET` names values for one formula, and each is worked out once. `LAMBDA` makes a function, which you call where you write
it or keep in a defined name; `MAP`, `REDUCE`, `SCAN`, `BYROW`, `BYCOL` and `MAKEARRAY` call one for each part of an array,
and take a function's own name too:

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
sheet["A1"].Value = 1;
sheet["A2"].Value = 2;
sheet["A3"].Value = 3;
book.Names.Add("TAX", "=LAMBDA(amount,[rate],amount*IF(ISOMITTED(rate),0.25,rate))");
sheet["C1"].Formula = "=LET(total,SUM(A1:A3),total*total)";     // 36
sheet["C2"].Formula = "=LAMBDA(x,x+1)(2)";                      // 3
sheet["C3"].Formula = "=TAX(100)+TAX(100,0.1)";                 // 35
sheet["E1"].Formula = "=MAP(A1:A3,LAMBDA(v,v*10))";             // spills 10, 20, 30
sheet["F1"].Formula = "=BYROW(A1:A3,SUM)";                      // spills 1, 2, 3
book.Calculate();
```

A LAMBDA in a name may call itself. Excel's limit on how deep that goes depends on the formula, as its stack is what runs out,
at 5,000 to 9,000 calls in what we measured; here calls end with `#NUM!` at 8,192 deep, and a recursion that branches ends
with `#NUM!` after about 5,000,000 calls from inside LAMBDAs in one cell's formula, fewer the deeper they are; each call
`MAP` and the others make for an element allows a few more. A LAMBDA left in a cell shows `#CALC!`. Files store these with prefixes on names (`_xlpm.x`), which Egap reads and
writes as Excel does.

### Structured references

A table's name and its parts work in formulas as in Excel: `Sales` or `Sales[]` for its data, `Sales[Qty]`,
`Sales[[Qty]:[Price]]`, `Sales[#All]`, `Sales[#Headers]`, `Sales[#Data]`, `Sales[#Totals]`,
`Sales[[#Headers],[#Data],[Qty]]` and `Sales[[#Totals],[Qty]]`. `Sales[@Qty]` is the column's cell in the formula's own row,
from any sheet, and gives `#VALUE!` in a row the table's data does not reach. In a cell of the table the table's name can go:
`[@Qty]*2`, `[Qty]`. Inside a name, escape `[`, `]`, `#` and `'` with `'`, as in `Sales[a'#b]`. Saved, each has the form Excel
stores, such as `Sales[[#This Row],[Qty]]*2`. A column or table that does not exist gives `#REF!`, where Excel refuses the
formula when it is typed.

### Functions

491 of the 524 functions on Microsoft's list of Excel's functions are built in, and [Spreadsheet functions](spreadsheet-functions.md) lists them and those that
are not: math and trigonometry, logic, text, date and time, lookup and reference, financial, engineering, database,
information and statistics, with the COUNTIF, SUMIF and AVERAGEIF families and their criteria (`">20"`,
`"a*"`, `"<>"`). `FunctionRegistry.BuiltInFunctions` lists them. Each follows Microsoft's function reference and is
checked against what Excel calculates: `tools/excel-function-oracle.ps1` runs the cases in
`tests/Egap.Spreadsheets.Tests/Oracle/functions*.txt` through Excel, and the tests compare Egap with its answers;
`tools/excel-workbook-oracle.ps1` has Excel build, calculate and save whole workbooks, which the tests calculate again
with `CalculateFull` and compare cell by cell. Text that depends on the culture, such as FIXED, DOLLAR, dates read from
text and numbers joined into text, follows `book.Culture`.

Some calls give `#VALUE!` instead of running on:

- SEARCH takes at most 255 characters to find, as in Excel. FIND takes any number.
- TEXTSPLIT, CHOOSEROWS and CHOOSECOLS make arrays of at most 4,194,304 cells, and XNPV and XIRR read ranges of at most
  as many.
- A FILTERXML expression may take 50,000,000 steps through its document, which only predicates that walk thousands of
  elements again for each element, or documents nested thousands of elements deep, come near.
- MMULT and MINVERSE do at most 4,294,967,296 multiplications in one formula (two 1,625 by 1,625 matrices); past that
  MMULT gives `#VALUE!` and MINVERSE `#NUM!`.

LINEST, LOGEST, TREND and GROWTH take at most 64 columns (or rows) of x values, as in Excel; more give `#REF!`.

#### Regular expressions

REGEXTEST, REGEXEXTRACT, REGEXREPLACE and the regular expression match mode of XLOOKUP and XMATCH take Excel's patterns,
which follow PCRE2: Unicode throughout, so `\w` and `\d` take any letter and digit, `^` and `$` know CR, LF and CRLF line
breaks, and classes nest and combine (`[\w--\d]`). Replacements take PCRE2's extended forms: `$1`, `${name}`, `$&`,
`${1:-none}`, `${1:+yes:no}` and the case changes `\U`, `\L`, `\u` and `\l`. Egap turns each pattern into a .NET regular
expression and runs it without backtracking where it can. Where it differs from Excel:

- Recursion (`(?R)`, `(?1)`), subroutine calls, branch reset groups (`(?|`) and the backtracking verbs other than `(*FAIL)`
  have no .NET form, so the pattern gives `#VALUE!`.
- A script in `\p{...}`, such as `\p{Greek}`, is the letters and marks of its Unicode blocks below U+10000, and `\P{...}`
  is every other character, digits, spaces and punctuation included. PCRE2 also counts the characters a script shares
  with others (its Script_Extensions), so `\p{Han}` matches the CJK comma `、` in Excel and not in Egap. Classes test
  characters of the Basic Multilingual Plane; a character beyond U+FFFF counts as one only for `.`, `\X`, a character it
  lists, and sets of every character but some (negated classes, `\D`, `\S`, `\W` and `\P{...}`).
- Excel stops a pattern that backtracks past PCRE2's match limit with `#VALUE!`, so `REGEXTEST(REPT("a",25)&"b","^(a+)+$")`
  is `#VALUE!` there. Egap runs every pattern it can without backtracking, in time linear in the text, so the answer does
  not depend on the machine: that one is `FALSE`. A pattern that needs backtracking (lookarounds, back references,
  atomic groups, or a `$` on text with a CR) runs with a two-second limit per match and gives `#VALUE!` when it hits it,
  as Excel does at its limit.
- Classes nest 15 deep and `${n:-...}` and `${n:+...}` in a replacement 10 deep, as in Excel. A class also takes at most
  1,024 `~~`, and a pattern whose .NET form is longer than about 2,000,000 characters gives `#VALUE!`; Excel has no such
  limit on `~~`.
- A global replace with a pattern that matches empty text skips the place after a CRLF in Excel, not in Egap.

#### Grouping, pivots and the workbook

GROUPBY and PIVOTBY lay out their headers, subtotals and totals as Excel does, and take HSTACK or VSTACK of functions
(`HSTACK(SUM,AVERAGE)`), LAMBDAs, and functions of two parameters such as PERCENTOF, which get the values their result is
relative to. When the headers argument is left out, the first row is a header when the first value is text and the values
below it are not. Where they differ: a function that gives an array gives `#CALC!` in its cell, where Excel keeps the
array inside the result; and COUNTA of a group skips an empty value cell, which Excel counts.

GETPIVOTDATA reads the value a pivot table shows, as it was last laid out or refreshed, from the row and column whose
items match; an item is matched by its text, without case, or by its number, and an empty item is `"(blank)"`.

CELL, INFO, SHEET and SHEETS answer from the workbook: CELL's `"filename"` is the path the workbook was loaded from or
last saved to (empty until then), `"width"` gives the column's width in characters and whether it is the default, and
`"format"` gives Excel's codes for the cell's number format. Without a reference, CELL is about the formula's own cell
(Excel takes the cell changed last); INFO gives `"16.0"` for `"release"` and `#N/A` for the memory it once reported, and
SHEET numbers worksheets without counting chart sheets.

`FunctionRegistry.Add` adds a function of your own, as a user-defined function in Excel; files that call one (stored as
`_xludf.NAME`) then calculate too. The function gets its arguments as given: `Value` reads one value, `Values` the cells
of a range, and an exception gives `#VALUE!` in the cell:

```csharp
using Egap.Spreadsheets;

FunctionRegistry.Add("HYPOT", 2, 2, arguments =>
    Math.Sqrt(Math.Pow(arguments[0].Value.Number, 2) + Math.Pow(arguments[1].Value.Number, 2)));
FunctionRegistry.Add("COUNTWORDS", 1, 1, arguments =>
{
    int words = 0;
    foreach (CellValue value in arguments[0].Values)
    {
        words += value.Kind == CellValueKind.Text ? value.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length : 0;
    }

    return words;
});

Worksheet sheet = Workbook.Create().Worksheets[0];
sheet["A1"].Value = "one two";
sheet["A2"].Value = "three";
CellValue length = sheet.Evaluate("HYPOT(3,4)");            // 5
CellValue words = sheet.Evaluate("COUNTWORDS(A1:A2)");      // 3
```

The registry is shared by the whole process, not kept per workbook: a function added is known to every workbook until
`FunctionRegistry.Remove` takes it away, so pick names that will not clash with another part of the program's. Adding and
removing are thread-safe, also while other threads calculate; a workbook compiles its formulas again on its next
calculation after a change. Built-in functions cannot be replaced.

## Number formats and cell text

Codes read as Excel reads them: up to four sections, for positive numbers, negative numbers, zero and text. A last section
with `@` and no digits is for text wherever it stands, so `0.00;@` shows negative numbers and zero through `0.00`.

`cell.Text` is the value as Excel shows it in the cell, through the cell's number format: `1,234.50` for 1234.5 with
`#,##0.00`, `2024-03-15` for the date serial 45366 with `yyyy-mm-dd`, `TRUE` for a boolean and `#DIV/0!` for an error. A
formula shows its last calculated value. The text is not cut to the column's width, as Excel's `###` is.

```csharp
using System.Globalization;
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Cell cell = book.Worksheets[0]["A1"];
cell.Value = 1234.5;
cell.NumberFormat = "#,##0.00;[Red]-#,##0.00";
string english = cell.Text;                          // "1,234.50"
book.Culture = CultureInfo.GetCultureInfo("de-DE");
string german = cell.Text;                           // "1.234,50"

NumberFormatCode code = NumberFormatCode.Parse("[h]:mm");
string elapsed = code.Format(1.5);                   // "36:00"
```

`NumberFormatCode` reads every part of Excel's format codes: up to four sections (positive, negative, zero, text),
conditions such as `[>=100]`, colours (`GetColor` tells which), digit placeholders `0`, `#` and `?`, thousands separators
and scaling by 1,000 with trailing commas, percent, scientific notation, fractions such as `# ?/?` and `# ?/8`, dates and
times with month and day names, AM/PM, elapsed times such as `[h]:mm`, fractions of a second, text with `@`, literal text,
padding with `_` and locale tags such as `[$-414]`. Numbers are rounded half away from zero after the 15 significant
digits Excel keeps, so `2.675` with `0.00` shows `2.68`, as in Excel.

`Workbook.Culture` gives the decimal and group separators, month and day names and the short date that the built-in
formats `mm-dd-yy` and `m/d/yy h:mm` follow, as Excel's follow the system's. The invariant culture, the default, shows
them as Excel in English does: `3/15/2024`. A locale tag in a code overrides the culture for that section. Dates follow
Excel's 1900 date system, 29 February 1900 included, or the 1904 system when `book.Date1904` is set; a date before the
system's start or after 9999-12-31 shows as `#` signs.

## CSV and TSV

`Workbook.LoadCsv` reads comma- or tab-separated text (RFC 4180) into a new workbook with one sheet, and
`Worksheet.SaveAsCsv` writes a sheet as text, from A1 to the last used cell. Quoted fields hold separators, doubled quotes
and line breaks.

```csharp
using System.Globalization;
using Egap.Spreadsheets;

Workbook book = Workbook.LoadCsv("prices.csv");      // separator, types and dates detected
Worksheet sheet = book.Worksheets[0];
sheet.SaveAsCsv("prices.tsv");                         // a tab for .tsv

CsvOptions german = new() { Culture = CultureInfo.GetCultureInfo("de-DE") };
Workbook local = Workbook.LoadCsv("preise.csv", german);   // 1.234,5 and 15.03.2024
local.Worksheets[0].SaveAsCsv("preise-kopie.csv", german);   // semicolons, as Excel in German
```

Reading picks the separator from `CsvOptions.Separator`, a `sep=` first line, the `.tsv` or `.tab` extension, or
whichever of comma, semicolon and tab the first line holds most of. It reads UTF-8 unless a byte order mark or
`CsvOptions.Encoding` says otherwise. With `DetectTypes`, the default, fields become numbers (in the options' culture,
with thousands separators and exponents), percentages, `TRUE` and `FALSE`, errors such as `#N/A`, ISO dates and times,
the culture's short dates and times of day, each with a number format that shows it as written. A number with a leading
zero, such as `007`, stays text, and so does a field that starts with `=`: reading never makes formulas. A text with more
rows or fields than a sheet holds, or a field longer than 32,767 characters, throws an `InvalidDataException`.

Writing shows each value as its cell does (`cell.Text`), as Excel saves CSV; set `WriteFormattedText` to false to write
numbers in full and dates as serial numbers. It writes UTF-8 with a byte order mark, so Excel reads it as UTF-8, uses the
culture's list separator unless you name one (a semicolon where the comma is the decimal separator), ends rows with
`\r\n` and pads every row to the same number of fields. `WriteSeparatorHint` adds a `sep=` line for Excel. A very large
sheet that is nearly all empty, more than 67 million fields and more than 64 for each value, ends at its last value;
when the values alone lie that far apart, saving throws `InvalidOperationException`.

`Workbook.Load` and `Workbook.Save` take `.csv`, `.tsv` and `.tab` paths too, with `WorkbookLoadOptions.Csv` and
`WorkbookSaveOptions.Csv` for the options; saving writes the first visible sheet.

## Importing and exporting data

`Cell.ImportData` writes .NET data into a sheet from a cell down and to the right: a list of objects (one column per
public property, in declaration order), a `DataTable`, or the rows an `IDataReader` has left. The first row holds the
property, column or field names unless `DataImportOptions.Header` is false, and `TableName` makes an Excel table over
the cells written. `CellRange.ToDataTable` and `CellRange.ToList<T>` read a range back.

```csharp
using System.Data;
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
List<Shipment> shipments = [new("Oslo", 12, new DateTime(2024, 3, 15)), new("Bergen", 4, new DateTime(2024, 3, 16))];
CellRange written = sheet["A1"].ImportData(shipments, new DataImportOptions { TableName = "Shipments" });

DataTable table = written.ToDataTable();                // City: string, Boxes: double, Sent: DateTime
List<Shipment> back = sheet.Range("A:C").ToList<Shipment>();

public sealed record Shipment(string City, int Boxes, DateTime Sent);
```

Numbers become numbers, `bool` becomes `TRUE` or `FALSE`, and strings, characters, enums and GUIDs become text. Dates
(`DateTime`, `DateOnly` and the clock time of a `DateTimeOffset`) become serial numbers with `DateFormat` or, with a
time of day, `DateTimeFormat`; `TimeSpan` and `TimeOnly` become fractions of a day with `TimeFormat`, `[h]:mm:ss` by
default, which also shows more than 24 hours. Null and `DBNull` leave the cell empty, NaN and infinity become `#NUM!`,
and a date before the date system's first day becomes ISO text, as Excel keeps such dates. `Columns` picks columns by
name and sets their order.

Reading gives each table column the type its cells share: `double` for numbers, `DateTime` for numbers with a date
format, `TimeSpan` for a time-only format, `bool`, or `string` for text, shown as the cell shows it. A column that mixes
them is `object`. `ToList<T>` fills each property (or a record's constructor parameter) from the column whose header
has its name, ignoring case, spaces, hyphens and underscores; without a header, columns fill properties in order. Text
converts in the workbook's culture, a whole-number property takes only whole numbers, and a value that does not
convert throws a `FormatException` naming the cell. Empty rows are left out unless `SkipEmptyRows` is false, and a
whole-column range reads only as far as the sheet holds anything.

## Spreadsheets as documents

`Document.Load` reads XLSX and CSV, and `Workbook.FromTables` puts the tables of a document or a PDF on sheets: see
[Spreadsheets and documents](spreadsheets-and-documents.md).

## Tables, validation and conditional formatting

`sheet.Tables` holds Excel tables: a named range with a header row, filter buttons, a style and an optional totals row,
which formulas can name, as in `SUM(Sales[Amount])`. `Add` names empty header cells `Column1`, `Column2` and so on and
turns other values into text, as Excel does; saving keeps the header cells and the column names the same, and makes the
totals row's labels and functions say what its cells hold. As in Excel, a number in a totals cell of a column with no
function becomes text. A custom column's formula goes into its totals cell when that is empty. Setting a
table's `Name` or a column's `Name` renames it in the formulas that refer to it, and a column's also writes its header cell.
`sheet.DataValidations` says what cells take and shows drop-down lists and input messages, and
`sheet.ConditionalFormats` holds rules that style cells by their values or draw bars, colour scales and icons in them.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
sheet["A1"].Value = "Region";
sheet["B1"].Value = "Amount";
sheet["A2"].Value = "North";
sheet["B2"].Value = 1250.5;
sheet["A3"].Value = "South";
sheet["B3"].Value = 980;

SheetTable sales = sheet.Tables.Add("A1:B4", "Sales");     // the header row, two rows of data and a totals row
sales.ShowTotalsRow = true;
sales.Columns[1].TotalsRowFunction = TableTotalsFunction.Sum;
sales.StyleName = "TableStyleMedium9";

DataValidation region = sheet.DataValidations.AddList(RangeAddress.Parse("A2:A3"), ["North", "South", "East", "West"]);
region.Prompt = "Pick a region";
sheet.DataValidations.Add(RangeAddress.Parse("B2:B3"), DataValidationType.DecimalNumber, "0").Operator = ComparisonOperator.GreaterThanOrEqual;

CellStyle high = CellStyle.Default with { Font = CellFont.Default with { Bold = true }, Fill = CellFill.Solid(CellColor.FromRgb(198, 239, 206)) };
sheet.ConditionalFormats.Add("B2:B3",
    ConditionalFormatRule.CellIs(ComparisonOperator.GreaterThan, "1000", high),
    ConditionalFormatRule.DataBar(CellColor.FromRgb(99, 142, 198)));
book.Save("sales.xlsx");
```

A rule's `Style` applies only what differs from `CellStyle.Default`: the font's colour, bold, italic, underline and
strikethrough, the fill, the borders and the number format, as Excel's differential formats hold. Rules Excel made that
the model does not describe in full, such as an icon set's thresholds, data bars' extensions or a table's filter
criteria, are written back as they were. Rules without a `Priority` get the places after the sheet's other rules.

### Evaluating rules

`ConditionalFormats.Evaluate` works the rules out as Excel shows them: for each cell, the rules that apply, the style they
give it on top of its own, the colour a colour scale gives its fill, the length and colour of a data bar, the icon of an
icon set, and whether the value still shows. `DataValidations.IsValid` checks a cell's value, or a value to be entered, as
Excel's Circle Invalid Data does; `FindInvalid` lists the cells that fail and `ListItems` gives a drop-down's items.
Printing uses the same evaluation, so a page shows what `Evaluate` reports.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("sales.xlsx");
Worksheet sheet = book.Worksheets[0];

ConditionalFormatEvaluation formats = sheet.ConditionalFormats.Evaluate();   // one evaluation for many cells
ConditionalCellFormat b2 = formats["B2"];
Console.WriteLine($"{b2.Rules.Count} rules, bold {b2.Style.Font.Bold}, fill {b2.Style.Fill.Foreground}");
if (b2.DataBar is { } bar)
{
    Console.WriteLine($"bar {bar.Fraction:P0} of the way");
}

foreach (CellAddress cell in sheet.DataValidations.FindInvalid())
{
    Console.WriteLine($"{cell} does not pass its rule");
}

bool takes = sheet.DataValidations.IsValid(CellAddress.Parse("A2"), CellValue.FromText("Central"));
IReadOnlyList<CellValue> regions = sheet.DataValidations.ListItems(CellAddress.Parse("A2"));
```

Rules follow their priority, and a rule with `StopIfTrue` keeps later rules off the cells it applies to; a style that
states a font flag false, as Excel writes `<b val="0"/>`, takes it away. Formulas count their relative references from
the top-left cell of all a rule's ranges. Comparisons, averages, top and bottom ranks, duplicates, text, blanks, errors
and time periods follow Excel, the time periods by today's date; colour scales, data bars and icon sets take their
thresholds from the rule's minimum, maximum, number, percent, percentile and formula values. A list validation's fixed
items match a value's text with case, its cells' values without; as in Excel, a list given by a name whose cells include
a blank one, or whose formula gives an error, takes any value while blanks are ignored. Rules that Excel keeps only in
the sheet's extension list are written back but not evaluated.

### Pivot tables

`Worksheet.PivotTables` lists the pivot tables a sheet holds, with their names, ranges and the source each one reads.
`PivotTable.Refresh` reads the source again and lays the table out as Excel's Refresh does, and
`Workbook.RefreshPivotTables` refreshes every table that can be. The cache, the table's definition and its cells are
written again, so Excel opens the file showing the new values.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("sales.xlsx");
Worksheet data = book.Worksheets["Data"];
data.InsertRows(60, 2);                     // the pivot tables' source grows with the rows
data["A61"].Value = "North";
data["F61"].Value = 12;

foreach (PivotTable table in book.Worksheets["Summary"].PivotTables)
{
    Console.WriteLine($"{table.Name} at {table.Range} reads {table.Source}");
    if (table.CanRefresh)
    {
        table.Refresh();
    }
}

int refreshed = book.RefreshPivotTables();  // or every table at once
book.Save("sales.xlsx");
```

A refresh follows Excel: new values become new items at the end of a field, or in order when the field is sorted;
values the source no longer has stay in the cache as missing items; a new item stays hidden when the field already hides
items and does not show new ones; a collapsed item stays collapsed; and a page field whose chosen item is gone shows all
items again. Rows and columns,
page fields, hidden items, subtotals (the default or Sum, Count, Average, Max, Min, Product, Count Numbers, StdDev,
StdDevP, Var and VarP), grand totals and the compact, outline, tabular and classic layouts are laid out with Excel's
labels, which name numbers and dates by `Workbook.Culture`. The source may be a range, an Excel table or a defined name,
also one given by a formula such as `OFFSET`; it follows rows and columns put in or taken out and sheets renamed. A source
column added or taken away adds or takes away its field, matched by header name as Excel does. The empty rows after a
source's last value count as one blank record, so a source of whole columns works as in Excel.

A field sorted by a value, largest or smallest first by one of the values, is sorted by it within the item above, an item
with no value counting as 0. Items with equal values keep the field's own order, which may differ from Excel's.

`Refresh` throws `InvalidOperationException` and changes nothing when the source's header row has a blank cell, or when a
table would grow over another pivot table or off the sheet; Excel refuses those too. `CanRefresh` is false for a table
that reads another workbook or a cube, groups items, has calculated fields or items, shows values as a share, a
difference, a rank or a running total, has label, value or Top 10 filters, sorts a field by a value in a particular row or
column, or has a field on its rows or columns twice; such a table is kept as it was read, and so are the others of its
cache.

A refresh also throws `InvalidOperationException` and changes nothing when the work would be far beyond a real table:
more than 256 fields on the rows or the columns, a source of over 4 million cells with less than one in 16 filled, over 8
million items with no data gone through, over 268 million value cells or 16 million written cells, or a value that is an
error to sort by.

`sheet.PivotTables.Add` makes a pivot table from a range, an Excel table or a defined name, as Excel's Insert PivotTable
does. `PivotTableOptions` names the source's fields by their headers: `Rows`, `Columns` and `Filters` (Excel's report
filters) take field names, and `Values` takes `PivotValueField`s, each a field with its summary function and an optional
name and number format. `Layout` chooses compact, outline or tabular form; the grand totals, the headers and the stripes
can be turned off, and `StyleName` takes any of Excel's built-in pivot styles (`PivotStyleLight16` by default). The new
table is laid out at once with the refresh above, its columns fitted as Excel fits them, and saves as the cache,
records and table parts Excel writes.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("sales.xlsx");
Worksheet report = book.Worksheets.Add("Report");
PivotTableOptions options = new()
{
    Rows = { "Region", "Product" },
    Columns = { "Year" },
    Filters = { "Rep" },
    Values = { new PivotValueField("Revenue") { NumberFormat = "#,##0" }, new PivotValueField("Units", PivotFunction.Average) },
    Layout = PivotTableLayout.Tabular,
};
PivotTable table = report.PivotTables.Add("A3", "Data!A1:G61", options, "Sales");
Console.WriteLine($"{table.Name} fills {table.Range}");
book.Save("sales.xlsx");
```

`Add` throws `ArgumentException` when the source, the options or the name are not ones Excel takes, such as a field the
source does not have, and `InvalidOperationException` when the table would overlap another pivot table or go off the
sheet; nothing is added then.

#### Slicers

A slicer shows a button for each item of a pivot table's field and filters the table by the items selected.
`sheet.Drawings.AddSlicer` puts one on a sheet's drawing layer over a range of cells, and `SheetDrawing.Slicer` gives the
slicers Excel made too. `Select` and `SelectAll` change the selection and refresh the pivot tables the slicer filters,
`Connect` makes it filter another table of the same cache, and `Caption`, `StyleName` (Excel's built-in slicer styles),
`ColumnCount` and `ShowHeader` change its look. A second slicer of a field shares the first one's selection, as in Excel.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("sales.xlsx");
Worksheet report = book.Worksheets["Report"];
PivotTable table = report.PivotTables["Sales"];

Slicer region = report.Drawings.AddSlicer(RangeAddress.Parse("H3:J14"), table, "Region").Slicer!;
region.Select(["North", "South"]);          // the table now sums those two regions

Slicer year = report.Drawings.AddSlicer(RangeAddress.Parse("L3:O8"), table, "Year").Slicer!;
year.ColumnCount = 2;
year.StyleName = "SlicerStyleDark2";

foreach (Slicer slicer in report.Drawings.Select(d => d.Slicer).OfType<Slicer>())
{
    Console.WriteLine($"{slicer.Name}: {string.Join(", ", slicer.SelectedItems)} of {slicer.Items.Count}");
}

book.Save("sales.xlsx");
```

A slicer filters on its field whether the table shows the field or not, and its items are labelled and sorted as Excel's.
Egap prints and exports slicers to PDF as Excel draws them. Slicers of Excel tables and of cubes are read and kept but
cannot be changed; timelines are kept as they were.

## Protection

`sheet.Protection` protects a sheet as Excel's Protect Sheet does: locked cells (`CellProtection.Locked`, the default)
cannot be changed, the formulas of hidden cells are not shown, and `SheetActions` says what users may still do.
`EditableRanges` lists ranges that stay editable, each with an optional password of its own, as Excel's Allow Edit
Ranges does. `book.Protection` locks the workbook's structure, so sheets cannot be added, removed, renamed, moved,
hidden or shown.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Create();
Worksheet sheet = book.Worksheets[0];
sheet.Range("B2:B10").UpdateStyle(s => s with { Protection = s.Protection with { Locked = false } });
sheet.Protection.EditableRanges.Add("D2:D10", "Prices", "prices-password");
sheet.Protection.Protect("sheet-password", SheetActions.Default | SheetActions.Sort | SheetActions.AutoFilter);
book.Protection.Protect("book-password");
book.Save("protected.xlsx");

Workbook loaded = Workbook.Load("protected.xlsx");
bool right = loaded.Worksheets[0].Protection.Verify("sheet-password");     // true
bool open = loaded.Worksheets[0].Protection.Unprotect("wrong");            // false: still protected
```

Passwords are stored as Excel stores them: a SHA-512 hash of the password with a random 16-byte salt, hashed again
100,000 times. `Verify` and `Unprotect` also check the SHA-1 and other hashes Excel has written, and the 16-bit hashes
of files from Excel 2007 and older. Egap does not enforce protection, as Excel does: it reads, writes and checks it, and
`CanEdit` says whether a user could change a cell without a password. Protection is not encryption; anyone with the
file can read every cell.

## Notes, hyperlinks and pictures

`sheet.Comments` holds notes (Excel's classic comments), `sheet.Hyperlinks` links to web addresses, files and places in
the workbook, and `sheet.Drawings` the pictures, shapes and charts on the sheet. Pictures can be added and moved, and a
picture's image replaced; charts are read, edited and made through `drawing.Chart` and `sheet.Drawings.AddChart`, as
[Charts](charts.md) shows; shapes, groups and other objects keep everything but their place, name and alternative text as
the file had them.

```csharp
using Egap.Spreadsheets;

Workbook book = Workbook.Load("report.xlsx");
Worksheet sheet = book.Worksheets[0];

sheet.Comments.Add("B2", "Checked against the ledger", author: "Ann").Visible = true;
sheet.Hyperlinks.Add("A10", "https://example.com/report").Display = "Full report";
sheet.Hyperlinks.AddLocation(RangeAddress.Parse("A11"), "'Data'!A1");

byte[] logo = File.ReadAllBytes("logo.png");
SheetDrawing picture = sheet.Drawings.AddPicture(CellAddress.Parse("E2"), logo, widthInPixels: 120, heightInPixels: 40);
picture.Description = "Company logo";

foreach (SheetDrawing drawing in sheet.Drawings)
{
    Console.WriteLine($"{drawing.Kind} {drawing.Name} at {drawing.From.Cell}");
}

book.Save("report.xlsx");
```

Parts nothing changed in are saved byte for byte: a table, the notes or the drawing layer are written again only when
something in them changed, a chart only when you changed that chart, and a pivot table and its cache only when they were
refreshed, and slicers only when one was made, changed or removed. Macros and other parts the model does not hold are
always kept as they were.

## Streaming large files

`SheetReader` and `SheetWriter` stream rows through XLSX files and CSV text without building a workbook, so memory stays
the same however many rows there are. Use them for exports and imports of more rows than fit comfortably in memory; use
`Workbook` to edit a file.

```csharp
using Egap.Spreadsheets;

using (SheetWriter writer = SheetWriter.Create("orders.xlsx"))      // .csv, .tsv and .tab write text
{
    writer.StartSheet("Orders");
    writer.SetColumnWidth(0, 14);
    writer.SetColumnFormat(1, "yyyy-mm-dd");
    writer.FreezeTopRows(1);
    writer.WriteRow(CellStyle.Default with { Font = CellFont.Default with { Bold = true } }, "Order", "Date", "Amount");
    for (int i = 0; i < 1_000_000; i++)
    {
        writer.WriteRow($"A-{i}", 45000 + i % 365, i * 0.25);
    }
}

using SheetReader reader = SheetReader.Open("orders.xlsx");
double total = 0;
while (reader.Read())
{
    if (reader.Row > 0 && reader[2].Kind == CellValueKind.Number)
    {
        total += reader[2].Number;
    }
}

Console.WriteLine($"{reader.SheetName}: {total} ({reader.GetText(1)} was the last date)");
```

The writer writes each row as it comes, and the workbook's own parts when it is disposed: dispose it to finish the file.
Text goes into the cells rather than a shared string table, column widths and frozen rows come before a sheet's first
row, and `SetColumnFormat` and a row's style set the cells' number formats and looks. The reader reads an XLSX file's
shared strings and styles first, then each row of the sheet as it reads it; `GetText` shows a cell through its number
format, and `SelectSheet` moves to another sheet. A stream that cannot seek is copied into memory first, as a ZIP file
is read from its end.

## Memory

Sheets store cells in blocks of 32 rows by 32 columns, made only where cells are: a sheet with values in A1 and
XFD1048576 holds two blocks. A cell takes 16 bytes, and a block makes its rows of 32 cells as cells arrive, so a full block
is about 16 KB and a lone cell far from the others a few KB at most. A cell with no value and the default style takes no
room, and a block goes again when its last cell is cleared.

A workbook is not safe to change from more than one thread at a time.

## Known limits

Egap.Spreadsheets does not do these yet. Tell us on [GitHub](https://github.com/inexin/Egap/issues) if you need one.

- XLS and XLSB files are read, not written: they save as XLSX.
- Excel 5.0/95 (BIFF5) and older workbooks, SpreadsheetML 2003 and Apple Numbers files are not read.
- XLS form controls and OLE objects are not read. XLSB pivot tables are kept as they are and saved again, but not read
  into the model. XLS pivot tables from encrypted files, with calculated or grouped fields, or from a database or cube are
  not read.
- 33 of Excel's functions are not built in, among them the FORECAST.ETS functions, the cube functions, WEBSERVICE, RTD
  and STOCKHISTORY. External data, Power Query, OLAP pivot tables and the Data Model are not supported.
- Formulas are written with Excel's English function names; translated names are not read.
- Macros are kept and saved again, but not run.
- Map charts show the picture saved with them. 3D column charts and surface charts may draw a little differently from
  Excel.
- Protection is read, written and checked, but code may still change protected cells, as the [Protection](#protection)
  section says.
- An XLSX encrypted with a password is built in memory as a whole; `SheetWriter` streams only unencrypted files.
