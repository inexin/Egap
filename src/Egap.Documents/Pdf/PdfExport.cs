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
    public static void SaveAsPdf(this Document document, string path, PdfExportOptions? options = null) =>
        SaveAsPdf(document, path, options, CancellationToken.None);

    /// <summary>
    /// Saves the document as a PDF file, checking <paramref name="cancellationToken"/> before each paragraph is laid out and
    /// each page and picture is drawn.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="path">The PDF file to write.</param>
    /// <param name="options">How to export; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the export; nothing is written once it is cancelled.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static void SaveAsPdf(this Document document, string path, PdfExportOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        using PdfDocument pdf = ToPdf(document, options, measure: false, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        pdf.Save(path, options?.Save);
    }

    /// <summary>Writes the document as PDF to a stream.</summary>
    public static void SaveAsPdf(this Document document, Stream output, PdfExportOptions? options = null) =>
        SaveAsPdf(document, output, options, CancellationToken.None);

    /// <summary>
    /// Writes the document as PDF to a stream, checking <paramref name="cancellationToken"/> before each paragraph is laid
    /// out and each page and picture is drawn.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="output">The stream to write to, from its current position.</param>
    /// <param name="options">How to export; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the export; nothing is written once it is cancelled.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static void SaveAsPdf(this Document document, Stream output, PdfExportOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        using PdfDocument pdf = ToPdf(document, options, measure: false, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        pdf.Save(output, options?.Save);
    }

    /// <summary>
    /// Writes the document as PDF to a stream that is slow to write, such as a network or response stream: the document is
    /// laid out and drawn on the calling thread, then the file is written to <paramref name="output"/> asynchronously.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="output">The stream to write to, from its current position.</param>
    /// <param name="options">How to export; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the export and the write.</param>
    /// <returns>The write.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task SaveAsPdfAsync(this Document document, Stream output, PdfExportOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        using PdfDocument pdf = ToPdf(document, options, measure: false, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await pdf.SaveAsync(output, options?.Save, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves the document as a PDF file, written asynchronously: the document is laid out and drawn on the calling thread,
    /// then the file is written. A cancelled write deletes the file it started.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="path">The PDF file to write.</param>
    /// <param name="options">How to export; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the export and the write.</param>
    /// <returns>The write.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task SaveAsPdfAsync(this Document document, string path, PdfExportOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrEmpty(path);
        using PdfDocument pdf = ToPdf(document, options, measure: false, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using FileStream file = new(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            await pdf.SaveAsync(file, options?.Save, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            File.Delete(path);
            throw;
        }
    }

    /// <summary>Lays the document out and makes a new PDF of it, open for more changes before it is saved.</summary>
    public static PdfDocument ToPdf(this Document document, PdfExportOptions? options = null)
    {
        return ToPdf(document, options, measure: true, CancellationToken.None);
    }

    /// <summary>
    /// Lays the document out and makes a new PDF of it, open for more changes before it is saved, checking
    /// <paramref name="cancellationToken"/> before each paragraph is laid out and each page and picture is drawn.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="options">How to export; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the export.</param>
    /// <returns>The PDF.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static PdfDocument ToPdf(this Document document, PdfExportOptions? options, CancellationToken cancellationToken)
    {
        return ToPdf(document, options, measure: true, cancellationToken);
    }

    /// <summary>The export; <paramref name="measure"/> false when the PDF is saved straight away, so its optimize report need not measure it.</summary>
    private static PdfDocument ToPdf(Document document, PdfExportOptions? options, bool measure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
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

        return new PdfExporter(document.Layout(layout, cancellationToken), options ?? PdfExportOptions.Default, measure, cancellationToken).Export();
    }

    /// <summary>Makes a new PDF of a layout already made, open for more changes before it is saved.</summary>
    public static PdfDocument ToPdf(this DocumentLayout layout, PdfExportOptions? options = null) => ToPdf(layout, options, CancellationToken.None);

    /// <summary>
    /// Makes a new PDF of a layout already made, open for more changes before it is saved, checking
    /// <paramref name="cancellationToken"/> before each page and picture is drawn.
    /// </summary>
    /// <param name="layout">The layout.</param>
    /// <param name="options">How to export; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the export.</param>
    /// <returns>The PDF.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static PdfDocument ToPdf(this DocumentLayout layout, PdfExportOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout);
        cancellationToken.ThrowIfCancellationRequested();
        return new PdfExporter(layout, options ?? PdfExportOptions.Default, cancellationToken: cancellationToken).Export();
    }
}
