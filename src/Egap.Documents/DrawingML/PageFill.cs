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

    public PageFill(XElement fill, IReadOnlyDictionary<string, ImageData> images)
    {
        Fill = fill;
        Images = images;
    }

    /// <summary>The fill element.</summary>
    public XElement Fill { get; }

    /// <summary>The pictures the fill names, by relationship id.</summary>
    public IReadOnlyDictionary<string, ImageData> Images { get; }

    /// <summary>Fills <paramref name="area"/>, the page, as a shape's fill draws over its box.</summary>
    public void Draw(Canvas canvas, RectF area, Theme theme)
    {
        ShapePaintContext context = new(theme, Blip: Blip);
        ShapePainter.FillArea(canvas, Egami.Drawing.Path.Rect(area), Fill, null, context);
    }

    // Each picture is decoded once for the document, so a PDF embeds it once however many pages it fills.
    private BlipImage? Blip(string id) =>
        Images.TryGetValue(id, out ImageData? image) ? blips.GetOrAdd(id, _ => new BlipImage(image.ContentType, image.Bytes.ToArray())) : null;
}
