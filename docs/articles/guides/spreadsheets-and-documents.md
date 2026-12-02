# Spreadsheets and documents

Workbooks reach Egap's document tools through `SpreadsheetFormat.Register()`, called once at startup: after it,
`Document.Load` takes XLSX and CSV files. Each visible sheet becomes a section with the sheet's name as a heading and a table
of its values as displayed, so HTML, Markdown, DOCX, text and RAG chunks work on them. `book.ToDocument()` does the same for
a workbook in hand.

```csharp
using Egap.Documents;
using Egap.Spreadsheets;

SpreadsheetFormat.Register();

Document document = Document.Load("budget.xlsx", out IReadOnlyList<ConversionWarning> warnings);
document.Save("budget.docx");

Workbook book = Workbook.Load("budget.xlsx");
Document same = book.ToDocument();
```

Hidden sheets, rows and columns are left out, and so are rows and columns that show nothing. Merged cells stay merged, and
bold, italic, alignment and hyperlinks carry over; the layout finds column widths from the text. Formulas show the values
saved with the file, and a workbook saved with no values is calculated first. CSV fields show exactly as written, and a CSV
file has no heading. Pictures, charts and notes are left out with a `ConversionWarning`, and a sheet stops at two million
table cells with one too.

## Tables as spreadsheets

`Workbook.FromTables` goes the other way: one sheet per table of a document or a PDF, named `Table 1`, `Table 2` and so on.
Text becomes numbers, dates and logical values as CSV reading makes them, in the culture of `TableImportOptions`. Header rows
turn bold, merged cells stay merged, and in a PDF a table that runs on across pages is one sheet, without its repeated
header. A table without ruling lines is found only as well as `PdfLayoutAnalyzer` finds it; tagged PDFs do best.

```csharp
using Egap.Documents;
using Egap.Pdf;
using Egap.Spreadsheets;

Workbook fromWord = Workbook.FromTables(Document.Load("report.docx"));
fromWord.Save("report-tables.xlsx");

using PdfDocument pdf = PdfDocument.Open("report.pdf");
Workbook fromPdf = Workbook.FromTables(pdf, new TableImportOptions { DetectTypes = false });
fromPdf.Save("pdf-tables.xlsx");
```

## PDF pages as spreadsheets

`Workbook.FromPdf` puts all of a PDF's text on sheets, not only its tables: one sheet per page by default, named `Page 1`,
`Page 2` and so on. Columns start where the page's tables have columns and where its lines of text start, and each line of
text outside a table is a row of its own, in the cell where it starts. Each table cell is one sheet cell, with spanned
cells merged. Rows and columns are as high and wide as on the page, and cells keep the font, size, bold, italic, colour and
alignment of their text; a running header and footer become the sheet's printed header and footer, with the page number
as `&P`.

Text becomes numbers, percentages, dates, times and amounts of money, such as `$1,234.50`, `(1,234.50)` and `1.234,50 kr`,
each with a number format that shows it as written. With no `Culture`, the decimal and thousands separators and the order
of day and month are guessed from the document's own numbers and dates; `DecimalSeparator` and `ThousandsSeparator`
override either. `Layout` puts every page on one sheet instead, with a table that runs on across pages joined without its
repeated header, or each table on a sheet of its own as `FromTables` does. Pictures and drawings are left out, and a
scanned page without text is reported, through `OnWarning`.

```csharp
using System.Globalization;

using Egap.Pdf;
using Egap.Spreadsheets;

using PdfDocument pdf = PdfDocument.Open("statement.pdf");
Workbook pages = Workbook.FromPdf(pdf);
pages.Save("statement.xlsx");

Workbook stacked = Workbook.FromPdf(pdf, new PdfToWorkbookOptions
{
    Layout = PdfSheetLayout.OneSheet,
    Culture = CultureInfo.GetCultureInfo("de-DE"),
    Pages = PdfPageRange.Parse("2-z"),
    OnWarning = warning => Console.WriteLine(warning.Message),
});
stacked.Save("statement-rows.ods");
```
