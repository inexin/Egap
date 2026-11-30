using System.Globalization;
using System.Xml.Linq;

using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>
/// Graphic properties (ODF 1.3 Part 3, 20) as DrawingML shape properties (ECMA-376 Part 1, 20.1): fills (solid, gradient,
/// hatch, bitmap), outlines (width, colour, dashes, caps, joins and arrowheads) and shadows.
/// </summary>
internal static class OdpGraphics
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace LoExt = LoExtNs;

    /// <summary>A colour element (a:srgbClr) with an alpha below 100 %.</summary>
    public static XElement Color(string hex, double? opacityPercent = null)
    {
        XElement color = new(A + "srgbClr", new XAttribute("val", hex));
        if (opacityPercent is { } opacity && opacity < 100)
        {
            color.Add(new XElement(A + "alpha", new XAttribute("val", Thousandths(Math.Clamp(opacity, 0, 100)))));
        }

        return color;
    }

    /// <summary>A solid fill of a colour.</summary>
    public static XElement Solid(string hex, double? opacityPercent = null) => new(A + "solidFill", Color(hex, opacityPercent));

    /// <summary>
    /// The fill the properties set (draw:fill and the properties of its kind), or null when they set none (the shape takes its
    /// placeholder's or nothing). <paramref name="image"/> gives the relationship id of a package picture.
    /// </summary>
    public static XElement? Fill(IReadOnlyDictionary<XName, string> properties, OdpStyles styles, Func<string, string?> image)
    {
        double? opacity = OdpValues.Percent(properties.Get(DrawNs, "opacity"));
        string? transparency = properties.Get(DrawNs, "transparency");
        if (opacity is null && OdpValues.Percent(transparency) is { } transparent)
        {
            opacity = 100 - transparent;
        }

        string fillColor = OdpValues.Hex(properties.Get(DrawNs, "fill-color")) ?? "99CCFF";
        switch (properties.Get(DrawNs, "fill"))
        {
            case null:
                return null;
            case "none":
                return new XElement(A + "noFill");
            case "solid":
                return Solid(fillColor, opacity);
            case "gradient" when styles.Named("gradient", properties.Get(DrawNs, "fill-gradient-name")) is { } gradient:
                return Gradient(gradient, opacity);
            case "hatch" when styles.Named("hatch", properties.Get(DrawNs, "fill-hatch-name")) is { } hatch:
                return Hatch(hatch, properties.Get(DrawNs, "fill-hatch-solid") == "true" ? fillColor : null, opacity);
            case "bitmap" when styles.Named("fill-image", properties.Get(DrawNs, "fill-image-name")) is { } bitmap
                && bitmap.Attr(XLinkNs, "href") is { } href && image(href) is { } id:
                return Bitmap(id, properties, opacity);
            default:
                return Solid(fillColor, opacity);
        }
    }

    /// <summary>A gradient (draw:gradient, ODF 1.3 Part 3, 16.40.1) as a:gradFill.</summary>
    public static XElement Gradient(XElement gradient, double? opacity)
    {
        string start = Intensity(OdpValues.Hex(gradient.Attr(DrawNs, "start-color")) ?? "000000", gradient.Attr(DrawNs, "start-intensity"));
        string end = Intensity(OdpValues.Hex(gradient.Attr(DrawNs, "end-color")) ?? "FFFFFF", gradient.Attr(DrawNs, "end-intensity"));
        double border = Math.Clamp(OdpValues.Percent(gradient.Attr(DrawNs, "border")) ?? 0, 0, 100);
        double angle = OdpValues.Degrees(gradient.Attr(DrawNs, "angle"), tenths: true) ?? 0;
        string style = gradient.Attr(DrawNs, "style") ?? "linear";

        XElement Stop(double position, string hex) => new(A + "gs", new XAttribute("pos", Thousandths(position)), Color(hex, opacity));

        XElement stops = new(A + "gsLst");
        XElement fill = new(A + "gradFill", new XAttribute("rotWithShape", "1"), stops);
        switch (style)
        {
            case "axial":
                // The start colour at both edges, the end colour along the middle.
                stops.Add(Stop(0, start), Stop(border / 2, start), Stop(50, end), Stop(100 - (border / 2), start), Stop(100, start));
                fill.Add(Linear(angle));
                break;
            case "radial" or "ellipsoid" or "square" or "rectangular":
                {
                    // The end colour at the centre, the start colour at the edge, past the border.
                    double cx = Math.Clamp(OdpValues.Percent(gradient.Attr(DrawNs, "cx")) ?? 50, 0, 100);
                    double cy = Math.Clamp(OdpValues.Percent(gradient.Attr(DrawNs, "cy")) ?? 50, 0, 100);
                    stops.Add(Stop(0, end), Stop(100 - border, start), Stop(100, start));
                    fill.Add(new XElement(A + "path", new XAttribute("path", style is "radial" or "ellipsoid" ? "circle" : "rect"),
                        new XElement(A + "fillToRect", new XAttribute("l", Thousandths(cx)), new XAttribute("t", Thousandths(cy)),
                            new XAttribute("r", Thousandths(100 - cx)), new XAttribute("b", Thousandths(100 - cy)))));
                    break;
                }

            default:
                stops.Add(Stop(0, start), Stop(border, start), Stop(100, end));
                fill.Add(Linear(angle));
                break;
        }

        // Stops at the same place with the same colour say nothing more.
        List<XElement> list = [.. stops.Elements()];
        for (int i = list.Count - 1; i > 0; i--)
        {
            if (XNode.DeepEquals(list[i], list[i - 1]))
            {
                list[i].Remove();
            }
        }

        return fill;
    }

    /// <summary>A hatch (draw:hatch) as the nearest pattern fill.</summary>
    public static XElement Hatch(XElement hatch, string? background, double? opacity)
    {
        string color = OdpValues.Hex(hatch.Attr(DrawNs, "color")) ?? "000000";
        double rotation = ((OdpValues.Degrees(hatch.Attr(DrawNs, "rotation"), tenths: true) ?? 0) % 180 + 180) % 180;
        string style = hatch.Attr(DrawNs, "style") ?? "single";
        bool diagonal = rotation is > 22.5 and < 67.5 or > 112.5 and < 157.5;
        string preset = style == "single"
            ? rotation switch
            {
                < 22.5 or >= 157.5 => "horz",
                < 67.5 => "upDiag",
                < 112.5 => "vert",
                _ => "dnDiag",
            }
            : diagonal ? "diagCross" : "cross";
        return new XElement(A + "pattFill", new XAttribute("prst", preset),
            new XElement(A + "fgClr", Color(color, opacity)),
            new XElement(A + "bgClr", background is null ? Color("FFFFFF", 0) : Color(background, opacity)));
    }

    /// <summary>A bitmap fill: stretched, or tiled at its size and reference point.</summary>
    public static XElement Bitmap(string id, IReadOnlyDictionary<XName, string> properties, double? opacity)
    {
        XElement blip = new(A + "blip", new XAttribute(PptxNames.R + "embed", id));
        if (opacity is { } alpha && alpha < 100)
        {
            blip.Add(new XElement(A + "alphaModFix", new XAttribute("amt", Thousandths(alpha))));
        }

        XElement fill = new(A + "blipFill", new XAttribute("dpi", "0"), new XAttribute("rotWithShape", "1"), blip);
        if (properties.Get(StyleNs, "repeat") == "repeat")
        {
            double sx = OdpValues.Percent(properties.Get(DrawNs, "fill-image-width")) ?? 100;
            double sy = OdpValues.Percent(properties.Get(DrawNs, "fill-image-height")) ?? 100;
            fill.Add(new XElement(A + "tile", new XAttribute("tx", "0"), new XAttribute("ty", "0"),
                new XAttribute("sx", Thousandths(sx)), new XAttribute("sy", Thousandths(sy)), new XAttribute("flip", "none"),
                new XAttribute("algn", Alignment(properties.Get(DrawNs, "fill-image-ref-point")))));
        }
        else
        {
            fill.Add(new XElement(A + "stretch", new XElement(A + "fillRect")));
        }

        return fill;
    }

    /// <summary>The outline the properties set (a:ln), or null when they set none.</summary>
    public static XElement? Line(IReadOnlyDictionary<XName, string> properties, OdpStyles styles)
    {
        string? stroke = properties.Get(DrawNs, "stroke");
        if (stroke is null && properties.Get(SvgNs, "stroke-width") is null && properties.Get(SvgNs, "stroke-color") is null)
        {
            return null;
        }

        long width = Math.Max(0, OdpValues.Emus(properties.Get(SvgNs, "stroke-width")) ?? 0);
        XElement line = new(A + "ln", new XAttribute("w", width));
        if (properties.Get(SvgNs, "stroke-linecap") is { } cap)
        {
            line.Add(new XAttribute("cap", cap switch { "round" => "rnd", "square" => "sq", _ => "flat" }));
        }

        if (stroke == "none")
        {
            line.Add(new XElement(A + "noFill"));
            return line;
        }

        double? opacity = OdpValues.Percent(properties.Get(SvgNs, "stroke-opacity"));
        line.Add(Solid(OdpValues.Hex(properties.Get(SvgNs, "stroke-color")) ?? "000000", opacity));
        if (stroke == "dash" && styles.Named("stroke-dash", properties.Get(DrawNs, "stroke-dash")) is { } dash)
        {
            line.Add(Dash(dash, width));
        }

        switch (properties.Get(DrawNs, "stroke-linejoin"))
        {
            case "round":
                line.Add(new XElement(A + "round"));
                break;
            case "bevel":
                line.Add(new XElement(A + "bevel"));
                break;
            case "miter":
                line.Add(new XElement(A + "miter", new XAttribute("lim", "800000")));
                break;
        }

        if (Arrowhead("headEnd", properties.Get(DrawNs, "marker-start"), properties.Get(DrawNs, "marker-start-width"), width, styles) is { } head)
        {
            line.Add(head);
        }

        if (Arrowhead("tailEnd", properties.Get(DrawNs, "marker-end"), properties.Get(DrawNs, "marker-end-width"), width, styles) is { } tail)
        {
            line.Add(tail);
        }

        return line;
    }

    /// <summary>The shadow the properties set, as an a:effectLst with an outer shadow; or null.</summary>
    public static XElement? Shadow(IReadOnlyDictionary<XName, string> properties)
    {
        if (properties.Get(DrawNs, "shadow") != "visible")
        {
            return null;
        }

        long dx = OdpValues.Emus(properties.Get(DrawNs, "shadow-offset-x")) ?? 0;
        long dy = OdpValues.Emus(properties.Get(DrawNs, "shadow-offset-y")) ?? 0;
        long blur = OdpValues.Emus(properties.Get(LoExt, "shadow-blur")) ?? 0;
        double distance = Math.Sqrt(((double)dx * dx) + ((double)dy * dy));
        double direction = distance == 0 ? 0 : (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
        double? opacity = OdpValues.Percent(properties.Get(DrawNs, "shadow-opacity"));
        string color = OdpValues.Hex(properties.Get(DrawNs, "shadow-color")) ?? "808080";
        return new XElement(A + "effectLst", new XElement(A + "outerShdw",
            new XAttribute("blurRad", Math.Max(0, blur)), new XAttribute("dist", (long)Math.Round(distance)),
            new XAttribute("dir", (long)Math.Round(direction * 60000) % 21600000), new XAttribute("algn", "tl"), new XAttribute("rotWithShape", "0"),
            Color(color, opacity ?? 100)));
    }

    /// <summary>A number of thousandths of a percent (DrawingML's ST_Percentage) as XML text.</summary>
    public static string Thousandths(double percent) => ((long)Math.Round(percent * 1000)).ToString(CultureInfo.InvariantCulture);

    /// <summary>A rectangle alignment (a:tile's algn) for an ODF reference point.</summary>
    private static string Alignment(string? point) => point switch
    {
        "top-left" => "tl",
        "top" => "t",
        "top-right" => "tr",
        "left" => "l",
        "right" => "r",
        "bottom-left" => "bl",
        "bottom" => "b",
        "bottom-right" => "br",
        "center" => "ctr",
        _ => "tl",
    };

    /// <summary>A linear gradient's direction: ODF's angle turns a top-to-bottom gradient counter-clockwise; DrawingML's lin turns a left-to-right one clockwise.</summary>
    private static XElement Linear(double angle)
    {
        double degrees = ((90 - angle) % 360 + 360) % 360;
        return new XElement(A + "lin", new XAttribute("ang", (long)Math.Round(degrees * 60000) % 21600000), new XAttribute("scaled", "0"));
    }

    /// <summary>A colour at an intensity below 100 %, darkened towards black as ODF's gradients do.</summary>
    private static string Intensity(string hex, string? intensity)
    {
        double share = Math.Clamp(OdpValues.Percent(intensity) ?? 100, 0, 100) / 100;
        if (share >= 1)
        {
            return hex;
        }

        int value = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int r = (int)Math.Round(((value >> 16) & 0xFF) * share), g = (int)Math.Round(((value >> 8) & 0xFF) * share), b = (int)Math.Round((value & 0xFF) * share);
        return string.Create(CultureInfo.InvariantCulture, $"{r:X2}{g:X2}{b:X2}");
    }

    /// <summary>A dash (draw:stroke-dash) as a custom dash in hundred-thousandths of the line width.</summary>
    private static XElement Dash(XElement dash, long width)
    {
        double lineWidth = Math.Max(width, 12700 / 2.0);
        double Length(string? value, double fallbackShare)
        {
            if (OdpValues.Percent(value) is { } percent)
            {
                return percent / 100;
            }

            return OdpValues.Emus(value) is { } emus ? emus / lineWidth : fallbackShare;
        }

        int dots1 = Math.Clamp(int.TryParse(dash.Attr(DrawNs, "dots1"), out int d1) ? d1 : 1, 0, 32);
        int dots2 = Math.Clamp(int.TryParse(dash.Attr(DrawNs, "dots2"), out int d2) ? d2 : 0, 0, 32);

        // A dot of no length is a dot as long as the line is wide.
        double length1 = Length(dash.Attr(DrawNs, "dots1-length"), 1);
        double length2 = Length(dash.Attr(DrawNs, "dots2-length"), 1);
        double distance = Length(dash.Attr(DrawNs, "distance"), 1);
        if (length1 <= 0)
        {
            length1 = 1;
        }

        if (length2 <= 0)
        {
            length2 = 1;
        }

        XElement custom = new(A + "custDash");
        void Add(double d, double sp) => custom.Add(new XElement(A + "ds", new XAttribute("d", Thousandths(d * 100)), new XAttribute("sp", Thousandths(sp * 100))));
        for (int i = 0; i < dots1; i++)
        {
            Add(length1, distance);
        }

        for (int i = 0; i < dots2; i++)
        {
            Add(length2, distance);
        }

        if (!custom.HasElements)
        {
            Add(1, distance);
        }

        return custom;
    }

    /// <summary>An arrowhead (a:headEnd or a:tailEnd) for a marker, by its name or the shape of its path.</summary>
    private static XElement? Arrowhead(string element, string? markerName, string? markerWidth, long lineWidth, OdpStyles styles)
    {
        if (string.IsNullOrEmpty(markerName))
        {
            return null;
        }

        XElement? marker = styles.Named("marker", markerName);
        string name = (marker?.Attr(DrawNs, "display-name") ?? markerName).ToUpperInvariant();
        string type = name switch
        {
            _ when name.Contains("CIRCLE", StringComparison.Ordinal) || name.Contains("OVAL", StringComparison.Ordinal) => "oval",
            _ when name.Contains("DIAMOND", StringComparison.Ordinal) => "diamond",
            _ when name.Contains("SQUARE", StringComparison.Ordinal) => "diamond",
            _ when name.Contains("LINE", StringComparison.Ordinal) || name.Contains("OPEN", StringComparison.Ordinal) => "arrow",
            _ when name.Contains("STEALTH", StringComparison.Ordinal) || name.Contains("CONCAVE", StringComparison.Ordinal) => "stealth",
            _ => "triangle",
        };

        double width = OdpValues.Emus(markerWidth) ?? lineWidth * 3;
        double ratio = width / Math.Max(lineWidth, 6350);
        string size = ratio <= 2.5 ? "sm" : ratio <= 4.5 ? "med" : "lg";
        return new XElement(A + element, new XAttribute("type", type), new XAttribute("w", size), new XAttribute("len", size));
    }
}
