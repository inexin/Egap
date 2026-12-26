using System.Globalization;

using Egami;
using Egami.Pixels;

using Egap.Cli.Host;
using Egap.Documents;
using Egap.Pdf;
using Egap.Spreadsheets;

namespace Egap.Cli.Commands;

/// <summary>The directions of <c>egap convert</c> that use a workbook's own printing, its CSV per sheet, or PDF pages and tables put on sheets.</summary>
internal static class WorkbookConvert
{
    /// <summary>The image formats a workbook's printed pages are written as.</summary>
    public static readonly string[] Images = ["png", "jpg", "webp", "tif"];

    /// <summary>A workbook as Excel prints it: its own page setup decides the pages.</summary>
    public static void ToPdf(EgapSession session, InputFile file, string path, string? password, SheetPdfOptions pdf)
    {
        Workbook book = WorkbookFiles.Load(file, password);
        SaveOptions.WriteFile(session, path, "pdf", temporary => book.SaveAsPdf(temporary, pdf));
    }

    /// <summary>A workbook's printed pages, one image per page.</summary>
    public static List<string> ToImages(EgapSession session, InputFile file, OutputTemplate template, string extension, double dpi, string? password)
    {
        if (template.IsStdout)
        {
            throw new UsageException("A workbook's pages are written to one file each; give a folder or a template such as out/{name}-{page}.png.");
        }

        Workbook book = WorkbookFiles.Load(file, password);
        List<string> written = [];
        int number = 0;
        foreach (SheetPage page in book.Paginate().Pages)
        {
            session.Cancellation.ThrowIfCancellationRequested();
            string path = RenderCommand.PagePath(session, template, file, extension, ++number);
            using Raster<Rgba8> image = page.Render(dpi);
            Output.Write(session, path, stream => image.Save(stream, extension));
            written.Add(path);
        }

        return written;
    }

    /// <summary>Each visible sheet as CSV; with more than one, each file has the sheet's name after the output's.</summary>
    public static List<string> ToCsv(EgapSession session, InputFile file, string path, string? password, PdfPageRange? pages)
    {
        // A PDF's tables, a CSV file each, as before whole pages went on sheets.
        Workbook book = Sheets(session, file, password, new FromPdfChoice(true, pages));
        List<Worksheet> sheets = [.. book.Worksheets.Where(s => s.Visibility == SheetVisibility.Visible)];
        if (sheets.Count == 0)
        {
            throw new UsageException($"{file.Display} has no visible sheet to write as CSV.");
        }

        if (sheets.Count > 1 && path == "-")
        {
            throw new UsageException($"{file.Display} has {sheets.Count} sheets, which make a CSV file each; give a file or a folder instead of -.");
        }

        List<string> written = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (Worksheet sheet in sheets)
        {
            string target = path;
            if (sheets.Count > 1)
            {
                // Two sheet names may differ only in characters a file name cannot hold, or in case.
                target = WorkbookFiles.SheetPath(path, sheet.Name);
                for (int number = 2; !names.Add(target); number++)
                {
                    target = WorkbookFiles.SheetPath(path, $"{sheet.Name}-{number.ToString(CultureInfo.InvariantCulture)}");
                }

                OutputOptions.RefuseInput(session, target, target);
            }

            Output.Write(session, target, stream => sheet.SaveAsCsv(stream));
            written.Add(target);
        }

        return written;
    }

    /// <summary>How a PDF goes on sheets: only its tables, and which pages.</summary>
    public readonly record struct FromPdfChoice(bool TablesOnly, PdfPageRange? Pages);

    /// <summary>
    /// A workbook, a PDF's pages (or only its tables) or a document's tables on sheets, saved as XLSX or ODS by
    /// <paramref name="extension"/>.
    /// </summary>
    public static void ToSheets(EgapSession session, InputFile file, string path, string extension, string? password, FromPdfChoice choice)
    {
        Workbook book = Sheets(session, file, password, choice);
        SaveOptions.WriteFile(session, path, extension, temporary => book.Save(temporary));
    }

    private static Workbook Sheets(EgapSession session, InputFile file, string? password, FromPdfChoice choice = default)
    {
        if (file.Path is null)
        {
            throw new UsageException("convert reads files, not standard input; give the file's name.");
        }

        if (WorkbookFiles.IsWorkbook(file.Path))
        {
            return Workbook.Load(file.Path, new WorkbookLoadOptions { Password = password });
        }

        if (Document.Identify(file.Path) == DocumentFormatKind.Pdf)
        {
            using PdfDocument pdf = PdfInput.Open(session, file, password);
            return Workbook.FromPdf(pdf, new PdfToWorkbookOptions
            {
                Layout = choice.TablesOnly ? PdfSheetLayout.SheetPerTable : PdfSheetLayout.SheetPerPage,
                Pages = choice.Pages,
                OnWarning = warning => session.Warn($"{file.Display}: {warning.Message}"),
            });
        }

        Document document = Document.Load(file.Path, out IReadOnlyList<ConversionWarning> warnings, new DocumentLoadOptions { Password = password });
        foreach (ConversionWarning warning in warnings)
        {
            session.Warn($"{file.Display}: {warning.Message}");
        }

        return Workbook.FromTables(document);
    }
}
