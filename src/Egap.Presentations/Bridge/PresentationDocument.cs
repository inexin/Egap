using Egap.Documents;

namespace Egap.Presentations;

/// <summary>
/// Connects decks to <see cref="Document.Load(string)"/>: after <see cref="Register"/>, PPTX, PPTM, PPSX, PPSM, POTX and
/// POTM files, PowerPoint 97-2003 PPT, PPS and POT files, and ODP, OTP and FODP files, load as documents, a section per slide with its title as a heading, its text in reading order, its tables,
/// pictures, chart data, SmartArt text and notes, so that DOCX, Markdown, HTML, text, document compare and RAG chunks work
/// on them. <see cref="Presentation.ToDocument(PresentationDocumentOptions?)"/> does the same for a deck already in hand.
/// </summary>
/// <example>
/// <code>
/// PresentationDocument.Register();
/// Document outline = Document.Load("talk.pptx");
/// outline.SaveAsDocx("talk.docx");
/// </code>
/// </example>
public static class PresentationDocument
{
    /// <summary>
    /// Lets <see cref="Document.Load(string)"/> read PowerPoint files (PPTX, PPTM, PPSX, PPSM, POTX and POTM, and PowerPoint
    /// 97-2003's PPT, PPS and POT) and OpenDocument presentations (ODP, OTP and FODP), encrypted ones with <see cref="DocumentLoadOptions.Password"/>, as
    /// <see cref="Presentation.ToDocument(PresentationDocumentOptions?)"/> writes them with its default options. Call it once
    /// at startup; calling it again changes nothing.
    /// </summary>
    public static void Register()
    {
        foreach (DocumentFormatKind kind in new[] { DocumentFormatKind.Pptx, DocumentFormatKind.Odp, DocumentFormatKind.Ppt })
        {
            DocumentFormatRegistry.Register(new(
                kind,
                (byte[] bytes, out IReadOnlyList<ConversionWarning> warnings) => Read(bytes, new DocumentLoadOptions(), out warnings),
                null,
                ReadWithOptions: Read));
        }
    }

    private static Document Read(byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        string? password = options.Password;
        for (int attempt = 1; ; attempt++)
        {
            using MemoryStream stream = new(bytes, writable: false);
            Presentation deck;
            try
            {
                deck = Presentation.Load(stream, new PresentationLoadOptions { Limits = options.Limits, Password = password });
            }
            catch (DocumentPasswordException) when (options.PasswordCallback is { } ask && ask(attempt) is { } next)
            {
                password = next;
                continue;
            }

            return SlideDocumentWriter.Build(deck, PresentationDocumentOptions.Default, out warnings);
        }
    }
}

/// <summary>What <see cref="Presentation.ToDocument(PresentationDocumentOptions?)"/> puts in the document.</summary>
public sealed record PresentationDocumentOptions
{
    /// <summary>The defaults: notes in, hidden slides out.</summary>
    public static PresentationDocumentOptions Default { get; } = new();

    /// <summary>
    /// Whether each slide's notes follow its content, under a <c>Notes</c> heading (Heading 2) in the <c>Slide Notes</c>
    /// paragraph style; true by default.
    /// </summary>
    public bool IncludeNotes { get; init; } = true;

    /// <summary>Whether hidden slides (<see cref="Slide.Hidden"/>) get a section too; false by default, as PowerPoint prints and exports.</summary>
    public bool IncludeHiddenSlides { get; init; }
}
