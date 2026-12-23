using System.Numerics;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

using DrawingPath = Egami.Drawing.Path;

namespace Egap.Pdf.Xps;

/// <summary>A brush, read and ready to paint with (ECMA-388 13).</summary>
internal abstract record XpsBrush;

/// <summary>One colour, its alpha the brush's opacity too.</summary>
internal sealed record XpsSolidBrush(RgbaF32 Color, PdfInk? Ink = null) : XpsBrush;

/// <summary>A linear or radial gradient.</summary>
internal sealed record XpsGradientBrush(XpsGradient Gradient) : XpsBrush;

/// <summary>A picture drawn once, in the brush's <see cref="Viewport"/>.</summary>
internal sealed record XpsImageBrush(XpsPicture Picture, Matrix3x2 Transform, RectF Viewport, RectF Destination, float Opacity) : XpsBrush;

/// <summary>A visual or picture as a form the size of the viewport, drawn once in it or tiled from it.</summary>
internal sealed record XpsTileBrush(PdfFormXObject Tile, Matrix3x2 Transform, RectF Viewport, string Mode, float Opacity) : XpsBrush;

/// <summary>Brushes, the tiles of visual and picture brushes, and opacity masks (ECMA-388 13 and 14.5).</summary>
internal sealed partial class XpsPageRenderer
{
    /// <summary>The most visual brushes one inside another.</summary>
    private const int MaxBrushDepth = 16;

    /// <summary>The most stops a gradient keeps.</summary>
    private const int MaxStops = 512;

    /// <summary>The most periods of a repeating gradient that are written; past it they are too fine to see.</summary>
    private const int MaxPeriods = 256;

    /// <summary>The brush of a property; null when it has none or it cannot be drawn.</summary>
    private XpsBrush? Brush(XElement element, string name, XpsResources resources, string part)
    {
        if (Property(element, name, resources, part) is not { } value)
        {
            return null;
        }

        if (value.Text is { } text)
        {
            return Color(value.Part, text) is { } color ? new XpsSolidBrush(color.Shown, color.Ink) : null;
        }

        XElement brush = value.Element!;
        if (converter.Assets.Brushes.TryGetValue((brush, value.Resources), out XpsBrush? known))
        {
            return known;
        }

        float opacity = Opacity(brush);
        XpsBrush? read = null;
        switch (brush.Name.LocalName)
        {
            case "SolidColorBrush":
                read = Color(value.Part, (string?)brush.Attribute("Color") ?? "") is { } color
                    ? new XpsSolidBrush(new RgbaF32(color.Shown.R, color.Shown.G, color.Shown.B, color.Shown.A * opacity), color.Ink)
                    : null;
                break;
            case "LinearGradientBrush" or "RadialGradientBrush":
                read = GradientBrush(brush, opacity, value.Resources, value.Part);
                break;
            case "ImageBrush" or "VisualBrush":
                read = TileBrush(brush, opacity, value.Resources, value.Part);
                break;
            default:
                converter.Warn(PdfWarningCode.XpsContentSkipped, $"{brush.Name.LocalName} is not a brush; what it paints was left out.");
                break;
        }

        converter.Assets.Brushes[(brush, value.Resources)] = read;
        return read;
    }

    private XpsColor? Color(string part, string text)
    {
        XpsColor? color = converter.Inks.Read(part, text);
        if (color is null)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A colour is not valid; what it paints was left out.");
        }

        return color;
    }

    /// <summary>Paints a path, or with a pen strokes it, at an element's opacity.</summary>
    private void Paint(XpsBrush brush, DrawingPath path, Stroke? pen, float opacity)
    {
        if (brush is XpsSolidBrush solid)
        {
            SolidPaint paint = new(solid.Color) { Opacity = opacity };
            canvas.Ink = solid.Ink;
            if (pen is null)
            {
                canvas.FillPath(path, paint);
            }
            else
            {
                canvas.StrokePath(path, pen, paint);
            }

            canvas.Ink = null;
            return;
        }

        if (!converter.Spend(64 + (pen is null ? 0 : XpsStroke.Cost(path, pen))))
        {
            return;
        }

        DrawingPath area = pen is null ? path : pen.ToPath(path, Scale());
        if (area.IsEmpty)
        {
            return;
        }

        canvas.Save();
        switch (brush)
        {
            case XpsGradientBrush gradient:
                Shade(gradient.Gradient, area, opacity);
                break;
            case XpsImageBrush image:
                canvas.ClipPath(area);
                canvas.Concat(image.Transform);
                canvas.ClipRect(image.Viewport);
                DrawPicture(image.Picture, image.Destination, opacity * image.Opacity);
                break;
            case XpsTileBrush tile:
                canvas.ClipPath(area);
                canvas.Concat(tile.Transform);
                if (tile.Mode == "None")
                {
                    canvas.DrawForm(tile.Tile, tile.Viewport, new SolidPaint(new RgbaF32(1, 1, 1, 1)) { Opacity = opacity * tile.Opacity });
                }
                else
                {
                    canvas.DrawTiledForm(tile.Tile, tile.Viewport, tile.Mode is "FlipX" or "FlipXY", tile.Mode is "FlipY" or "FlipXY", opacity * tile.Opacity);
                }

                break;
        }

        canvas.Restore();
    }

    private void Shade(XpsGradient gradient, DrawingPath area, float opacity)
    {
        // Only what the path covers is shaded: a repeating gradient is written period by period.
        canvas.ClipRect(area.Bounds);

        // Outside the cone of an origin that lies beyond the ellipse is the last stop's colour (18.3.3).
        RgbaF32 last = gradient.Stops[^1].Color;
        if (gradient.Cone && converter.Spend(64))
        {
            canvas.Save();

            // A colour that hides what is under it may lie under the cone too, and then there is no seam between them.
            if (last.A * gradient.Opacity * opacity < 1)
            {
                canvas.ClipPath(Outside(gradient, area.Bounds));
            }

            canvas.Ink = gradient.Ink is { } flat ? new PdfInk(flat.Space, flat.Stops[^1]) : null;
            canvas.FillPath(area, new SolidPaint(last) { Opacity = gradient.Opacity * opacity });
            canvas.Ink = null;
            canvas.Restore();
        }

        Gradient paint = gradient.Paint(opacity);
        if (gradient.Spread != TileMode.Clamp)
        {
            int? periods = canvas.GradientPeriods(paint);
            if (periods is not <= MaxPeriods)
            {
                converter.Warn(PdfWarningCode.XpsFeatureIgnored, "A gradient repeats too finely to be written; its average colour was used.");
                canvas.FillPath(area, new SolidPaint(gradient.Average()) { Opacity = gradient.Opacity * opacity });
                return;
            }

            if (!converter.Spend(16L * periods.Value * gradient.Stops.Length))
            {
                return;
            }
        }
        else if (!converter.Spend(16L * gradient.Stops.Length))
        {
            return;
        }

        canvas.GradientInk = gradient.PaintInk;
        canvas.FillPath(area, paint);
        canvas.GradientInk = null;
    }

    /// <summary>
    /// The part of <paramref name="bounds"/> outside the cone from a radial gradient's origin round its ellipse: everything,
    /// less a wedge from the origin, taken out by the even-odd rule.
    /// </summary>
    private static DrawingPath Outside(XpsGradient gradient, RectF bounds)
    {
        _ = Matrix3x2.Invert(gradient.Transform, out Matrix3x2 back);
        Vector2 origin = gradient.From, toward = gradient.To - origin;
        float distance = toward.Length();
        float middle = MathF.Atan2(toward.Y, toward.X), half = MathF.Asin(Math.Min(1, gradient.Radius / distance));
        Vector2[] corners = [new(bounds.Left, bounds.Top), new(bounds.Right, bounds.Top), new(bounds.Right, bounds.Bottom), new(bounds.Left, bounds.Bottom)];

        // Far enough in the gradient's own space to pass everything the area can show.
        float far = distance + gradient.Radius;
        foreach (Vector2 corner in corners)
        {
            far = Math.Max(far, 2 * (Vector2.Distance(origin, Vector2.Transform(corner, back)) + distance + gradient.Radius));
        }

        Vector2 At(float angle) => Vector2.Transform(origin + (far * new Vector2(MathF.Cos(angle), MathF.Sin(angle))), gradient.Transform);
        PathBuilder outside = new();
        outside.AddPolygon(corners, true);
        outside.AddPolygon([Vector2.Transform(origin, gradient.Transform), At(middle - half), At(middle), At(middle + half)], true);
        return outside.ToPath(FillRule.EvenOdd);
    }

    private XpsBrush? GradientBrush(XElement brush, float opacity, XpsResources resources, string part)
    {
        List<(float Offset, XpsColor Color)> stops = [];
        XNamespace ns = brush.Name.Namespace;
        foreach (XElement stop in brush.Elements(ns + (brush.Name.LocalName + ".GradientStops")).Elements(ns + "GradientStop"))
        {
            if (stops.Count == MaxStops)
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, "A gradient has too many stops; the rest were left out.");
                break;
            }

            if (XpsValues.TryNumber((string?)stop.Attribute("Offset"), out double offset) && float.IsFinite((float)offset)
                && Color(part, (string?)stop.Attribute("Color") ?? "") is { } color)
            {
                stops.Add(((float)offset, color));
            }
        }

        if (stops.Count == 0 || !converter.Spend(8L * stops.Count))
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A gradient has no stops; what it paints was left out.");
            return null;
        }

        bool linear = (string?)brush.Attribute("ColorInterpolationMode") == "ScRgbLinearInterpolation";
        (GradientStop[] prepared, PdfGradientInk? inks) = XpsGradient.Prepare(stops, linear);
        RgbaF32 last = prepared[^1].Color;
        XpsSolidBrush flat = new(new RgbaF32(last.R, last.G, last.B, last.A * opacity), inks is null ? null : new PdfInk(inks.Space, inks.Stops[^1]));
        TileMode spread = (string?)brush.Attribute("SpreadMethod") switch
        {
            "Reflect" => TileMode.Mirror,
            "Repeat" => TileMode.Repeat,
            _ => TileMode.Clamp,
        };
        Matrix3x2 transform = Transform(brush, "Transform", resources, part);
        if (transform.GetDeterminant() == 0)
        {
            // A brush with no area to lay out is its average colour (18.1.3 and 18.7.1).
            RgbaF32 mean = new XpsGradient(false, default, default, 0, prepared, spread, linear, transform, opacity).Average();
            return new XpsSolidBrush(new RgbaF32(mean.R, mean.G, mean.B, mean.A * opacity), null);
        }

        if (brush.Name.LocalName == "LinearGradientBrush")
        {
            if (Point(brush, "StartPoint") is not { } start || Point(brush, "EndPoint") is not { } end)
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, "A linear gradient lacks its start or end point; what it paints was left out.");
                return null;
            }

            return start == end ? flat : new XpsGradientBrush(new XpsGradient(false, start, end, 0, prepared, spread, linear, transform, opacity, inks));
        }

        if (Point(brush, "Center") is not { } center || Point(brush, "GradientOrigin") is not { } origin
            || !XpsValues.TryNumber((string?)brush.Attribute("RadiusX"), out double rx)
            || !XpsValues.TryNumber((string?)brush.Attribute("RadiusY"), out double ry))
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A radial gradient lacks its centre, origin or radii; what it paints was left out.");
            return null;
        }

        float radius = (float)rx, squash = (float)(ry / rx);
        if (!(radius > 0 && squash > 0 && float.IsFinite(radius) && float.IsFinite(squash)))
        {
            return flat;
        }

        // In the space where the ellipse is a circle of the x radius.
        origin.Y = center.Y + ((origin.Y - center.Y) / squash);
        Matrix3x2 ellipse = Matrix3x2.CreateScale(1, squash, center) * transform;

        // Rings repeat only around an origin inside the ellipse; one outside is brought just within it.
        float distance = Vector2.Distance(origin, center);
        if (spread != TileMode.Clamp && distance >= radius * 0.99f)
        {
            origin = center + ((origin - center) * (radius * 0.99f / distance));
        }

        return new XpsGradientBrush(new XpsGradient(true, origin, center, radius, prepared, spread, linear, ellipse, opacity, inks));
    }

    private static Vector2? Point(XElement element, string name) =>
        XpsValues.Numbers((string?)element.Attribute(name), 2) is [var x, var y] && float.IsFinite((float)x) && float.IsFinite((float)y)
            ? new Vector2((float)x, (float)y)
            : null;

    /// <summary>An ImageBrush or VisualBrush (ECMA-388 13.2 to 13.4).</summary>
    private XpsBrush? TileBrush(XElement brush, float opacity, XpsResources resources, string part)
    {
        if (XpsValues.Numbers((string?)brush.Attribute("Viewbox"), 4) is not [_, _, > 0, > 0] box
            || XpsValues.Numbers((string?)brush.Attribute("Viewport"), 4) is not [_, _, > 0, > 0] port)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A tiling brush lacks its viewbox or viewport.");
            return null;
        }

        RectF viewbox = new((float)box[0], (float)box[1], (float)box[2], (float)box[3]);
        RectF viewport = new((float)port[0], (float)port[1], (float)port[2], (float)port[3]);
        string mode = (string?)brush.Attribute("TileMode") switch { "Tile" => "Tile", "FlipX" => "FlipX", "FlipY" => "FlipY", "FlipXY" => "FlipXY", _ => "None" };
        Matrix3x2 transform = Transform(brush, "Transform", resources, part);
        if (transform.GetDeterminant() == 0)
        {
            return null;
        }

        if (!Sized(viewport) || !Sized(viewbox))
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A tiling brush's viewbox or viewport is too small or too large to draw.");
            return null;
        }

        if (brush.Name.LocalName == "ImageBrush")
        {
            if (Picture(brush, part) is not { } picture)
            {
                return null;
            }

            double sx = port[2] / box[2], sy = port[3] / box[3];
            if (mode == "None")
            {
                RectF destination = new(
                    (float)(port[0] - (box[0] * sx)), (float)(port[1] - (box[1] * sy)), (float)(picture.Width * sx), (float)(picture.Height * sy));
                return new XpsImageBrush(picture, transform, viewport, destination, opacity);
            }

            PdfFormXObject image = Tile(viewbox, viewport, renderer => renderer.DrawPicture(
                picture, new RectF(0, 0, (float)picture.Width, (float)picture.Height), 1));
            return new XpsTileBrush(image, transform, viewport, mode, opacity);
        }

        if (Property(brush, "Visual", resources, part) is not { Element: { } visual } content)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A visual brush has no visual.");
            return null;
        }

        if (depth >= MaxBrushDepth)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "Visual brushes are nested too deeply; the inner ones were left out.");
            return null;
        }

        PdfFormXObject drawn = Tile(viewbox, viewport, renderer => renderer.Element(visual, content.Resources, content.Part));
        return new XpsTileBrush(drawn, transform, viewport, mode, opacity);

        static bool Sized(RectF r) => float.IsFinite(r.X) && float.IsFinite(r.Y) && r.Width is > 1e-4f and < 1e7f && r.Height is > 1e-4f and < 1e7f;
    }

    private XpsPicture? Picture(XElement brush, string part)
    {
        if ((string?)brush.Attribute("ImageSource") is not { } source)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "An image brush lacks its picture.");
            return null;
        }

        string? profile = null;
        if (source.StartsWith("{ColorConvertedBitmap ", StringComparison.Ordinal))
        {
            // {ColorConvertedBitmap image profile} (15.3.7)
            string[] uris = source.Trim().TrimEnd('}').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            (source, profile) = (uris.ElementAtOrDefault(1) ?? "", uris.ElementAtOrDefault(2));
        }

        return converter.Assets.Picture(part, source, profile);
    }

    private void DrawPicture(XpsPicture picture, RectF destination, float opacity)
    {
        if (picture.XObject is { } written)
        {
            canvas.DrawImageObject(written, destination, opacity);
        }
        else
        {
            canvas.DrawImage(picture.Image, destination, new SamplingOptions { Filter = ResampleFilter.Bilinear }, new SolidPaint(new RgbaF32(1, 1, 1, 1)) { Opacity = opacity });
        }
    }

    /// <summary>
    /// A form the size of the viewport showing what is in the viewbox, drawn once by <paramref name="draw"/> in the viewbox's
    /// coordinates: a transparency group, so that an opacity fades it as one.
    /// </summary>
    private PdfFormXObject Tile(RectF viewbox, RectF viewport, Action<XpsPageRenderer> draw)
    {
        PdfDocument document = converter.Pdf;
        PdfCanvas inner = PdfCanvas.ForForm(document, viewport.Width, viewport.Height);
        using (inner)
        {
            inner.RunsCarryOwnText = true;
            inner.Concat(Matrix3x2.CreateTranslation(-viewbox.X, -viewbox.Y) * Matrix3x2.CreateScale(viewport.Width / viewbox.Width, viewport.Height / viewbox.Height));
            inner.ClipRect(viewbox);
            draw(new XpsPageRenderer(converter, inner, cancellationToken) { depth = depth + 1 });
        }

        foreach (PdfWarning warning in inner.Warnings)
        {
            converter.Warn(warning.Code, warning.Message);
        }

        PdfStream form = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfReal(viewport.Width), new PdfReal(viewport.Height) },
            ["Resources"] = inner.FormResources.Clone(),
            ["Group"] = new PdfDictionary { ["S"] = PdfName.Get("Transparency"), ["CS"] = PdfName.Get("DeviceRGB") },
        });

        form.SetDecodedBytes(inner.FormContent ?? []);
        return new PdfFormXObject(form, document.Objects.Add(form), viewport.Width, viewport.Height, []);
    }

    /// <summary>
    /// Saves a layer for an element's opacity mask, or for its opacity when it draws <paramref name="several"/> things that
    /// fade as one, and takes the opacity over; false when none was needed. A mask of one colour is an opacity.
    /// </summary>
    private bool Layer(XElement element, XpsResources resources, string part, ref float opacity, bool several)
    {
        XpsBrush? mask = Brush(element, "OpacityMask", resources, part);
        if (mask is XpsSolidBrush solid)
        {
            opacity *= Math.Clamp(solid.Color.A, 0, 1);
            mask = null;
        }

        if (mask is null && !(several && opacity < 1))
        {
            return false;
        }

        // A gradient's alpha is drawn as gray, which needs no mask of its own inside the mask.
        SoftMask? soft = mask switch
        {
            null => null,
            XpsGradientBrush g => new SoftMask(_ => Cover(new XpsGradientBrush(g.Gradient.AsMask(1))), SoftMaskKind.Luminosity, null, null),
            _ => new SoftMask(_ => Cover(mask), SoftMaskKind.Alpha, null, null),
        };
        canvas.SaveLayer(new LayerOptions { Opacity = opacity, Mask = soft });
        opacity = 1;
        return true;
    }

    /// <summary>Paints everything the clip leaves with a mask's brush.</summary>
    private void Cover(XpsBrush brush)
    {
        if (!Matrix3x2.Invert(canvas.Matrix, out Matrix3x2 back))
        {
            return;
        }

        RectF clip = canvas.DeviceClipBounds;
        Vector2[] corners =
        [
            Vector2.Transform(new Vector2(clip.Left, clip.Top), back),
            Vector2.Transform(new Vector2(clip.Right, clip.Top), back),
            Vector2.Transform(new Vector2(clip.Right, clip.Bottom), back),
            Vector2.Transform(new Vector2(clip.Left, clip.Bottom), back),
        ];
        Paint(brush, DrawingPath.Polygon(corners), null, 1);
    }
}
