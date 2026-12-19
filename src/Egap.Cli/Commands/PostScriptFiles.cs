using System.Globalization;

using Egap.Cli.Host;
using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Cli.Commands;

/// <summary>PostScript and EPS files, which <c>egap convert</c> runs and writes as PDF.</summary>
internal static class PostScriptFiles
{
    /// <summary>Whether the file, by its extension and then its first bytes, is PostScript or EPS.</summary>
    public static bool IsPostScript(string path)
    {
        if (Path.GetExtension(path).ToUpperInvariant() is ".PS" or ".EPS" or ".EPSF" or ".EPSI")
        {
            return true;
        }

        if (!File.Exists(path))
        {
            return false;
        }

        byte[] head = new byte[4096];
        using FileStream file = File.OpenRead(path);
        ReadOnlySpan<byte> start = head.AsSpan(0, file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false));
        if (start is [4, ..])
        {
            start = start[1..];
        }

        // A printer driver's job has PJL commands before the program.
        return ImageData.GuessContentType(start) == "application/postscript"
            || (start.StartsWith("\u001b%-12345X"u8) && start.IndexOf("%!PS"u8) > 0);
    }

    /// <summary>
    /// Runs the file within the session's limits (<c>--limit steps=...,memory=...</c>) and writes what the PDF does not keep as
    /// warnings; with <c>--strict</c> a program that stops with an error or at a limit fails.
    /// </summary>
    public static PdfDocument ToPdf(EgapSession session, InputFile file, PdfConvertOptions options)
    {
        if (options.PageSize is not null || options.Margins is not null || options.Header is not null || options.Footer is not null
            || options.TableOfContents != TableOfContentsMode.None || options.Letterhead is not null || options.AppendPdfs is not null || options.Tagged)
        {
            session.Warn($"{file.Display}: PostScript has its own pages; --page-size, --margins, --header, --footer, --toc, --letterhead, --append-pdf and --tagged apply to documents.");
        }

        PdfDocument pdf = PdfConvert.FromFile(file.Path!, options with { PostScript = session.PostScript });
        PdfWarning? stopped = pdf.Warnings.FirstOrDefault(w => w.Code is PdfWarningCode.PostScriptError or PdfWarningCode.PostScriptLimitReached);
        if (stopped is not null && session.ReadOptions.Strict)
        {
            pdf.Dispose();
            throw stopped.Code == PdfWarningCode.PostScriptLimitReached ? new DocumentLimitException(stopped.Message) : new DocumentException(stopped.Message);
        }

        session.Report(file.Display, pdf.Warnings);
        if (pdf.LastOptimizeReport is { } report)
        {
            session.Info($"{file.Display}: {report.BytesAfter.ToString(CultureInfo.InvariantCulture)} bytes, {report.Images.Count} images made smaller, {report.Savings.ImageBytes.ToString(CultureInfo.InvariantCulture)} image bytes saved");
        }

        return pdf;
    }
}
