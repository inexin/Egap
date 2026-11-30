using Egami;
using Egami.Drawing;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egap.Presentations.Drawing;

/// <summary>One shape drawn alone, for a format that has no form of its own for it.</summary>
internal sealed partial class SlideRenderer
{
    /// <summary>The most pixels a side of a picture of one shape takes.</summary>
    private const int AloneMaxSide = 4096;

    /// <summary>
    /// Draws <paramref name="shape"/> alone, on a clear background, over the area <paramref name="x"/>, <paramref name="y"/>,
    /// <paramref name="width"/>, <paramref name="height"/> (EMUs, in the coordinates of the shape's own tree) at
    /// <paramref name="scale"/> pixels a point, as PNG; null when the area is empty.
    /// </summary>
    internal static byte[]? RenderAlone(SlideShape shape, double x, double y, double width, double height, double scale)
    {
        double points = ShapeTransform.EmusPerPoint;
        double w = width / points, h = height / points;
        if (w <= 0 || h <= 0 || double.IsNaN(w) || double.IsNaN(h))
        {
            return null;
        }

        double factor = Math.Min(scale, AloneMaxSide / Math.Max(w, h));
        int pixelsWide = Math.Clamp((int)Math.Ceiling(w * factor), 1, AloneMaxSide);
        int pixelsHigh = Math.Clamp((int)Math.Ceiling(h * factor), 1, AloneMaxSide);
        Raster<Rgba8> raster = Raster.Create(pixelsWide, pixelsHigh, new Rgba8(0, 0, 0, 0));
        using (RasterCanvas<Rgba8> canvas = new(raster))
        {
            canvas.Scale((float)(pixelsWide / w), (float)(pixelsHigh / h));
            canvas.Translate((float)(-x / points), (float)(-y / points));
            SlideRenderer renderer = new(shape.Owner, canvas, new SlideRenderOptions());
            renderer.pageMatrix = canvas.Matrix;
            renderer.DrawOne(shape, Points, null);
        }

        using MemoryStream png = new();
        raster.Save(png, PngFormat.Info);
        return png.ToArray();
    }
}
