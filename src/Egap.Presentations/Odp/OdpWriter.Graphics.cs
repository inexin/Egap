using System.Numerics;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Formats.Png;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.DrawingML;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>The writer's graphic properties: fills, outlines and shadows from DrawingML to draw: attributes.</summary>
internal sealed partial class OdpWriter
{
    private static readonly Rgba8 Black = new(0, 0, 0, 255);
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    /// <summary>
    /// Sets a fill (<c>a:solidFill</c>, <c>a:gradFill</c>, <c>a:blipFill</c>, <c>a:pattFill</c>, <c>a:noFill</c> or
    /// <c>a:grpFill</c>) on graphic or drawing-page properties. A gradient ODF draws as it is (two colours, linear or from a
    /// centre) is written as one; any other gradient, and every pattern, is drawn into a picture the fill stretches or tiles.
    /// </summary>
    private void Fill(XElement properties, XElement? fill, Rgba8? placeholder, Sheet sheet, string ownerPart, bool page = false, Vector2? size = null)
    {
        switch (fill?.Name.LocalName)
        {
            case null or "noFill" or "grpFill":
                properties.SetAttributeValue(DrawNs + "fill", "none");
                break;
            case "solidFill":
                {
                    Rgba8 color = DrawingColors.Resolve(fill, sheet.Theme, placeholder) ?? Black;
                    properties.SetAttributeValue(DrawNs + "fill", "solid");
                    properties.SetAttributeValue(DrawNs + "fill-color", Hex(color));
                    if (color.A < 255)
                    {
                        properties.SetAttributeValue(DrawNs + "opacity", Percent(color.A / 255.0));
                    }

                    break;
                }

            case "gradFill":
                Gradient(properties, fill, placeholder, sheet, size ?? new Vector2(100, 100));
                break;
            case "blipFill":
                Bitmap(properties, fill, ownerPart);
                break;
            case "pattFill":
                Pattern(properties, fill, placeholder, sheet);
                break;
            default:
                properties.SetAttributeValue(DrawNs + "fill", "none");
                break;
        }
    }

    private void Gradient(XElement properties, XElement fill, Rgba8? placeholder, Sheet sheet, Vector2 size)
    {
        List<GradientStop> stops = DrawingGradients.Stops(fill, sheet.Theme, placeholder);
        if (stops.Count == 0)
        {
            properties.SetAttributeValue(DrawNs + "fill", "none");
            return;
        }

        if (stops.Count == 1 || stops.All(s => C(s) == C(stops[0])))
        {
            properties.SetAttributeValue(DrawNs + "fill", "solid");
            properties.SetAttributeValue(DrawNs + "fill-color", Hex(C(stops[0])));
            if (C(stops[0]).A < 255)
            {
                properties.SetAttributeValue(DrawNs + "opacity", Percent(C(stops[0]).A / 255.0));
            }

            return;
        }

        XElement? path = fill.Element(A + "path");
        bool twoStops = stops.Count == 2 && stops[0].Offset <= 0.001f && stops[1].Offset >= 0.999f && stops.All(s => C(s).A == 255);
        bool tiled = fill.Element(A + "tileRect") is not null || (string?)fill.Attribute("flip") is "x" or "y" or "xy";
        if (twoStops && !tiled && path is null)
        {
            // DrawingML's angle runs clockwise from left to right; ODF's counter-clockwise from top to bottom.
            double angle = (DrawingFills.Angle(fill) ?? 0) % 360;
            double odf = ((90 - angle) % 360 + 360) % 360;
            XElement gradient = new(DrawNs + "gradient",
                new XAttribute(DrawNs + "style", "linear"),
                new XAttribute(DrawNs + "angle", Number(Math.Round(odf * 10), 0)),
                new XAttribute(DrawNs + "start-color", Hex(C(stops[0]))),
                new XAttribute(DrawNs + "end-color", Hex(C(stops[1]))),
                new XAttribute(DrawNs + "start-intensity", "100%"),
                new XAttribute(DrawNs + "end-intensity", "100%"),
                new XAttribute(DrawNs + "border", "0%"));
            properties.SetAttributeValue(DrawNs + "fill", "gradient");
            properties.SetAttributeValue(DrawNs + "fill-gradient-name", named.Add(gradient, "Gradient"));
            return;
        }

        if (twoStops && !tiled && path is not null && (string?)path.Attribute("path") is "circle" or "rect" or "shape")
        {
            // From a centre: ODF's start colour is at the edge, its end colour at the centre.
            XElement? to = path.Element(A + "fillToRect");
            double side = to is null ? 50 : 0;
            double l = (DrawingNs.Percent((string?)to?.Attribute("l")) / 1000) ?? side;
            double t = (DrawingNs.Percent((string?)to?.Attribute("t")) / 1000) ?? side;
            double r = (DrawingNs.Percent((string?)to?.Attribute("r")) / 1000) ?? side;
            double b = (DrawingNs.Percent((string?)to?.Attribute("b")) / 1000) ?? side;
            double cx = (l + (100 - r)) / 2, cy = (t + (100 - b)) / 2;
            XElement gradient = new(DrawNs + "gradient",
                new XAttribute(DrawNs + "style", (string?)path.Attribute("path") == "circle" ? "radial" : "rectangular"),
                new XAttribute(DrawNs + "cx", Number(cx, 2) + "%"),
                new XAttribute(DrawNs + "cy", Number(cy, 2) + "%"),
                new XAttribute(DrawNs + "start-color", Hex(C(stops[1]))),
                new XAttribute(DrawNs + "end-color", Hex(C(stops[0]))),
                new XAttribute(DrawNs + "start-intensity", "100%"),
                new XAttribute(DrawNs + "end-intensity", "100%"),
                new XAttribute(DrawNs + "border", "0%"));
            properties.SetAttributeValue(DrawNs + "fill", "gradient");
            properties.SetAttributeValue(DrawNs + "fill-gradient-name", named.Add(gradient, "Gradient"));
            return;
        }

        // Any other gradient as a picture of itself, stretched over the shape.
        float scale = 256 / Math.Max(1, Math.Max(size.X, size.Y));
        int width = Math.Clamp((int)Math.Round(size.X * scale), 4, 512), height = Math.Clamp((int)Math.Round(size.Y * scale), 4, 512);
        Raster<Rgba8> raster = Raster.Create(width, height, new Rgba8(0, 0, 0, 0));
        using (RasterCanvas<Rgba8> canvas = new(raster))
        {
            ShapePainter.FillArea(canvas, Egami.Drawing.Path.Rect(new RectF(0, 0, width, height)), fill, placeholder, new ShapePaintContext(sheet.Theme));
        }

        StretchedPicture(properties, Png(raster));
    }

    private void Pattern(XElement properties, XElement fill, Rgba8? placeholder, Sheet sheet)
    {
        Rgba8 ink = DrawingColors.Resolve(fill.Element(A + "fgClr"), sheet.Theme, placeholder) ?? Black;
        Rgba8 paper = DrawingColors.Resolve(fill.Element(A + "bgClr"), sheet.Theme, placeholder) ?? White;

        // The pattern's eight by eight bits as a tile, a bit to a pixel at 96 dpi as Office lays them.
        Raster<Rgba8> raster = Raster.Create(8, 8, paper);
        using (RasterCanvas<Rgba8> canvas = new(raster))
        {
            canvas.FillPath(Egami.Drawing.Path.Rect(new RectF(0, 0, 8, 8)), DrawingPatterns.Paint((string?)fill.Attribute("prst"), ink, paper, Matrix3x2.Identity));
        }

        string href = AddPicture(Png(raster), ".png", "image/png");
        properties.SetAttributeValue(DrawNs + "fill", "bitmap");
        properties.SetAttributeValue(DrawNs + "fill-image-name", named.Add(FillImage(href), "Bitmap"));
        properties.SetAttributeValue(StyleNs + "repeat", "repeat");
        properties.SetAttributeValue(DrawNs + "fill-image-width", "0.08333in");
        properties.SetAttributeValue(DrawNs + "fill-image-height", "0.08333in");
        properties.SetAttributeValue(DrawNs + "fill-image-ref-point", "top-left");
    }

    private void Bitmap(XElement properties, XElement fill, string ownerPart)
    {
        XElement? blip = fill.Element(A + "blip");
        string? id = (string?)blip?.Attribute(R + "embed");
        // A fill of the theme's format scheme (a bgRef or fillRef) names its picture in the theme part.
        if (fill.Document?.Root is { } root && root.Name == A + "theme")
        {
            ownerPart = deck.Package.Parts.FirstOrDefault(p => p.Xml?.Root == root)?.Name ?? ownerPart;
        }

        PackagePart? picture = id is null ? null : deck.Package.Target(ownerPart, id);
        string? href = picture?.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true ? Media(picture) : null;
        if (href is null)
        {
            properties.SetAttributeValue(DrawNs + "fill", "none");
            return;
        }

        properties.SetAttributeValue(DrawNs + "fill", "bitmap");
        properties.SetAttributeValue(DrawNs + "fill-image-name", named.Add(FillImage(href), "Bitmap"));
        if (fill.Element(A + "tile") is { } tile)
        {
            properties.SetAttributeValue(StyleNs + "repeat", "repeat");
            properties.SetAttributeValue(DrawNs + "fill-image-width", Number((DrawingNs.Percent((string?)tile.Attribute("sx")) ?? 100000) / 1000, 2) + "%");
            properties.SetAttributeValue(DrawNs + "fill-image-height", Number((DrawingNs.Percent((string?)tile.Attribute("sy")) ?? 100000) / 1000, 2) + "%");
            properties.SetAttributeValue(DrawNs + "fill-image-ref-point", (string?)tile.Attribute("algn") switch
            {
                "t" => "top",
                "tr" => "top-right",
                "l" => "left",
                "ctr" => "center",
                "r" => "right",
                "bl" => "bottom-left",
                "b" => "bottom",
                "br" => "bottom-right",
                _ => "top-left",
            });
        }
        else
        {
            properties.SetAttributeValue(StyleNs + "repeat", "stretch");
        }

        if (blip!.Element(A + "alphaModFix") is { } alpha && DrawingNs.Percent((string?)alpha.Attribute("amt")) is double amount && amount < 100000)
        {
            properties.SetAttributeValue(DrawNs + "opacity", Percent(amount / 100000));
        }
    }

    /// <summary>A picture made by the writer as a stretched bitmap fill.</summary>
    private void StretchedPicture(XElement properties, byte[] png)
    {
        string href = AddPicture(png, ".png", "image/png");
        properties.SetAttributeValue(DrawNs + "fill", "bitmap");
        properties.SetAttributeValue(DrawNs + "fill-image-name", named.Add(FillImage(href), "Bitmap"));
        properties.SetAttributeValue(StyleNs + "repeat", "stretch");
    }

    private static Rgba8 C(GradientStop stop) => stop.Color.ToRgba8();

    private static XElement FillImage(string href) => new(DrawNs + "fill-image",
        new XAttribute(XLinkNs + "href", href), new XAttribute(XLinkNs + "type", "simple"), new XAttribute(XLinkNs + "show", "embed"), new XAttribute(XLinkNs + "actuate", "onLoad"));

    private static byte[] Png(Raster<Rgba8> raster)
    {
        using MemoryStream png = new();
        raster.Save(png, PngFormat.Info);
        return png.ToArray();
    }

    /// <summary>
    /// Sets an outline (<c>a:ln</c>): none, or solid or dashed in a colour, width and opacity, with its caps, joins and
    /// arrowheads.
    /// </summary>
    private void Line(XElement properties, XElement? line, Rgba8? placeholder, Sheet sheet)
    {
        string? kind = DrawingFills.Kind(line);
        if (line is null || kind is null or "noFill")
        {
            properties.SetAttributeValue(DrawNs + "stroke", "none");
            return;
        }

        XElement fill = line.Elements().First(DrawingFills.IsFill);
        Rgba8 color = kind switch
        {
            "solidFill" => DrawingColors.Resolve(fill, sheet.Theme, placeholder) ?? Black,
            "gradFill" => DrawingGradients.Stops(fill, sheet.Theme, placeholder).Select(s => (Rgba8?)C(s)).FirstOrDefault() ?? Black,
            "pattFill" => DrawingColors.Resolve(fill.Element(A + "fgClr"), sheet.Theme, placeholder) ?? Black,
            _ => Black,
        };
        double width = (PptxNames.Long(line, "w") ?? 9525) / (double)ShapeTransform.EmusPerPoint;
        properties.SetAttributeValue(SvgNs + "stroke-color", Hex(color));
        properties.SetAttributeValue(SvgNs + "stroke-width", Pt(width));
        if (color.A < 255)
        {
            properties.SetAttributeValue(SvgNs + "stroke-opacity", Percent(color.A / 255.0));
        }

        if (Dash(line, width) is { } dash)
        {
            properties.SetAttributeValue(DrawNs + "stroke", "dash");
            properties.SetAttributeValue(DrawNs + "stroke-dash", named.Add(dash, "Dash"));
        }
        else
        {
            properties.SetAttributeValue(DrawNs + "stroke", "solid");
        }

        properties.SetAttributeValue(DrawNs + "stroke-linejoin", line.Element(A + "round") is not null ? "round" : line.Element(A + "bevel") is not null ? "bevel" : "miter");
        properties.SetAttributeValue(SvgNs + "stroke-linecap", (string?)line.Attribute("cap") switch
        {
            "rnd" => "round",
            "sq" => "square",
            _ => "butt",
        });

        foreach ((string end, string side) in new[] { ("headEnd", "start"), ("tailEnd", "end") })
        {
            if (line.Element(A + end) is { } head && (string?)head.Attribute("type") is { } type && type != "none")
            {
                (XElement marker, double factor) = Marker(type, (string?)head.Attribute("w") ?? "med", (string?)head.Attribute("len") ?? "med");
                properties.SetAttributeValue(DrawNs + "marker-" + side, named.Add(marker, "Arrow"));
                properties.SetAttributeValue(DrawNs + "marker-" + side + "-width", Pt(Math.Max(width, 1) * factor));
                properties.SetAttributeValue(DrawNs + "marker-" + side + "-center", "false");
            }
        }
    }

    /// <summary>A dash (<c>a:prstDash</c> or <c>a:custDash</c>) as a draw:stroke-dash in lengths for a line <paramref name="width"/> points wide; null for a solid line.</summary>
    private static XElement? Dash(XElement line, double width)
    {
        double[]? pattern = null;
        if (line.Element(A + "custDash") is { } custom)
        {
            pattern = [.. custom.Elements(A + "ds").SelectMany(ds => new[] { (DrawingNs.Percent((string?)ds.Attribute("d")) ?? 100000) / 100000, (DrawingNs.Percent((string?)ds.Attribute("sp")) ?? 100000) / 100000 })];
        }
        else if ((string?)line.Element(A + "prstDash")?.Attribute("val") is { } preset)
        {
            pattern = preset switch
            {
                "dash" => [4, 3],
                "sysDash" => [3, 1],
                "dot" => [1, 3],
                "sysDot" => [1, 1],
                "dashDot" => [4, 3, 1, 3],
                "lgDash" => [8, 3],
                "lgDashDot" => [8, 3, 1, 3],
                "lgDashDotDot" => [8, 3, 1, 3, 1, 3],
                "sysDashDot" => [3, 1, 1, 1],
                "sysDashDotDot" => [3, 1, 1, 1, 1, 1],
                _ => null,
            };
        }

        if (pattern is null || pattern.Length < 2)
        {
            return null;
        }

        // ODF's dash is one or more first dashes, then one or more second ones, each set apart by one distance.
        double unit = Math.Max(width, 0.75);
        double first = pattern[0], gap = pattern[1];
        int firstCount = 1, secondCount = 0;
        double second = 0;
        if (pattern.Length >= 4)
        {
            second = pattern[2];
            secondCount = (pattern.Length - 2) / 2;
        }

        return new XElement(DrawNs + "stroke-dash",
            new XAttribute(DrawNs + "style", (string?)line.Attribute("cap") is "rnd" ? "round" : "rect"),
            new XAttribute(DrawNs + "dots1", firstCount),
            new XAttribute(DrawNs + "dots1-length", Pt(first * unit)),
            new XAttribute(DrawNs + "dots2", secondCount),
            new XAttribute(DrawNs + "dots2-length", Pt(second * unit)),
            new XAttribute(DrawNs + "distance", Pt(gap * unit)));
    }

    /// <summary>An arrowhead as a draw:marker pointing up its view box, and its width as a multiple of the line's.</summary>
    private static (XElement Marker, double Factor) Marker(string type, string w, string len)
    {
        double wide = w switch { "sm" => 2, "lg" => 5, _ => 3 };
        double longer = len switch { "sm" => 2, "lg" => 5, _ => 3 };
        int width = (int)(wide * 100), height = (int)(longer * 100);
        string half = (width / 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string W = width.ToString(System.Globalization.CultureInfo.InvariantCulture), H = height.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string d = type switch
        {
            "stealth" => $"M{half} 0L{W} {H}L{half} {(int)(height * 0.7)}L0 {H}Z",
            "diamond" => $"M{half} 0L{W} {height / 2}L{half} {H}L0 {height / 2}Z",
            "oval" => $"M{half} 0C{(int)(width * 0.776)} 0 {W} {(int)(height * 0.224)} {W} {height / 2}C{W} {(int)(height * 0.776)} {(int)(width * 0.776)} {H} {half} {H}C{(int)(width * 0.224)} {H} 0 {(int)(height * 0.776)} 0 {height / 2}C0 {(int)(height * 0.224)} {(int)(width * 0.224)} 0 {half} 0Z",
            "arrow" => $"M{half} 0L{W} {H}L{(int)(width * 0.8)} {H}L{half} {(int)(height * 0.25)}L{(int)(width * 0.2)} {H}L0 {H}Z",
            _ => $"M{half} 0L{W} {H}L0 {H}Z",
        };
        return (new XElement(DrawNs + "marker", new XAttribute(SvgNs + "viewBox", $"0 0 {W} {H}"), new XAttribute(SvgNs + "d", d)), wide);
    }

    /// <summary>Sets a shadow from an effect list's outer shadow (<c>a:outerShdw</c>): its offset, colour, opacity and blur.</summary>
    private static void Shadow(XElement properties, XElement? effects, Rgba8? placeholder, Sheet sheet)
    {
        if (effects?.Element(A + "outerShdw") is not { } shadow)
        {
            return;
        }

        double distance = (DrawingNs.Double((string?)shadow.Attribute("dist")) ?? 0) / ShapeTransform.EmusPerPoint;
        double direction = (DrawingNs.Double((string?)shadow.Attribute("dir")) ?? 0) / 60000 * Math.PI / 180;
        Rgba8 color = DrawingColors.Resolve(shadow, sheet.Theme, placeholder) ?? Black;
        properties.SetAttributeValue(DrawNs + "shadow", "visible");
        properties.SetAttributeValue(DrawNs + "shadow-offset-x", Pt(distance * Math.Cos(direction)));
        properties.SetAttributeValue(DrawNs + "shadow-offset-y", Pt(distance * Math.Sin(direction)));
        properties.SetAttributeValue(DrawNs + "shadow-color", Hex(color));
        properties.SetAttributeValue(DrawNs + "shadow-opacity", Percent(color.A / 255.0));
        if (DrawingNs.Double((string?)shadow.Attribute("blurRad")) is double blur && blur > 0)
        {
            properties.SetAttributeValue(LoExtNs + "shadow-blur", Pt(blur / ShapeTransform.EmusPerPoint));
        }
    }
}
