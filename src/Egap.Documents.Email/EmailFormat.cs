using Egap.Documents.Email;
using Egap.Documents.Email.Msg;

namespace Egap.Documents;

/// <summary>
/// E-mail messages: EML files (RFC 5322 with MIME, as Outlook, Thunderbird and most mail programs save them), Apple Mail's
/// EMLX files and Outlook's MSG files (mail, calendar items and meeting messages), read into an <see cref="EmailMessage"/> or
/// into a document laid out as a mail reader prints the message, a header block over the body.
/// </summary>
public static partial class EmailFormat
{
    /// <summary>
    /// Lets <see cref="Document.Load(string)"/> read and <see cref="Document.Identify(Stream, string?)"/>-based tools such as
    /// <see cref="Pdf.PdfConvert.FromFile(string, Pdf.PdfConvertOptions?)"/> convert .eml, .emlx and .msg files. Also registers
    /// HTML, MHTML and EPUB, as <see cref="HtmlFormat.Register"/> does. Call it once at startup; calling it again changes
    /// nothing.
    /// </summary>
    public static void Register()
    {
        HtmlFormat.Register();
        DocumentFormatRegistry.Register(new(
            DocumentFormatKind.Eml,
            (byte[] bytes, out IReadOnlyList<ConversionWarning> warnings) => Read(bytes, 0, bytes.Length, new EmailLoadOptions(), out warnings),
            null,
            ReadWithOptions: (byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings) =>
                Read(bytes, 0, bytes.Length, new EmailLoadOptions { Limits = options.Limits }, out warnings)));
        DocumentFormatRegistry.Register(new(
            DocumentFormatKind.Msg,
            (byte[] bytes, out IReadOnlyList<ConversionWarning> warnings) => Read(bytes, 0, bytes.Length, new EmailLoadOptions(), out warnings),
            null,
            ReadWithOptions: (byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings) =>
                Read(bytes, 0, bytes.Length, new EmailLoadOptions { Limits = options.Limits }, out warnings)));
    }

    /// <summary>Reads an EML, EMLX or MSG file as a document: the header block, then the body.</summary>
    /// <exception cref="DocumentException">The file is not an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static Document Load(string path, EmailLoadOptions? options = null) => Load(path, out _, options);

    /// <summary>Reads an EML, EMLX or MSG file as a document, reporting what the body could only approximate or left out.</summary>
    /// <exception cref="DocumentException">The file is not an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] bytes = File.ReadAllBytes(path);
        Document document = Read(bytes, 0, bytes.Length, options ?? new EmailLoadOptions(), out warnings);
        document.FileName = path;
        return document;
    }

    /// <summary>Reads an EML, EMLX or MSG message from a stream as a document, leaving the stream open.</summary>
    /// <exception cref="DocumentException">The stream does not hold an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static Document Load(Stream stream, EmailLoadOptions? options = null) => Load(stream, out _, options);

    /// <summary>Reads an EML, EMLX or MSG message from a stream as a document, reporting what the body could only approximate or left out.</summary>
    /// <exception cref="DocumentException">The stream does not hold an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options = null)
    {
        (byte[] bytes, int count) = ReadAll(stream);
        return Read(bytes, 0, count, options ?? new EmailLoadOptions(), out warnings);
    }

    /// <summary>Reads the bytes of an EML, EMLX or MSG message as a document, reporting what the body could only approximate or left out.</summary>
    /// <exception cref="DocumentException">The bytes are not an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static Document Load(ReadOnlySpan<byte> message, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options = null)
    {
        // The parsed message reads its parts from the bytes, which a span cannot hand it.
        byte[] bytes = message.ToArray();
        return Read(bytes, 0, bytes.Length, options ?? new EmailLoadOptions(), out warnings);
    }

    /// <summary>Reads an EML, EMLX or MSG file as a message: its fields, body and attachments, without laying it out.</summary>
    /// <exception cref="DocumentException">The file is not an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static EmailMessage ReadMessage(string path, EmailLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] bytes = File.ReadAllBytes(path);
        return Message(bytes, 0, bytes.Length, (options ?? new EmailLoadOptions()).Limits);
    }

    /// <summary>Reads an EML, EMLX or MSG message from a stream as a message, leaving the stream open.</summary>
    /// <exception cref="DocumentException">The stream does not hold an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static EmailMessage ReadMessage(Stream stream, EmailLoadOptions? options = null)
    {
        (byte[] bytes, int count) = ReadAll(stream);
        return Message(bytes, 0, count, (options ?? new EmailLoadOptions()).Limits);
    }

    /// <summary>Reads the bytes of an EML, EMLX or MSG message as a message.</summary>
    /// <exception cref="DocumentException">The bytes are not an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static EmailMessage ReadMessage(ReadOnlySpan<byte> message, EmailLoadOptions? options = null)
    {
        byte[] bytes = message.ToArray();
        return Message(bytes, 0, bytes.Length, (options ?? new EmailLoadOptions()).Limits);
    }

    /// <summary>
    /// Lays out a message as a document: the header block (unless <see cref="EmailLoadOptions.IncludeHeader"/> is off), then
    /// the body, reporting what the body could only approximate or left out.
    /// </summary>
    public static Document ToDocument(EmailMessage message, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        return EmailDocument.Build(message, options ?? new EmailLoadOptions(), out warnings);
    }

    /// <summary>Lays out a message as a document: the header block, then the body.</summary>
    public static Document ToDocument(EmailMessage message, EmailLoadOptions? options = null) => ToDocument(message, out _, options);

    private static Document Read(byte[] bytes, int offset, int count, EmailLoadOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        EmailMessage message = Message(bytes, offset, count, options.Limits);
        return EmailDocument.Build(message, options, out warnings);
    }

    /// <summary>An MSG file (a compound file) or an EML or EMLX message, told apart by the compound file's signature.</summary>
    private static EmailMessage Message(byte[] bytes, int offset, int count, DocumentLimits limits) =>
        Office.CompoundFile.IsCompoundFile(bytes.AsSpan(offset, count))
            ? MsgReader.Read(bytes, offset, count, limits)
            : EmailReader.Read(bytes, offset, count, limits);

    private static (byte[] Bytes, int Count) ReadAll(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        MemoryStream copy = new();
        stream.CopyTo(copy);
        return (copy.GetBuffer(), (int)copy.Length);
    }
}
