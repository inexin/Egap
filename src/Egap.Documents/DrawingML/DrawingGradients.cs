using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egap.Documents.DrawingML;

/// <summary>
/// DrawingML's gradient fills (<c>a:gradFill</c>, ECMA-376 Part 1, 20.1.8.33): linear ones at their angle, scaled with the box
/// when <c>scaled</c> says so; path ones from the focus (<c>fillToRect</c>) out to the box's edge as a circle, a rectangle or the
/// shape's own outline; and the tile rectangle (<c>tileRect</c>) a gradient spans, mirrored past it as <c>flip</c> asks.
/// </summary>
internal static class DrawingGradients
{
    private static readonly XNamespace A = DrawingNs.A;

    /// <summary>The gradient's stops in order, their colours resolved.</summary>
    public static List<GradientStop> Stops(XElement fill, Theme theme, Rgba8? placeholder)
    {
        List<GradientStop> stops = [];
        foreach ((double position, XElement stop) in DrawingFills.Stops(fill).OrderBy(s => s.Position))
        {
            if (DrawingColors.Resolve(stop, theme, placeholder) is { } color)
            {
                stops.Add(new GradientStop((float)Math.Clamp(position, 0, 1), color));
            }
        }

        return stops;
    }

    /// <summary>The rectangle the gradient spans: the box, or the box moved out (or in) by the tile rectangle's fractions.</summary>
    private static RectF Span(XElement fill, RectF bounds)
    {
        if (fill.Element(A + "tileRect") is not { } tile)
        {
            return bounds;
        }

        double l = Fraction(tile, "l"), t = Fraction(tile, "t"), r = Fraction(tile, "r"), b = Fraction(tile, "b");
        return RectF.FromEdges(
            (float)(bounds.Left + (l * bounds.Width)),
            (float)(bounds.Top + (t * bounds.Height)),
            (float)(bounds.Right - (r * bounds.Width)),
            (float)(bounds.Bottom - (b * bounds.Height)));
    }

    private static double Fraction(XElement? element, string name) => (DrawingNs.Percent((string?)element?.Attribute(name)) ?? 0) / 100000;

    /// <summary>
    /// How a linear gradient goes on past its tile rectangle: mirrored, tile after tile, whatever <c>flip</c> says, as PowerPoint
    /// draws it (measured with each flip and tile rectangles inside and outside the box); without a tile rectangle the flip
    /// alone mirrors it.
    /// </summary>
    private static TileMode Tile(XElement fill) =>
        fill.Element(A + "tileRect") is not null || (string?)fill.Attribute("flip") is "x" or "y" or "xy" ? TileMode.Mirror : TileMode.Clamp;

    /// <summary>
    /// A linear gradient over <paramref name="bounds"/>. Its angle is the page's; with <c>scaled</c> it is the angle in a square
    /// stretched to the box, so a 45-degree gradient runs corner to corner.
    /// </summary>
    public static Paint Linear(XElement fill, RectF bounds, GradientStop[] stops)
    {
        RectF span = Span(fill, bounds);
        double degrees = DrawingFills.Angle(fill) ?? 0;
        if ((string?)fill.Element(A + "lin")?.Attribute("scaled") is "1" or "true" && span.Width > 0 && span.Height > 0)
        {
            double radians = degrees * Math.PI / 180;
            degrees = Math.Atan2(Math.Sin(radians) * span.Width, Math.Cos(radians) * span.Height) * 180 / Math.PI;
        }

        (Vector2 start, Vector2 end) = DrawingFills.LinearEnds(span.X, span.Y, span.Width, span.Height, degrees);
        return new LinearGradient(start, end, stops) { Tile = Tile(fill) };
    }

    /// <summary>
    /// Fills a path with a rectangle or shape path gradient, in bands from the box's edge (or the shape's outline) in to the
    /// focus; false for any other gradient, which <see cref="ShapePainter.PaintOf"/> paints.
    /// </summary>
    public static bool FillPath(Canvas canvas, Path path, XElement fill, Theme theme, Rgba8? placeholder, Bevel? bevel, RectF? area = null)
    {
        if (fill.Element(A + "path") is not { } shade || (string?)shade.Attribute("path") is not ("rect" or "shape" or "circle"))
        {
            return false;
        }

        bool tiled = Tiled(fill);
        if ((string?)shade.Attribute("path") == "circle" && !tiled)
        {
            return false;
        }

        List<GradientStop> stops = Stops(fill, theme, placeholder);
        if (stops.Count < 2)
        {
            return false;
        }

        if (tiled && (string?)shade.Attribute("path") is "circle" or "rect")
        {
            FillTiles(canvas, path, shade, Span(fill, area ?? path.Bounds), area ?? path.Bounds, stops);
            if (bevel is not null)
            {
                canvas.DrawBevel(path, bevel);
            }

            return true;
        }

        RectF bounds = Span(fill, area ?? path.Bounds);
        XElement? to = shade.Element(A + "fillToRect");
        double side = to is null ? 0.5 : 0;
        double l = to?.Attribute("l") is null ? side : Fraction(to, "l");
        double t = to?.Attribute("t") is null ? side : Fraction(to, "t");
        double r = to?.Attribute("r") is null ? side : Fraction(to, "r");
        double b = to?.Attribute("b") is null ? side : Fraction(to, "b");
        RectF focus = RectF.FromEdges(
            bounds.Left + (float)(l * bounds.Width),
            bounds.Top + (float)(t * bounds.Height),
            bounds.Right - (float)(r * bounds.Width),
            bounds.Bottom - (float)(b * bounds.Height));
        if (focus.Width < 0 || focus.Height < 0)
        {
            // Crossed sides meet at their middle.
            Vector2 middle = new(focus.X + (focus.Width / 2), focus.Y + (focus.Height / 2));
            focus = new RectF(middle.X, middle.Y, 0, 0);
        }

        bool rect = (string?)shade.Attribute("path") == "rect";
        float scale = DrawingEffects.DeviceScale(canvas);
        float reach = Math.Max(Math.Max(focus.Left - bounds.Left, bounds.Right - focus.Right), Math.Max(focus.Top - bounds.Top, bounds.Bottom - focus.Bottom));
        int bands = Math.Clamp((int)MathF.Ceiling(reach * scale / 1.5f), 1, 256);

        // The band at f reaches a fraction f of the way from the focus out to the box: for a rectangle path the box itself
        // shrunk toward the focus rectangle, for a shape path the shape's outline mapped the same way.
        RectF Band(float f) => RectF.FromEdges(
            focus.Left + ((bounds.Left - focus.Left) * f),
            focus.Top + ((bounds.Top - focus.Top) * f),
            focus.Right + ((bounds.Right - focus.Right) * f),
            focus.Bottom + ((bounds.Bottom - focus.Bottom) * f));
        Path Shape(float f)
        {
            RectF band = Band(f);
            float sx = bounds.Width > 0 ? band.Width / bounds.Width : 0;
            float sy = bounds.Height > 0 ? band.Height / bounds.Height : 0;
            return path.Transform(Matrix3x2.CreateTranslation(-bounds.X, -bounds.Y) * Matrix3x2.CreateScale(sx, sy) * Matrix3x2.CreateTranslation(band.X, band.Y));
        }

        int saved = canvas.Save();
        try
        {
            canvas.ClipPath(path);

            // Outer bands first, each in the stops' colour at its middle, the inner ones over them; the focus itself is the
            // first stop's colour.
            for (int i = bands; i >= 0; i--)
            {
                float f = (float)i / bands;
                SolidPaint paint = new(At(stops, i == 0 ? 0 : f - (0.5f / bands)));
                if (rect)
                {
                    RectF band = Band(f);
                    if (i == bands)
                    {
                        band = RectF.FromEdges(band.Left - 1, band.Top - 1, band.Right + 1, band.Bottom + 1);
                    }

                    canvas.FillRect(band, paint);
                }
                else
                {
                    canvas.FillPath(i == bands ? path : Shape(f), paint);
                }
            }
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }

        if (bevel is not null)
        {
            canvas.DrawBevel(path, bevel);
        }

        return true;
    }

    /// <summary>Whether the fill has a tile rectangle that is not the box itself.</summary>
    private static bool Tiled(XElement fill) =>
        fill.Element(A + "tileRect") is { } tile && tile.Attributes().Any(a => a.Name.LocalName is "l" or "t" or "r" or "b" && Fraction(tile, a.Name.LocalName) != 0);

    /// <summary>About the most bands all the tiles of one tiled path gradient are filled with.</summary>
    private const int MostTileBands = 32_768;

    /// <summary>
    /// A circle or rectangle path gradient tiled over the box, as PowerPoint draws one with a tile rectangle (measured): a
    /// rectangle's tiles repeat the tile, mirrored one to the next; a circle's are circles reaching the tile's farthest corner
    /// from the focus, side by side with nothing between them; both spread their colours from the box's focus.
    /// </summary>
    private static void FillTiles(Canvas canvas, Path path, XElement shade, RectF tile, RectF box, List<GradientStop> stops)
    {
        if (tile.Width <= 0.01f || tile.Height <= 0.01f)
        {
            return;
        }

        XElement? to = shade.Element(A + "fillToRect");
        double side = to is null ? 0.5 : 0;
        float l = (float)(to?.Attribute("l") is null ? side : Fraction(to, "l")), t = (float)(to?.Attribute("t") is null ? side : Fraction(to, "t"));
        float r = (float)(to?.Attribute("r") is null ? side : Fraction(to, "r")), b = (float)(to?.Attribute("b") is null ? side : Fraction(to, "b"));
        int saved = canvas.Save();
        try
        {
            canvas.ClipPath(path);
            if ((string?)shade.Attribute("path") == "circle")
            {
                Vector2 focus = new(tile.X + (tile.Width * l), tile.Y + (tile.Height * t));
                float reach = Math.Max(Math.Max(focus.X - tile.Left, tile.Right - focus.X), 0) is var dx && Math.Max(Math.Max(focus.Y - tile.Top, tile.Bottom - focus.Y), 0) is var dy
                    ? MathF.Sqrt((dx * dx) + (dy * dy)) : 0;
                if (reach <= 0.01f)
                {
                    return;
                }

                // The colours spread from the box's focus, not the tile's: each circle's own focus sits that far from its
                // centre, mirrored from one circle to the next.
                Vector2 offset = new Vector2(box.X + (box.Width * l), box.Y + (box.Height * t)) - focus;
                if (offset.Length() > reach * 0.98f)
                {
                    offset *= reach * 0.98f / offset.Length();
                }

                float period = 2 * reach;
                int first = (int)MathF.Floor((box.Left - focus.X - reach) / period), last = (int)MathF.Ceiling((box.Right - focus.X + reach) / period);
                int top = (int)MathF.Floor((box.Top - focus.Y - reach) / period), bottom = (int)MathF.Ceiling((box.Bottom - focus.Y + reach) / period);
                for (int j = top; j <= bottom && j - top < 64; j++)
                {
                    for (int i = first; i <= last && i - first < 64; i++)
                    {
                        Vector2 center = new(focus.X + (i * period), focus.Y + (j * period));
                        Vector2 spot = center + new Vector2((i & 1) != 0 ? -offset.X : offset.X, (j & 1) != 0 ? -offset.Y : offset.Y);
                        canvas.FillPath(Path.Circle(center, reach), new ConicalGradient(spot, 0, center, reach, [.. stops]));
                    }
                }

                return;
            }

            // Rectangle tiles: bands from each tile's edge in to the box's focus rectangle where it falls in the first tile,
            // mirrored on every other column and row.
            l = (box.Left + (box.Width * l) - tile.Left) / tile.Width;
            t = (box.Top + (box.Height * t) - tile.Top) / tile.Height;
            r = (tile.Right - (box.Right - (box.Width * r))) / tile.Width;
            b = (tile.Bottom - (box.Bottom - (box.Height * b))) / tile.Height;
            int c0 = (int)MathF.Floor((box.Left - tile.Left) / tile.Width), c1 = (int)MathF.Ceiling((box.Right - tile.Left) / tile.Width);
            int r0 = (int)MathF.Floor((box.Top - tile.Top) / tile.Height), r1 = (int)MathF.Ceiling((box.Bottom - tile.Top) / tile.Height);
            float scale = DrawingEffects.DeviceScale(canvas);

            // However small the tiles, all of them together take a bounded number of bands.
            int tiles = Math.Max(1, Math.Clamp(r1 - r0, 1, 64) * Math.Clamp(c1 - c0, 1, 64));
            int mostBands = Math.Clamp(MostTileBands / tiles, 1, 256);
            for (int row = r0; row < r1 && row - r0 < 64; row++)
            {
                for (int column = c0; column < c1 && column - c0 < 64; column++)
                {
                    RectF cell = new(tile.Left + (column * tile.Width), tile.Top + (row * tile.Height), tile.Width, tile.Height);
                    bool flipX = (column & 1) != 0, flipY = (row & 1) != 0;
                    RectF focus = RectF.FromEdges(
                        cell.Left + (cell.Width * (flipX ? r : l)),
                        cell.Top + (cell.Height * (flipY ? b : t)),
                        cell.Right - (cell.Width * (flipX ? l : r)),
                        cell.Bottom - (cell.Height * (flipY ? t : b)));
                    if (focus.Width < 0 || focus.Height < 0)
                    {
                        Vector2 middle = new(focus.X + (focus.Width / 2), focus.Y + (focus.Height / 2));
                        focus = new RectF(middle.X, middle.Y, 0, 0);
                    }

                    float reach = Math.Max(Math.Max(focus.Left - cell.Left, cell.Right - focus.Right), Math.Max(focus.Top - cell.Top, cell.Bottom - focus.Bottom));
                    int bands = Math.Clamp((int)MathF.Ceiling(reach * scale / 1.5f), 1, mostBands);
                    for (int k = bands; k >= 0; k--)
                    {
                        float f = (float)k / bands;
                        RectF band = RectF.FromEdges(
                            focus.Left + ((cell.Left - focus.Left) * f),
                            focus.Top + ((cell.Top - focus.Top) * f),
                            focus.Right + ((cell.Right - focus.Right) * f),
                            focus.Bottom + ((cell.Bottom - focus.Bottom) * f));

                        // A focus outside the tile puts bands past its edges, where only other tiles draw.
                        band = RectF.FromEdges(Math.Max(band.Left, cell.Left), Math.Max(band.Top, cell.Top), Math.Min(band.Right, cell.Right), Math.Min(band.Bottom, cell.Bottom));
                        if (band.Width > 0 && band.Height > 0)
                        {
                            canvas.FillRect(band, new SolidPaint(At(stops, k == 0 ? 0 : f - (0.5f / bands))));
                        }
                    }
                }
            }
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }
    }

    /// <summary>The stops' colour at <paramref name="t"/>, mixed as the gradient paints mix them.</summary>
    private static RgbaF32 At(List<GradientStop> stops, float t)
    {
        if (t <= stops[0].Offset)
        {
            return stops[0].Color;
        }

        for (int i = 1; i < stops.Count; i++)
        {
            if (t <= stops[i].Offset)
            {
                GradientStop a = stops[i - 1];
                GradientStop b = stops[i];
                float span = b.Offset - a.Offset;
                float k = span <= 0 ? 1 : (t - a.Offset) / span;
                return new RgbaF32(
                    a.Color.R + ((b.Color.R - a.Color.R) * k),
                    a.Color.G + ((b.Color.G - a.Color.G) * k),
                    a.Color.B + ((b.Color.B - a.Color.B) * k),
                    a.Color.A + ((b.Color.A - a.Color.A) * k));
            }
        }

        return stops[^1].Color;
    }
}
