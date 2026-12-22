using System.Numerics;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

using DrawingPath = Egami.Drawing.Path;

namespace Egap.Pdf.Xps;

/// <summary>Draws one fixed page's markup on a canvas in XPS units: canvases, paths and their brushes (ECMA-388 10 to 15).</summary>
internal sealed partial class XpsPageRenderer(XpsConverter converter, PdfCanvas canvas, CancellationToken cancellationToken)
{
    public void Page(XElement page, string part)
    {
        Children(page, Resources(page, XpsResources.None, part), part);
    }

    private void Children(XElement parent, XpsResources resources, string part)
    {
        foreach (XElement element in parent.Elements())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = element.Name.LocalName;
            if (element.Name.NamespaceName != converter.Dialect.Markup)
            {
                Unknown(element);
            }
            else if (name is "Path" or "Glyphs")
            {
                Leaf(element, resources, part);
            }
            else if (name == "Canvas")
            {
                Group(element, resources, part);
            }
            else if (!name.Contains('.', StringComparison.Ordinal))
            {
                Unknown(element);
            }
        }
    }

    /// <summary>A Path or Glyphs element. One that turns out damaged, a font's table read late, takes nothing else with it.</summary>
    private void Leaf(XElement element, XpsResources resources, string part)
    {
        int saves = canvas.SaveCount;
        try
        {
            if (element.Name.LocalName == "Path")
            {
                Path(element, resources, part);
            }
            else
            {
                Glyphs(element, resources, part);
            }
        }
        catch (EgamiException e)
        {
            canvas.RestoreToCount(saves);
            canvas.GlyphOutlineWidth = 0;
            converter.Warn(PdfWarningCode.XpsContentSkipped, $"A {element.Name.LocalName} element cannot be drawn, so it was left out: {e.Message}");
        }
    }

    private void Unknown(XElement element) =>
        converter.Warn(PdfWarningCode.XpsContentSkipped, $"The element {element.Name.LocalName} is not part of XPS; it was left out.");

    /// <summary>A Canvas: its transform, clip and opacity apply to its children as one group (ECMA-388 14.1).</summary>
    private void Group(XElement element, XpsResources outer, string part)
    {
        XpsResources resources = Resources(element, outer, part);
        if (!Enter(element, resources, part))
        {
            return;
        }

        float opacity = Opacity(element);
        if (opacity < 1)
        {
            canvas.SaveLayer(opacity);
        }

        Children(element, resources, part);
        if (opacity < 1)
        {
            canvas.Restore();
        }

        canvas.Restore();
    }

    private void Path(XElement element, XpsResources resources, string part)
    {
        if (Property(element, "Data", resources, part) is not { } data || Geometry(data) is not { } geometry)
        {
            return;
        }

        XpsBrush? fill = Brush(element, "Fill", resources, part);
        XpsBrush? stroke = Brush(element, "Stroke", resources, part);
        Stroke? pen = stroke is null ? null : Pen(element);
        if (fill is null && pen is null)
        {
            return;
        }

        if (!Enter(element, resources, part))
        {
            return;
        }

        // An element drawn twice over, filled and stroked, fades as one.
        float opacity = Opacity(element);
        bool layer = opacity < 1 && fill is not null && pen is not null;
        if (layer)
        {
            canvas.SaveLayer(opacity);
            opacity = 1;
        }

        if (fill is not null && !geometry.Fill.IsEmpty)
        {
            Paint(fill, geometry.Fill, null, opacity);
        }

        if (pen is not null && !geometry.Stroke.IsEmpty)
        {
            Paint(stroke!, geometry.Stroke, pen, opacity);
        }

        if (layer)
        {
            canvas.Restore();
        }

        canvas.Restore();
    }

    private void Paint(XpsBrush brush, DrawingPath path, Stroke? pen, float opacity)
    {
        if (brush is XpsSolidBrush solid)
        {
            SolidPaint paint = new(solid.Color) { Opacity = opacity };
            if (pen is null)
            {
                canvas.FillPath(path, paint);
            }
            else
            {
                canvas.StrokePath(path, pen, paint);
            }
        }
        else if (brush is XpsImageBrush image)
        {
            canvas.Save();
            canvas.ClipPath(pen is null ? path : pen.ToPath(path, 4));
            canvas.Concat(image.Transform);
            canvas.ClipRect(image.Viewport);
            canvas.DrawImage(image.Picture.Image, image.Destination, new SamplingOptions { Filter = ResampleFilter.Bilinear }, new SolidPaint(new RgbaF32(1, 1, 1, 1)) { Opacity = opacity * image.Opacity });
            canvas.Restore();
        }
    }

    /// <summary>The pen of a path's stroke (ECMA-388 18.6); null when it draws nothing.</summary>
    private Stroke? Pen(XElement element)
    {
        float width = (float)XpsValues.Number((string?)element.Attribute("StrokeThickness"), 1);
        if (width <= 0)
        {
            return null;
        }

        DashPattern? dash = Dashes(element, width);
        string start = (string?)element.Attribute("StrokeStartLineCap") ?? "Flat";
        string end = (string?)element.Attribute("StrokeEndLineCap") ?? "Flat";
        string between = (string?)element.Attribute("StrokeDashCap") ?? "Flat";

        // PDF has one cap for a line's ends and its dashes, and no triangle.
        string cap = dash is null ? start : between;
        if (start != end || (dash is not null && between != start) || cap == "Triangle")
        {
            converter.Warn(PdfWarningCode.XpsFeatureIgnored, "Line caps that differ between a line's ends and dashes, or are triangles, are drawn approximately.");
        }

        return new Stroke(width)
        {
            Cap = cap switch
            {
                "Round" or "Triangle" => LineCap.Round,
                "Square" => LineCap.Square,
                _ => LineCap.Butt,
            },
            Join = (string?)element.Attribute("StrokeLineJoin") switch
            {
                "Bevel" => LineJoin.Bevel,
                "Round" => LineJoin.Round,
                _ => LineJoin.Miter,
            },
            MiterLimit = (float)Math.Max(1, XpsValues.Number((string?)element.Attribute("StrokeMiterLimit"), 10)),
            Dash = dash,
        };
    }

    /// <summary>The dash pattern, its lengths given in multiples of the thickness.</summary>
    private static DashPattern? Dashes(XElement element, float width)
    {
        if ((string?)element.Attribute("StrokeDashArray") is not { } text)
        {
            return null;
        }

        string[] tokens = text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || tokens.Length % 2 != 0 || tokens.Length > 1000)
        {
            return null;
        }

        float[] lengths = new float[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!XpsValues.TryNumber(tokens[i], out double length) || length < 0)
            {
                return null;
            }

            lengths[i] = (float)length * width;
        }

        float phase = (float)XpsValues.Number((string?)element.Attribute("StrokeDashOffset"), 0) * width;
        return lengths.All(float.IsFinite) && float.IsFinite(phase) ? new DashPattern(lengths, phase) : null;
    }

    /// <summary>
    /// Saves the canvas and applies an element's transform and then its clip, which is in the transformed space; false,
    /// with nothing saved, when the transform flattens everything away.
    /// </summary>
    private bool Enter(XElement element, XpsResources resources, string part)
    {
        Matrix3x2 transform = Transform(element, "RenderTransform", resources, part);
        // Transforms multiply as canvases nest: one that flattens or runs out of range leaves nothing to see.
        Matrix3x2 total = transform * canvas.Matrix;
        if (transform.GetDeterminant() == 0 || !(Math.Abs(total.M11) + Math.Abs(total.M12) + Math.Abs(total.M21) + Math.Abs(total.M22) + Math.Abs(total.M31) + Math.Abs(total.M32) < 1e12f))
        {
            return false;
        }

        canvas.Save();
        canvas.Concat(transform);
        if (Property(element, "Clip", resources, part) is { } clip && Geometry(clip) is { } geometry)
        {
            canvas.ClipPath(geometry.Fill);
        }

        if (element.Attribute("OpacityMask") is not null || element.Element(element.Name.Namespace + (element.Name.LocalName + ".OpacityMask")) is not null)
        {
            converter.Warn(PdfWarningCode.XpsFeatureIgnored, "Opacity masks are not applied yet.");
        }

        return true;
    }

    private static float Opacity(XElement element) => (float)Math.Clamp(XpsValues.Number((string?)element.Attribute("Opacity"), 1), 0, 1);

    /// <summary>The resources in scope inside an element: those outside it and its own dictionary's (ECMA-388 14.2).</summary>
    private XpsResources Resources(XElement element, XpsResources outer, string part)
    {
        XElement? dictionary = element.Element(element.Name.Namespace + (element.Name.LocalName + ".Resources"))
            ?.Element(element.Name.Namespace + "ResourceDictionary");
        if (dictionary is null)
        {
            return outer;
        }

        if ((string?)dictionary.Attribute("Source") is { } source)
        {
            // A remote dictionary's references resolve against its own part (14.2.3.1).
            part = XpsPackage.Resolve(part, source);
            dictionary = converter.Markup(part, "ResourceDictionary");
            if (dictionary is null)
            {
                return outer;
            }
        }

        return outer.With(dictionary, XName.Get("Key", converter.Dialect.ResourceKey), part);
    }

    /// <summary>A property given as an attribute, a resource reference or a property element; null when not given.</summary>
    private XpsProperty? Property(XElement element, string name, XpsResources resources, string part)
    {
        if ((string?)element.Attribute(name) is { } text)
        {
            if (!text.StartsWith("{StaticResource ", StringComparison.Ordinal) || !text.EndsWith('}'))
            {
                return new XpsProperty(text, null, resources, part);
            }

            string key = text["{StaticResource ".Length..^1].Trim();
            if (resources.Find(key) is { } found)
            {
                return new XpsProperty(null, found.Element, found.Scope, found.Part);
            }

            converter.Warn(PdfWarningCode.XpsContentSkipped, $"There is no resource named {key}.");
            return null;
        }

        XElement? child = element.Element(element.Name.Namespace + (element.Name.LocalName + "." + name))?.Elements().FirstOrDefault();
        return child is null ? null : new XpsProperty(null, child, resources, part);
    }

    private Matrix3x2 Transform(XElement element, string name, XpsResources resources, string part)
    {
        if (Property(element, name, resources, part) is not { } value)
        {
            return Matrix3x2.Identity;
        }

        string? text = value.Text ?? (value.Element!.Name.LocalName == "MatrixTransform" ? (string?)value.Element.Attribute("Matrix") : null);
        if (XpsValues.Matrix(text) is { } matrix)
        {
            return matrix;
        }

        converter.Warn(PdfWarningCode.XpsContentSkipped, "A transform is not a valid matrix; it was not applied.");
        return Matrix3x2.Identity;
    }

    private XpsGeometry? Geometry(XpsProperty value)
    {
        XpsGeometry geometry;
        bool valid;
        if (value.Text is { } text)
        {
            geometry = XpsGeometry.Parse(text, out valid);
        }
        else if (value.Element!.Name.LocalName == "PathGeometry")
        {
            geometry = XpsGeometry.FromElement(value.Element, Transform(value.Element, "Transform", value.Resources, value.Part), out valid);
        }
        else
        {
            return null;
        }

        if (!valid)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A path's geometry is not valid; it was drawn as far as it could be read.");
        }

        return geometry;
    }

    /// <summary>The brush of a property; null when it has none or it cannot be drawn.</summary>
    private XpsBrush? Brush(XElement element, string name, XpsResources resources, string part)
    {
        if (Property(element, name, resources, part) is not { } value)
        {
            return null;
        }

        if (value.Text is { } text)
        {
            return Color(text) is { } color ? new XpsSolidBrush(color) : null;
        }

        XElement brush = value.Element!;
        float opacity = Opacity(brush);
        switch (brush.Name.LocalName)
        {
            case "SolidColorBrush":
                return Color((string?)brush.Attribute("Color") ?? "") is { } color
                    ? new XpsSolidBrush(new RgbaF32(color.R, color.G, color.B, color.A * opacity))
                    : null;
            case "ImageBrush":
                return ImageBrush(brush, opacity, value.Resources, value.Part);
            case "LinearGradientBrush" or "RadialGradientBrush":
                converter.Warn(PdfWarningCode.XpsFeatureIgnored, "Gradients are drawn as one colour for now.");
                return Average(brush, opacity);
            default:
                converter.Warn(PdfWarningCode.XpsFeatureIgnored, $"The brush {brush.Name.LocalName} is not drawn yet.");
                return null;
        }
    }

    private RgbaF32? Color(string text)
    {
        RgbaF32? color = XpsColors.Parse(text, out bool approximate);
        if (color is null)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A colour is not valid; what it paints was left out.");
        }
        else if (approximate)
        {
            converter.Warn(PdfWarningCode.XpsFeatureIgnored, "ContextColor colours are converted without their ICC profiles for now.");
        }

        return color;
    }

    private XpsSolidBrush? Average(XElement gradient, float opacity)
    {
        Vector4 sum = default;
        int count = 0;
        foreach (XElement stop in gradient.Descendants(gradient.Name.Namespace + "GradientStop"))
        {
            if (Color((string?)stop.Attribute("Color") ?? "") is { } c)
            {
                sum += new Vector4(c.R, c.G, c.B, c.A);
                count++;
            }
        }

        if (count == 0)
        {
            return null;
        }

        sum /= count;
        return new XpsSolidBrush(new RgbaF32(sum.X, sum.Y, sum.Z, sum.W * opacity));
    }

    private XpsImageBrush? ImageBrush(XElement brush, float opacity, XpsResources resources, string part)
    {
        if ((string?)brush.Attribute("ImageSource") is not { } source
            || XpsValues.Numbers((string?)brush.Attribute("Viewbox"), 4) is not [_, _, > 0, > 0] viewbox
            || XpsValues.Numbers((string?)brush.Attribute("Viewport"), 4) is not [_, _, > 0, > 0] viewport)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "An image brush lacks its picture, viewbox or viewport.");
            return null;
        }

        if (source.StartsWith("{ColorConvertedBitmap ", StringComparison.Ordinal))
        {
            // {ColorConvertedBitmap image profile}
            source = source.TrimEnd('}').Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? "";
            converter.Warn(PdfWarningCode.XpsFeatureIgnored, "A picture's separate ICC profile is not applied yet.");
        }

        if (((string?)brush.Attribute("TileMode") ?? "None") != "None")
        {
            converter.Warn(PdfWarningCode.XpsFeatureIgnored, "Tiled brushes are drawn once for now.");
        }

        if (converter.Assets.Picture(part, source) is not { } picture)
        {
            return null;
        }

        Matrix3x2 transform = Transform(brush, "Transform", resources, part);
        double sx = viewport[2] / viewbox[2], sy = viewport[3] / viewbox[3];
        RectF destination = new(
            (float)(viewport[0] - (viewbox[0] * sx)), (float)(viewport[1] - (viewbox[1] * sy)), (float)(picture.Width * sx), (float)(picture.Height * sy));
        RectF clip = new((float)viewport[0], (float)viewport[1], (float)viewport[2], (float)viewport[3]);
        return transform.GetDeterminant() == 0 ? null : new XpsImageBrush(picture, transform, clip, destination, opacity);
    }

    /// <summary>A property's text, or its element with what that element's references see.</summary>
    private readonly record struct XpsProperty(string? Text, XElement? Element, XpsResources Resources, string Part);

    private abstract record XpsBrush;

    private sealed record XpsSolidBrush(RgbaF32 Color) : XpsBrush;

    private sealed record XpsImageBrush(XpsPicture Picture, Matrix3x2 Transform, RectF Viewport, RectF Destination, float Opacity) : XpsBrush;
}
