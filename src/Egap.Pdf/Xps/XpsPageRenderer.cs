using System.Numerics;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Operations;
using Egami.Pixels;

using DrawingPath = Egami.Drawing.Path;

namespace Egap.Pdf.Xps;

/// <summary>Draws one fixed page's markup on a canvas in XPS units: canvases, paths and their brushes (ECMA-388 10 to 15).</summary>
internal sealed partial class XpsPageRenderer(XpsConverter converter, PdfCanvas canvas, CancellationToken cancellationToken, XpsPageMarks? marks = null)
{
    /// <summary>
    /// The most canvases one inside another, those of the visual brushes around them counted: each one is drawn on the stack.
    /// A part nests at most <see cref="XpsMarkup.MaxDepth"/> elements.
    /// </summary>
    private const int MaxNesting = 512;

    /// <summary>What a dot, a figure of no length, costs to draw: a circle's worth of curves.</summary>
    private const int DotCost = 128;

    /// <summary>How many visual brushes this renderer's content is inside.</summary>
    private int depth;

    /// <summary>How many canvases what is being drawn is inside.</summary>
    private int nesting;

    public void Page(XElement page, string part)
    {
        if ((string?)page.Attribute("Name") is { Length: > 0 } name && marks?.Navigation is { } navigation)
        {
            // The page's own name is its top.
            PdfRectangle top = canvas.ToPage(canvas.DeviceClipBounds);
            navigation.Place(marks.Index, name, top.Left, top.Top);
        }

        Children(page, Resources(page, XpsResources.None, part), part);
    }

    private void Children(XElement parent, XpsResources resources, string part)
    {
        foreach (XElement element in parent.Elements())
        {
            Element(element, resources, part);
        }
    }

    private void Element(XElement element, XpsResources resources, string part)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = element.Name.LocalName;
        if (element.Name.NamespaceName != converter.Dialect.Markup)
        {
            Unknown(element);
        }
        else if (name is "Path" or "Glyphs" or "Canvas")
        {
            if (!converter.Spend(16))
            {
                return;
            }

            if (marks is null)
            {
                Draw(element, resources, part);
            }
            else
            {
                Marked(element, resources, part);
            }
        }
        else if (!name.Contains('.', StringComparison.Ordinal))
        {
            Unknown(element);
        }
    }

    private void Draw(XElement element, XpsResources resources, string part)
    {
        if (element.Name.LocalName == "Canvas")
        {
            Group(element, resources, part);
        }
        else
        {
            Leaf(element, resources, part);
        }
    }

    /// <summary>An element of the page itself, with its name, its hyperlink and its place in the structure (ECMA-388 16).</summary>
    private void Marked(XElement element, XpsResources resources, string part)
    {
        string? name = (string?)element.Attribute("Name") is { Length: > 0 } given ? given : null;
        XpsTarget? target = (string?)element.Attribute("FixedPage.NavigateUri") is { } uri ? marks!.Navigation?.Target(part, uri) : null;
        XpsPageMarks.State before = marks!.Enter(name, target);

        // A canvas with a layer is marked as one: what is inside a layer cannot be marked apart.
        bool group = element.Name.LocalName == "Canvas";
        bool open = false;
        string? alternate = (string?)element.Attribute("AutomationProperties.Name") ?? (string?)element.Attribute("AutomationProperties.HelpText");

        // So is a picture of its own with a text for it, when the structure refers to nothing inside it (16.4).
        if (marks.Tagging && !marks.Open && (!group || Fades(element) || (alternate is not null && (marks.Named(name) is not null || ReferredTo(element) is null))))
        {
            bool text = element.Name.LocalName == "Glyphs" || (group && element.Descendants(element.Name.Namespace + "Glyphs").Any());
            bool figure = !text && (alternate is not null || Pictured(element, resources, part));
            marks.Begin(group ? name ?? ReferredTo(element) : name, text, figure, alternate);
            open = true;
        }

        Draw(element, resources, part);
        if (open)
        {
            marks.End();
        }

        marks.Leave(before, name);
    }

    private static bool Fades(XElement element) =>
        Opacity(element) < 1 || element.Attribute("OpacityMask") is not null || element.Element(element.Name.Namespace + "Canvas.OpacityMask") is not null;

    /// <summary>The first name inside a canvas that the structure refers to.</summary>
    private string? ReferredTo(XElement canvasElement) =>
        canvasElement.Descendants().Select(e => (string?)e.Attribute("Name")).FirstOrDefault(n => marks!.Named(n) is not null);

    private bool Pictured(XElement element, XpsResources resources, string part) =>
        element.Name.LocalName == "Path" && Property(element, "Fill", resources, part) is { Element.Name.LocalName: "ImageBrush" };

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
            (canvas.Ink, canvas.GradientInk) = (null, null);
            converter.Warn(PdfWarningCode.XpsContentSkipped, $"A {element.Name.LocalName} element cannot be drawn, so it was left out: {e.Message}");
        }
    }

    private void Unknown(XElement element) =>
        converter.Warn(PdfWarningCode.XpsContentSkipped, $"The element {element.Name.LocalName} is not part of XPS; it was left out.");

    /// <summary>A Canvas: its transform, clip and opacity apply to its children as one group (ECMA-388 14.1).</summary>
    private void Group(XElement element, XpsResources outer, string part)
    {
        if (nesting >= MaxNesting)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "Canvases are nested too deeply; the inner ones were left out.");
            return;
        }

        XpsResources resources = Resources(element, outer, part);
        if (!Enter(element, resources, part))
        {
            return;
        }

        float opacity = Opacity(element);
        bool layer = Layer(element, resources, part, ref opacity, true);
        nesting++;
        Children(element, resources, part);
        nesting--;
        if (layer)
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
        if (pen is null)
        {
            // A stroke of no width draws nothing, whatever its brush.
            stroke = null;
        }

        // An area that draws nothing can still be a link's; its clip bounds it.
        if (marks is { Wants: true } && Enter(element, resources, part))
        {
            float half = (float)XpsValues.Number((string?)element.Attribute("StrokeThickness"), 1) / 2;
            Matrix3x2 total = canvas.Matrix;
            if (!geometry.Fill.IsEmpty)
            {
                marks.Cover(geometry.Fill.Bounds, total);
            }

            if (stroke is not null && !geometry.Stroke.IsEmpty)
            {
                RectF line = geometry.Stroke.Bounds;
                marks.Cover(new RectF(line.X - half, line.Y - half, line.Width + (2 * half), line.Height + (2 * half)), total);
            }

            canvas.Restore();
        }

        if (fill is null && stroke is null)
        {
            return;
        }

        if (!Enter(element, resources, part))
        {
            return;
        }

        // A stroke PDF's pen cannot draw is filled as its outline. Only that writes the dashes out, so only that pays for them.
        DrawingPath stroked = geometry.Stroke;
        DrawingPath? dots = null;
        if (pen is not null)
        {
            XpsCap start = Cap(element, "StrokeStartLineCap"), end = Cap(element, "StrokeEndLineCap"), between = Cap(element, "StrokeDashCap");
            dots = geometry.DotCount > 0 && converter.Spend((long)DotCost * geometry.DotCount) ? XpsStroke.Dots(geometry.Dots, pen.Width, start, end) : null;
            if (XpsStroke.NeedsOutline(geometry, pen, start, end, between) && converter.Spend(XpsStroke.Cost(stroked, pen)))
            {
                stroked = XpsStroke.Outline(geometry, pen, start, end, between, Scale());
                pen = null;
            }
        }

        // An element drawn twice over, filled and stroked, fades as one.
        float opacity = Opacity(element);
        bool layer = Layer(element, resources, part, ref opacity, fill is not null && stroke is not null);

        if (fill is not null && !geometry.Fill.IsEmpty)
        {
            Paint(fill, geometry.Fill, null, opacity);
        }

        if (stroke is not null && !stroked.IsEmpty)
        {
            Paint(stroke, stroked, pen, opacity);
        }

        if (stroke is not null && dots is { IsEmpty: false })
        {
            Paint(stroke, dots, null, opacity);
        }

        if (layer)
        {
            canvas.Restore();
        }

        canvas.Restore();
    }

    /// <summary>The pen of a path's stroke (ECMA-388 18.6); null when it draws nothing.</summary>
    private static Stroke? Pen(XElement element)
    {
        float width = (float)XpsValues.Number((string?)element.Attribute("StrokeThickness"), 1);
        if (width <= 0)
        {
            return null;
        }

        // PDF's pen has one cap for a line's ends and its dashes; where they differ, or are triangles, XpsStroke draws.
        DashPattern? dash = Dashes(element, width);
        return new Stroke(width)
        {
            Cap = Cap(element, "StrokeStartLineCap") switch
            {
                XpsCap.Round => LineCap.Round,
                XpsCap.Square => LineCap.Square,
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

    private static XpsCap Cap(XElement element, string name) => (string?)element.Attribute(name) switch
    {
        "Square" => XpsCap.Square,
        "Round" => XpsCap.Round,
        "Triangle" => XpsCap.Triangle,
        _ => XpsCap.Flat,
    };

    /// <summary>How much larger than the canvas's units things are drawn, and then some, for how finely curves are cut.</summary>
    private float Scale() => Math.Clamp(MathF.Sqrt(MathF.Abs(canvas.Matrix.GetDeterminant())), 1, 16) * 4;

    /// <summary>The most numbers of a StrokeDashArray that are read.</summary>
    private const int MaxDashes = 1000;

    /// <summary>The dash pattern, its lengths given in multiples of the thickness.</summary>
    private static DashPattern? Dashes(XElement element, float width)
    {
        if ((string?)element.Attribute("StrokeDashArray") is not { } text)
        {
            return null;
        }

        string[] tokens = text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || tokens.Length % 2 != 0 || tokens.Length > MaxDashes)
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
        float period = lengths.Sum();

        // Dashes and gaps of no length are a solid line (18.6.4.6), which PDF cannot say as a dash pattern.
        if (!float.IsFinite(period) || !float.IsFinite(phase) || period <= 0)
        {
            return null;
        }

        // PDF's phase is not negative.
        phase %= period;
        return new DashPattern(lengths, phase < 0 ? phase + period : phase);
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
            return converter.Assets.Resources(part, source) is { } remote ? outer.With(remote) : outer;
        }

        return outer.With(XpsResources.Read(dictionary, XName.Get("Key", converter.Dialect.ResourceKey), part));
    }

    /// <summary>A property given as an attribute, a resource reference or a property element; null when not given.</summary>
    private XpsProperty? Property(XElement element, string name, XpsResources resources, string part)
    {
        if ((string?)element.Attribute(name) is { } text)
        {
            if (element.Element(element.Name.Namespace + (element.Name.LocalName + "." + name)) is not null)
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, $"{element.Name.LocalName}.{name} is given twice; the attribute was used.");
            }

            text = text.TrimEnd();
            if (!text.StartsWith("{StaticResource ", StringComparison.Ordinal) || !text.EndsWith('}'))
            {
                return new XpsProperty(text, null, resources, part);
            }

            string key = text["{StaticResource ".Length..^1].Trim();
            if (resources.Find(key) is { } found)
            {
                return new XpsProperty(null, found.Element, found.Scope, found.Part, Shared: true);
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

        Matrix3x2? read;
        if (!value.Shared || !converter.Assets.Matrices.TryGetValue(value.Element!, out read))
        {
            read = XpsValues.Matrix(value.Text ?? (value.Element!.Name.LocalName == "MatrixTransform" ? (string?)value.Element.Attribute("Matrix") : null));
            if (value.Shared)
            {
                converter.Assets.Matrices[value.Element!] = read;
            }
        }

        if (read is { } matrix)
        {
            return matrix;
        }

        converter.Warn(PdfWarningCode.XpsContentSkipped, "A transform is not a valid matrix; it was not applied.");
        return Matrix3x2.Identity;
    }

    private XpsGeometry? Geometry(XpsProperty value)
    {
        XpsGeometry? geometry;
        if (!value.Shared)
        {
            geometry = ReadGeometry(value);
        }
        else
        {
            // Read once for all that refer to it. Only a transform given by reference makes it differ with where it is seen from.
            bool refers = ((string?)value.Element!.Attribute("Transform"))?.StartsWith('{') == true;
            (XElement, XpsResources?) key = (value.Element, refers ? value.Resources : null);
            if (!converter.Assets.Geometries.TryGetValue(key, out geometry))
            {
                converter.Assets.Geometries[key] = geometry = ReadGeometry(value);
            }
        }

        // A geometry many elements refer to is written for each of them.
        return geometry is not null && converter.Spend(8L * (geometry.Fill.Verbs.Length + geometry.Stroke.Verbs.Length)) ? geometry : null;
    }

    /// <summary>Reads a geometry, its size charged first: what has no segments still takes reading.</summary>
    private XpsGeometry? ReadGeometry(XpsProperty value)
    {
        XpsGeometry geometry;
        bool valid;
        if (value.Text is { } text)
        {
            if (!converter.Spend(text.Length / 8))
            {
                return null;
            }

            geometry = XpsGeometry.Parse(text, out valid);
        }
        else if (value.Element!.Name.LocalName == "PathGeometry")
        {
            if (!converter.Spend(0) || !converter.Spend(Size(value.Element) / 8))
            {
                return null;
            }

            geometry = XpsGeometry.FromElement(value.Element, Transform(value.Element, "Transform", value.Resources, value.Part), out valid);
        }
        else
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, $"A {value.Element.Name.LocalName} is used where a geometry is needed; it was left out.");
            return null;
        }

        if (!valid)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A path's geometry is not valid; it was drawn as far as it could be read.");
        }

        return geometry;
    }

    /// <summary>About how many characters of markup an element is. Allocates nothing.</summary>
    private static long Size(XElement element)
    {
        long size = 16;
        for (XAttribute? attribute = element.FirstAttribute; attribute is not null; attribute = attribute.NextAttribute)
        {
            size += attribute.Value.Length;
        }

        for (XNode? node = element.FirstNode; node is not null; node = node.NextNode)
        {
            if (node is XElement child)
            {
                size += Size(child);
            }
        }

        return size;
    }

    /// <summary>
    /// A property's text, or its element with what that element's references see; <c>Shared</c> when the element is a
    /// resource, which others may refer to too.
    /// </summary>
    private readonly record struct XpsProperty(string? Text, XElement? Element, XpsResources Resources, string Part, bool Shared = false);
}
