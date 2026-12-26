using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Xml;
using System.Xml.Xsl;

namespace Egap.Documents;

/// <summary>
/// An XSLT 1.0 style sheet that turns XML into XSL-FO, compiled once by .NET's <see cref="XslCompiledTransform"/> and used by
/// <see cref="XslFoLoadOptions.Stylesheet"/> for as many files as need it. The style sheet runs with safe settings: no
/// <c>document()</c> function, no embedded scripts, no document type declarations, and nothing fetched (no
/// <c>xsl:include</c> or <c>xsl:import</c>) unless the caller passes a resolver, such as <see cref="FolderResolver"/>.
/// XSLT 2.0 and 3.0 style sheets are refused: .NET runs XSLT 1.0 only. A style sheet is code: run only those you trust,
/// as one can loop for ever. Compiling needs dynamic code, so native AOT builds cannot use style sheets.
/// </summary>
public sealed class XslFoStylesheet
{
    private const string XsltNamespace = "http://www.w3.org/1999/XSL/Transform";

    /// <summary>Why compiling needs dynamic code, for native AOT builds.</summary>
    internal const string DynamicCode = "XslCompiledTransform compiles a style sheet to IL at run time, which native AOT cannot run.";

    private readonly XslCompiledTransform transform;

    private XslFoStylesheet(XslCompiledTransform transform)
    {
        this.transform = transform;
    }

    /// <summary>Compiles the style sheet at <paramref name="path"/>.</summary>
    /// <param name="path">The style sheet's file.</param>
    /// <param name="resolver">Fetches the files its <c>xsl:include</c> and <c>xsl:import</c> name; none are fetched when null.</param>
    /// <returns>The compiled style sheet.</returns>
    /// <exception cref="DocumentException">The file is not an XSLT 1.0 style sheet, or does not compile.</exception>
    [RequiresDynamicCode(DynamicCode)]
    public static XslFoStylesheet Load(string path, XmlResolver? resolver = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Compile(File.ReadAllBytes(path), new Uri(Path.GetFullPath(path)), resolver);
    }

    /// <summary>Compiles a style sheet read from <paramref name="stream"/>, which is left open.</summary>
    /// <param name="stream">The style sheet.</param>
    /// <param name="resolver">Fetches the files its <c>xsl:include</c> and <c>xsl:import</c> name; none are fetched when null.</param>
    /// <param name="baseUri">The address its includes and imports are resolved against; none when null.</param>
    /// <returns>The compiled style sheet.</returns>
    /// <exception cref="DocumentException">The stream is not an XSLT 1.0 style sheet, or does not compile.</exception>
    [RequiresDynamicCode(DynamicCode)]
    public static XslFoStylesheet Load(Stream stream, XmlResolver? resolver = null, Uri? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return Compile(copy.ToArray(), baseUri, resolver);
    }

    /// <summary>Compiles a style sheet from its text.</summary>
    /// <param name="xslt">The style sheet.</param>
    /// <param name="resolver">Fetches the files its <c>xsl:include</c> and <c>xsl:import</c> name; none are fetched when null.</param>
    /// <returns>The compiled style sheet.</returns>
    /// <exception cref="DocumentException">The text is not an XSLT 1.0 style sheet, or does not compile.</exception>
    [RequiresDynamicCode(DynamicCode)]
    public static XslFoStylesheet Parse(string xslt, XmlResolver? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(xslt);
        return Compile(System.Text.Encoding.UTF8.GetBytes(StripDeclaration(xslt)), null, resolver);
    }

    /// <summary>
    /// A resolver that reads files inside <paramref name="folder"/> and its subfolders and nothing else, for a style sheet's
    /// includes and imports.
    /// </summary>
    /// <param name="folder">The folder files may come from.</param>
    /// <returns>The resolver.</returns>
    public static XmlResolver FolderResolver(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        string root = Path.GetFullPath(folder);
        return new FetchResolver(uri => uri.IsFile ? Pdf.PdfConvert.ReadInside(root, uri.LocalPath) : null);
    }

    /// <summary>A resolver that fetches through <paramref name="fetch"/>, as <see cref="XslFoLoadOptions.ResourceResolver"/> does.</summary>
    internal static XmlResolver ResolverFor(Func<Uri, byte[]?> fetch) => new FetchResolver(fetch);

    /// <summary>Compiles a style sheet, refusing one that is not XSLT 1.0.</summary>
    [RequiresDynamicCode(DynamicCode)]
    internal static XslFoStylesheet Compile(byte[] bytes, Uri? baseUri, XmlResolver? resolver)
    {
        CheckVersion(bytes);
        XslCompiledTransform transform = new();
        try
        {
            using XmlReader reader = XmlReader.Create(new MemoryStream(bytes, writable: false), ReaderSettings(), baseUri?.AbsoluteUri);
            transform.Load(reader, new XsltSettings(enableDocumentFunction: false, enableScript: false), resolver);
        }
        catch (Exception e) when (e is XsltException or XmlException or IOException or UnauthorizedAccessException)
        {
            throw new DocumentException($"The style sheet does not compile: {e.Message}", e);
        }

        return new XslFoStylesheet(transform);
    }

    /// <summary>
    /// Runs the style sheet over the XML in <paramref name="xml"/> with its parameters, and returns the XSL-FO it writes. The
    /// input's document type declarations are refused, and the output may not be larger than the limits' part size.
    /// </summary>
    internal byte[] Transform(byte[] xml, IReadOnlyDictionary<string, string>? parameters, DocumentLimits limits)
    {
        if (xml.LongLength > limits.MaxPartSize)
        {
            throw new DocumentLimitException($"The file is {xml.LongLength} bytes, more than the limit of {limits.MaxPartSize}.");
        }

        XsltArgumentList arguments = new();
        foreach ((string name, string value) in parameters ?? new Dictionary<string, string>())
        {
            try
            {
                XmlConvert.VerifyXmlChars(value);
                arguments.AddParam(name, "", value);
            }
            catch (Exception e) when (e is ArgumentException or XmlException)
            {
                throw new ArgumentException($"The style sheet parameter '{name}' cannot be passed: {e.Message}", nameof(parameters), e);
            }
        }

        using BoundedStream output = new(limits.MaxPartSize, limits.Cancellation);
        try
        {
            CheckDepth(xml, limits);
            using XmlReader reader = XmlReader.Create(new MemoryStream(xml, writable: false), ReaderSettings());
            XmlWriterSettings settings = transform.OutputSettings?.Clone() ?? new XmlWriterSettings();
            settings.CloseOutput = false;
            using (XmlWriter writer = XmlWriter.Create(output, settings))
            {
                transform.Transform(reader, arguments, writer, null);
            }
        }
        catch (Exception e) when (e is XsltException or XmlException or ArgumentException or InvalidOperationException)
        {
            throw new DocumentException($"The style sheet could not transform the file: {e.Message}", e);
        }

        return output.ToArray();
    }

    /// <summary>
    /// Refuses XML that nests deeper than the limit before the style sheet sees it: a transform can recurse once for each
    /// level.
    /// </summary>
    private static void CheckDepth(byte[] xml, DocumentLimits limits)
    {
        using XmlReader reader = XmlReader.Create(new MemoryStream(xml, writable: false), ReaderSettings());
        int read = 0;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Depth >= limits.MaxDepth)
            {
                throw new DocumentLimitException($"Elements nest deeper than the limit of {limits.MaxDepth}.");
            }

            if ((++read & 1023) == 0)
            {
                limits.Cancellation.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>The settings XML is read with: no document type declarations, nothing fetched.</summary>
    private static XmlReaderSettings ReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        CloseInput = true,
    };

    /// <summary>Refuses a style sheet whose version is 2.0 or later, or whose root is not a style sheet.</summary>
    private static void CheckVersion(byte[] bytes)
    {
        string? version;
        try
        {
            using XmlReader reader = XmlReader.Create(new MemoryStream(bytes, writable: false), ReaderSettings());
            reader.MoveToContent();
            bool stylesheet = reader.NamespaceURI == XsltNamespace && reader.LocalName is "stylesheet" or "transform";

            // A literal result element can be a whole style sheet when it carries xsl:version.
            version = stylesheet ? reader.GetAttribute("version") : reader.GetAttribute("version", XsltNamespace);
            if (!stylesheet && version is null)
            {
                throw new DocumentException("The file is not an XSLT style sheet: its root is not xsl:stylesheet or xsl:transform.");
            }
        }
        catch (XmlException e)
        {
            throw new DocumentException($"The style sheet is not well-formed XML: {e.Message}", e);
        }

        if (double.TryParse(version, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number >= 2)
        {
            throw new DocumentException($"The style sheet is XSLT {version}; only XSLT 1.0 is supported.");
        }
    }

    private static string StripDeclaration(string text)
    {
        if (!text.StartsWith("<?xml ", StringComparison.Ordinal))
        {
            return text;
        }

        int end = text.IndexOf("?>", StringComparison.Ordinal);
        return end < 0 ? text : text[(end + 2)..];
    }

    /// <summary>Fetches a style sheet's includes and imports through a function; what it does not give is not found.</summary>
    private sealed class FetchResolver(Func<Uri, byte[]?> fetch) : XmlResolver
    {
        public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (ofObjectToReturn is not null && ofObjectToReturn != typeof(Stream) && ofObjectToReturn != typeof(object))
            {
                throw new XmlException($"Only streams are given for {absoluteUri}.");
            }

            return fetch(absoluteUri) is { } bytes ? new MemoryStream(bytes, writable: false) : throw new XmlException($"{absoluteUri} may not be read.");
        }
    }

    /// <summary>A memory stream that refuses to grow past a limit and stops when its token is cancelled.</summary>
    private sealed class BoundedStream(long limit, CancellationToken cancellation) : MemoryStream
    {
        // A subclass's span writes come back here through Stream's own fallback.
        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override void WriteByte(byte value)
        {
            Check(1);
            base.WriteByte(value);
        }

        private void Check(int count)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Length + count > limit)
            {
                throw new DocumentLimitException($"The style sheet writes more than the limit of {limit} bytes.");
            }
        }
    }
}
