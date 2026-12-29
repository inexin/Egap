using Egap.Documents.Html;

namespace Egap.Documents;

/// <summary>How HTML is read (Phase 6 design Q14 to Q16).</summary>
public sealed class HtmlLoadOptions
{
    /// <summary>The address relative URLs (images, style sheets) are resolved against; none by default.</summary>
    public Uri? BaseUri { get; init; }

    /// <summary>
    /// Fetches what the page links to (images, style sheets and the sheets their <c>@import</c> rules name) by absolute URL,
    /// or returns null to leave it out. The reader fetches nothing by itself and never runs scripts (design Q16); data: URLs
    /// need no resolver. The synchronous methods call this one; the asynchronous ones call it only when
    /// <see cref="ResourceResolverAsync"/> is not set.
    /// </summary>
    public Func<Uri, byte[]?>? ResourceResolver { get; init; }

    /// <summary>
    /// Fetches what the page links to asynchronously, for <see cref="HtmlFormat.LoadAsync(string, HtmlLoadOptions?, CancellationToken)"/>
    /// and <see cref="HtmlFormat.ParseAsync(string, HtmlLoadOptions?, CancellationToken)"/>, which prefer it to
    /// <see cref="ResourceResolver"/> when both are set. It gets an absolute URL and the load's cancellation token and
    /// returns the bytes, or null to leave the resource out. Up to six fetches run at once. The page is read, what it links to
    /// is fetched, and the page is read again with it, for up to three rounds while new addresses turn up (a style sheet's
    /// <c>@import</c>, say). The synchronous methods refuse options with only this resolver set.
    /// </summary>
    public Func<Uri, CancellationToken, ValueTask<byte[]?>>? ResourceResolverAsync { get; init; }

    /// <summary>
    /// The encoding of HTML given as bytes when neither a byte order mark nor a meta charset names one; when null, UTF-8 if the
    /// bytes are valid UTF-8, else windows-1252.
    /// </summary>
    public string? Encoding { get; init; }

    /// <summary>The media the style sheets are applied for: "print" (the default) or "screen".</summary>
    public string Media { get; init; } = "print";

    /// <summary>Style sheets applied as the user's, after the user agent's and before the page's own.</summary>
    public IReadOnlyList<string> UserStyleSheets { get; init; } = [];

    /// <summary>
    /// How far justified paragraphs (<c>text-align: justify</c>) stretch Arabic lines with tatweels when laid out by Egap. CSS
    /// has no kashida value and browsers justify at spaces, so the default, <see cref="KashidaLevel.None"/>, keeps their look.
    /// </summary>
    public KashidaLevel Kashida { get; init; }

    /// <summary>
    /// The limits kept on untrusted pages: the largest page (<see cref="DocumentLimits.MaxPartSize"/>) and how deep elements
    /// are read as structure (<see cref="DocumentLimits.MaxDepth"/>). Content deeper than the element limit or 32 nested
    /// tables is kept as plain text.
    /// </summary>
    public DocumentLimits Limits { get; init; } = new();

    /// <summary>A copy with another synchronous resolver and the load's cancellation token in its limits.</summary>
    internal HtmlLoadOptions With(Func<Uri, byte[]?>? resolver, CancellationToken cancellationToken) => new()
    {
        BaseUri = BaseUri,
        ResourceResolver = resolver,
        ResourceResolverAsync = ResourceResolverAsync,
        Encoding = Encoding,
        Media = Media,
        UserStyleSheets = UserStyleSheets,
        Kashida = Kashida,
        Limits = Limits.WithCancellation(cancellationToken),
    };
}

/// <summary>How the model is written as HTML (Phase 6 design Q16).</summary>
public sealed class HtmlSaveOptions
{
    /// <summary>
    /// Stores a picture and returns the URL the page uses for it (a file beside the page, say); null leaves it to
    /// <see cref="EmbedImages"/>. The page shows the stored file whole: crop it here when <see cref="Picture.Crop"/> asks.
    /// </summary>
    public Func<Picture, string?>? ImageWriter { get; init; }

    /// <summary>Set by the web archive and EPUB writers, whose <see cref="ImageWriter"/> stores cropped pictures cut.</summary>
    internal bool CutsPictures { get; init; }

    /// <summary>Whether pictures no writer stored are embedded as data URLs; on by default.</summary>
    public bool EmbedImages { get; init; } = true;

    /// <summary>Whether the page size, margins and simple headers and footers are written as @page rules; on by default.</summary>
    public bool WritePageSetup { get; init; } = true;

    /// <summary>
    /// How tracked changes are written: as if accepted (<see cref="RevisionView.Final"/>, the default, with a
    /// <see cref="ConversionWarningKind.ChangesAccepted"/> warning), as markup (<see cref="RevisionView.Markup"/>:
    /// inserted text in <c>ins</c>, deleted text in <c>del</c>, both with <c>data-author</c> and <c>datetime</c> and
    /// coloured per author, and text whose formatting changed in a <c>span class="egap-format-change"</c> whose title names
    /// the old formatting), or as if rejected (<see cref="RevisionView.Original"/>).
    /// </summary>
    public RevisionView RevisionView { get; init; }
}

/// <summary>
/// HTML read into the model: parsed by AngleSharp as browsers parse it, styled through Egami.Css's cascade with HTML's
/// default style sheet, and the computed styles mapped onto paragraphs, runs, lists, tables, and flex and grid containers;
/// positioned boxes become floating text boxes.
/// </summary>
public static partial class HtmlFormat
{
    /// <summary>
    /// Lets <see cref="Document.Load(string)"/> read and <see cref="Document.Save(string)"/> write HTML, MHTML and EPUB, and
    /// <see cref="Pdf.PdfConvert.FromFile(string, Pdf.PdfConvertOptions?)"/> convert it and lay out
    /// <see cref="Pdf.PageBand.Html(string)"/> bands. Call it once at startup; calling it again changes nothing.
    /// </summary>
    public static void Register()
    {
        DocumentFormatRegistry.Register(new(
            DocumentFormatKind.Html,
            (byte[] bytes, out IReadOnlyList<ConversionWarning> warnings) => Load(bytes, out warnings),
            (document, path) => Save(document, path),
            (path, folder) => Load(path, InFolder(folder)),
            (html, folder) => Parse(html, InFolder(folder)),
            (byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings) =>
                Load(bytes, out warnings, new HtmlLoadOptions { Limits = options.Limits })));
        DocumentFormatRegistry.Register(new(
            DocumentFormatKind.Mhtml,
            (byte[] bytes, out IReadOnlyList<ConversionWarning> warnings) => MhtmlReader.Read(bytes, 0, bytes.Length, new HtmlLoadOptions(), out warnings),
            (document, path) => SaveMhtml(document, path),
            ReadWithOptions: (byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings) =>
                MhtmlReader.Read(bytes, 0, bytes.Length, new HtmlLoadOptions { Limits = options.Limits }, out warnings)));
        DocumentFormatRegistry.Register(new(
            DocumentFormatKind.Epub,
            (byte[] bytes, out IReadOnlyList<ConversionWarning> warnings) =>
            {
                using MemoryStream stream = new(bytes, writable: false);
                return EpubFormat.Load(stream, out warnings);
            },
            (document, path) => EpubFormat.Save(document, path),
            ReadWithOptions: (byte[] bytes, DocumentLoadOptions options, out IReadOnlyList<ConversionWarning> warnings) =>
            {
                using MemoryStream stream = new(bytes, writable: false);
                return EpubFormat.Load(stream, out warnings, new EpubLoadOptions { Limits = options.Limits });
            }));
    }

    /// <summary>Reads HTML from a string.</summary>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="ParseAsync"/>.</exception>
    public static Document Parse(string html, HtmlLoadOptions? options = null)
    {
        return Parse(html, out _, options, CancellationToken.None);
    }

    /// <summary>Reads HTML from a string, reporting what could only be approximated or was left out.</summary>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="ParseAsync"/>.</exception>
    public static Document Parse(string html, out IReadOnlyList<ConversionWarning> warnings, HtmlLoadOptions? options = null)
    {
        return Parse(html, out warnings, options, CancellationToken.None);
    }

    /// <summary>Reads HTML from a string, checking <paramref name="cancellationToken"/> before each block.</summary>
    /// <param name="html">The page.</param>
    /// <param name="options">How to read; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="ParseAsync"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Parse(string html, HtmlLoadOptions? options, CancellationToken cancellationToken)
    {
        return Parse(html, out _, options, cancellationToken);
    }

    /// <summary>
    /// Reads HTML from a string, reporting what could only be approximated or was left out and checking
    /// <paramref name="cancellationToken"/> before each block.
    /// </summary>
    /// <param name="html">The page.</param>
    /// <param name="warnings">What could only be approximated or was left out.</param>
    /// <param name="options">How to read; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="ParseAsync"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Parse(string html, out IReadOnlyList<ConversionWarning> warnings, HtmlLoadOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(html);
        options = SyncOptions(options, "HtmlFormat.ParseAsync", cancellationToken);
        HtmlDocument dom = ParseDom(html, options);
        return HtmlReader.Read(dom, options, out warnings);
    }

    /// <summary>
    /// Reads HTML from a string, fetching what it links to through <see cref="HtmlLoadOptions.ResourceResolverAsync"/> (or
    /// <see cref="HtmlLoadOptions.ResourceResolver"/> when only that is set). The page is parsed on the calling thread,
    /// checking <paramref name="cancellationToken"/> before each block.
    /// </summary>
    /// <param name="html">The page.</param>
    /// <param name="options">How to read and where its resources come from; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read and the fetches.</param>
    /// <returns>The document.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Task<Document> ParseAsync(string html, HtmlLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(html);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new HtmlLoadOptions();
        return ReadAsync(ParseDom(html, options), options, cancellationToken);
    }

    /// <summary>Reads an HTML file; its encoding is sniffed unless the options name one.</summary>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(string, HtmlLoadOptions?, CancellationToken)"/>.</exception>
    public static Document Load(string path, HtmlLoadOptions? options = null)
    {
        return Load(path, out _, options, CancellationToken.None);
    }

    /// <summary>Reads an HTML file, reporting what could only be approximated or was left out.</summary>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(string, HtmlLoadOptions?, CancellationToken)"/>.</exception>
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings, HtmlLoadOptions? options = null)
    {
        return Load(path, out warnings, options, CancellationToken.None);
    }

    /// <summary>Reads an HTML file, checking <paramref name="cancellationToken"/> before each block.</summary>
    /// <param name="path">The file.</param>
    /// <param name="options">How to read; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(string, HtmlLoadOptions?, CancellationToken)"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(string path, HtmlLoadOptions? options, CancellationToken cancellationToken)
    {
        return Load(path, out _, options, cancellationToken);
    }

    /// <summary>
    /// Reads an HTML file, reporting what could only be approximated or was left out and checking
    /// <paramref name="cancellationToken"/> before each block.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="warnings">What could only be approximated or was left out.</param>
    /// <param name="options">How to read; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(string, HtmlLoadOptions?, CancellationToken)"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings, HtmlLoadOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        options = SyncOptions(options, "HtmlFormat.LoadAsync", cancellationToken);
        Document document = Read(File.ReadAllBytes(path), out warnings, options);
        document.FileName = path;
        return document;
    }

    /// <summary>
    /// Reads an HTML file, its bytes read asynchronously and what it links to fetched through
    /// <see cref="HtmlLoadOptions.ResourceResolverAsync"/> (or <see cref="HtmlLoadOptions.ResourceResolver"/> when only that is
    /// set). The page is parsed on the calling thread, checking <paramref name="cancellationToken"/> before each block.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="options">How to read and where its resources come from; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read and the fetches.</param>
    /// <returns>The document.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<Document> LoadAsync(string path, HtmlLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new HtmlLoadOptions();
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        Document document = await ReadAsync(ParseDom(bytes, options), options, cancellationToken).ConfigureAwait(false);
        document.FileName = path;
        return document;
    }

    /// <summary>Reads HTML from a stream; its encoding is sniffed unless the options name one.</summary>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(Stream, HtmlLoadOptions?, CancellationToken)"/>.</exception>
    public static Document Load(Stream stream, HtmlLoadOptions? options = null)
    {
        return Load(stream, out _, options, CancellationToken.None);
    }

    /// <summary>Reads HTML from a stream, reporting what could only be approximated or was left out.</summary>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(Stream, HtmlLoadOptions?, CancellationToken)"/>.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings, HtmlLoadOptions? options = null)
    {
        return Load(stream, out warnings, options, CancellationToken.None);
    }

    /// <summary>Reads HTML from a stream, checking <paramref name="cancellationToken"/> before each block.</summary>
    /// <param name="stream">The page.</param>
    /// <param name="options">How to read; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(Stream, HtmlLoadOptions?, CancellationToken)"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(Stream stream, HtmlLoadOptions? options, CancellationToken cancellationToken)
    {
        return Load(stream, out _, options, cancellationToken);
    }

    /// <summary>
    /// Reads HTML from a stream, reporting what could only be approximated or was left out and checking
    /// <paramref name="cancellationToken"/> before each block.
    /// </summary>
    /// <param name="stream">The page.</param>
    /// <param name="warnings">What could only be approximated or was left out.</param>
    /// <param name="options">How to read; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(Stream, HtmlLoadOptions?, CancellationToken)"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings, HtmlLoadOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options = SyncOptions(options, "HtmlFormat.LoadAsync", cancellationToken);
        using MemoryStream bytes = new();
        stream.CopyTo(bytes);
        return Read(bytes.ToArray(), out warnings, options);
    }

    /// <summary>
    /// Reads HTML from a stream, read asynchronously, fetching what it links to through
    /// <see cref="HtmlLoadOptions.ResourceResolverAsync"/> (or <see cref="HtmlLoadOptions.ResourceResolver"/> when only that is
    /// set). The page is parsed on the calling thread, checking <paramref name="cancellationToken"/> before each block.
    /// </summary>
    /// <param name="stream">The page.</param>
    /// <param name="options">How to read and where its resources come from; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read and the fetches.</param>
    /// <returns>The document.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<Document> LoadAsync(Stream stream, HtmlLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new HtmlLoadOptions();
        using MemoryStream bytes = new();
        await stream.CopyToAsync(bytes, cancellationToken).ConfigureAwait(false);
        return await ReadAsync(ParseDom(bytes.ToArray(), options), options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Saves the document as an HTML file (UTF-8), returning what HTML could not hold.</summary>
    public static IReadOnlyList<ConversionWarning> Save(Document document, string path, HtmlSaveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        File.WriteAllText(path, document.ToHtml(out IReadOnlyList<ConversionWarning> warnings, options), new System.Text.UTF8Encoding(false));
        return warnings;
    }

    /// <summary>Writes the document as HTML (UTF-8) to a stream, returning what HTML could not hold.</summary>
    public static IReadOnlyList<ConversionWarning> Save(Document document, Stream stream, HtmlSaveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(document.ToHtml(out IReadOnlyList<ConversionWarning> warnings, options));
        stream.Write(bytes);
        return warnings;
    }

    /// <summary>Reads HTML bytes, reporting what could only be approximated or was left out.</summary>
    /// <exception cref="ArgumentException">The options set only <see cref="HtmlLoadOptions.ResourceResolverAsync"/>: use <see cref="LoadAsync(Stream, HtmlLoadOptions?, CancellationToken)"/>.</exception>
    public static Document Load(ReadOnlySpan<byte> html, out IReadOnlyList<ConversionWarning> warnings, HtmlLoadOptions? options = null)
    {
        options = SyncOptions(options, "HtmlFormat.LoadAsync", CancellationToken.None);
        return Read(html, out warnings, options);
    }

    private static Document Read(ReadOnlySpan<byte> html, out IReadOnlyList<ConversionWarning> warnings, HtmlLoadOptions options)
    {
        HtmlDocument dom = ParseDom(html, options);
        return HtmlReader.Read(dom, options, out warnings);
    }

    /// <summary>The page parsed, once it is known to be within the limits.</summary>
    private static HtmlDocument ParseDom(string html, HtmlLoadOptions options)
    {
        if ((long)html.Length * 2 > options.Limits.MaxPartSize)
        {
            throw new DocumentLimitException($"The page is larger than the limit of {options.Limits.MaxPartSize} bytes.");
        }

        return HtmlParsing.Parse(html);
    }

    /// <summary>The page's bytes parsed, once they are known to be within the limits.</summary>
    private static HtmlDocument ParseDom(ReadOnlySpan<byte> html, HtmlLoadOptions options)
    {
        if (html.Length > options.Limits.MaxPartSize)
        {
            throw new DocumentLimitException($"The page is larger than the limit of {options.Limits.MaxPartSize} bytes.");
        }

        return HtmlParsing.Parse(html, options.Encoding);
    }

    /// <summary>
    /// The options a synchronous load reads with: the defaults when null, refused when they have only an asynchronous
    /// resolver, and with the token in their limits when it can be cancelled.
    /// </summary>
    private static HtmlLoadOptions SyncOptions(HtmlLoadOptions? options, string asyncMethod, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new HtmlLoadOptions();
        ResourceRounds.ThrowIfOnlyAsync(options.ResourceResolver is not null, options.ResourceResolverAsync is not null, asyncMethod);
        return cancellationToken.CanBeCanceled ? options.With(options.ResourceResolver, cancellationToken) : options;
    }

    /// <summary>
    /// Reads a parsed page for an asynchronous load: through rounds of fetches when the options have an asynchronous
    /// resolver, else at once with the synchronous one.
    /// </summary>
    internal static async Task<Document> ReadAsync(HtmlDocument dom, HtmlLoadOptions options, CancellationToken cancellationToken)
    {
        if (options.ResourceResolverAsync is not { } resolver)
        {
            return HtmlReader.Read(dom, options.With(options.ResourceResolver, cancellationToken), out _);
        }

        return await ResourceRounds.ReadAsync(resolver, fetch => HtmlReader.Read(dom, options.With(fetch, cancellationToken), out _), cancellationToken)
            .ConfigureAwait(false);
    }
}
