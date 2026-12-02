using System.Globalization;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Spreadsheets;

/// <summary>How <see cref="Workbook.FromPdf(PdfDocument, PdfToWorkbookOptions?)"/> lays a PDF's pages out on sheets.</summary>
public enum PdfSheetLayout
{
    /// <summary>One sheet per page, named <c>Page 1</c>, <c>Page 2</c> and so on, with all of the page's text on it.</summary>
    SheetPerPage = 0,

    /// <summary>
    /// One sheet named <c>Document</c> for all the pages, one below the other, with a table carried on from the page before
    /// joining the rows above it without its repeated header.
    /// </summary>
    OneSheet = 1,

    /// <summary>
    /// One sheet per table and nothing else, named <c>Table 1</c>, <c>Table 2</c> and so on, as
    /// <see cref="Workbook.FromTables(PdfDocument, TableImportOptions?)"/> makes them.
    /// </summary>
    SheetPerTable = 2,
}

/// <summary>How <see cref="Workbook.FromPdf(PdfDocument, PdfToWorkbookOptions?)"/> reads a PDF into a workbook.</summary>
public sealed record PdfToWorkbookOptions
{
    /// <summary>The defaults: a sheet per page, types detected, separators guessed from the document.</summary>
    public static PdfToWorkbookOptions Default { get; } = new();

    /// <summary>How the pages are laid out on sheets: <see cref="PdfSheetLayout.SheetPerPage"/> by default.</summary>
    public PdfSheetLayout Layout { get; init; }

    /// <summary>
    /// Whether text becomes numbers, percentages, amounts of money, dates, times, TRUE and FALSE, with a number format that
    /// shows them as written; when false, every cell is text. Negative amounts in brackets, <c>(1,234.50)</c>, and with a
    /// minus after them, <c>1,234.50-</c>, are read as numbers too. Default true.
    /// </summary>
    public bool DetectTypes { get; init; } = true;

    /// <summary>
    /// The culture numbers and dates are read in, such as <c>de-DE</c> for <c>1.234,5</c> and <c>31.12.2024</c>; null (the
    /// default) guesses the decimal and thousands separators and the order of day and month from the document's own numbers
    /// and dates, the invariant culture's when nothing tells.
    /// </summary>
    public CultureInfo? Culture { get; init; }

    /// <summary>The decimal separator numbers are read with, overriding the culture's or the guessed one; null for those.</summary>
    /// <exception cref="ArgumentException">The separator set is empty.</exception>
    public string? DecimalSeparator
    {
        get;
        init => field = value is { Length: 0 } ? throw new ArgumentException("A decimal separator is at least one character.", nameof(value)) : value;
    }

    /// <summary>The thousands separator numbers are read with, overriding the culture's or the guessed one; null for those.</summary>
    /// <exception cref="ArgumentException">The separator set is empty.</exception>
    public string? ThousandsSeparator
    {
        get;
        init => field = value is { Length: 0 } ? throw new ArgumentException("A thousands separator is at least one character.", nameof(value)) : value;
    }

    /// <summary>The pages to read; null (the default) for all of them.</summary>
    public PdfPageRange? Pages { get; init; }

    /// <summary>How the pages are analysed: tags, tables, replaceable stages and thresholds.</summary>
    public PdfLayoutOptions Analysis
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = PdfLayoutOptions.Default;

    /// <summary>
    /// Called with what the workbook could not hold, once per kind and message with a count, such as the pictures and
    /// drawings left out and scanned pages that had no text; null to ignore.
    /// </summary>
    public Action<ConversionWarning>? OnWarning { get; init; }
}
