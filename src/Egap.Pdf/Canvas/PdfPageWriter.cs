using Egami.Drawing;

namespace Egap.Pdf;

/// <summary>
/// An Egami page writer that writes a PDF: each page a printing app, a report or any other <see cref="PageWriter"/> client
/// draws becomes a PDF page of the size it asks for, drawn through a <see cref="PdfCanvas"/>, so shapes stay vectors and text
/// stays text, in embedded font subsets, that can be selected, searched and extracted. Named as a printer with
/// Egami.SystemDrawing's printer registry, it stands in for Windows' "Microsoft Print to PDF".
/// </summary>
/// <remarks>
/// <para>
/// A page's canvas is in units of 1/resolution inch from the top left of the page, y down, as <see cref="PageWriter.BeginPage"/>
/// says; the page's media box is the width and height it was begun with, in points, so a landscape page is wider than tall.
/// </para>
/// <para>
/// Written to a stream or a file, the PDF is saved when the writer closes, and not at all when it is aborted: an aborted
/// print leaves no file. Written into a <see cref="PdfDocument"/>, the pages are added at its end as they are drawn; an abort
/// removes them again, and the document is never saved or disposed by the writer.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// using (PdfPageWriter writer = new("report.pdf", new PdfPageWriterOptions { Title = "Report" }))
/// {
///     Canvas page = writer.BeginPage(595, 842);   // A4 in points
///     page.DrawText("Hello", new Vector2(72, 72), font, paint);
///     writer.EndPage();
/// }                                               // closed and saved here
/// </code>
/// </example>
public sealed class PdfPageWriter : PageWriter
{
    private readonly PdfDocument document;
    private readonly bool ownsDocument;
    private readonly Stream? output;
    private readonly string? path;
    private readonly PdfPageWriterOptions options;
    private readonly int firstPage;
    private readonly List<PdfWarning> warnings = [];

    /// <summary>Starts a PDF that is written to a stream, from its position, when the writer closes; the stream is left open.</summary>
    /// <param name="output">The stream the PDF is written to.</param>
    /// <param name="options">The document's title and author and how to draw and save; the defaults when <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> is <see langword="null"/>.</exception>
    public PdfPageWriter(Stream output, PdfPageWriterOptions? options = null)
        : this(PdfDocument.Create(), ownsDocument: true, options)
    {
        ArgumentNullException.ThrowIfNull(output);
        this.output = output;
    }

    /// <summary>Starts a PDF that is written to a file when the writer closes; an aborted writer writes no file.</summary>
    /// <param name="path">The file, replaced if it is there.</param>
    /// <param name="options">The document's title and author and how to draw and save; the defaults when <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    public PdfPageWriter(string path, PdfPageWriterOptions? options = null)
        : this(PdfDocument.Create(), ownsDocument: true, options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        this.path = path;
    }

    /// <summary>
    /// Adds the pages at the end of a document, which the caller saves and disposes; an aborted writer removes the pages it
    /// added. The options' title and author, when set, replace the document's.
    /// </summary>
    /// <param name="document">The document the pages are added to.</param>
    /// <param name="options">The document's title and author and how to draw; the defaults when <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public PdfPageWriter(PdfDocument document, PdfPageWriterOptions? options = null)
        : this(document ?? throw new ArgumentNullException(nameof(document)), ownsDocument: false, options)
    {
    }

    private PdfPageWriter(PdfDocument document, bool ownsDocument, PdfPageWriterOptions? options)
    {
        this.document = document;
        this.ownsDocument = ownsDocument;
        this.options = options ?? new PdfPageWriterOptions();
        firstPage = document.Pages.Count;
    }

    /// <summary>Gets the document the pages are written into.</summary>
    public PdfDocument Document => document;

    /// <summary>Gets what the page canvases could not draw as PDF and drew another way, in page order.</summary>
    public IReadOnlyList<PdfWarning> Warnings => warnings;

    /// <inheritdoc/>
    protected override Canvas OnBeginPage(float width, float height, float resolution)
    {
        PdfPage page = document.Pages.AddBlank(new PdfRectangle(0, 0, width, height));
        return PdfCanvas.ForPageWriter(page, options.CanvasOptions, resolution);
    }

    /// <inheritdoc/>
    protected override void OnEndPage(Canvas page)
    {
        PdfCanvas canvas = (PdfCanvas)page;
        canvas.Dispose();
        warnings.AddRange(canvas.Warnings);
    }

    /// <inheritdoc/>
    protected override void OnClose()
    {
        if (options.Title is { } title)
        {
            document.Metadata.Title = title;
        }

        if (options.Author is { } author)
        {
            document.Metadata.Author = author;
        }

        if (output is not null)
        {
            document.Save(output, options.SaveOptions);
            output.Flush();
        }
        else if (path is not null)
        {
            document.Save(path, options.SaveOptions);
        }
    }

    /// <inheritdoc/>
    protected override void OnAbort()
    {
        if (!ownsDocument)
        {
            while (document.Pages.Count > firstPage)
            {
                document.Pages.RemoveAt(document.Pages.Count - 1);
            }
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && ownsDocument)
        {
            document.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>How a <see cref="PdfPageWriter"/> writes its PDF.</summary>
public sealed record PdfPageWriterOptions
{
    /// <summary>Gets the document's title, such as a print job's document name; none when <see langword="null"/>.</summary>
    public string? Title { get; init; }

    /// <summary>Gets the document's author; none when <see langword="null"/>.</summary>
    public string? Author { get; init; }

    /// <summary>Gets how pages are drawn; <see cref="PdfCanvasOptions.Default"/> when <see langword="null"/>.</summary>
    public PdfCanvasOptions? CanvasOptions { get; init; }

    /// <summary>Gets how the PDF is saved to a stream or a file; the defaults when <see langword="null"/>.</summary>
    public PdfSaveOptions? SaveOptions { get; init; }
}
