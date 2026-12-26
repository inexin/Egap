using Egap.Documents;

namespace Egap.Presentations;

/// <summary>The bridge between decks and documents.</summary>
public sealed partial class Presentation
{
    /// <summary>
    /// The deck as a document: a section per slide (hidden ones left out unless asked for), with the slide's title as a
    /// heading (Heading 1, or "Slide n" when it has none) and its content in reading order: the placeholders by type (title,
    /// subtitle, then the rest by index), then the other shapes top to bottom and left to right, groups taken apart. Text keeps
    /// its paragraphs, bullets and numbering as lists at their levels, bold, italic and web links; tables keep their merged cells
    /// and header row; pictures keep their crop and alternative text; a chart becomes its title and a table of its data; SmartArt its
    /// text as a list by the diagram's levels; and notes follow, marked as notes. Dates, footers and slide numbers are left out.
    /// </summary>
    /// <param name="options">Notes and hidden slides; null for notes in and hidden slides out.</param>
    public Document ToDocument(PresentationDocumentOptions? options = null) => ToDocument(out _, options);

    /// <summary>The deck as a document, reporting what it could not hold. See <see cref="ToDocument(PresentationDocumentOptions?)"/>.</summary>
    /// <param name="warnings">What was left out: OLE objects, media, pictures in formats a document cannot hold and the rows of charts' tables past what a document takes.</param>
    /// <param name="options">Notes and hidden slides; null for notes in and hidden slides out.</param>
    public Document ToDocument(out IReadOnlyList<ConversionWarning> warnings, PresentationDocumentOptions? options = null) =>
        SlideDocumentWriter.Build(this, options ?? PresentationDocumentOptions.Default, out warnings);

    /// <summary>
    /// A deck of the PDF's pages, a slide each at the page's size as it is shown (its rotation applied); pages of another size
    /// than the first are scaled to fit and centred. Each block of text the layout analysis finds is a text box where it
    /// stood, its lines breaking where the PDF's do, with its runs' fonts (mapped to names an editor knows), sizes, bold,
    /// italic, underline, colour and character spacing, its list markers as bullets or numbers, and turned text at its angle.
    /// Stored images become pictures with their bytes kept (a JPEG stays a JPEG), turned and cropped as drawn and with their
    /// soft masks; an opaque fill or image over the whole page becomes the slide's background; link annotations become
    /// hyperlinks on their text. Drawings are lines, rectangles, ellipses and freeforms, figures groups of them (or pictures
    /// drawn from the page when too large), their text in text boxes over them. Tables are PowerPoint tables with their
    /// merged cells, borders and fills (<see cref="PdfToPresentationOptions.Tables"/>). Fonts are named, and embedded only when
    /// <see cref="PdfToPresentationOptions.EmbedFonts"/> asks. Scanned pages are read with OCR by
    /// <see cref="FromPdfAsync(Egap.Pdf.PdfDocument, PdfToPresentationOptions?, CancellationToken)"/>.
    /// </summary>
    /// <param name="pdf">The PDF; it is read, not changed.</param>
    /// <param name="options">Which pages, how they are analysed, the resolution of drawn pictures and warnings; <see cref="PdfToPresentationOptions.Default"/> when null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pdf"/> is null.</exception>
    public static Presentation FromPdf(Egap.Pdf.PdfDocument pdf, PdfToPresentationOptions? options = null) => PdfToPresentation.Convert(pdf, options);

    /// <summary>A deck of the PDF file's pages, as <see cref="FromPdf(Egap.Pdf.PdfDocument, PdfToPresentationOptions?)"/> makes it.</summary>
    /// <param name="path">The PDF file.</param>
    /// <param name="options">Which pages, how they are analysed, the resolution of drawn pictures and warnings; <see cref="PdfToPresentationOptions.Default"/> when null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static Presentation FromPdf(string path, PdfToPresentationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(path);
        return PdfToPresentation.Convert(pdf, options);
    }

    /// <summary>
    /// A deck of the pages of the PDF in <paramref name="stream"/>, which is left open, as
    /// <see cref="FromPdf(Egap.Pdf.PdfDocument, PdfToPresentationOptions?)"/> makes it.
    /// </summary>
    /// <param name="stream">The PDF.</param>
    /// <param name="options">Which pages, how they are analysed, the resolution of drawn pictures and warnings; <see cref="PdfToPresentationOptions.Default"/> when null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public static Presentation FromPdf(Stream stream, PdfToPresentationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(stream, leaveOpen: true);
        return PdfToPresentation.Convert(pdf, options);
    }

    /// <summary>
    /// A deck of a PDF's pages, as <see cref="FromPdf(Egap.Pdf.PdfDocument, PdfToPresentationOptions?)"/> makes it, with the
    /// scanned pages (no text, one image over most of the page) read by <see cref="PdfToPresentationOptions.OcrEngine"/>
    /// first when one is set, so their text is in text boxes over the scan. <paramref name="pdf"/> is not changed.
    /// </summary>
    /// <param name="pdf">The PDF.</param>
    /// <param name="options">Which pages, how they are analysed, OCR and warnings; <see cref="PdfToPresentationOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Cancels the OCR and stops between pages.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pdf"/> is null.</exception>
    public static Task<Presentation> FromPdfAsync(Egap.Pdf.PdfDocument pdf, PdfToPresentationOptions? options = null, CancellationToken cancellationToken = default) =>
        PdfToPresentation.ConvertAsync(pdf, options, cancellationToken);

    /// <summary>A deck of the PDF file's pages, as <see cref="FromPdfAsync(Egap.Pdf.PdfDocument, PdfToPresentationOptions?, CancellationToken)"/> makes it.</summary>
    /// <param name="path">The PDF file.</param>
    /// <param name="options">Which pages, how they are analysed, OCR and warnings; <see cref="PdfToPresentationOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Cancels the OCR and stops between pages.</param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static async Task<Presentation> FromPdfAsync(string path, PdfToPresentationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(path);
        return await PdfToPresentation.ConvertAsync(pdf, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A deck of the pages of the PDF in <paramref name="stream"/>, which is left open, as
    /// <see cref="FromPdfAsync(Egap.Pdf.PdfDocument, PdfToPresentationOptions?, CancellationToken)"/> makes it.
    /// </summary>
    /// <param name="stream">The PDF.</param>
    /// <param name="options">Which pages, how they are analysed, OCR and warnings; <see cref="PdfToPresentationOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Cancels the OCR and stops between pages.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public static async Task<Presentation> FromPdfAsync(Stream stream, PdfToPresentationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(stream, leaveOpen: true);
        return await PdfToPresentation.ConvertAsync(pdf, options, cancellationToken).ConfigureAwait(false);
    }
}
