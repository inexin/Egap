using Egap.Documents;
using Egap.Documents.Office;

namespace Egap.Spreadsheets;

/// <summary>
/// Connects spreadsheets to <see cref="Document.Load(string)"/>: after <see cref="Register"/>, XLSX and CSV files load as
/// documents, one section per visible sheet with its table of displayed values, so that HTML, Markdown, DOCX, text and RAG
/// chunks work on them. <see cref="Workbook.ToDocument()"/> does the same for a workbook already in hand.
/// </summary>
/// <example>
/// <code>
/// SpreadsheetFormat.Register();
/// Document report = Document.Load("budget.xlsx");
/// report.SaveAsPdf("budget.pdf");
/// </code>
/// </example>
public static class SpreadsheetFormat
{
    /// <summary>
    /// Lets <see cref="Document.Load(string)"/> read XLSX, XLSM, XLTX and XLTM files and <c>.csv</c>, <c>.tsv</c> and
    /// <c>.tab</c> text, whose fields show exactly as written. Formulas show the values saved with the file; a workbook saved with no values, as some libraries
    /// write them, is calculated first. An encrypted workbook takes <see cref="DocumentLoadOptions.Password"/> or
    /// <see cref="DocumentLoadOptions.PasswordCallback"/>; its file's extension is what tells it from an encrypted Word file.
    /// Call it once at startup; calling it again changes nothing.
    /// </summary>
    public static void Register()
    {
        DocumentFormatRegistry.Register(new(
            DocumentFormatKind.Xlsx,
            (byte[] bytes, out IReadOnlyList<ConversionWarning> warnings) => ReadWorkbook(bytes, new DocumentLoadOptions(), out warnings),
            null,
            ReadWithOptions: ReadWorkbook));
        DocumentFormatRegistry.Register(new(
            DocumentFormatKind.Csv,
            (byte[] bytes, out IReadOnlyList<ConversionWarning> warnings) => ReadCsv(bytes, null, out warnings),
            null,
            ReadWithOptions: (byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings) => ReadCsv(bytes, options.Extension, out warnings)));
    }

    private static Document ReadWorkbook(byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        Workbook book = Load(bytes, options);
        if (book.Worksheets.Any(sheet => sheet.Cells.Any(cell => cell.HasFormula && cell.ValueKind == CellValueKind.Empty)))
        {
            book.CalculateFull();
        }

        return WorkbookDocument.Build(book, sheetHeadings: true, out warnings);
    }

    /// <summary>
    /// The workbook the bytes hold. An encrypted one is opened with Excel's default password, which needs none given, or else
    /// with the options' password and then those its callback gives.
    /// </summary>
    private static Workbook Load(byte[] bytes, DocumentLoadOptions options)
    {
        using MemoryStream stream = new(bytes, writable: false);
        WorkbookLoadOptions load = new() { Limits = options.Limits };
        if (!OfficeEncryption.IsEncryptedPackage(stream))
        {
            return Workbook.Load(stream, load);
        }

        CompoundFile file = CompoundFile.Read(stream, options.Limits);
        byte[] package;
        bool notChecked;
        try
        {
            package = OfficeEncryption.Decrypt(file, Xls.XlsReader.DefaultPassword, null, options.Limits, out notChecked);
        }
        catch (DocumentPasswordException)
        {
            package = OfficeEncryption.Decrypt(file, options.Password, options.PasswordCallback, options.Limits, out notChecked);
        }

        Workbook book = Workbook.Load(new MemoryStream(package, writable: false), load);
        book.IntegrityNotChecked = notChecked;
        return book;
    }

    private static Document ReadCsv(byte[] bytes, string? extension, out IReadOnlyList<ConversionWarning> warnings)
    {
        using MemoryStream stream = new(bytes, writable: false);
        try
        {
            // The extension stands for the path: it says the separator of a .tsv or .tab file.
            Workbook book = Csv.CsvReader.Read(stream, "file" + extension, new CsvOptions { DetectTypes = false });
            return WorkbookDocument.Build(book, sheetHeadings: false, out warnings);
        }
        catch (InvalidDataException e)
        {
            throw new DocumentException(e.Message, e);
        }
    }
}
