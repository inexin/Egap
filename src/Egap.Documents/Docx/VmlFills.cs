using System.Globalization;
using System.Xml.Linq;

using Egami.Pixels;

using Egap.Documents.DrawingML;

namespace Egap.Documents.Docx;

/// <summary>
/// A Word background's fill effect (<c>w:background/v:background/v:fill</c>, ECMA-376 Part 4, 14.1.2.5 and 14.1.2.2) as the
/// DrawingML fill the shape painter draws: a gradient (<c>gradient</c>, <c>gradientRadial</c>) as <c>a:gradFill</c>, a texture
/// (<c>tile</c>) and a picture (<c>frame</c>) as <c>a:blipFill</c> tiled or stretched, and a pattern (<c>pattern</c>) as its
/// bitmap tiled with a duotone of the foreground and background colours.
/// </summary>
/// <remarks>
/// A gradient runs along a vector that points up the page at angle 0 and turns counterclockwise with <c>angle</c>; the second
/// colour sits at <c>focus</c> along it (0 its start, 100 % its end, 50 % its middle with the first colour at both ends,
/// −50 % the other way round). A radial gradient runs from the focus rectangle (<c>focusposition</c>, <c>focussize</c>) out
/// to the page's edges.
/// </remarks>
internal static class VmlFills
{
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace O = "urn:schemas-microsoft-com:office:office";
    private static readonly XNamespace A = DrawingNs.A;
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    /// <summary>
    /// The fill effect of a <c>w:background</c>, or null for a plain colour or a fill this does not draw.
    /// <paramref name="pageColor"/> is the background's own colour, used when the VML gives none; <paramref name="imageOf"/>
    /// finds a picture by relationship id.
    /// </summary>
    public static PageFill? PageFill(XElement background, Rgba8 pageColor, Func<string, ImageData?> imageOf)
    {
        if (background.Element(V + "background") is not { } shape || shape.Element(V + "fill") is not { } fill)
        {
            return null;
        }

        Rgba8 color = Color((string?)fill.Attribute("color"), pageColor) ?? Color((string?)shape.Attribute("fillcolor"), pageColor) ?? pageColor;
        Rgba8 color2 = Color((string?)fill.Attribute("color2"), color) ?? White;
        switch ((string?)fill.Attribute("type"))
        {
            case "gradient":
            case "gradientRadial":
                {
                    color = WithOpacity(color, (string?)fill.Attribute("opacity"));
                    color2 = WithOpacity(color2, (string?)fill.Attribute(O + "opacity2"));
                    bool radial = (string?)fill.Attribute("type") == "gradientRadial";
                    return new PageFill(Gradient(fill, radial, color, color2), new Dictionary<string, ImageData>(), Tiling(fill, radial, color, color2));
                }

            case "tile" or "frame" or "pattern":
                {
                    string? id = (string?)fill.Attribute(Ns.R + "id") ?? (string?)fill.Attribute(O + "relid");
                    if (id is null || imageOf(id) is not { } image)
                    {
                        return null;
                    }

                    XElement blip = new(A + "blip", new XAttribute(Ns.R + "embed", id));
                    if ((string?)fill.Attribute("type") == "pattern")
                    {
                        // The pattern's bitmap is black ink on white: the ink takes the fill colour, the paper the second colour.
                        blip.Add(new XElement(A + "duotone", Srgb(color), Srgb(color2)));
                    }

                    XElement placing = (string?)fill.Attribute("type") == "frame"
                        ? new XElement(A + "stretch", new XElement(A + "fillRect"))
                        : new XElement(A + "tile", new XAttribute("algn", "tl"));
                    PageTiling? tiling = (string?)fill.Attribute("type") == "frame" ? new PageTiling.Frame(id) : null;
                    return new PageFill(new XElement(A + "blipFill", blip, placing), new Dictionary<string, ImageData>(StringComparer.Ordinal) { [id] = image }, tiling);
                }

            default:
                return null;
        }
    }

    /// <summary>
    /// How Word's PDF export tiles a two-colour gradient, or null for one with more colours (<c>colors</c>), which is drawn over
    /// the page as before.
    /// </summary>
    private static PageTiling? Tiling(XElement fill, bool radial, Rgba8 color, Rgba8 color2)
    {
        if (!string.IsNullOrWhiteSpace((string?)fill.Attribute("colors")))
        {
            return null;
        }

        double focus = Math.Clamp(Fraction((string?)fill.Attribute("focus")) ?? 0, -1, 1);
        if (!radial)
        {
            return new PageTiling.Linear(color, color2, DrawingNs.Double((string?)fill.Attribute("angle")) ?? 0, focus);
        }

        (double x, double y) = Pair((string?)fill.Attribute("focusposition"));
        (double w, double h) = Pair((string?)fill.Attribute("focussize"));
        x = Math.Clamp(x, 0, 1);
        y = Math.Clamp(y, 0, 1);
        return new PageTiling.Radial(color, color2, focus, x, y, Math.Clamp(w, 0, 1 - x), Math.Clamp(h, 0, 1 - y));
    }

    /// <summary>The gradient as <c>a:gradFill</c>: its stops placed by the focus, along its angle or out from its focus rectangle.</summary>
    internal static XElement Gradient(XElement fill, bool radial, Rgba8 color, Rgba8 color2)
    {
        List<(double Position, Rgba8 Color)> stops = Stops((string?)fill.Attribute("colors"), color) ?? [(0, color), (1, color2)];
        double focus = Math.Clamp(Fraction((string?)fill.Attribute("focus")) ?? 0, -1, 1);
        List<(double Position, Rgba8 Color)> placed = Place(stops, focus);
        XElement gsLst = new(A + "gsLst", placed.Select(s => new XElement(A + "gs", new XAttribute("pos", Thousandths(s.Position)), Srgb(s.Color))));
        if (!radial)
        {
            // DrawingML's angle runs clockwise from a vector pointing right; VML's counterclockwise from one pointing up.
            double angle = (270 - (DrawingNs.Double((string?)fill.Attribute("angle")) ?? 0)) % 360;
            angle = angle < 0 ? angle + 360 : angle;
            return new XElement(A + "gradFill", new XAttribute("rotWithShape", "1"), gsLst,
                new XElement(A + "lin", new XAttribute("ang", Math.Round(angle * 60000).ToString("0", CultureInfo.InvariantCulture)), new XAttribute("scaled", "1")));
        }

        (double x, double y) = Pair((string?)fill.Attribute("focusposition"));
        (double w, double h) = Pair((string?)fill.Attribute("focussize"));
        x = Math.Clamp(x, 0, 1);
        y = Math.Clamp(y, 0, 1);
        w = Math.Clamp(w, 0, 1 - x);
        h = Math.Clamp(h, 0, 1 - y);
        return new XElement(A + "gradFill", new XAttribute("rotWithShape", "1"), gsLst,
            new XElement(A + "path", new XAttribute("path", "rect"),
                new XElement(A + "fillToRect", new XAttribute("l", Thousandths(x)), new XAttribute("t", Thousandths(y)),
                    new XAttribute("r", Thousandths(1 - x - w)), new XAttribute("b", Thousandths(1 - y - h)))));
    }

    /// <summary>
    /// The stops along the gradient's vector, with the second colour (the stops' end) at the focus: at 0 the stops run
    /// backwards, at 1 forwards, between them forwards to the focus and back again; a negative focus mirrors the other way.
    /// </summary>
    private static List<(double Position, Rgba8 Color)> Place(List<(double Position, Rgba8 Color)> stops, double focus)
    {
        List<(double Position, Rgba8 Color)> reversed = [.. stops.Select(s => (1 - s.Position, s.Color)).Reverse()];
        if (focus is 0 or -1)
        {
            return reversed;
        }

        if (focus == 1)
        {
            return stops;
        }

        List<(double Position, Rgba8 Color)> half = focus > 0 ? stops : reversed;
        double at = Math.Abs(focus);
        List<(double Position, Rgba8 Color)> placed = [.. half.Select(s => (s.Position * at, s.Color))];
        placed.AddRange(half.Select(s => (1 - ((1 - at) * s.Position), s.Color)).Reverse().Skip(1));
        return placed;
    }

    /// <summary>The stops of a <c>colors</c> attribute ("0 red;.5 #00ff00;1 blue", positions as fractions or 16.16 fixed with f), or null.</summary>
    private static List<(double Position, Rgba8 Color)>? Stops(string? colors, Rgba8 fill)
    {
        if (string.IsNullOrWhiteSpace(colors))
        {
            return null;
        }

        List<(double Position, Rgba8 Color)> stops = [];
        foreach (string entry in colors.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int space = entry.IndexOf(' ', StringComparison.Ordinal);
            if (space <= 0 || Fraction(entry[..space]) is not { } position || Color(entry[(space + 1)..], fill) is not { } color)
            {
                continue;
            }

            stops.Add((Math.Clamp(position, 0, 1), color));
        }

        return stops.Count >= 2 ? [.. stops.OrderBy(s => s.Position)] : null;
    }

    /// <summary>
    /// A VML colour: <c>#rrggbb</c>, <c>#rgb</c>, a colour name, or <c>fill darken(n)</c> and <c>fill lighten(n)</c> of
    /// <paramref name="fill"/>; Word's scheme index in brackets after it is ignored. Null when there is none or it can't be read.
    /// </summary>
    internal static Rgba8? Color(string? value, Rgba8 fill)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string text = value.Trim();
        if (text.IndexOf('[', StringComparison.Ordinal) is > 0 and int bracket)
        {
            text = text[..bracket].Trim();
        }

        if (text.StartsWith("fill", StringComparison.OrdinalIgnoreCase))
        {
            string rest = text[4..].Trim();
            int open = rest.IndexOf('(', StringComparison.Ordinal);
            int close = rest.IndexOf(')', StringComparison.Ordinal);
            if (open < 0 || close < open)
            {
                return fill;
            }

            double amount = Math.Clamp((DrawingNs.Double(rest[(open + 1)..close]) ?? 255) / 255, 0, 1);
            return rest[..open].Trim().ToLowerInvariant() switch
            {
                "darken" => new Rgba8(Byte(fill.R * amount), Byte(fill.G * amount), Byte(fill.B * amount), 255),
                "lighten" => new Rgba8(Byte(255 - ((255 - fill.R) * amount)), Byte(255 - ((255 - fill.G) * amount)), Byte(255 - ((255 - fill.B) * amount)), 255),
                _ => fill,
            };
        }

        if (text.StartsWith('#'))
        {
            string hex = text[1..];
            if (hex.Length == 3)
            {
                hex = string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]);
            }

            return hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)
                ? new Rgba8((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255)
                : null;
        }

        return DrawingPresetColors.FindAnyCase(text);
    }

    private static Rgba8 WithOpacity(Rgba8 color, string? opacity) =>
        Fraction(opacity) is { } alpha && alpha < 1 ? color with { A = Byte(Math.Clamp(alpha, 0, 1) * 255) } : color;

    /// <summary>A VML fraction: "0.5", ".5", "50%" or 16.16 fixed point with an f ("32768f").</summary>
    private static double? Fraction(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = text.Trim();
        return text.EndsWith('%') ? DrawingNs.Double(text[..^1]) / 100
            : text.EndsWith('f') ? DrawingNs.Double(text[..^1]) / 65536
            : DrawingNs.Double(text);
    }

    /// <summary>A pair of fractions such as "0.5,.25"; a missing one is 0.</summary>
    private static (double, double) Pair(string? text)
    {
        string[] parts = (text ?? "").Split(',');
        return (Fraction(parts[0]) ?? 0, parts.Length > 1 ? Fraction(parts[1]) ?? 0 : 0);
    }

    private static XElement Srgb(Rgba8 color)
    {
        XElement element = new(A + "srgbClr", new XAttribute("val", $"{color.R:X2}{color.G:X2}{color.B:X2}"));
        if (color.A < 255)
        {
            element.Add(new XElement(A + "alpha", new XAttribute("val", Thousandths(color.A / 255.0))));
        }

        return element;
    }

    private static string Thousandths(double fraction) => Math.Round(fraction * 100000).ToString("0", CultureInfo.InvariantCulture);

    private static byte Byte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
}
