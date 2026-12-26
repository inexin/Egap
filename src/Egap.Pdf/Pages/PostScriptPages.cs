using Egap.Pdf.Objects;
using Egap.Pdf.PostScript;

namespace Egap.Pdf;

/// <summary>
/// How a PostScript or EPS file becomes a PDF in <see cref="PdfDocument.FromPostScript(string, PdfPostScriptOptions?, CancellationToken)"/>.
/// </summary>
public sealed record PdfPostScriptOptions
{
    /// <summary>Gets the defaults: every page, 200 million steps, 1 GiB of memory.</summary>
    public static PdfPostScriptOptions Default { get; } = new();

    /// <summary>
    /// Gets the pages to keep, in the order given; null (the default) for every page. The program still runs every page
    /// before the last one kept, as a page's drawing can depend on what came before.
    /// </summary>
    public PdfPageRange? Pages { get; init; }

    /// <summary>
    /// Gets the work the program may do, counted in steps: one for each object it runs, more for operators that do more
    /// (copying a long string, filling a large path). A program that does more is stopped with a
    /// <see cref="PdfWarningCode.PostScriptLimitReached"/> warning, keeping the pages it finished. Defaults to 200 million,
    /// some seconds of work.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long MaxSteps
    {
        get;
        init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The step budget must be positive.");
    } = PostScriptLimits.Default.MaxSteps;

    /// <summary>
    /// Gets the bytes the job may keep: the program's strings, arrays and dictionaries, and what is kept for it, such as the
    /// content of its pages, its images, colour spaces, fonts and copies of its paths. A job that keeps more is stopped with a
    /// <see cref="PdfWarningCode.PostScriptLimitReached"/> warning, keeping the pages it finished. Defaults to 1 GiB.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long MaxMemory
    {
        get;
        init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The memory budget must be positive.");
    } = PostScriptLimits.Default.MaxMemory;

    /// <summary>
    /// Gets what finds a font the program uses but does not include: called with the font's PostScript name (such as
    /// <c>Palatino-Roman</c>), it returns the font's file, a Type 1 font (<c>.pfa</c> or <c>.pfb</c>), a TrueType font or an
    /// OpenType font, or null when it has none. Null (the default) finds none. A font it does not find is drawn with a bundled
    /// substitute: Times, Helvetica, Helvetica-Narrow, Courier, Symbol and ZapfDingbats with Adobe's widths; the rest of the
    /// 35 standard PostScript fonts (Palatino, Bookman and others) with the bundled font's own widths; and other names the
    /// same way with a <see cref="PdfWarningCode.PostScriptFontSubstituted"/> warning.
    /// </summary>
    /// <example>
    /// <code>
    /// PdfPostScriptOptions options = new()
    /// {
    ///     FontResolver = name => File.Exists($"fonts/{name}.pfb") ? File.ReadAllBytes($"fonts/{name}.pfb") : null,
    /// };
    /// </code>
    /// </example>
    public Func<string, byte[]?>? FontResolver { get; init; }
}

/// <summary>PostScript and EPS files as PDF documents.</summary>
public sealed partial class PdfDocument
{
    /// <summary>The steps the PostScript this document was made from ran; 0 for other documents.</summary>
    internal long PostScriptSteps { get; set; }

    /// <summary>
    /// A new document from a PostScript or Encapsulated PostScript file: the program is run by Egap's PostScript interpreter
    /// (PostScript Language Reference, third edition) and each page it shows becomes a PDF page, its paths, fills, strokes and
    /// clips as PDF vectors and its colours in their own spaces: gray, RGB and CMYK as they are, CIE-based colours as Lab,
    /// spot colours as Separation and DeviceN with their tint transforms, overprint kept. Pages are the size
    /// <c>setpagedevice</c> sets, or else the size the file's <c>%%BoundingBox</c> comment gives when it starts at the
    /// origin, else US Letter; an EPS file is one page the size of its bounding box (<c>%%HiResBoundingBox</c> first;
    /// a box with a side or a corner past 1,000,000 points gives US Letter), and a DOS EPS binary header is followed to the
    /// PostScript. The title and creator comments go into the document information.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A program that stops with a PostScript error or passes a limit of <paramref name="options"/> keeps the pages it
    /// finished, and the page it was drawing; the reason is in <see cref="Warnings"/> as
    /// <see cref="PdfWarningCode.PostScriptError"/> or <see cref="PdfWarningCode.PostScriptLimitReached"/>. Transfer
    /// functions are applied to the colours; halftone screens, which a PDF has no place for, are accepted and left out with a
    /// <see cref="PdfWarningCode.PostScriptFeatureIgnored"/> warning. An image whose data is
    /// damaged is drawn as far as its data goes, with the same warning.
    /// </para>
    /// <para>The program cannot reach files or the network: <c>file</c> and <c>run</c> read only the program itself.</para>
    /// </remarks>
    /// <param name="path">The PostScript (<c>.ps</c>) or EPS (<c>.eps</c>) file.</param>
    /// <param name="options">How to convert; <see cref="PdfPostScriptOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the program.</param>
    /// <returns>The document, with no page when the program showed none.</returns>
    /// <example>
    /// <code>
    /// using PdfDocument pdf = PdfDocument.FromPostScript("drawing.eps");
    /// pdf.Save("drawing.pdf");
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The options' pages name a page the program did not make.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static PdfDocument FromPostScript(string path, PdfPostScriptOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return FromPostScript(File.ReadAllBytes(path), options, cancellationToken);
    }

    /// <summary>
    /// A new document from a PostScript or EPS file read from a stream, as
    /// <see cref="FromPostScript(string, PdfPostScriptOptions?, CancellationToken)"/> makes it.
    /// </summary>
    /// <param name="stream">The file. It is read to its end and left open.</param>
    /// <param name="options">How to convert; <see cref="PdfPostScriptOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the program.</param>
    /// <returns>The document, with no page when the program showed none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The options' pages name a page the program did not make.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static PdfDocument FromPostScript(Stream stream, PdfPostScriptOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return FromPostScript(copy.ToArray(), options, cancellationToken);
    }

    /// <summary>
    /// A new document from a PostScript or EPS file held in memory, as
    /// <see cref="FromPostScript(string, PdfPostScriptOptions?, CancellationToken)"/> makes it.
    /// </summary>
    /// <param name="data">The file's bytes.</param>
    /// <param name="options">How to convert; <see cref="PdfPostScriptOptions.Default"/> when null.</param>
    /// <param name="cancellationToken">Stops the program.</param>
    /// <returns>The document, with no page when the program showed none.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The options' pages name a page the program did not make.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static PdfDocument FromPostScript(ReadOnlyMemory<byte> data, PdfPostScriptOptions? options = null, CancellationToken cancellationToken = default)
    {
        return PostScriptConverter.Convert(data, options ?? PdfPostScriptOptions.Default, cancellationToken);
    }
}
