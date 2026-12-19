using System.Collections.Concurrent;
using System.Xml.Linq;

using Egami.Drawing;

namespace Egap.Documents.DrawingML;

/// <summary>
/// A page's fill effect beyond its colour: a DrawingML fill (<c>a:gradFill</c> or <c>a:blipFill</c>) that a reader made from
/// the file's own markup (a DOCX background's VML fill), with the pictures it names by relationship id. The file's markup stays
/// what is saved; this is only drawn.
/// </summary>
internal sealed class PageFill
{
    private readonly ConcurrentDictionary<string, BlipImage> blips = new(StringComparer.Ordinal);

    public PageFill(XElement fill, IReadOnlyDictionary<string, ImageData> images, PageTiling? tiling = null)
    {
        Fill = fill;
        Images = images;
        Tiling = tiling;
    }

    /// <summary>The fill element.</summary>
    public XElement Fill { get; }

    /// <summary>The pictures the fill names, by relationship id.</summary>
    public IReadOnlyDictionary<string, ImageData> Images { get; }

    /// <summary>
    /// How Word's PDF export tiles the fill from the page's corner, or null where it draws it as <see cref="Fill"/> over the
    /// page as Word shows it.
    /// </summary>
    public PageTiling? Tiling { get; }

    /// <summary>Fills <paramref name="area"/>, the page: in Word's PDF tiles where it has them, else as a shape's fill draws over its box.</summary>
    public void Draw(Canvas canvas, RectF area, Theme theme)
    {
        if (Tiling?.Paint(new System.Numerics.Vector2(area.X, area.Y), id => Images.TryGetValue(id, out ImageData? image) ? image.Bytes.ToArray() : null) is { } tiles)
        {
            canvas.FillRect(area, tiles);
            return;
        }

        ShapePaintContext context = new(theme, Blip: Blip);
        ShapePainter.FillArea(canvas, Egami.Drawing.Path.Rect(area), Fill, null, context);
    }

    // Each picture is decoded once for the document, so a PDF embeds it once however many pages it fills.
    private BlipImage? Blip(string id) =>
        Images.TryGetValue(id, out ImageData? image) ? blips.GetOrAdd(id, _ => new BlipImage(image.ContentType, image.Bytes.ToArray(), this)) : null;
}
