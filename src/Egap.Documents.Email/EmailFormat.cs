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
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options = null) =>
        Load(path, out warnings, options, CancellationToken.None);

    /// <summary>
    /// Reads an EML, EMLX or MSG file as a document, checking <paramref name="cancellationToken"/> before each block of the
    /// body and each attachment drawn.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="options">How to lay the message out; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The file is not an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    /// <exception cref="ArgumentException">The options set only <see cref="EmailLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(string, EmailLoadOptions?, CancellationToken)"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(string path, EmailLoadOptions? options, CancellationToken cancellationToken) => Load(path, out _, options, cancellationToken);

    /// <summary>
    /// Reads an EML, EMLX or MSG file as a document, reporting what the body could only approximate or left out and checking
    /// <paramref name="cancellationToken"/> before each block of the body and each attachment drawn.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="warnings">What the body could only approximate or left out.</param>
    /// <param name="options">How to lay the message out; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The file is not an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    /// <exception cref="ArgumentException">The options set only <see cref="EmailLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(string, EmailLoadOptions?, CancellationToken)"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        options = SyncOptions(options, cancellationToken);
        byte[] bytes = File.ReadAllBytes(path);
        Document document = Read(bytes, 0, bytes.Length, options, out warnings);
        document.FileName = path;
        return document;
    }

    /// <summary>
    /// Reads an EML, EMLX or MSG file as a document, its bytes read asynchronously and what the HTML body links to outside the
    /// message fetched through <see cref="EmailLoadOptions.ResourceResolverAsync"/> (or
    /// <see cref="EmailLoadOptions.ResourceResolver"/> when only that is set). The message is parsed and laid out on the
    /// calling thread, checking <paramref name="cancellationToken"/> before each block of the body and each attachment drawn.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="options">How to lay the message out and where outside resources come from; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read and the fetches.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The file is not an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<Document> LoadAsync(string path, EmailLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        Document document = await ReadAsync(bytes, bytes.Length, options ?? new EmailLoadOptions(), cancellationToken).ConfigureAwait(false);
        document.FileName = path;
        return document;
    }

    /// <summary>
    /// Reads an EML, EMLX or MSG message from a stream as a document, leaving the stream open: the stream is read
    /// asynchronously, and what the body links to fetched as <see cref="LoadAsync(string, EmailLoadOptions?, CancellationToken)"/>
    /// fetches it.
    /// </summary>
    /// <param name="stream">The message.</param>
    /// <param name="options">How to lay the message out and where outside resources come from; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read and the fetches.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The stream does not hold an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<Document> LoadAsync(Stream stream, EmailLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        MemoryStream copy = new();
        await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
        return await ReadAsync(copy.GetBuffer(), (int)copy.Length, options ?? new EmailLoadOptions(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads an EML, EMLX or MSG message from a stream as a document, leaving the stream open.</summary>
    /// <exception cref="DocumentException">The stream does not hold an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static Document Load(Stream stream, EmailLoadOptions? options = null) => Load(stream, out _, options);

    /// <summary>Reads an EML, EMLX or MSG message from a stream as a document, reporting what the body could only approximate or left out.</summary>
    /// <exception cref="DocumentException">The stream does not hold an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options = null) =>
        Load(stream, out warnings, options, CancellationToken.None);

    /// <summary>
    /// Reads an EML, EMLX or MSG message from a stream as a document, leaving the stream open, checking
    /// <paramref name="cancellationToken"/> before each block of the body and each attachment drawn.
    /// </summary>
    /// <param name="stream">The message.</param>
    /// <param name="options">How to lay the message out; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The stream does not hold an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    /// <exception cref="ArgumentException">The options set only <see cref="EmailLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(Stream, EmailLoadOptions?, CancellationToken)"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(Stream stream, EmailLoadOptions? options, CancellationToken cancellationToken) => Load(stream, out _, options, cancellationToken);

    /// <summary>
    /// Reads an EML, EMLX or MSG message from a stream as a document, leaving the stream open, reporting what the body could
    /// only approximate or left out and checking <paramref name="cancellationToken"/> before each block of the body and each
    /// attachment drawn.
    /// </summary>
    /// <param name="stream">The message.</param>
    /// <param name="warnings">What the body could only approximate or left out.</param>
    /// <param name="options">How to lay the message out; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The stream does not hold an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    /// <exception cref="ArgumentException">The options set only <see cref="EmailLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(Stream, EmailLoadOptions?, CancellationToken)"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options, CancellationToken cancellationToken)
    {
        options = SyncOptions(options, cancellationToken);
        (byte[] bytes, int count) = ReadAll(stream);
        return Read(bytes, 0, count, options, out warnings);
    }

    /// <summary>Reads the bytes of an EML, EMLX or MSG message as a document, reporting what the body could only approximate or left out.</summary>
    /// <exception cref="DocumentException">The bytes are not an e-mail message.</exception>
    /// <exception cref="DocumentLimitException">The message is past a limit of <see cref="EmailLoadOptions.Limits"/>.</exception>
    public static Document Load(ReadOnlySpan<byte> message, out IReadOnlyList<ConversionWarning> warnings, EmailLoadOptions? options = null)
    {
        // The parsed message reads its parts from the bytes, which a span cannot hand it.
        byte[] bytes = message.ToArray();
        return Read(bytes, 0, bytes.Length, SyncOptions(options, CancellationToken.None), out warnings);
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
        return EmailDocument.Build(message, SyncOptions(options, CancellationToken.None), out warnings);
    }

    /// <summary>Lays out a message as a document: the header block, then the body.</summary>
    public static Document ToDocument(EmailMessage message, EmailLoadOptions? options = null) => ToDocument(message, out _, options);

    private static Document Read(byte[] bytes, int offset, int count, EmailLoadOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        EmailMessage message = Message(bytes, offset, count, options.Limits);
        return EmailDocument.Build(message, options, out warnings);
    }

    /// <summary>
    /// The options a synchronous load reads with: the defaults when null, refused when they have only an asynchronous
    /// resolver, and with the token in their limits when it can be cancelled.
    /// </summary>
    private static EmailLoadOptions SyncOptions(EmailLoadOptions? options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new EmailLoadOptions();
        ResourceRounds.ThrowIfOnlyAsync(options.ResourceResolver is not null, options.ResourceResolverAsync is not null, "EmailFormat.LoadAsync");
        return cancellationToken.CanBeCanceled ? options.With(options.ResourceResolver, cancellationToken) : options;
    }

    /// <summary>
    /// A message's bytes read for an asynchronous load: parsed once, then laid out through rounds of fetches when the options
    /// have an asynchronous resolver.
    /// </summary>
    private static async Task<Document> ReadAsync(byte[] bytes, int count, EmailLoadOptions options, CancellationToken cancellationToken)
    {
        EmailLoadOptions read = options.With(options.ResourceResolver, cancellationToken);
        EmailMessage message = Message(bytes, 0, count, read.Limits);
        return options.ResourceResolverAsync is { } resolver
            ? await ResourceRounds.ReadAsync(resolver, fetch => EmailDocument.Build(message, options.With(fetch, cancellationToken), out _), cancellationToken)
                .ConfigureAwait(false)
            : EmailDocument.Build(message, read, out _);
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
