using System.Buffers.Binary;
using System.Xml.Linq;

using Egap.Documents.Doc;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Ppt;

/// <summary>
/// The geometry of an Office Art shape ([MS-ODRAW] 2.4.24 MSOSPT and 2.3.6 Geometry properties) as DrawingML: a preset for
/// each shape type DrawingML names, the adjust values of callouts, arrows, stars and the types with one length, and a custom
/// geometry from the shape's vertices and segments (and for the trapezoid and the arc, whose presets differ).
/// </summary>
internal static class PptGeometry
{
    private static readonly XNamespace A = PptxNames.A;

    private static readonly string?[] Presets = BuildPresets();

    /// <summary>Types whose one adjust value is a length of the 21600 square, as DrawingML's is of 100000.</summary>
    private static readonly HashSet<int> LinearAdjust = [2, 5, 7, 9, 10, 11, 16, 21, 22, 23, 84];

    /// <summary>The DrawingML preset of a shape type, or null for one that is not a preset (custom geometry, or unknown).</summary>
    public static string? Preset(int type) => type >= 0 && type < Presets.Length ? Presets[type] : null;

    /// <summary>Whether a type is a connector (straight, bent or curved), which DrawingML writes as <c>p:cxnSp</c>.</summary>
    public static bool IsConnector(int type) => type is >= 32 and <= 40;

    /// <summary>
    /// The shape's geometry: a custom geometry when it has vertices, else its type's preset with its adjust values; a rectangle
    /// when neither says.
    /// </summary>
    public static XElement Geometry(OfficeArtShape shape, int type, XElement xfrm)
    {
        if (Custom(shape) is { } custom)
        {
            return custom;
        }

        if (type == 8)
        {
            return Trapezoid(shape);
        }

        if (type == 19)
        {
            return Arc(shape);
        }

        string preset = Preset(type) ?? "rect";
        XElement av = new(A + "avLst");
        XElement? extent = xfrm.Element(A + "ext");
        double width = Math.Max(1, (long?)extent?.Attribute("cx") ?? 1), height = Math.Max(1, (long?)extent?.Attribute("cy") ?? 1);
        AddAdjusts(av, shape, type, width, height);
        if (LinearAdjust.Contains(type) && shape[0x147] is uint adjust)
        {
            long value = (long)Math.Round((int)adjust * 100000.0 / 21600);
            av.Add(new XElement(A + "gd", new XAttribute("name", "adj"), new XAttribute("fmla", "val " + Math.Clamp(value, 0, 100000))));
        }

        return new XElement(A + "prstGeom", new XAttribute("prst", preset), av);
    }

    /// <summary>
    /// The adjust values of the types whose values DrawingML measures otherwise, with Office Art's defaults where the shape
    /// gives none (they are not always DrawingML's). Office Art's values are in the 21600 square.
    /// </summary>
    private static void AddAdjusts(XElement av, OfficeArtShape shape, int type, double width, double height)
    {
        double shortest = Math.Min(width, height);
        double Value(int index, int fallback) => (int)(shape[0x147 + index] ?? (uint)fallback);
        double FromCentre(int index, int fallback) => (Value(index, fallback) - 10800) / 21600 * 100000;
        void Add(string name, double value) => av.Add(new XElement(A + "gd", new XAttribute("name", name),
            new XAttribute("fmla", "val " + PptxNames.Text((long)Math.Round(Math.Clamp(value, -2e9, 2e9))))));

        // An arrow's head: its length along the shaft from the value, and the shaft's width from the other.
        void Arrow(double head, double along, double shaft)
        {
            Add("adj1", Math.Clamp((21600 - (2 * shaft)) / 21600 * 100000, 0, 100000));
            Add("adj2", Math.Max(0, head / 21600 * along / shortest * 100000));
        }

        // A line callout's points, x then y from the line's far end; DrawingML has them y then x from the text's end.
        void Line(params ReadOnlySpan<int> fallbacks)
        {
            for (int i = 0; i < fallbacks.Length; i++)
            {
                int from = fallbacks.Length - 1 - i;
                Add("adj" + PptxNames.Text(i + 1), Value(from, fallbacks[from]) / 21600 * 100000);
            }
        }

        switch (type)
        {
            case 13 or 14:
                Arrow(21600 - Value(0, 16200), width, Value(1, 5400));
                break;
            case 15 or 55:
                // A pentagon arrow's or chevron's tip: Office Art gives where it starts across the width, DrawingML its
                // length against the shorter side.
                Add("adj", Math.Max(0, (21600 - Value(0, 16200)) / 21600 * width / shortest * 100000));
                break;
            case 66:
                Arrow(Value(0, 5400), width, Value(1, 5400));
                break;
            case 67:
                Arrow(21600 - Value(0, 16200), height, Value(1, 5400));
                break;
            case 68:
                Arrow(Value(0, 5400), height, Value(1, 5400));
                break;
            case 69:
                Arrow(Value(0, 4320), width, Value(1, 5400));
                break;
            case 70:
                Arrow(Value(1, 4320), height, Value(0, 5400));
                break;
            case 41 or 44 or 47 or 50 or 178 or 179 or 180 or 181:
                Line(-8280, 24300, -1800, 4050);
                break;
            case 42 or 45 or 48 or 51:
                Line(-10080, 24300, -3600, 4050, -1800, 4050);
                break;
            case 43 or 46 or 49 or 52:
                Line(23400, 24400, 25200, 21600, 25200, 4050, 23400, 4050);
                break;
            case 61 or 62 or 63 or 106:
                Add("adj1", FromCentre(0, 1350));
                Add("adj2", FromCentre(1, 25920));
                if (type == 62)
                {
                    Add("adj3", 16667);
                }

                break;
            case 58 or 59 or 60 or 92 or 187:
                // The inner radius: Office Art gives its distance from the box's edge.
                if (shape[0x147] is not null)
                {
                    Add("adj", Math.Clamp((10800 - Value(0, 0)) / 10800 * 50000, 0, 50000));
                }

                break;
        }
    }

    /// <summary>
    /// The trapezoid (msosptTrapezoid): its long side on top, the short one inset by the adjust value at the bottom;
    /// DrawingML's preset stands the other way up.
    /// </summary>
    private static XElement Trapezoid(OfficeArtShape shape)
    {
        long inset = Math.Clamp((long)(int)(shape[0x147] ?? 5400), 0, 10800);
        return CustomGeometry([new XElement(A + "path", new XAttribute("w", 21600), new XAttribute("h", 21600),
            new XElement(A + "moveTo", At(0, 0)), new XElement(A + "lnTo", At(21600, 0)), new XElement(A + "lnTo", At(21600 - inset, 21600)),
            new XElement(A + "lnTo", At(inset, 21600)), new XElement(A + "close"))]);
    }

    /// <summary>
    /// The arc (msosptArc): the shape's box is a quarter of its circle, whose centre is the box's bottom left, and the adjust
    /// values are the angles it goes between, clockwise, in 16.16 fixed-point degrees. Its fill is the pie slice.
    /// </summary>
    private static XElement Arc(OfficeArtShape shape)
    {
        double start = (int)(shape[0x147] ?? unchecked((uint)(-90 * 65536))) / 65536.0 * Math.PI / 180;
        double end = (int)(shape[0x148] ?? 0) / 65536.0 * Math.PI / 180;
        double sweep = (end - start) % (2 * Math.PI);
        if (sweep <= 0)
        {
            sweep += 2 * Math.PI;
        }

        XElement line = new(A + "path", new XAttribute("w", 21600), new XAttribute("h", 21600), new XAttribute("fill", "none"));
        XElement fill = new(A + "path", new XAttribute("w", 21600), new XAttribute("h", 21600), new XAttribute("stroke", "0"));
        foreach (XElement path in (XElement[])[line, fill])
        {
            Ellipse(path, 0, 21600, 21600, 21600, start, sweep, "moveTo");
        }

        fill.Add(new XElement(A + "lnTo", At(0, 21600)), new XElement(A + "close"));
        return CustomGeometry([fill, line]);
    }

    private static XElement At(double x, double y) =>
        new(A + "pt", new XAttribute("x", (long)Math.Round(x)), new XAttribute("y", (long)Math.Round(y)));

    /// <summary>
    /// Part of an ellipse as cubic curves, from the angle <paramref name="start"/> (of the ellipse's parameter, clockwise
    /// from three o'clock) through <paramref name="sweep"/> radians, after a <paramref name="join"/> to its first point.
    /// </summary>
    private static (double X, double Y) Ellipse(XElement path, double cx, double cy, double rx, double ry, double start, double sweep, string join)
    {
        path.Add(new XElement(A + join, At(cx + (rx * Math.Cos(start)), cy + (ry * Math.Sin(start)))));
        int pieces = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
        double step = sweep / pieces, k = 4.0 / 3 * Math.Tan(step / 4), angle = start;
        for (int i = 0; i < pieces; i++, angle += step)
        {
            double next = angle + step;
            path.Add(new XElement(A + "cubicBezTo",
                At(cx + (rx * (Math.Cos(angle) - (k * Math.Sin(angle)))), cy + (ry * (Math.Sin(angle) + (k * Math.Cos(angle))))),
                At(cx + (rx * (Math.Cos(next) + (k * Math.Sin(next)))), cy + (ry * (Math.Sin(next) - (k * Math.Cos(next))))),
                At(cx + (rx * Math.Cos(next)), cy + (ry * Math.Sin(next)))));
        }

        return (cx + (rx * Math.Cos(angle)), cy + (ry * Math.Sin(angle)));
    }

    private static XElement CustomGeometry(IEnumerable<XElement> paths) => new(A + "custGeom",
        new XElement(A + "avLst"), new XElement(A + "gdLst"), new XElement(A + "ahLst"), new XElement(A + "cxnLst"),
        new XElement(A + "rect", new XAttribute("l", "l"), new XAttribute("t", "t"), new XAttribute("r", "r"), new XAttribute("b", "b")),
        new XElement(A + "pathLst", paths));

    /// <summary>
    /// A custom geometry from pVertices (0x145) and pSegmentInfo (0x146) in the geoLeft-geoRight, geoTop-geoBottom space
    /// (0x140-0x143; 21600 square by default); null without vertices. Arcs, ellipses, quadrants and quadratic curves are
    /// drawn as curves ([MS-ODRAW] 2.4.31); other escapes take no vertices or draw lines to theirs.
    /// </summary>
    public static XElement? Custom(OfficeArtShape shape)
    {
        if (!shape.Complex.TryGetValue(0x145, out byte[]? vertexData) || Points(vertexData) is not { Count: > 0 } points)
        {
            return null;
        }

        int left = (int)(shape[0x140] ?? 0), top = (int)(shape[0x141] ?? 0);
        int right = (int)(shape[0x142] ?? 21600), bottom = (int)(shape[0x143] ?? 21600);
        long width = Math.Max(1, (long)right - left), height = Math.Max(1, (long)bottom - top);
        List<int> segments = shape.Complex.TryGetValue(0x146, out byte[]? segmentData) ? Segments(segmentData) : [];
        bool noFill = false, noLine = false;
        List<XElement> paths = [];
        XElement path = NewPath();
        int next = 0;
        bool open = false;

        // Where the path is: quadrants and quadratic curves start there.
        (double X, double Y) last = default;
        void Went(int i) => last = (points[i].X - left, points[i].Y - top);
        XElement Point(int i) => new(A + "pt", new XAttribute("x", points[i].X - left), new XAttribute("y", points[i].Y - top));
        XElement NewPath() => new(A + "path", new XAttribute("w", width), new XAttribute("h", height));
        void Finish()
        {
            if (path.HasElements)
            {
                if (noFill)
                {
                    path.Add(new XAttribute("fill", "none"));
                }

                if (noLine)
                {
                    path.Add(new XAttribute("stroke", "0"));
                }

                paths.Add(path);
            }

            path = NewPath();
            noFill = noLine = false;
            open = false;
        }

        (double X, double Y) Vertex(int i) => (points[i].X - (double)left, points[i].Y - (double)top);
        void Line((double X, double Y) to)
        {
            path.Add(new XElement(open ? A + "lnTo" : A + "moveTo", At(to.X, to.Y)));
            open = true;
            last = to;
        }

        void Escape(int escape, int end)
        {
            const double Quarter = Math.PI / 2;
            switch (escape)
            {
                case 1 or 2: // an ellipse's centre, radii and angles (16.16 degrees)
                    for (int i = next; i + 3 <= end; i += 3)
                    {
                        (double cx, double cy) = Vertex(i);
                        double rx = points[i + 1].X, ry = points[i + 1].Y;
                        double start = points[i + 2].X / 65536.0 * Math.PI / 180, stop = points[i + 2].Y / 65536.0 * Math.PI / 180;
                        double sweep = Math.Clamp(stop - start, -2 * Math.PI, 2 * Math.PI);
                        last = Ellipse(path, cx, cy, rx, ry, start, sweep, escape == 1 && open ? "lnTo" : "moveTo");
                        open = true;
                    }

                    break;
                case >= 3 and <= 6: // the ellipse's box, then two points the arc's ends lie towards
                    for (int i = next; i + 4 <= end; i += 4)
                    {
                        (double x0, double y0) = Vertex(i);
                        (double x1, double y1) = Vertex(i + 1);
                        double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, rx = Math.Abs(x1 - x0) / 2, ry = Math.Abs(y1 - y0) / 2;
                        double Towards((double X, double Y) p) => Math.Atan2((p.Y - cy) * rx, (p.X - cx) * ry);
                        double start = Towards(Vertex(i + 2));
                        double sweep = (Towards(Vertex(i + 3)) - start) % (2 * Math.PI);

                        // 3 and 4 go counterclockwise, 5 and 6 clockwise; equal ends go all the way round.
                        sweep = escape <= 4 ? (sweep < 0 ? sweep : sweep - (2 * Math.PI)) : (sweep > 0 ? sweep : sweep + (2 * Math.PI));
                        last = Ellipse(path, cx, cy, rx, ry, start, sweep, escape is 3 or 5 && open ? "lnTo" : "moveTo");
                        open = true;
                    }

                    break;
                case 7 or 8: // quarter ellipses, the first leaving along the x axis (7) or the y axis (8), then turn about
                    for (int i = next; i < end; i++)
                    {
                        (double x, double y) = Vertex(i);
                        if (!open)
                        {
                            Line((x, y));
                            continue;
                        }

                        bool alongX = (escape == 7) == (((i - next) & 1) == 0);
                        double dx = x - last.X, dy = y - last.Y, k = 4.0 / 3 * Math.Tan(Quarter / 4);
                        path.Add(new XElement(A + "cubicBezTo",
                            alongX ? At(last.X + (k * dx), last.Y) : At(last.X, last.Y + (k * dy)),
                            alongX ? At(x, y - (k * dy)) : At(x - (k * dx), y),
                            At(x, y)));
                        last = (x, y);
                    }

                    break;
                case 9: // control points of quadratic curves, one curve to the next halfway between; the last point ends
                    if (!open && next < end)
                    {
                        Line(Vertex(next));
                    }

                    for (int i = next; i + 1 < end; i++)
                    {
                        (double x, double y) = Vertex(i);
                        (double X, double Y) to = Vertex(i + 1);
                        if (i + 2 < end)
                        {
                            to = ((x + to.X) / 2, (y + to.Y) / 2);
                        }

                        path.Add(new XElement(A + "quadBezTo", At(x, y), At(to.X, to.Y)));
                        last = to;
                    }

                    break;
                default:
                    for (int i = next; i < end; i++)
                    {
                        Line(Vertex(i));
                    }

                    break;
            }
        }

        if (segments.Count == 0)
        {
            // Without segment info the vertices are one open polyline.
            path.Add(new XElement(A + "moveTo", Point(0)));
            for (int i = 1; i < points.Count; i++)
            {
                path.Add(new XElement(A + "lnTo", Point(i)));
            }

            Finish();
        }

        foreach (int info in segments)
        {
            int kind = (info >> 13) & 0x7;
            int count = info & 0x1FFF;
            switch (kind)
            {
                case 0: // lineTo
                    for (int i = 0; i < Math.Max(1, count) && next < points.Count; i++)
                    {
                        Went(next);
                        path.Add(new XElement(open ? A + "lnTo" : A + "moveTo", Point(next++)));
                        open = true;
                    }

                    break;
                case 1: // curveTo: three points a segment
                    for (int i = 0; i < Math.Max(1, count) && next + 2 < points.Count; i++)
                    {
                        if (!open)
                        {
                            path.Add(new XElement(A + "moveTo", Point(next)));
                            open = true;
                        }

                        path.Add(new XElement(A + "cubicBezTo", Point(next), Point(next + 1), Point(next + 2)));
                        Went(next + 2);
                        next += 3;
                    }

                    break;
                case 2: // moveTo
                    if (next < points.Count)
                    {
                        Went(next);
                        path.Add(new XElement(A + "moveTo", Point(next++)));
                        open = true;
                    }

                    break;
                case 3: // close
                    if (open)
                    {
                        path.Add(new XElement(A + "close"));
                    }

                    break;
                case 4: // end: the path ends
                    Finish();
                    break;
                case 5: // escape
                    {
                        int escape = (info >> 8) & 0x1F;
                        int vertices = info & 0xFF;
                        if (escape == 0xA)
                        {
                            noFill = true;
                        }
                        else if (escape == 0xB)
                        {
                            noLine = true;
                        }
                        else if (escape is < 0xA or > 0x14)
                        {
                            // The low byte counts the vertices the escape takes; the editing hints (0xC to 0x14) take none.
                            int end = Math.Min(next + vertices, points.Count);
                            Escape(escape, end);
                            next = end;
                        }

                        break;
                    }

                default:
                    break;
            }
        }

        Finish();
        if (paths.Count == 0)
        {
            return null;
        }

        return CustomGeometry(paths);
    }

    /// <summary>An IMsoArray of points: count, allocated count, element size (0xFFF0 for two 16-bit values), then the points.</summary>
    private static List<(int X, int Y)> Points(byte[] data)
    {
        List<(int, int)> points = [];
        if (data.Length < 6)
        {
            return points;
        }

        int count = BinaryPrimitives.ReadUInt16LittleEndian(data);
        int size = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
        if (size == 0xFFF0)
        {
            size = 4;
        }

        for (int i = 0; i < count && 6 + ((i + 1) * size) <= data.Length; i++)
        {
            int at = 6 + (i * size);
            points.Add(size == 8
                ? (BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at)), BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 4)))
                : size == 4 ? (BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at)), BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at + 2))) : (0, 0));
        }

        return points;
    }

    /// <summary>An IMsoArray of MSOPATHINFO: 16-bit entries.</summary>
    private static List<int> Segments(byte[] data)
    {
        List<int> segments = [];
        if (data.Length < 6)
        {
            return segments;
        }

        int count = BinaryPrimitives.ReadUInt16LittleEndian(data);
        int size = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
        if (size is 0xFFF0 or 0)
        {
            size = 2;
        }

        // Each entry is read as 16 bits whatever size the array gives, so 2 bytes must be left at each.
        for (int i = 0; i < count && 6 + (i * size) + 2 <= data.Length; i++)
        {
            segments.Add(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6 + (i * size))));
        }

        return segments;
    }

    private static string?[] BuildPresets()
    {
        string?[] map = new string?[203];
        void Set(int first, params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                map[first + i] = names[i];
            }
        }

        Set(1, "rect", "roundRect", "ellipse", "diamond", "triangle", "rtTriangle", "parallelogram", "trapezoid", "hexagon", "octagon", "plus", "star5",
            "rightArrow", "rightArrow", "homePlate", "cube", "wedgeRoundRectCallout", "star16", "arc", "line", "plaque", "can", "donut");
        Set(24, "rect", "rect", "rect", "rect", "rect", "rect", "rect", "rect");
        Set(32, "straightConnector1", "bentConnector2", "bentConnector3", "bentConnector4", "bentConnector5",
            "curvedConnector2", "curvedConnector3", "curvedConnector4", "curvedConnector5");
        Set(41, "callout1", "callout2", "callout3", "accentCallout1", "accentCallout2", "accentCallout3", "borderCallout1", "borderCallout2", "borderCallout3",
            "accentBorderCallout1", "accentBorderCallout2", "accentBorderCallout3", "ribbon", "ribbon2", "chevron", "pentagon", "noSmoking", "star8", "star16", "star32",
            "wedgeRectCallout", "wedgeRoundRectCallout", "wedgeEllipseCallout", "wave", "foldedCorner", "leftArrow", "downArrow", "upArrow", "leftRightArrow",
            "upDownArrow", "irregularSeal1", "irregularSeal2", "lightningBolt", "heart", "rect", "quadArrow", "leftArrowCallout", "rightArrowCallout",
            "upArrowCallout", "downArrowCallout", "leftRightArrowCallout", "upDownArrowCallout", "quadArrowCallout", "bevel", "leftBracket", "rightBracket",
            "leftBrace", "rightBrace", "leftUpArrow", "bentUpArrow", "bentArrow", "star24", "stripedRightArrow", "notchedRightArrow", "blockArc", "smileyFace",
            "verticalScroll", "horizontalScroll", "circularArrow", "circularArrow", "uturnArrow", "curvedRightArrow", "curvedLeftArrow", "curvedUpArrow",
            "curvedDownArrow", "cloudCallout", "ellipseRibbon", "ellipseRibbon2", "flowChartProcess", "flowChartDecision", "flowChartInputOutput",
            "flowChartPredefinedProcess", "flowChartInternalStorage", "flowChartDocument", "flowChartMultidocument", "flowChartTerminator", "flowChartPreparation",
            "flowChartManualInput", "flowChartManualOperation", "flowChartConnector", "flowChartPunchedCard", "flowChartPunchedTape", "flowChartSummingJunction",
            "flowChartOr", "flowChartCollate", "flowChartSort", "flowChartExtract", "flowChartMerge", "flowChartOfflineStorage", "flowChartOnlineStorage",
            "flowChartMagneticTape", "flowChartMagneticDisk", "flowChartMagneticDrum", "flowChartDisplay", "flowChartDelay");
        for (int i = 136; i <= 175; i++)
        {
            map[i] = "rect";
        }

        Set(176, "flowChartAlternateProcess", "flowChartOffpageConnector", "callout1", "accentCallout1", "borderCallout1", "accentBorderCallout1",
            "leftRightUpArrow", "sun", "moon", "bracketPair", "bracePair", "star4", "doubleWave", "actionButtonBlank", "actionButtonHome", "actionButtonHelp",
            "actionButtonInformation", "actionButtonForwardNext", "actionButtonBackPrevious", "actionButtonEnd", "actionButtonBeginning", "actionButtonReturn",
            "actionButtonDocument", "actionButtonSound", "actionButtonMovie", "rect", "rect");
        return map;
    }
}
