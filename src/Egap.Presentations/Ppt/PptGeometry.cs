using System.Buffers.Binary;
using System.Xml.Linq;

using Egap.Documents.Doc;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Ppt;

/// <summary>
/// The geometry of an Office Art shape ([MS-ODRAW] 2.4.24 MSOSPT and 2.3.6 Geometry properties) as DrawingML: a preset for
/// each shape type DrawingML names, its adjust values where they scale the same way, and a custom geometry from the shape's
/// vertices and segments.
/// </summary>
internal static class PptGeometry
{
    private static readonly XNamespace A = PptxNames.A;

    private static readonly string?[] Presets = BuildPresets();

    /// <summary>Types whose one adjust value is a length of the 21600 square, as DrawingML's is of 100000.</summary>
    private static readonly HashSet<int> LinearAdjust = [2, 5, 7, 8, 9, 10, 11, 16, 21, 22, 23, 84];

    /// <summary>The DrawingML preset of a shape type, or null for one that is not a preset (custom geometry, or unknown).</summary>
    public static string? Preset(int type) => type >= 0 && type < Presets.Length ? Presets[type] : null;

    /// <summary>Whether a type is a connector (straight, bent or curved), which DrawingML writes as <c>p:cxnSp</c>.</summary>
    public static bool IsConnector(int type) => type is >= 32 and <= 40;

    /// <summary>
    /// The shape's geometry: a custom geometry when it has vertices, else its type's preset with its adjust values; a rectangle
    /// when neither says.
    /// </summary>
    public static XElement Geometry(OfficeArtShape shape, int type)
    {
        if (Custom(shape) is { } custom)
        {
            return custom;
        }

        string preset = Preset(type) ?? "rect";
        XElement av = new(A + "avLst");
        if (LinearAdjust.Contains(type) && shape[0x147] is uint adjust)
        {
            long value = (long)Math.Round((int)adjust * 100000.0 / 21600);
            av.Add(new XElement(A + "gd", new XAttribute("name", "adj"), new XAttribute("fmla", "val " + Math.Clamp(value, 0, 100000))));
        }

        return new XElement(A + "prstGeom", new XAttribute("prst", preset), av);
    }

    /// <summary>
    /// A custom geometry from pVertices (0x145) and pSegmentInfo (0x146) in the geoLeft-geoRight, geoTop-geoBottom space
    /// (0x140-0x143; 21600 square by default); null without vertices. Arcs and other escapes draw as lines to their points.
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
                        next += 3;
                    }

                    break;
                case 2: // moveTo
                    if (open && path.HasElements && next < points.Count)
                    {
                        // A new subpath in the same path.
                    }

                    if (next < points.Count)
                    {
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
                        else
                        {
                            // Arcs, quadrants and the like: straight lines to their vertices stand in.
                            int take = escape switch { 1 or 2 or 3 or 4 or 5 or 6 => vertices * 4, 7 or 8 => vertices, 9 => vertices * 2, _ => vertices };
                            for (int i = 0; i < take && next < points.Count; i++)
                            {
                                path.Add(new XElement(open ? A + "lnTo" : A + "moveTo", Point(next++)));
                                open = true;
                            }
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

        return new XElement(A + "custGeom", new XElement(A + "avLst"), new XElement(A + "gdLst"), new XElement(A + "ahLst"), new XElement(A + "cxnLst"),
            new XElement(A + "rect", new XAttribute("l", "l"), new XAttribute("t", "t"), new XAttribute("r", "r"), new XAttribute("b", "b")),
            new XElement(A + "pathLst", paths));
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
