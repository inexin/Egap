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
}
