using System.Collections.Concurrent;
using System.Text;

using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents;

/// <summary>
/// The formats <see cref="Document.Load(string)"/> and <see cref="Document.Save(string)"/> reach: the core's own, and those an
/// add-on package registers once with its format class's <c>Register()</c>, such as <c>MarkdownFormat.Register()</c>. An
/// explicit call keeps the lookup free of reflection, so it works trimmed and ahead-of-time compiled.
/// </summary>
internal static class DocumentFormatRegistry
{
    /// <summary>Reads a whole file's bytes.</summary>
    internal delegate Document Reader(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings);

    /// <summary>Reads a whole file's bytes with the options <see cref="Document.Load(string, DocumentLoadOptions?)"/> was given.</summary>
    internal delegate Document OptionsReader(byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings);

    /// <summary>Reads a file for conversion, taking its images and style sheets only from <paramref name="folder"/>.</summary>
    internal delegate Document FolderReader(string path, string folder);

    /// <summary>
    /// A format's readers and writer, any of which may be missing: <c>Read</c> and <c>Save</c> for whole files,
    /// <c>ReadInFolder</c> for how <see cref="Pdf.PdfConvert"/> reads a file whose links point at files beside it (HTML's and
    /// Markdown's images), and <c>ParseInFolder</c> for text whose links resolve in a folder, or nowhere when it is null (how
    /// <see cref="Pdf.PageBand"/> reads an HTML band). <c>ReadWithOptions</c> is for a format whose reader takes the load
    /// options; without it, <c>Read</c> gets the file and the options are not used.
    /// </summary>
    internal sealed record Format(
        DocumentFormatKind Kind,
        Reader? Read,
        Func<Document, string, IReadOnlyList<ConversionWarning>>? Save,
        FolderReader? ReadInFolder = null,
        Func<string, string?, Document>? ParseInFolder = null,
        OptionsReader? ReadWithOptions = null)
    {
        /// <summary>
        /// The constructor from before <c>ReadWithOptions</c>, which Egap.Documents.Html and Egap.Documents.Markdown 2.2.0
        /// call; kept so they run on a later Egap.Documents.
        /// </summary>
        public Format(
            DocumentFormatKind Kind,
            Reader? Read,
            Func<Document, string, IReadOnlyList<ConversionWarning>>? Save,
            FolderReader? ReadInFolder,
            Func<string, string?, Document>? ParseInFolder)
            : this(Kind, Read, Save, ReadInFolder, ParseInFolder, null)
        {
        }
    }

    private static readonly ConcurrentDictionary<DocumentFormatKind, Format> Formats = new()
    {
        [DocumentFormatKind.Docx] = new(DocumentFormatKind.Docx, ReadDocx, (document, path) => DocxFormat.Save(document, path)),
        [DocumentFormatKind.Text] = new(DocumentFormatKind.Text, ReadText, (document, path) => TextFormat.Save(document, path)),
        [DocumentFormatKind.Pdf] = new(DocumentFormatKind.Pdf, ReadPdf, SavePdf, ReadWithOptions: ReadPdf),
        [DocumentFormatKind.Rtf] = new(DocumentFormatKind.Rtf, ReadRtf, (document, path) => RtfFormat.Save(document, path)),

        [DocumentFormatKind.Odt] = new(DocumentFormatKind.Odt, ReadOdt, (document, path) => OdtFormat.Save(document, path)),

        // XSL-FO is read, not written; a file's graphics come from its folder.
        [DocumentFormatKind.XslFo] = new(DocumentFormatKind.XslFo, ReadXslFo, null, ReadInFolder: ReadXslFoInFolder),

        // Binary Word files are read, not written.
        [DocumentFormatKind.Doc] = new(DocumentFormatKind.Doc, ReadDoc, null),

        // Word 4 and 5 for the Macintosh are read, not written.
        [DocumentFormatKind.MacWord] = new(DocumentFormatKind.MacWord, ReadMacWord, null, ReadWithOptions: ReadMacWord),

        // Docling JSON holds page layouts, which a document is read from; a document is not written back as one.
        [DocumentFormatKind.DoclingJson] = new(DocumentFormatKind.DoclingJson, ReadDocling, null),
    };

    /// <summary>Adds or replaces a format; registering the same format again changes nothing.</summary>
    public static void Register(Format format)
    {
        Formats[format.Kind] = format;
    }

    /// <summary>Whether a reader or writer for <paramref name="kind"/> is registered.</summary>
    public static bool IsRegistered(DocumentFormatKind kind) => Formats.ContainsKey(kind);

    /// <summary>The reader for <paramref name="kind"/>.</summary>
    /// <exception cref="NotSupportedException">No reader is registered; the message names the package and the call that adds one.</exception>
    public static Reader ReaderFor(DocumentFormatKind kind)
    {
        return Formats.TryGetValue(kind, out Format? format) && format.Read is { } read
            ? read
            : throw new NotSupportedException($"Reading {Name(kind)} {Missing(kind)}");
    }

    /// <summary>The reader for <paramref name="kind"/> that takes load options, or null when it has none.</summary>
    public static OptionsReader? OptionsReaderFor(DocumentFormatKind kind)
    {
        return Formats.TryGetValue(kind, out Format? format) ? format.ReadWithOptions : null;
    }

    /// <summary>The reader for files of <paramref name="kind"/> that link to files beside them, or null when it has none.</summary>
    /// <exception cref="NotSupportedException">The format is not registered; the message names the package and the call that adds it.</exception>
    public static FolderReader? FolderReaderFor(DocumentFormatKind kind)
    {
        return Formats.TryGetValue(kind, out Format? format)
            ? format.ReadInFolder
            : throw new NotSupportedException($"Reading {Name(kind)} {Missing(kind)}");
    }

    /// <summary>The reader for text of <paramref name="kind"/> whose links resolve in a folder.</summary>
    /// <exception cref="NotSupportedException">The format is not registered; the message names the package and the call that adds it.</exception>
    public static Func<string, string?, Document> TextReaderFor(DocumentFormatKind kind)
    {
        return Formats.TryGetValue(kind, out Format? format) && format.ParseInFolder is { } parse
            ? parse
            : throw new NotSupportedException($"Reading {Name(kind)} {Missing(kind)}");
    }

    /// <summary>The writer for <paramref name="kind"/>.</summary>
    /// <exception cref="NotSupportedException">No writer is registered; the message names the package and the call that adds one.</exception>
    public static Func<Document, string, IReadOnlyList<ConversionWarning>> WriterFor(DocumentFormatKind kind)
    {
        return Formats.TryGetValue(kind, out Format? format) && format.Save is { } save
            ? save
            : throw new NotSupportedException($"Writing {Name(kind)} {MissingWriter(kind)}");
    }

    private static Document ReadDocx(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings)
    {
        using MemoryStream stream = new(bytes, writable: false);
        return DocxFormat.Load(stream, out warnings);
    }

    private static Document ReadRtf(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings)
    {
        return RtfFormat.Read(bytes, out warnings, null);
    }

    private static Document ReadXslFo(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings)
    {
        return XslFoFormat.Read(bytes, out warnings, null);
    }

    private static Document ReadXslFoInFolder(string path, string folder)
    {
        return XslFoFormat.Read(File.ReadAllBytes(path), out _, XslFoLoadOptions.InFolder(folder));
    }

    private static Document ReadDoc(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings)
    {
        return Doc.DocReader.Read(bytes, new DocumentLimits(), out warnings);
    }

    private static Document ReadMacWord(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings)
    {
        return Doc.DocReader.ReadMacWord(bytes, new DocumentLimits(), out warnings);
    }

    private static Document ReadMacWord(byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        return Doc.DocReader.ReadMacWord(bytes, options.Limits, out warnings);
    }

    private static Document ReadOdt(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings)
    {
        return OdtFormat.Read(bytes, out warnings, null);
    }

    private static Document ReadText(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings)
    {
        warnings = [];
        using MemoryStream stream = new(bytes, writable: false);
        return TextFormat.Load(stream);
    }

    private static Document ReadPdf(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings)
    {
        return ReadPdf(bytes, new DocumentLoadOptions(), out warnings);
    }

    /// <summary>
    /// A PDF read into a document, stopping between pages when the options' limits carry a cancelled token. What the PDF
    /// reader throws is given as <see cref="Document.Load(string)"/>'s own exceptions.
    /// </summary>
    private static Document ReadPdf(byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        warnings = [];
        try
        {
            using PdfDocument pdf = OpenPdf(bytes, options);
            return PdfToDocument.Convert(pdf, cancellationToken: options.Limits.Cancellation);
        }
        catch (PdfPasswordException e)
        {
            throw new DocumentPasswordException(e.Message, options.Password is not null || options.PasswordCallback is not null);
        }
        catch (PdfLimitException e)
        {
            throw new DocumentLimitException(e.Message);
        }
        catch (PdfException e)
        {
            throw new DocumentException(e.Message, e);
        }
    }

    /// <summary>Opens with the options' password, then with those their callback gives, until one opens it or it gives up.</summary>
    private static PdfDocument OpenPdf(byte[] bytes, DocumentLoadOptions options)
    {
        string? password = options.Password;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return PdfDocument.Open(bytes, new PdfReadOptions { Password = password });
            }
            catch (PdfPasswordException) when (options.PasswordCallback?.Invoke(attempt) is { } next)
            {
                password = next;
            }
        }
    }

    private static IReadOnlyList<ConversionWarning> SavePdf(Document document, string path)
    {
        document.SaveAsPdf(path);
        return [];
    }

    private static Document ReadDocling(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings)
    {
        warnings = [];
        try
        {
            return DoclingJson.ToDocument(Encoding.UTF8.GetString(bytes.AsSpan(bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0)));
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            // Cut off, or a value of the wrong kind or out of range.
            throw new DocumentException("The file is not a DoclingDocument that can be read: " + e.Message, e);
        }
    }

    private static string Name(DocumentFormatKind kind) => kind switch
    {
        DocumentFormatKind.Pdf => "PDF",
        DocumentFormatKind.Docx => "DOCX",
        DocumentFormatKind.Html => "HTML",
        DocumentFormatKind.Markdown => "Markdown",
        DocumentFormatKind.Text => "plain text",
        DocumentFormatKind.DoclingJson => "Docling JSON",
        DocumentFormatKind.Epub => "EPUB",
        DocumentFormatKind.Mhtml => "MHTML",
        DocumentFormatKind.Rtf => "RTF",
        DocumentFormatKind.XslFo => "XSL-FO",
        DocumentFormatKind.Odt => "ODT",
        DocumentFormatKind.Doc => "DOC",
        DocumentFormatKind.MacWord => "Word for the Macintosh",
        DocumentFormatKind.Xlsx => "XLSX",
        DocumentFormatKind.Csv => "CSV",
        DocumentFormatKind.Pptx => "PPTX",
        DocumentFormatKind.Odp => "ODP",
        DocumentFormatKind.Ppt => "PPT",
        DocumentFormatKind.Eml => "e-mail (EML)",
        DocumentFormatKind.Msg => "Outlook message (MSG)",
        _ => "this file",
    };

    private static string Missing(DocumentFormatKind kind) => kind switch
    {
        DocumentFormatKind.Html or DocumentFormatKind.Epub or DocumentFormatKind.Mhtml => "needs the Egap.Documents.Html package: add it and call HtmlFormat.Register() once at startup.",
        DocumentFormatKind.Eml or DocumentFormatKind.Msg => "needs the Egap.Documents.Email package: add it and call EmailFormat.Register() once at startup.",
        DocumentFormatKind.Markdown => "needs the Egap.Documents.Markdown package: add it and call MarkdownFormat.Register() once at startup.",
        DocumentFormatKind.DoclingJson => "is not supported: Docling JSON holds page layouts, which DoclingJson.Write writes from PdfLayoutAnalyzer's.",
        DocumentFormatKind.Xlsx or DocumentFormatKind.Csv => "needs the Egap.Spreadsheets package: add it and call SpreadsheetFormat.Register() once at startup.",
        DocumentFormatKind.Pptx or DocumentFormatKind.Odp or DocumentFormatKind.Ppt => "needs the Egap.Presentations package: add it and call PresentationDocument.Register() once at startup.",
        DocumentFormatKind.Doc => "is not supported: Egap reads binary Word files but writes Word's DOCX; save as .docx.",
        DocumentFormatKind.MacWord => "is not supported: Egap reads Word 4 and 5 for the Macintosh but writes Word's DOCX; save as .docx.",
        _ => "is not supported.",
    };

    private static string MissingWriter(DocumentFormatKind kind) => kind switch
    {
        DocumentFormatKind.Xlsx or DocumentFormatKind.Csv => "from a document is not supported: Workbook.FromTables in the Egap.Spreadsheets package puts its tables on sheets to save.",
        DocumentFormatKind.Pptx or DocumentFormatKind.Odp => "from a document is not supported: build a deck with Egap.Presentations' Presentation instead.",
        DocumentFormatKind.XslFo => "is not supported: Egap reads XSL-FO but does not write it; save as PDF or DOCX.",
        DocumentFormatKind.Eml or DocumentFormatKind.Msg => "is not supported: Egap reads e-mail messages but does not write them.",
        DocumentFormatKind.Ppt => "is not supported: Egap reads PowerPoint 97-2003 decks but writes PPTX; save as .pptx.",
        _ => Missing(kind),
    };
}
