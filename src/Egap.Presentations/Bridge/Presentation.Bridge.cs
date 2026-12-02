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
    /// and header row; pictures keep their alternative text; a chart becomes its title and a table of its data; SmartArt its
    /// text as a list by the diagram's levels; and notes follow, marked as notes. Dates, footers and slide numbers are left out.
    /// </summary>
    /// <param name="options">Notes and hidden slides; null for notes in and hidden slides out.</param>
    public Document ToDocument(PresentationDocumentOptions? options = null) => ToDocument(out _, options);

    /// <summary>The deck as a document, reporting what it could not hold. See <see cref="ToDocument(PresentationDocumentOptions?)"/>.</summary>
    /// <param name="warnings">What was left out: OLE objects, media and pictures in formats a document cannot hold.</param>
    /// <param name="options">Notes and hidden slides; null for notes in and hidden slides out.</param>
    public Document ToDocument(out IReadOnlyList<ConversionWarning> warnings, PresentationDocumentOptions? options = null) =>
        SlideDocumentWriter.Build(this, options ?? PresentationDocumentOptions.Default, out warnings);

    /// <summary>
    /// A deck of the PDF's pages, a slide each at the page's size as it is shown (its rotation applied); pages of another size
    /// than the first are scaled to fit and centred. Each block of text the layout analysis finds is a text box where it
    /// stood, its lines breaking where the PDF's do, with its runs' fonts (mapped to names an editor knows), sizes, bold,
    /// italic, underline, colour and character spacing, its list markers as bullets or numbers, and turned text at its angle.
    /// Stored images become pictures with their bytes kept (a JPEG stays a JPEG), turned and cropped as drawn and with their
    /// soft masks; a fill or an image over the whole page becomes the slide's background; link annotations become
    /// hyperlinks on their text. Drawings are lines, rectangles, ellipses and freeforms, and figures pictures drawn from the
    /// page, their text in text boxes over them. Fonts are named, not embedded.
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
}
