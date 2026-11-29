using Egami;
using Egami.Drawing;
using Egami.Pixels;
using Egami.Svg;

using Egap.Pdf;
using Egap.Presentations.Drawing;

using Path = System.IO.Path;

namespace Egap.Presentations;

/// <summary>What a presentation's PDF holds, as PowerPoint's Publish What choice.</summary>
public enum PresentationPdfContent
{
    /// <summary>A page per slide, at the slide size.</summary>
    Slides,

    /// <summary>A notes page per slide: the slide's picture and its notes, laid out by the notes master, at the notes size.</summary>
    NotesPages,

    /// <summary>Handouts: <see cref="PresentationPdfOptions.SlidesPerPage"/> slides to a page, laid out by the handout master.</summary>
    Handouts,
}

/// <summary>How a presentation exports to PDF.</summary>
public sealed record PresentationPdfOptions
{
    /// <summary>The defaults: a page per slide, hidden slides left out, links and bookmarks, untagged.</summary>
    public static PresentationPdfOptions Default { get; } = new();

    /// <summary>Slides, notes pages or handouts; slides by default.</summary>
    public PresentationPdfContent Content { get; init; }

    /// <summary>
    /// How many slides a handout page shows: 1, 2, 3, 4, 6 (the default) or 9. Three to a page get lines for notes beside them.
    /// </summary>
    public int SlidesPerPage { get; init; } = 6;

    /// <summary>Whether hidden slides (<see cref="Slide.Hidden"/>) are exported too; false by default, as PowerPoint does.</summary>
    public bool IncludeHiddenSlides { get; init; }

    /// <summary>Whether the PDF's outline lists the slides by title (each slide's title placeholder, or "Slide n"); true by default. Handouts have none.</summary>
    public bool Bookmarks { get; init; } = true;

    /// <summary>Whether text and shape links become link annotations: web addresses, and jumps to other slides; true by default.</summary>
    public bool Links { get; init; } = true;

    /// <summary>
    /// Whether to write a tagged PDF: a section per page, the slide's title a heading, each text shape a paragraph, pictures,
    /// tables and charts figures with their alternative text, and backgrounds, the master's shapes, headers and footers artifacts.
    /// </summary>
    public bool Tagged { get; init; }

    /// <summary>The PDF/A part and level to conform to, or none. The a levels are tagged.</summary>
    public PdfAConformance Conformance { get; init; }

    /// <summary>Whether to conform to PDF/UA-1, which is tagged and needs a language and a title.</summary>
    public bool UniversalAccessibility { get; init; }

    /// <summary>The document's language, such as <c>en-US</c>; null for the presentation's default text language.</summary>
    public string? Language { get; init; }

    /// <summary>The document's title; null for the presentation's title, the file name, or the first slide's title.</summary>
    public string? Title { get; init; }

    /// <summary>The fonts and date the pages are drawn with; null for the defaults. The resolution and width are not used.</summary>
    public SlideRenderOptions? Render { get; init; }

    /// <summary>How the PDF is saved: compression, encryption and the like; null for the defaults.</summary>
    public PdfSaveOptions? Save { get; init; }

    /// <summary>Whether the PDF is tagged: asked for, or needed by PDF/UA or an a level of PDF/A.</summary>
    internal bool IsTagged => Tagged || UniversalAccessibility || Conformance is PdfAConformance.PdfA2a or PdfAConformance.PdfA3a;
}

/// <summary>Which slides handouts show and how many to a page.</summary>
public sealed record HandoutOptions
{
    /// <summary>The defaults: six slides to a page, hidden slides left out.</summary>
    public static HandoutOptions Default { get; } = new();

    /// <summary>How many slides a page shows: 1, 2, 3, 4, 6 (the default) or 9.</summary>
    public int SlidesPerPage { get; init; } = 6;

    /// <summary>Whether hidden slides are shown too; false by default, as PowerPoint prints.</summary>
    public bool IncludeHiddenSlides { get; init; }
}

public abstract partial class SlideBase
{
    /// <summary>
    /// Saves the slide, layout or master as a picture, in the format the extension names: <c>.svg</c> for SVG, or any raster
    /// format Egami writes, such as PNG, JPEG, WebP or TIFF, at <see cref="SlideRenderOptions.Dpi"/> or
    /// <see cref="SlideRenderOptions.Width"/>.
    /// </summary>
    /// <param name="path">The file to write.</param>
    /// <param name="options">The size, fonts and date; null for 96 dots per inch.</param>
    /// <exception cref="ArgumentException">The path is null or empty.</exception>
    /// <exception cref="NotSupportedException">No format Egami writes has the path's extension.</exception>
    public void SaveAsImage(string path, SlideRenderOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase))
        {
            using FileStream stream = File.Create(path);
            SaveAsSvg(stream, options);
            return;
        }

        using Raster<Rgba8> raster = Render(options);
        raster.Save(path);
    }

    /// <summary>
    /// Writes the slide, layout or master as SVG to a stream, which is left open: shapes as paths, text as glyph outlines,
    /// pictures embedded, one unit to the point.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="options">The fonts and date; null for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public void SaveAsSvg(Stream stream, SlideRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        (double width, double height) = SizePoints;
        using (SvgCanvas canvas = new(stream, (float)width, (float)height))
        {
            Draw(canvas, options);
        }
    }

    /// <summary>A picture of a page <paramref name="width"/> by <paramref name="height"/> points, drawn by <paramref name="draw"/>.</summary>
    internal static Raster<Rgba8> RenderPage(double width, double height, SlideRenderOptions options, Action<Canvas> draw)
    {
        double scale;
        if (options.Width is int pixels)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels, nameof(options));
            scale = pixels / Math.Max(width, 1e-6);
        }
        else
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Dpi, nameof(options));
            scale = options.Dpi / 72;
        }

        int w = options.Width ?? Math.Max(1, (int)Math.Ceiling((width * scale) - 1e-6));
        int h = Math.Max(1, (int)Math.Ceiling((height * scale) - 1e-6));
        Raster<Rgba8> raster = Raster.Create(w, h, new Rgba8(255, 255, 255, 255));
        using RasterCanvas<Rgba8> canvas = new(raster);
        canvas.Scale((float)scale, (float)scale);
        draw(canvas);
        return raster;
    }
}

public sealed partial class Slide
{
    /// <summary>
    /// Draws the slide's notes page onto <paramref name="canvas"/>, one unit to the point at the notes size, as PowerPoint prints
    /// it: the notes page's own shapes, or for a slide without notes the notes master's (without its prompt text), with the
    /// slide's picture in the slide image placeholder.
    /// </summary>
    /// <param name="canvas">The canvas to draw on.</param>
    /// <param name="options">The fonts and date; null for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="canvas"/> is null.</exception>
    public void DrawNotesPage(Canvas canvas, SlideRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        options ??= new SlideRenderOptions();
        if (Notes is { } notes)
        {
            new SlideRenderer(notes, canvas, options.With(options.Observer, this)).Draw();
        }
        else if (Presentation.NotesMaster is { } master)
        {
            new SlideRenderer(master, canvas, options.With(options.Observer, this)).Draw();
        }
        else
        {
            // No notes master: the slide where PowerPoint's standard notes master puts it.
            SlideSize page = Presentation.NotesSize;
            RectF box = new((float)(page.WidthPoints * 0.1), (float)(page.HeightPoints * 0.125), (float)(page.WidthPoints * 0.8), (float)(page.HeightPoints * 0.3375));
            options.Observer?.BeginSlideImage(this);
            try
            {
                (double width, double height) = SizePoints;
                float scale = (float)(box.Height / Math.Max(height, 1e-6));
                float w = (float)(width * scale), h = (float)(height * scale);
                RectF image = new(box.X + ((box.Width - w) / 2), box.Y + ((box.Height - h) / 2), w, h);
                SlideRenderer.DrawSlide(canvas, this, image, options);
                canvas.StrokeRect(image, new Stroke(1), new Rgba8(0, 0, 0, 255));
            }
            finally
            {
                options.Observer?.End();
            }
        }
    }

    /// <summary>The slide's notes page drawn as a picture, at <see cref="SlideRenderOptions.Dpi"/> or <see cref="SlideRenderOptions.Width"/>.</summary>
    /// <param name="options">The size, fonts and date; null for 96 dots per inch.</param>
    /// <returns>The picture, as wide and high as the notes size at that resolution.</returns>
    public Raster<Rgba8> RenderNotesPage(SlideRenderOptions? options = null)
    {
        options ??= new SlideRenderOptions();
        SlideSize size = Presentation.NotesSize;
        return RenderPage(size.WidthPoints, size.HeightPoints, options, canvas => DrawNotesPage(canvas, options));
    }
}

public sealed partial class Presentation
{
    /// <summary>How many handout pages the slides fill, at least one.</summary>
    /// <param name="handout">The slides per page and whether hidden slides count; null for six to a page.</param>
    /// <exception cref="ArgumentOutOfRangeException">The slides per page is not 1, 2, 3, 4, 6 or 9.</exception>
    public int GetHandoutPageCount(HandoutOptions? handout = null)
    {
        handout ??= HandoutOptions.Default;
        Handouts.CheckPerPage(handout.SlidesPerPage, nameof(handout));
        return Handouts.PageCount(Handouts.Slides(this, handout.IncludeHiddenSlides).Count, handout.SlidesPerPage);
    }

    /// <summary>
    /// Draws handout page <paramref name="index"/> (from zero) onto <paramref name="canvas"/>, one unit to the point at the notes
    /// size, as PowerPoint prints it: the handout master (the presentation's, or PowerPoint's standard one) with the page number,
    /// and the slides in a grid, each numbered under it.
    /// </summary>
    /// <param name="canvas">The canvas to draw on.</param>
    /// <param name="index">The page, from zero.</param>
    /// <param name="handout">The slides per page and whether hidden slides show; null for six to a page.</param>
    /// <param name="options">The fonts and date; null for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="canvas"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The page is not one of the handout's, or the slides per page is not 1, 2, 3, 4, 6 or 9.</exception>
    public void DrawHandoutPage(Canvas canvas, int index, HandoutOptions? handout = null, SlideRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        handout ??= HandoutOptions.Default;
        Handouts.CheckPerPage(handout.SlidesPerPage, nameof(handout));
        List<Slide> slides = Handouts.Slides(this, handout.IncludeHiddenSlides);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Handouts.PageCount(slides.Count, handout.SlidesPerPage));
        Handouts.Draw(this, canvas, index, slides, handout.SlidesPerPage, options ?? new SlideRenderOptions());
    }

    /// <summary>Handout page <paramref name="index"/> drawn as a picture, at <see cref="SlideRenderOptions.Dpi"/> or <see cref="SlideRenderOptions.Width"/>.</summary>
    /// <param name="index">The page, from zero.</param>
    /// <param name="handout">The slides per page and whether hidden slides show; null for six to a page.</param>
    /// <param name="options">The size, fonts and date; null for 96 dots per inch.</param>
    /// <exception cref="ArgumentOutOfRangeException">The page is not one of the handout's, or the slides per page is not 1, 2, 3, 4, 6 or 9.</exception>
    public Raster<Rgba8> RenderHandoutPage(int index, HandoutOptions? handout = null, SlideRenderOptions? options = null)
    {
        options ??= new SlideRenderOptions();
        SlideSize size = NotesSize;
        handout ??= HandoutOptions.Default;
        Handouts.CheckPerPage(handout.SlidesPerPage, nameof(handout));
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, GetHandoutPageCount(handout));
        return SlideBase.RenderPage(size.WidthPoints, size.HeightPoints, options, canvas => DrawHandoutPage(canvas, index, handout, options));
    }

    /// <summary>
    /// Writes the slides, their notes pages or handouts to a PDF file, as PowerPoint's Save as PDF does: text kept as text with
    /// the fonts' subsets embedded, links, and the slide titles as bookmarks.
    /// </summary>
    /// <param name="path">The file to write.</param>
    /// <param name="options">What to export and how; null for the slides with links and bookmarks.</param>
    /// <exception cref="ArgumentException">The path is null or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The handout's slides per page is not 1, 2, 3, 4, 6 or 9.</exception>
    public void SaveAsPdf(string path, PresentationPdfOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        options ??= PresentationPdfOptions.Default;
        Handouts.CheckPerPage(options.SlidesPerPage, nameof(options));
        using PdfDocument pdf = new PresentationPdfExporter(this, options).Export(Path.GetFileNameWithoutExtension(path));
        pdf.Save(path, options.Save);
    }

    /// <summary>Writes the slides, their notes pages or handouts as a PDF to a stream, which is left open.</summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="options">What to export and how; null for the slides with links and bookmarks.</param>
    /// <exception cref="ArgumentNullException">The stream is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The handout's slides per page is not 1, 2, 3, 4, 6 or 9.</exception>
    public void SaveAsPdf(Stream stream, PresentationPdfOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= PresentationPdfOptions.Default;
        Handouts.CheckPerPage(options.SlidesPerPage, nameof(options));
        using PdfDocument pdf = new PresentationPdfExporter(this, options).Export(null);
        pdf.Save(stream, options.Save);
    }
}
