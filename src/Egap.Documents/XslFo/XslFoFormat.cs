using System.Text;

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
    /// <see cref="ConversionWarningKind.ResourceNotLoaded"/> warning.
    /// </summary>
    public Func<Uri, byte[]?>? ResourceResolver { get; init; }

    /// <summary>
    /// The resolution, in dots per inch, that a <c>px</c> length, a bitmap's pixels and an SVG drawing's user units are
    /// measured at; 72 by default, so a pixel is a point, as XSL formatters commonly take it.
    /// </summary>
    public double SourceResolution { get; init; } = 72;

    /// <summary>
    /// The limits on the file: <see cref="DocumentLimits.MaxPartSize"/> caps the file and each image, and
    /// <see cref="DocumentLimits.MaxDepth"/> caps how deep elements nest.
    /// </summary>
    public DocumentLimits Limits { get; init; } = new();

    /// <summary>A copy with the load's cancellation token in its limits.</summary>
    internal XslFoLoadOptions WithCancellation(CancellationToken cancellationToken) => !cancellationToken.CanBeCanceled ? this : new()
    {
        BaseUri = BaseUri,
        ResourceResolver = ResourceResolver,
        SourceResolution = SourceResolution,
        Limits = Limits.WithCancellation(cancellationToken),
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
        options ??= XslFoLoadOptions.InFolder(Path.GetDirectoryName(Path.GetFullPath(path))!);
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
        return FoReader.Read(bytes, options ?? new XslFoLoadOptions(), out warnings);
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
