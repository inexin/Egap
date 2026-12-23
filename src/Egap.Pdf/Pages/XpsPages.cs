using Egap.Pdf.Xps;

namespace Egap.Pdf;

/// <summary>
/// How an XPS or OpenXPS document becomes a PDF in <see cref="PdfDocument.FromXps(string, PdfXpsOptions?, CancellationToken)"/>.
/// </summary>
public sealed record PdfXpsOptions
{
    /// <summary>Gets the defaults: every page, with links, outline and structure.</summary>
    public static PdfXpsOptions Default { get; } = new();

    /// <summary>Gets the pages to keep, in the order given; null (the default) for every page.</summary>
    public PdfPageRange? Pages { get; init; }

    /// <summary>Gets whether hyperlinks become link annotations and named places destinations; true by default.</summary>
    public bool Links { get; init; } = true;

    /// <summary>Gets whether the document outline becomes bookmarks; true by default.</summary>
    public bool Outline { get; init; } = true;

    /// <summary>
    /// Gets whether sections, paragraphs, lists, tables, figures and reading order become PDF tags; true by default. A
    /// document that does not describe its structure is not tagged.
    /// </summary>
    public bool Structure { get; init; } = true;
}

/// <summary>XPS and OpenXPS documents as PDF documents.</summary>
public sealed partial class PdfDocument
{
    /// <summary>
    /// A new document from an XPS (<c>.xps</c>) or OpenXPS (<c>.oxps</c>, ECMA-388) file: each fixed page of each fixed
    /// document becomes a PDF page of its size, with its paths as vectors, its text as selectable and searchable text in
    /// subsets of its fonts, and its pictures without loss. Gradients, picture and visual brushes with their tile modes,
    /// opacity masks and line caps are drawn as vectors. The bleed box becomes the page's bleed, the content box its art box.
    /// Colours of ICC profiles, CMYK, spot and named colours stay in colour spaces of their own. Hyperlinks, the outline,
    /// the document structure and the title, author and dates are carried over.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Digital signatures are not checked or carried over. Print settings, signature requests and 3D content are left out
    /// without a warning.
    /// </para>
    /// <para>
    /// What is broken is left out, and what is left out or approximated is said in <see cref="Warnings"/> as
    /// <see cref="PdfWarningCode.XpsContentSkipped"/> or <see cref="PdfWarningCode.XpsFeatureIgnored"/>. Nothing outside the
    /// file is opened.
    /// </para>
    /// </remarks>
    /// <param name="path">The XPS or OpenXPS file.</param>
    /// <param name="options">How to convert; <see cref="PdfXpsOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the conversion.</param>
    /// <returns>The document.</returns>
    /// <example>
    /// <code>
    /// using PdfDocument pdf = PdfDocument.FromXps("report.oxps");
    /// pdf.Save("report.pdf");
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The options' pages name a page the document does not have.</exception>
    /// <exception cref="PdfException">The file is not an XPS document.</exception>
    /// <exception cref="PdfLimitException">The package passes a safety limit.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static PdfDocument FromXps(string path, PdfXpsOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return FromXps(File.ReadAllBytes(path), options, cancellationToken);
    }

    /// <summary>
    /// A new document from an XPS or OpenXPS file read from a stream, as
    /// <see cref="FromXps(string, PdfXpsOptions?, CancellationToken)"/> makes it.
    /// </summary>
    /// <param name="stream">The file. It is read to its end and left open.</param>
    /// <param name="options">How to convert; <see cref="PdfXpsOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the conversion.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The options' pages name a page the document does not have.</exception>
    /// <exception cref="PdfException">The file is not an XPS document.</exception>
    /// <exception cref="PdfLimitException">The package passes a safety limit.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static PdfDocument FromXps(Stream stream, PdfXpsOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return FromXps(copy.ToArray(), options, cancellationToken);
    }

    /// <summary>
    /// A new document from an XPS or OpenXPS file held in memory, as
    /// <see cref="FromXps(string, PdfXpsOptions?, CancellationToken)"/> makes it.
    /// </summary>
    /// <param name="data">The file's bytes.</param>
    /// <param name="options">How to convert; <see cref="PdfXpsOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the conversion.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The options' pages name a page the document does not have.</exception>
    /// <exception cref="PdfException">The data is not an XPS document.</exception>
    /// <exception cref="PdfLimitException">The package passes a safety limit.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static PdfDocument FromXps(ReadOnlyMemory<byte> data, PdfXpsOptions? options = null, CancellationToken cancellationToken = default)
    {
        return XpsConverter.Convert(data, options ?? PdfXpsOptions.Default, cancellationToken);
    }
}
