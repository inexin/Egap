using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Presentations;

/// <summary>How <see cref="Presentation.FromPdf(PdfDocument, PdfToPresentationOptions?)"/> turns a PDF's pages into slides.</summary>
public sealed record PdfToPresentationOptions
{
    /// <summary>The defaults: every page, Egap's layout analysis with its defaults, figures drawn at 200 dpi.</summary>
    public static PdfToPresentationOptions Default { get; } = new();

    /// <summary>The pages to make slides of, in the order given; null (the default) for all of them. A page named twice is one slide.</summary>
    public PdfPageRange? Pages { get; init; }

    /// <summary>How the pages are analysed: tags, tables, replaceable stages and thresholds.</summary>
    /// <exception cref="ArgumentNullException">The value is null.</exception>
    public PdfLayoutOptions Layout
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = PdfLayoutOptions.Default;

    /// <summary>
    /// The resolution, in pixels per inch, at which drawings (figures of paths, and images that cannot be kept as they are
    /// stored) become pictures. 200 by default.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 10 and 1200.</exception>
    public double FigureResolution
    {
        get;
        init => field = value is >= 10 and <= 1200 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Figures are drawn at 10 to 1200 dpi.");
    } = 200;

    /// <summary>
    /// The most paths, shadings and images a figure may have to be drawn as editable shapes, grouped; a figure with more is one
    /// picture (SVG, with a PNG for viewers without SVG). 1000 by default; 0 makes every drawing a picture. A slide holds
    /// no more than 2,000 shapes whatever the limit: past that its largest figures are pictures.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxFigureShapes
    {
        get;
        init => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The limit cannot be negative.");
    } = 1000;

    /// <summary>Counts of figure paths kept as shapes and drawn as pictures, for the gate; null to count nothing.</summary>
    internal DrawingStatistics? Statistics { get; init; }

    /// <summary>
    /// Called with what the slides could not hold as it was, once per kind and message with a count, such as pages of another
    /// size scaled to the slide and drawings kept as pictures; null to ignore.
    /// </summary>
    public Action<ConversionWarning>? OnWarning { get; init; }
}

/// <summary>How many of the figures' paths, shadings and images a conversion kept as shapes and how many it drew as pictures.</summary>
internal sealed class DrawingStatistics
{
    public int Kept { get; set; }

    public int Pictured { get; set; }

    public int Figures { get; set; }

    public int PicturedFigures { get; set; }

    /// <summary>Each figure's count of paths, shadings and images, and whether it was kept as shapes.</summary>
    public List<(int Parts, bool Kept)> Sizes { get; } = [];
}
