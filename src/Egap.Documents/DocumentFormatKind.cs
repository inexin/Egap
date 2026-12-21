namespace Egap.Documents;

/// <summary>The kind of file <see cref="Document.Identify(Stream, string?)"/> finds, without loading it.</summary>
public enum DocumentFormatKind
{
    /// <summary>Not a file Egap reads: binary data no format here knows.</summary>
    Unknown,

    /// <summary>A PDF file.</summary>
    Pdf,

    /// <summary>
    /// A Word file: DOCX, DOTX, DOCM or DOTM (a binary Word file is <see cref="Doc"/>), or another compound file Egap does
    /// not read, whose error names it. An encrypted Word file is this kind too; <see cref="Document.IsEncrypted(Stream, string?)"/> tells.
    /// </summary>
    Docx,

    /// <summary>An HTML or XHTML page; reading it needs the Egap.Documents.Html package.</summary>
    Html,

    /// <summary>A Markdown file; reading it needs the Egap.Documents.Markdown package.</summary>
    Markdown,

    /// <summary>A plain-text file.</summary>
    Text,

    /// <summary>A Docling JSON document.</summary>
    DoclingJson,

    /// <summary>An EPUB book (EPUB 2 or 3); reading and writing it needs the Egap.Documents.Html package.</summary>
    Epub,

    /// <summary>An MHTML web archive (.mht, .mhtml); reading and writing it needs the Egap.Documents.Html package.</summary>
    Mhtml,

    /// <summary>An RTF file (Rich Text Format, as Word and WordPad write it).</summary>
    Rtf,

    /// <summary>
    /// OpenDocument Text: an ODT document or OTT template (a ZIP package whose stored first entry is its <c>mimetype</c>), or a
    /// flat FODT file (one XML document). A password-protected one is this kind too; <see cref="Document.IsEncrypted(Stream, string?)"/> tells.
    /// </summary>
    Odt = 11,

    /// <summary>
    /// An Excel workbook: XLSX, XLSM, XLTX or XLTM, known by a package part under <c>xl/</c> or by its extension. Loading one
    /// as a document needs the Egap.Spreadsheets package and <c>SpreadsheetFormat.Register()</c>.
    /// </summary>
    Xlsx = 12,

    /// <summary>
    /// A binary Word document or template (DOC or DOT): Word 97 to 2003, and Word 6 and Word 95, a compound file with a
    /// <c>WordDocument</c> stream. Egap reads it and does not write it. A password-protected one is this kind too; <see cref="Document.IsEncrypted(Stream, string?)"/> tells.
    /// </summary>
    Doc = 13,

    /// <summary>
    /// Comma- or tab-separated text, known by a <c>.csv</c>, <c>.tsv</c> or <c>.tab</c> extension. Loading it as a document needs
    /// the Egap.Spreadsheets package and <c>SpreadsheetFormat.Register()</c>.
    /// </summary>
    Csv = 14,

    /// <summary>
    /// A PowerPoint deck: PPTX, PPTM, PPSX, PPSM, POTX or POTM, known by a package part under <c>ppt/</c> or by its extension.
    /// Loading one as a document needs the Egap.Presentations package and <c>PresentationDocument.Register()</c>.
    /// </summary>
    Pptx = 15,

    /// <summary>
    /// An OpenDocument presentation: ODP, OTP or FODP, known by its media type or by its extension. Loading one as a document
    /// needs the Egap.Presentations package and <c>PresentationDocument.Register()</c>.
    /// </summary>
    Odp = 16,

    /// <summary>
    /// A PowerPoint 97-2003 deck: PPT, PPS or POT, a compound file with a <c>PowerPoint Document</c> stream. Loading one as a
    /// document needs the Egap.Presentations package and <c>PresentationDocument.Register()</c>; Egap reads it and does not write it.
    /// </summary>
    Ppt = 17,

    /// <summary>
    /// An e-mail message: an EML file (RFC 5322 with MIME) or Apple Mail's EMLX; reading it needs the Egap.Documents.Email
    /// package.
    /// </summary>
    Eml = 18,

    /// <summary>
    /// An Outlook item saved as an MSG file: a compound file with a <c>__properties_version1.0</c> stream, holding a mail message,
    /// a calendar item or a meeting message; reading it needs the Egap.Documents.Email package.
    /// </summary>
    Msg = 19,

    /// <summary>
    /// An XSL-FO document (XSL 1.1 formatting objects, usually <c>.fo</c>): read into the document model and laid out by
    /// Egap's own engine; there is no writer.
    /// </summary>
    XslFo = 20,

    /// <summary>
    /// A Word 4 or 5 document for the Macintosh (type <c>WDBN</c>, whose data fork starts $FE37), bare or wrapped in MacBinary,
    /// AppleSingle or AppleDouble, whatever its extension. Egap reads it and does not write it; Word 1 and Word 3 documents
    /// are this kind too, and loading one reports that they are not read.
    /// </summary>
    MacWord = 21,
}
