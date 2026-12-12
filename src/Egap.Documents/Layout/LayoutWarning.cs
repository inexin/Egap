namespace Egap.Documents.Layout;

/// <summary>What a layout laid out differently from what the document asks for.</summary>
public enum LayoutWarningKind
{
    /// <summary>
    /// A floating table or a paragraph frame laid out in the text instead of floating. Floating tables float in a section's
    /// body, headers and footers and their table cells; one inside another floating table, or in a margin box, flex item or
    /// grid item, takes its place in the text there. One in a note or text box is laid out in the text too, as Word lays it
    /// out, without this warning. Paragraph frames float only in a section's body.
    /// </summary>
    FloatLaidOutInline,

    /// <summary>
    /// A SmartArt diagram whose file stores no drawing of it (Word 2007 wrote none), drawn as a stacked list of its text instead
    /// of in its layout.
    /// </summary>
    SmartArtDrawnAsList,

    /// <summary>
    /// The document has tracked changes, laid out as if accepted (<see cref="RevisionView.Final"/>); one warning names the
    /// first paragraph with a change. <see cref="LayoutOptions.RevisionView"/> shows them or the original instead.
    /// </summary>
    ChangesAccepted,

    /// <summary>
    /// The document asks for automatic hyphenation, but <see cref="LayoutOptions.Hyphenation"/> has no dictionary for a
    /// language its text is in, so that text is not hyphenated; one warning for each such language names the first paragraph
    /// in it.
    /// </summary>
    HyphenationDictionaryMissing,

    /// <summary>
    /// A picture layout cannot draw, left as an empty box: an Encapsulated PostScript (EPS) picture whose PostScript draws
    /// nothing and that has no preview. One warning for each such picture.
    /// </summary>
    PictureNotDrawn,

    /// <summary>
    /// A stamp added at PDF export with an opacity below 1 drawn opaque, its colour blended toward white, because PDF/A-1 has
    /// no transparency. One warning for each such stamp; it names the document and the first page.
    /// </summary>
    StampDrawnOpaque,

    /// <summary>
    /// A file in <see cref="Document.Attachments"/> left out of a PDF export because its PDF/A part allows no such file:
    /// PDF/A-1 and PDF/A-4 embed no files, PDF/A-2 only PDF/A files. One warning for each such file; it names the document
    /// and the first page.
    /// </summary>
    AttachmentNotEmbedded,

    /// <summary>
    /// A PDF page placed as a picture (see <see cref="ImageData.FromPdf"/>) drawn into a PDF/A export as an image at 300 dots
    /// per inch, because its content cannot meet the export's PDF/A part even after Egap's PDF/A conversion: transparency in
    /// PDF/A-1, say, or a font that cannot be embedded. One warning for each such page of each file; it names the picture and
    /// the first page it is on.
    /// </summary>
    PdfPictureRasterized,

    /// <summary>
    /// A form field of a PDF page placed with its fields (<see cref="DocumentBuilder.AppendPdf(string, Pdf.PdfAppendOptions?)"/>)
    /// was renamed in the PDF, because the document already has a field of its name: one warning for each field, naming the
    /// picture of the first page placed with fields.
    /// </summary>
    PdfPictureFieldsRenamed,

    /// <summary>
    /// An Encapsulated PostScript (EPS) picture not drawn whole from its PostScript, which stopped with an error, passed a
    /// limit or drew nothing: it is drawn by the preview the file carries, or, without one, as far as its PostScript came. One
    /// warning for each such picture; the message says which and why.
    /// </summary>
    EpsPictureFallback,
}

/// <summary>Something a layout laid out differently from what the document asks for, with the node and page it is on.</summary>
/// <param name="Kind">What was laid out differently.</param>
/// <param name="Message">What, in words.</param>
/// <param name="Node">The node laid out differently, such as the table or the framed paragraph.</param>
/// <param name="PageIndex">The 0-based index of the first page it is on.</param>
public sealed record LayoutWarning(LayoutWarningKind Kind, string Message, Node Node, int PageIndex)
{
    /// <summary>The warning as one line, with its page.</summary>
    public override string ToString()
    {
        return $"{Kind}: {Message} (page {PageIndex + 1})";
    }
}
