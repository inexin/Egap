using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// Flow documents saved as PDF (Phase 6 design Q2, Build Plan task 22): each laid-out page drawn on a
/// <see cref="PdfCanvas"/>, with link annotations for hyperlinks, an outline, named destinations for bookmarks, the
/// document's properties as metadata, and on request tags and PDF/A.
/// </summary>
public static class PdfExport
{
    /// <summary>Saves the document as a PDF file.</summary>
    /// <example>
    /// <code>
    /// Document word = DocxFormat.Load("report.docx");
    /// word.SaveAsPdf("report.pdf", new PdfExportOptions { Tagged = true });
    /// </code>
    /// </example>
    public static void SaveAsPdf(this Document document, string path, PdfExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using PdfDocument pdf = ToPdf(document, options, measure: false);
        pdf.Save(path, options?.Save);
    }

    /// <summary>Writes the document as PDF to a stream.</summary>
    public static void SaveAsPdf(this Document document, Stream output, PdfExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        using PdfDocument pdf = ToPdf(document, options, measure: false);
        pdf.Save(output, options?.Save);
    }

    /// <summary>Lays the document out and makes a new PDF of it, open for more changes before it is saved.</summary>
    public static PdfDocument ToPdf(this Document document, PdfExportOptions? options = null)
    {
        return ToPdf(document, options, measure: true);
    }

    /// <summary>The export; <paramref name="measure"/> false when the PDF is saved straight away, so its optimize report need not measure it.</summary>
    private static PdfDocument ToPdf(Document document, PdfExportOptions? options, bool measure)
    {
        ArgumentNullException.ThrowIfNull(document);
        LayoutOptions? layout = options?.Layout;
        if ((options is { RevisionView: not RevisionView.Final } && layout?.RevisionView != options.RevisionView)
            || (options is { RevisionBalloons: not RevisionBalloons.Inline } && layout?.RevisionBalloons != options.RevisionBalloons))
        {
            layout ??= document.DefaultLayoutOptions;
            layout = new LayoutOptions
            {
                Fonts = layout?.Fonts,
                Strict = layout?.Strict ?? false,
                OnWarning = layout?.OnWarning,
                RevisionView = options.RevisionView != RevisionView.Final ? options.RevisionView : layout?.RevisionView ?? default,
                RevisionBalloons = options.RevisionBalloons != RevisionBalloons.Inline ? options.RevisionBalloons : layout?.RevisionBalloons ?? default,
                Hyphenation = layout is null ? Egami.Fonts.Layout.HyphenationDictionaries.BuiltIn : layout.Hyphenation,
                LineFill = layout?.LineFill ?? default,
                DrawPageColor = layout?.DrawPageColor ?? true,
            };
        }

        return new PdfExporter(document.Layout(layout), options ?? PdfExportOptions.Default, measure).Export();
    }

    /// <summary>Makes a new PDF of a layout already made, open for more changes before it is saved.</summary>
    public static PdfDocument ToPdf(this DocumentLayout layout, PdfExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return new PdfExporter(layout, options ?? PdfExportOptions.Default).Export();
    }
}
