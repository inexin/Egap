using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;

using Egap.Documents.XslFo;

namespace Egap.Documents;

/// <summary>How <see cref="XslFoFormat"/> reads a file.</summary>
public sealed class XslFoLoadOptions
{
    /// <summary>The address relative image addresses (<c>fo:external-graphic</c>'s <c>src</c>) are resolved against; none by default.</summary>
    public Uri? BaseUri { get; init; }

    /// <summary>
    /// Fetches an image the file names, by absolute address, or returns null to leave it out. The reader fetches nothing by
    /// itself: without a resolver only <c>data:</c> addresses are read, and other images are left out with a
    /// <see cref="ConversionWarningKind.ResourceNotLoaded"/> warning. Loading a file by its path without a resolver reads
    /// images from the file's folder.
    /// </summary>
    public Func<Uri, byte[]?>? ResourceResolver { get; init; }

    /// <summary>
    /// The resolution, in dots per inch, that a <c>px</c> length, a bitmap's pixels and an SVG drawing's user units are
    /// measured at; 72 by default, so a pixel is a point, as XSL formatters commonly take it.
    /// </summary>
    public double SourceResolution { get; init; } = 72;

    /// <summary>
    /// The limits on the file: <see cref="DocumentLimits.MaxPartSize"/> caps the file and each image, and
    /// <see cref="DocumentLimits.MaxDepth"/> caps how deep elements nest, in XSL-FO and in XML for a style sheet. The reader
    /// also has fixed limits on how deep property expressions nest and on the columns and spanned cells of tables.
    /// </summary>
    public DocumentLimits Limits { get; init; } = new();

    /// <summary>
    /// An XSLT 1.0 style sheet that turns the file, XML of any vocabulary, into XSL-FO before it is read; null to read the
    /// file as XSL-FO (or by its <c>xml-stylesheet</c> instruction, with <see cref="ApplyStylesheetInstruction"/>).
    /// </summary>
    public XslFoStylesheet? Stylesheet { get; init; }

    /// <summary>The values of the style sheet's top-level parameters (<c>xsl:param</c>), by name, as strings; none by default.</summary>
    public IReadOnlyDictionary<string, string>? StylesheetParameters { get; init; }

    /// <summary>
    /// Whether XML that is not XSL-FO and has no <see cref="Stylesheet"/> is transformed by the style sheet its
    /// <c>&lt;?xml-stylesheet type="text/xsl" href="..."?&gt;</c> instruction names, fetched (with its includes and imports)
    /// through <see cref="ResourceResolver"/> relative to <see cref="BaseUri"/>. A file that names itself as its style sheet is
    /// refused. Off by default.
    /// </summary>
    public bool ApplyStylesheetInstruction { get; init; }

    /// <summary>A copy with the load's cancellation token in its limits.</summary>
    internal XslFoLoadOptions WithCancellation(CancellationToken cancellationToken) => !cancellationToken.CanBeCanceled ? this : With(Limits.WithCancellation(cancellationToken));

    /// <summary>A copy that reads from <paramref name="folder"/>, for options that give no resolver of their own.</summary>
    internal XslFoLoadOptions WithFolder(string folder)
    {
        XslFoLoadOptions inFolder = InFolder(folder);
        return new()
        {
            BaseUri = BaseUri ?? inFolder.BaseUri,
            ResourceResolver = inFolder.ResourceResolver,
            SourceResolution = SourceResolution,
            Limits = Limits,
            Stylesheet = Stylesheet,
            StylesheetParameters = StylesheetParameters,
            ApplyStylesheetInstruction = ApplyStylesheetInstruction,
        };
    }

    /// <summary>A copy with other limits.</summary>
    internal XslFoLoadOptions With(DocumentLimits limits) => new()
    {
        BaseUri = BaseUri,
        ResourceResolver = ResourceResolver,
        SourceResolution = SourceResolution,
        Limits = limits,
        Stylesheet = Stylesheet,
        StylesheetParameters = StylesheetParameters,
        ApplyStylesheetInstruction = ApplyStylesheetInstruction,
    };

    /// <summary>Options whose images come from <paramref name="folder"/> and nothing outside it.</summary>
    internal static XslFoLoadOptions InFolder(string folder, DocumentLimits? limits = null)
    {
        string root = Path.GetFullPath(folder);
        return new XslFoLoadOptions
        {
            BaseUri = new Uri(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar),
            ResourceResolver = uri => uri.IsFile ? Pdf.PdfConvert.ReadInside(root, uri.LocalPath) : null,
            Limits = limits ?? new DocumentLimits(),
        };
    }
}

/// <summary>
/// XSL-FO, the formatting objects of XSL 1.1 that XSLT style sheets turn XML into for printing, read into the model and laid
/// out by Egap's one layout engine: page masters become sections with their page size, margins, columns, headers and
/// footers, and blocks, inlines, lists, tables, footnotes, floats, leaders, graphics, links, bookmarks and page number
/// citations become paragraphs, runs, tables, notes, pictures, hyperlinks, an outline and PAGE and PAGEREF fields. What the
/// model cannot hold is approximated or left out, with a warning for each kind. Egap reads XSL-FO and does not write it.
/// </summary>
public static class XslFoFormat
{
    /// <summary>Reads the XSL-FO file at <paramref name="path"/>; its images come from the file's own folder.</summary>
    /// <exception cref="DocumentException">The file is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The file is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    public static Document Load(string path, XslFoLoadOptions? options = null)
    {
        return Load(path, out _, options);
    }

    /// <summary>Reads the XSL-FO file at <paramref name="path"/>, reporting what could not be read as it was; its images come from the file's own folder unless the options give a resolver.</summary>
    /// <exception cref="DocumentException">The file is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The file is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings, XslFoLoadOptions? options = null)
    {
        return Load(path, out warnings, options, CancellationToken.None);
    }

    /// <summary>Reads XSL-FO from <paramref name="stream"/>, which is left open.</summary>
    /// <exception cref="DocumentException">The stream is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The file is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    public static Document Load(Stream stream, XslFoLoadOptions? options = null)
    {
        return Load(stream, out _, options);
    }

    /// <summary>Reads XSL-FO from <paramref name="stream"/>, which is left open, reporting what could not be read as it was.</summary>
    /// <exception cref="DocumentException">The stream is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The file is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings, XslFoLoadOptions? options = null)
    {
        return Load(stream, out warnings, options, CancellationToken.None);
    }

    /// <summary>Reads an XSL-FO file, checking <paramref name="cancellationToken"/> as it goes.</summary>
    /// <param name="path">The file.</param>
    /// <param name="options">How to read; the defaults (images from the file's folder) when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The file is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The file is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(string path, XslFoLoadOptions? options, CancellationToken cancellationToken)
    {
        return Load(path, out _, options, cancellationToken);
    }

    /// <summary>Reads an XSL-FO file, reporting what could not be read as it was and checking <paramref name="cancellationToken"/> as it goes.</summary>
    /// <param name="path">The file.</param>
    /// <param name="warnings">What could not be read as it was.</param>
    /// <param name="options">How to read; the defaults (images from the file's folder) when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The file is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The file is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(string path, out IReadOnlyList<ConversionWarning> warnings, XslFoLoadOptions? options, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        cancellationToken.ThrowIfCancellationRequested();
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        options = options is null ? XslFoLoadOptions.InFolder(folder)
            : options.ResourceResolver is null ? options.WithFolder(folder)
            : options;
        Document document = Read(File.ReadAllBytes(path), out warnings, options.WithCancellation(cancellationToken));
        document.FileName = path;
        return document;
    }

    /// <summary>Reads XSL-FO from a stream, which is left open, checking <paramref name="cancellationToken"/> as it goes.</summary>
    /// <param name="stream">The file.</param>
    /// <param name="options">How to read; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The stream is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The file is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(Stream stream, XslFoLoadOptions? options, CancellationToken cancellationToken)
    {
        return Load(stream, out _, options, cancellationToken);
    }

    /// <summary>Reads XSL-FO from a stream, which is left open, reporting what could not be read as it was and checking <paramref name="cancellationToken"/> as it goes.</summary>
    /// <param name="stream">The file.</param>
    /// <param name="warnings">What could not be read as it was.</param>
    /// <param name="options">How to read; the defaults when null.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The document.</returns>
    /// <exception cref="DocumentException">The stream is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The file is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static Document Load(Stream stream, out IReadOnlyList<ConversionWarning> warnings, XslFoLoadOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return Read(copy.ToArray(), out warnings, (options ?? new XslFoLoadOptions()).WithCancellation(cancellationToken));
    }

    /// <summary>Reads XSL-FO from a string, such as an XSLT transformation's output.</summary>
    /// <exception cref="DocumentException">The text is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The text is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    public static Document Parse(string xslFo, XslFoLoadOptions? options = null)
    {
        return Parse(xslFo, out _, options);
    }

    /// <summary>Reads XSL-FO from a string, reporting what could not be read as it was.</summary>
    /// <exception cref="DocumentException">The text is not XSL-FO.</exception>
    /// <exception cref="DocumentLimitException">The text is past one of <see cref="XslFoLoadOptions.Limits"/>.</exception>
    public static Document Parse(string xslFo, out IReadOnlyList<ConversionWarning> warnings, XslFoLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xslFo);

        // The string is text already: an encoding its declaration names does not apply.
        return Read(Encoding.UTF8.GetBytes(StripEncoding(xslFo)), out warnings, options ?? new XslFoLoadOptions());
    }

    /// <summary>Reads XSL-FO from bytes, for <see cref="Document.Load(string)"/>.</summary>
    internal static Document Read(byte[] bytes, out IReadOnlyList<ConversionWarning> warnings, XslFoLoadOptions? options)
    {
        options ??= new XslFoLoadOptions();
        if (options.Stylesheet is { } stylesheet)
        {
            bytes = stylesheet.Transform(bytes, options.StylesheetParameters, options.Limits);
        }
        else if (options.ApplyStylesheetInstruction && StylesheetInstruction(bytes) is { } href)
        {
            if (!RuntimeFeature.IsDynamicCodeSupported)
            {
                throw new NotSupportedException("The file names an XSLT style sheet, which needs dynamic code; native AOT builds cannot run it.");
            }

            bytes = FromInstruction(href, bytes, options).Transform(bytes, options.StylesheetParameters, options.Limits);
        }

        return FoReader.Read(bytes, options, out warnings);
    }

    /// <summary>
    /// The address the file's <c>xml-stylesheet</c> instruction names for an XSLT style sheet, when its root is not
    /// <c>fo:root</c>; null otherwise. Only the prolog is read.
    /// </summary>
    internal static string? StylesheetInstruction(byte[] bytes)
    {
        XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreComments = true, MaxCharactersFromEntities = 1024 };
        string? href = null;
        try
        {
            using XmlReader reader = XmlReader.Create(new MemoryStream(bytes, writable: false), settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    return reader.NamespaceURI == "http://www.w3.org/1999/XSL/Format" ? null : href;
                }

                if (reader.NodeType == XmlNodeType.ProcessingInstruction && reader.Name == "xml-stylesheet" && href is null)
                {
                    href = PseudoAttribute(reader.Value, "href") is { Length: > 0 } address
                        && PseudoAttribute(reader.Value, "type") is null or "text/xsl" or "application/xslt+xml" or "application/xml" or "text/xml"
                        ? address : null;
                }
            }
        }
        catch (XmlException)
        {
            return null;
        }

        return null;
    }

    /// <summary>A pseudo-attribute of a processing instruction, such as <c>href="style.xsl"</c>; null when it has none.</summary>
    private static string? PseudoAttribute(string data, string name)
    {
        int at = 0;
        while ((at = data.IndexOf(name, at, StringComparison.Ordinal)) >= 0)
        {
            int i = at + name.Length;
            bool starts = at == 0 || char.IsWhiteSpace(data[at - 1]);
            while (i < data.Length && char.IsWhiteSpace(data[i]))
            {
                i++;
            }

            if (starts && i < data.Length && data[i] == '=')
            {
                i++;
                while (i < data.Length && char.IsWhiteSpace(data[i]))
                {
                    i++;
                }

                if (i < data.Length && data[i] is '"' or '\'')
                {
                    int end = data.IndexOf(data[i], i + 1);
                    return end < 0 ? null : System.Net.WebUtility.HtmlDecode(data[(i + 1)..end]);
                }
            }

            at += name.Length;
        }

        return null;
    }

    /// <summary>The style sheet an <c>xml-stylesheet</c> instruction names, fetched and compiled through the options' resolver.</summary>
    [RequiresDynamicCode(XslFoStylesheet.DynamicCode)]
    private static XslFoStylesheet FromInstruction(string href, byte[] file, XslFoLoadOptions options)
    {
        Uri? address = options.BaseUri is { } baseUri ? (Uri.TryCreate(baseUri, href, out Uri? joined) ? joined : null) : Uri.TryCreate(href, UriKind.Absolute, out Uri? absolute) ? absolute : null;
        if (address is null || options.ResourceResolver is not { } fetch || fetch(address) is not { } bytes)
        {
            throw new DocumentException($"The style sheet the file names ({href}) could not be read.");
        }

        if (bytes.AsSpan().SequenceEqual(file))
        {
            // Such a file is data and program at once: running it is left to a caller who passes it as the style sheet.
            throw new DocumentException($"The file names itself ({href}) as its style sheet.");
        }

        return XslFoStylesheet.Compile(bytes, address, XslFoStylesheet.ResolverFor(fetch));
    }

    /// <summary>The text with its XML declaration's encoding left out, as the text is read as UTF-8.</summary>
    private static string StripEncoding(string text)
    {
        if (!text.StartsWith("<?xml", StringComparison.Ordinal))
        {
            return text;
        }

        int end = text.IndexOf("?>", StringComparison.Ordinal);
        return end < 0 ? text : text[(end + 2)..];
    }
}
