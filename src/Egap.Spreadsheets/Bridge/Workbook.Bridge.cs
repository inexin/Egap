using Egap.Documents;
using Egap.Documents.Pdf;

namespace Egap.Spreadsheets;

/// <summary>The bridge between workbooks, documents and tables.</summary>
public sealed partial class Workbook
{
    /// <summary>
    /// The workbook as a document: a section per visible sheet, with the sheet's name as a heading and a table of its values as
    /// displayed. Formulas show the value they hold now; hidden rows and columns, and rows and columns that show nothing, are
    /// left out, and the layout finds column widths from the text. Merged cells stay merged; bold, italic, alignment, line breaks
    /// and web links carry over, and links to places in the workbook are left out with a warning. A sheet is cut off at two million table cells, and the workbook at four million, with a warning.
    /// </summary>
    public Document ToDocument() => ToDocument(out _);

    /// <summary>The workbook as a document, reporting what it could not hold. See <see cref="ToDocument()"/>.</summary>
    public Document ToDocument(out IReadOnlyList<ConversionWarning> warnings) => WorkbookDocument.Build(this, sheetHeadings: true, out warnings);

    /// <summary>
    /// A workbook of one sheet per table in <paramref name="document"/>'s section bodies, named <c>Table 1</c>, <c>Table 2</c>
    /// and so on, in document order with nested tables after the table holding them. Header rows turn bold, merged cells stay
    /// merged, and a cell's paragraphs become lines of one wrapped cell. A document with no tables gives one empty sheet.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public static Workbook FromTables(Document document, TableImportOptions? options = null) => TableImporter.FromDocument(document, options);

    /// <summary>
    /// A workbook of one sheet per table <see cref="PdfLayoutAnalyzer"/> finds in <paramref name="pdf"/>, read as
    /// <see cref="FromTables(IEnumerable{PdfPageLayout}, TableImportOptions?)"/> does.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="pdf"/> is null.</exception>
    public static Workbook FromTables(Egap.Pdf.PdfDocument pdf, TableImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        return TableImporter.FromLayouts(PdfLayoutAnalyzer.Analyze(pdf), options);
    }

    /// <summary>
    /// A workbook of one sheet per table on the analysed pages; a table carried on from the page before joins the sheet it
    /// carries on, without its repeated header. Sheets are named as in <see cref="FromTables(Document, TableImportOptions?)"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="pages"/> is null.</exception>
    public static Workbook FromTables(IEnumerable<PdfPageLayout> pages, TableImportOptions? options = null) => TableImporter.FromLayouts(pages, options);

    /// <summary>
    /// A workbook of a PDF's pages, as laid out by <see cref="PdfToWorkbookOptions.Layout"/>: by default one sheet per page,
    /// named <c>Page 1</c>, <c>Page 2</c> and so on, with all of the page's text. Columns start where the page's table columns
    /// and lines of text start, each table row and each line of text is a row, and rows and columns are as high and wide as
    /// on the page. A table cell is one sheet cell, its span merged, with its fill; a line with wide gaps between its words is
    /// split there into cells. Each cell has the font, size, bold, italic and colour most of its text has, and its alignment
    /// in the table cell. Numbers, amounts, percentages and dates become values with formats that show them as written (see
    /// <see cref="PdfToWorkbookOptions.DetectTypes"/>), running headers and footers become the sheet's, with page numbers as
    /// the page field, and links become hyperlinks. Ruling lines become cell borders, as wide, dashed and coloured as drawn,
    /// filled boxes become cell fills, and figures become pictures over the cells they stand on, a stored JPEG kept as it is.
    /// A scanned page becomes a picture with a warning; <see cref="FromPdfAsync(Egap.Pdf.PdfDocument, PdfToWorkbookOptions?, CancellationToken)"/>
    /// with an OCR engine reads its text into cells instead.
    /// </summary>
    /// <param name="pdf">The PDF.</param>
    /// <param name="options">How to lay the pages out and read values; <see cref="PdfToWorkbookOptions.Default"/> when null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pdf"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="PdfToWorkbookOptions.Pages"/> names a page the PDF does not have.</exception>
    public static Workbook FromPdf(Egap.Pdf.PdfDocument pdf, PdfToWorkbookOptions? options = null) => PdfToWorkbook.Convert(pdf, options);

    /// <summary>A workbook of the PDF file's pages, as <see cref="FromPdf(Egap.Pdf.PdfDocument, PdfToWorkbookOptions?)"/> makes it.</summary>
    /// <param name="path">The PDF file.</param>
    /// <param name="options">How to lay the pages out and read values; <see cref="PdfToWorkbookOptions.Default"/> when null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static Workbook FromPdf(string path, PdfToWorkbookOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(path);
        return PdfToWorkbook.Convert(pdf, options);
    }

    /// <summary>
    /// A workbook of the pages of the PDF in <paramref name="stream"/>, which is left open, as
    /// <see cref="FromPdf(Egap.Pdf.PdfDocument, PdfToWorkbookOptions?)"/> makes it.
    /// </summary>
    /// <param name="stream">The PDF.</param>
    /// <param name="options">How to lay the pages out and read values; <see cref="PdfToWorkbookOptions.Default"/> when null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public static Workbook FromPdf(Stream stream, PdfToWorkbookOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(stream, leaveOpen: true);
        return PdfToWorkbook.Convert(pdf, options);
    }

    /// <summary>
    /// A workbook of a PDF's pages, as <see cref="FromPdf(Egap.Pdf.PdfDocument, PdfToWorkbookOptions?)"/> makes it, with the
    /// scanned pages (no text, one image over most of the page) read by <see cref="PdfToWorkbookOptions.OcrEngine"/> first
    /// when one is set, so their text goes into cells. <paramref name="pdf"/> is not changed.
    /// </summary>
    /// <param name="pdf">The PDF.</param>
    /// <param name="options">How to lay the pages out, read values and run OCR; <see cref="PdfToWorkbookOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Cancels the OCR and stops between pages.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pdf"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="PdfToWorkbookOptions.Pages"/> names a page the PDF does not have.</exception>
    public static Task<Workbook> FromPdfAsync(Egap.Pdf.PdfDocument pdf, PdfToWorkbookOptions? options = null, CancellationToken cancellationToken = default) =>
        PdfToWorkbook.ConvertAsync(pdf, options, cancellationToken);

    /// <summary>A workbook of the PDF file's pages, as <see cref="FromPdfAsync(Egap.Pdf.PdfDocument, PdfToWorkbookOptions?, CancellationToken)"/> makes it.</summary>
    /// <param name="path">The PDF file.</param>
    /// <param name="options">How to lay the pages out, read values and run OCR; <see cref="PdfToWorkbookOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Cancels the OCR and stops between pages.</param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static async Task<Workbook> FromPdfAsync(string path, PdfToWorkbookOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(path);
        return await PdfToWorkbook.ConvertAsync(pdf, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A workbook of the pages of the PDF in <paramref name="stream"/>, which is left open, as
    /// <see cref="FromPdfAsync(Egap.Pdf.PdfDocument, PdfToWorkbookOptions?, CancellationToken)"/> makes it.
    /// </summary>
    /// <param name="stream">The PDF.</param>
    /// <param name="options">How to lay the pages out, read values and run OCR; <see cref="PdfToWorkbookOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Cancels the OCR and stops between pages.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public static async Task<Workbook> FromPdfAsync(Stream stream, PdfToWorkbookOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(stream, leaveOpen: true);
        return await PdfToWorkbook.ConvertAsync(pdf, options, cancellationToken).ConfigureAwait(false);
    }
}
