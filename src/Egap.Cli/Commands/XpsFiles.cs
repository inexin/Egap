using System.Globalization;

using Egap.Cli.Host;
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Cli.Commands;

/// <summary>XPS and OpenXPS files, which <c>egap convert</c> writes as PDF.</summary>
internal static class XpsFiles
{
    /// <summary>Whether the file is XPS or OpenXPS, by its extension or by what it holds.</summary>
    public static bool IsXps(string path) => Path.GetExtension(path).ToUpperInvariant() is ".XPS" or ".OXPS" || PdfConvert.IsXps(path);

    /// <summary>
    /// Converts the file and writes what the PDF does not keep as warnings; with <c>--strict</c> a document with content that
    /// had to be left out fails.
    /// </summary>
    public static PdfDocument ToPdf(EgapSession session, InputFile file, PdfConvertOptions options)
    {
        if (options.PageSize is not null || options.Margins is not null || options.Header is not null || options.Footer is not null
            || options.TableOfContents != TableOfContentsMode.None || options.Letterhead is not null || options.AppendPdfs is not null)
        {
            session.Warn($"{file.Display}: XPS has its own pages; --page-size, --margins, --header, --footer, --toc, --letterhead and --append-pdf apply to documents.");
        }

        PdfDocument pdf = PdfConvert.FromFile(file.Path!, options);
        PdfWarning? skipped = pdf.Warnings.FirstOrDefault(w => w.Code == PdfWarningCode.XpsContentSkipped);
        if (skipped is not null && session.ReadOptions.Strict)
        {
            pdf.Dispose();
            throw new DocumentException(skipped.Message);
        }

        session.Report(file.Display, pdf.Warnings);
        if (pdf.LastOptimizeReport is { } report)
        {
            session.Info($"{file.Display}: {report.BytesAfter.ToString(CultureInfo.InvariantCulture)} bytes, {report.Images.Count} images made smaller, {report.Savings.ImageBytes.ToString(CultureInfo.InvariantCulture)} image bytes saved");
        }

        return pdf;
    }
}
