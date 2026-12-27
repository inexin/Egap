using System.Globalization;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>
/// The drawing of a page (ODF 1.3 Part 3, 10: frames, custom shapes, rectangles, ellipses, lines, polygons, paths, connectors
/// and groups) as a DrawingML shape tree (ECMA-376 Part 1, 19.3.1): text boxes and placeholders, pictures, tables, charts and
/// the other shapes, each with its position, rotation, geometry, fill, outline, shadow and text.
/// </summary>
internal sealed partial class OdpShapes
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace R = PptxNames.R;
    private static readonly XNamespace PresentationNs = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    private static readonly XName EventListeners = OfficeNs + "event-listeners";

    private readonly OdpReader reader;
    private readonly OdpStyles styles;
    private readonly OdpPart part;
    private readonly OdpText text;
    private readonly PartKind kind;
    private readonly string? masterName;
    private int nextContentIndex = 1;
    private int depth;

    public OdpShapes(OdpReader reader, OdpPart part, PartKind kind, string? masterName)
    {
        this.reader = reader;
        styles = reader.Styles;
        this.part = part;
        this.kind = kind;
        this.masterName = masterName;
        text = new OdpText(styles, part);
    }

    /// <summary>The kind of part a page becomes, which sets the placeholders' types and indexes.</summary>
    public enum PartKind
    {
        Master,
        Layout,
        Slide,
        Notes,
    }

    /// <summary>The shape elements (p:sp, p:pic, p:graphicFrame, p:grpSp, p:cxnSp) of a page's drawing, in z-order.</summary>
    public List<XElement> Shapes(XElement page)
    {
        List<XElement> shapes = [];
        foreach (XElement child in Ordered(page.Elements()))
        {
            if (Shape(child) is { } shape)
            {
                shapes.Add(shape);
            }
        }

        return shapes;
    }

    /// <summary>One drawing element as a shape, or null when it draws nothing Egap keeps.</summary>
    public XElement? Shape(XElement element)
    {
        part.Context.Count();
        if (depth > 32)
        {
            return null;
        }

        depth++;
        try
        {
            if (element.Name.Namespace != DrawNs)
            {
                return null;
            }

            XElement? shape = element.Name.LocalName switch
            {
                "frame" => Frame(element),
                "custom-shape" => CustomShape(element),
                "rect" => Simple(element, Rect(element)),
                "ellipse" or "circle" => Simple(element, Ellipse(element)),
                "line" => Line(element),
                "connector" => Connector(element),
                "polyline" or "polygon" => Polygon(element),
                "path" => PathShape(element),
                "regular-polygon" => RegularPolygon(element),
                "g" => Group(element),
                "a" => element.Elements().Select(Shape).FirstOrDefault(s => s is not null) is { } linked
                    ? Linked(linked, element.Attr(XLinkNs, "href")) : null,
                "page-thumbnail" => Thumbnail(element),
                _ => Dropped(element),
            };

            // A link on the shape itself (ODF 1.3 Part 3, 10.3.19), as PowerPoint writes it.
            string? href = element.Element(EventListeners)?.Elements(PresentationNs + "event-listener")
                .FirstOrDefault(e => e.Attr(PresentationNs, "action") is "show" && e.Attr(XLinkNs, "href") is { Length: > 0 })?.Attr(XLinkNs, "href");
            return shape is null || href is null ? shape : Linked(shape, href);
        }
        finally
        {
            depth--;
        }
    }

    private XElement? Dropped(XElement element)
    {
        part.Context.Warn($"Shapes of the kind draw:{element.Name.LocalName} are left out.");
        return null;
    }

    /// <summary>Drawing elements in z-order: by draw:z-index where shapes give one, otherwise as they come.</summary>
    private static IEnumerable<XElement> Ordered(IEnumerable<XElement> elements)
    {
        List<XElement> list = [.. elements];
        if (!list.Any(e => e.Attribute(DrawNs + "z-index") is not null))
        {
            return list;
        }

        return list.Select((e, i) => (Element: e, Index: i, Z: int.TryParse(e.Attr(DrawNs, "z-index"), out int z) ? z : int.MaxValue))
            .OrderBy(x => x.Z).ThenBy(x => x.Index).Select(x => x.Element);
    }

    private XElement? Frame(XElement frame)
    {
        string? presentationClass = frame.Attr(PresentationNs, "class");
        XElement? textBox = frame.Element(DrawNs + "text-box");
        XElement? table = frame.Element(TableNs + "table");
        XElement? embedded = frame.Element(DrawNs + "object") ?? frame.Element(DrawNs + "object-ole");
        XElement? image = frame.Elements(DrawNs + "image").FirstOrDefault(i => i.Attr(XLinkNs, "href") is { } href && reader.Media(href) is not null)
            ?? frame.Elements(DrawNs + "image").FirstOrDefault();

        if (table is not null)
        {
            return Table(frame, table);
        }

        if (embedded is not null && embedded.Name.LocalName == "object" && Chart(frame, embedded) is { } chart)
        {
            return chart;
        }

        if (image is not null && image.Attr(XLinkNs, "href") is not null)
        {
            if (Picture(frame, image, presentationClass) is { } picture)
            {
                return picture;
            }
        }

        if (embedded is not null)
        {
            part.Context.Warn("Embedded objects without a picture of them are left out.");
            return presentationClass is null ? null : TextShape(frame, null, presentationClass);
        }

        if (frame.Element(DrawNs + "plugin") is not null)
        {
            part.Context.Warn("Media (draw:plugin) without a picture of it are left out.");
            return null;
        }

        return TextShape(frame, textBox, presentationClass);
    }

    /// <summary>A text box or placeholder: a rectangle with the frame's style and text.</summary>
    private XElement TextShape(XElement frame, XElement? textBox, string? presentationClass)
    {
        (string family, string? styleName) = StyleOf(frame);
        IReadOnlyDictionary<XName, string> graphic = styles.Properties(part.Scope, family, styleName, StyleNs + "graphic-properties");
        XElement spPr = new(P + "spPr", Transform(frame), OdpGeometry.Preset(PresetOfFrame(graphic)));
        AddLook(spPr, graphic, isText: true);

        XElement shape = new(P + "sp",
            NonVisual("nvSpPr", "cNvSpPr", frame, presentationClass, textBox: presentationClass is null),
            spPr);
        XElement? content = textBox ?? (presentationClass is not null ? new XElement(DrawNs + "text-box") : null);
        if (content is not null)
        {
            shape.Add(TextBody(P + "txBody", content, family, styleName, graphic, presentationClass));
        }

        return shape;
    }

    /// <summary>A text frame's corners: a rounded rectangle when the frame names a corner radius.</summary>
    private static string PresetOfFrame(IReadOnlyDictionary<XName, string> graphic) => "rect";

    private XElement CustomShape(XElement element)
    {
        (string family, string? styleName) = StyleOf(element);
        IReadOnlyDictionary<XName, string> graphic = styles.Properties(part.Scope, family, styleName, StyleNs + "graphic-properties");
        (XElement xfrm, long width, long height) = TransformAndSize(element);
        XElement? enhanced = element.Element(DrawNs + "enhanced-geometry");
        XElement geometry = enhanced is null ? OdpGeometry.Preset("rect") : OdpGeometry.CustomShape(enhanced, width, height, out _);
        if (enhanced?.Attr(DrawNs, "mirror-horizontal") == "true")
        {
            Flip(xfrm, "flipH");
        }

        if (enhanced?.Attr(DrawNs, "mirror-vertical") == "true")
        {
            Flip(xfrm, "flipV");
        }

        XElement spPr = new(P + "spPr", xfrm, geometry);
        AddLook(spPr, graphic, isText: false);
        XElement shape = new(P + "sp", NonVisual("nvSpPr", "cNvSpPr", element, element.Attr(PresentationNs, "class"), textBox: false), spPr);
        shape.Add(TextBody(P + "txBody", element, family, styleName, graphic, null, enhanced));
        return shape;
    }

    /// <summary>A rectangle, ellipse or other simple shape with its preset geometry and text.</summary>
    private XElement Simple(XElement element, XElement geometry)
    {
        (string family, string? styleName) = StyleOf(element);
        IReadOnlyDictionary<XName, string> graphic = styles.Properties(part.Scope, family, styleName, StyleNs + "graphic-properties");
        XElement spPr = new(P + "spPr", Transform(element), geometry);
        AddLook(spPr, graphic, isText: false);
        XElement shape = new(P + "sp", NonVisual("nvSpPr", "cNvSpPr", element, null, textBox: false), spPr);
        shape.Add(TextBody(P + "txBody", element, family, styleName, graphic, null));
        return shape;
    }

    private static XElement Rect(XElement element)
    {
        double width = OdpValues.Points(element.Attr(SvgNs, "width")) ?? 0, height = OdpValues.Points(element.Attr(SvgNs, "height")) ?? 0;
        if (OdpValues.Points(element.Attr(DrawNs, "corner-radius")) is { } radius && radius > 0 && Math.Min(width, height) > 0)
        {
            long adjust = (long)Math.Round(Math.Clamp(radius / Math.Min(width, height), 0, 0.5) * 100000);
            return OdpGeometry.Preset("roundRect", ("adj", adjust));
        }

        return OdpGeometry.Preset("rect");
    }

    private static XElement Ellipse(XElement element)
    {
        string kind = element.Attr(DrawNs, "kind") ?? "full";
        if (kind == "full")
        {
            return OdpGeometry.Preset("ellipse");
        }

        // ODF's angles turn counter-clockwise from 3 o'clock; DrawingML's clockwise.
        double start = OdpValues.Degrees(element.Attr(DrawNs, "start-angle"), tenths: false) ?? 0;
        double end = OdpValues.Degrees(element.Attr(DrawNs, "end-angle"), tenths: false) ?? 360;
        long first = Angle(360 - end), second = Angle(360 - start);
        string preset = kind switch
        {
            "section" => "pie",
            "cut" => "chord",
            _ => "arc",
        };
        return OdpGeometry.Preset(preset, ("adj1", first), ("adj2", second));
    }

    private static long Angle(double degrees) => (long)Math.Round(((degrees % 360) + 360) % 360 * 60000);

    private XElement? Line(XElement element)
    {
        double x1 = OdpValues.Points(element.Attr(SvgNs, "x1")) ?? 0, y1 = OdpValues.Points(element.Attr(SvgNs, "y1")) ?? 0;
        double x2 = OdpValues.Points(element.Attr(SvgNs, "x2")) ?? 0, y2 = OdpValues.Points(element.Attr(SvgNs, "y2")) ?? 0;
        if (element.Attr(DrawNs, "transform") is { } transform && OdpTransform.Parse(transform) is { } matrix)
        {
            (x1, y1) = matrix.Apply(x1, y1);
            (x2, y2) = matrix.Apply(x2, y2);
        }

        return LineShape(element, x1, y1, x2, y2);
    }

    private XElement? Connector(XElement element)
    {
        if (element.Attr(SvgNs, "d") is { Length: > 0 } data && OdpGeometry.PathBounds(data) is { } path)
        {
            return ConnectorPath(element, data, path);
        }

        double x1 = OdpValues.Points(element.Attr(SvgNs, "x1")) ?? 0, y1 = OdpValues.Points(element.Attr(SvgNs, "y1")) ?? 0;
        double x2 = OdpValues.Points(element.Attr(SvgNs, "x2")) ?? 0, y2 = OdpValues.Points(element.Attr(SvgNs, "y2")) ?? 0;
        return LineShape(element, x1, y1, x2, y2);
    }

    /// <summary>
    /// A connector drawn by its path (ODF 1.3 Part 3, 10.3.10): an open line. A connector has no svg:x or svg:width; its path is
    /// in page coordinates of hundredths of a millimetre, or else is fitted between the connector's end points.
    /// </summary>
    private XElement? ConnectorPath(XElement element, string data, (double Left, double Top, double Right, double Bottom, double StartX, double StartY) path)
    {
        const double Unit = 72 / 2540.0;
        double? x1 = OdpValues.Points(element.Attr(SvgNs, "x1")), y1 = OdpValues.Points(element.Attr(SvgNs, "y1"));
        double? x2 = OdpValues.Points(element.Attr(SvgNs, "x2")), y2 = OdpValues.Points(element.Attr(SvgNs, "y2"));
        double width = path.Right - path.Left, height = path.Bottom - path.Top;
        double left = path.Left * Unit, top = path.Top * Unit, across = width * Unit, down = height * Unit;
        if (x1 is { } ax && y1 is { } ay && x2 is { } bx && y2 is { } by && (Math.Abs((path.StartX * Unit) - ax) > 1 || Math.Abs((path.StartY * Unit) - ay) > 1))
        {
            (left, top, across, down) = (Math.Min(ax, bx), Math.Min(ay, by), Math.Abs(bx - ax), Math.Abs(by - ay));
        }

        string viewBox = string.Create(CultureInfo.InvariantCulture, $"{path.Left} {path.Top} {Math.Max(width, 1)} {Math.Max(height, 1)}");
        XElement? geometry = OdpGeometry.SvgPath(data, viewBox, Emu(across), Emu(down));
        return geometry is null ? null : PathLike(element, Xfrm(left, top, across, down, 0, false, false), geometry, open: true);
    }

    /// <summary>A straight line between two points, in points on the page, flipped as it runs.</summary>
    private XElement LineShape(XElement element, double x1, double y1, double x2, double y2)
    {
        (string family, string? styleName) = StyleOf(element);
        IReadOnlyDictionary<XName, string> graphic = styles.Properties(part.Scope, family, styleName, StyleNs + "graphic-properties");

        // A connector (p:cxnSp) holds no text: a line with a label is a shape. It runs as the line does without flips, which
        // would turn the text too, its ends exchanged where the line runs leftwards.
        bool labelled = element.Elements().Any(e => (e.Name == TextNs + "p" || e.Name == TextNs + "list") && e.DescendantNodes().Any());
        XElement xfrm = Xfrm(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1), 0, !labelled && x2 < x1, !labelled && y2 < y1);
        XElement spPr = new(P + "spPr", xfrm, OdpGeometry.Preset(labelled && (x2 < x1) != (y2 < y1) ? "lineInv" : "line"));
        AddLook(spPr, graphic, isText: false, line: true);
        if (!labelled)
        {
            return new XElement(P + "cxnSp", NonVisual("nvCxnSpPr", "cNvCxnSpPr", element, null, textBox: false), spPr);
        }

        if (x2 < x1 && spPr.Element(A + "ln") is { } outline)
        {
            XElement? head = outline.Element(A + "headEnd"), tail = outline.Element(A + "tailEnd");
            head?.Remove();
            tail?.Remove();
            outline.Add(tail is null ? null : new XElement(A + "headEnd", tail.Attributes()), head is null ? null : new XElement(A + "tailEnd", head.Attributes()));
        }

        XElement body = TextBody(P + "txBody", element, family, styleName, graphic, null);
        XElement bodyPr = body.Element(A + "bodyPr")!;
        bodyPr.SetAttributeValue("wrap", "none");
        bodyPr.SetAttributeValue("anchor", "ctr");
        bodyPr.SetAttributeValue("anchorCtr", "1");
        return new XElement(P + "sp", NonVisual("nvSpPr", "cNvSpPr", element, null, textBox: false), spPr, body);
    }

    private XElement? Polygon(XElement element)
    {
        (XElement xfrm, long width, long height) = TransformAndSize(element);
        XElement? geometry = OdpGeometry.Points(element.Attr(DrawNs, "points"), element.Attr(SvgNs, "viewBox"), width, height, closed: element.Name.LocalName == "polygon");
        return geometry is null ? null : PathLike(element, xfrm, geometry, open: element.Name.LocalName == "polyline");
    }

    private XElement? PathShape(XElement element)
    {
        (XElement xfrm, long width, long height) = TransformAndSize(element);
        XElement? geometry = OdpGeometry.SvgPath(element.Attr(SvgNs, "d"), element.Attr(SvgNs, "viewBox"), width, height);
        return geometry is null ? null : PathLike(element, xfrm, geometry, open: false);
    }

    private XElement? RegularPolygon(XElement element)
    {
        int corners = Math.Clamp(int.TryParse(element.Attr(DrawNs, "corners"), out int c) ? c : 5, 3, 1000);
        bool star = element.Attr(DrawNs, "concave") == "true";
        double sharpness = Math.Clamp(OdpValues.Percent(element.Attr(DrawNs, "sharpness")) ?? 0, 0, 100) / 100;
        List<string> points = [];
        int count = star ? corners * 2 : corners;
        for (int i = 0; i < count; i++)
        {
            double angle = (-Math.PI / 2) + (i * 2 * Math.PI / count);
            double radius = star && i % 2 == 1 ? 1 - sharpness : 1;
            points.Add(string.Create(CultureInfo.InvariantCulture, $"{1000 + (1000 * radius * Math.Cos(angle)):0.###},{1000 + (1000 * radius * Math.Sin(angle)):0.###}"));
        }

        (XElement xfrm, long width, long height) = TransformAndSize(element);
        XElement? geometry = OdpGeometry.Points(string.Join(' ', points), "0 0 2000 2000", width, height, closed: true);
        return geometry is null ? null : PathLike(element, xfrm, geometry, open: false);
    }

    private XElement PathLike(XElement element, XElement xfrm, XElement geometry, bool open)
    {
        (string family, string? styleName) = StyleOf(element);
        IReadOnlyDictionary<XName, string> graphic = styles.Properties(part.Scope, family, styleName, StyleNs + "graphic-properties");
        XElement spPr = new(P + "spPr", xfrm, geometry);
        AddLook(spPr, graphic, isText: false, line: open);
        XElement shape = new(P + "sp", NonVisual("nvSpPr", "cNvSpPr", element, null, textBox: false), spPr);
        shape.Add(TextBody(P + "txBody", element, family, styleName, graphic, null));
        return shape;
    }

    /// <summary>A group: its shapes, in a group whose child space is the page's own.</summary>
    private XElement? Group(XElement element)
    {
        List<XElement> children = [];
        foreach (XElement child in Ordered(element.Elements()))
        {
            if (Shape(child) is { } shape)
            {
                children.Add(shape);
            }
        }

        if (children.Count == 0)
        {
            return null;
        }

        long left = long.MaxValue, top = long.MaxValue, right = long.MinValue, bottom = long.MinValue;
        foreach (XElement child in children)
        {
            XElement? xfrm = child.Descendants(A + "xfrm").FirstOrDefault();
            XElement? off = xfrm?.Element(A + "off");
            XElement? ext = xfrm?.Element(A + "ext");
            if (off is null || ext is null)
            {
                continue;
            }

            long x = PptxNames.Long(off, "x") ?? 0, y = PptxNames.Long(off, "y") ?? 0, cx = PptxNames.Long(ext, "cx") ?? 0, cy = PptxNames.Long(ext, "cy") ?? 0;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x + cx);
            bottom = Math.Max(bottom, y + cy);
        }

        if (left > right)
        {
            left = top = right = bottom = 0;
        }

        XElement groupXfrm = new(A + "xfrm",
            new XElement(A + "off", new XAttribute("x", left), new XAttribute("y", top)),
            new XElement(A + "ext", new XAttribute("cx", right - left), new XAttribute("cy", bottom - top)),
            new XElement(A + "chOff", new XAttribute("x", left), new XAttribute("y", top)),
            new XElement(A + "chExt", new XAttribute("cx", right - left), new XAttribute("cy", bottom - top)));
        // A group whose shapes are all hidden is a hidden group: ODF hides the shapes, not the group.
        XElement cNvPr = CNvPr(element);
        XAttribute?[] hidden = [.. children.Select(c => c.Elements().FirstOrDefault()?.Element(P + "cNvPr")?.Attribute("hidden"))];
        if (hidden.All(h => h is not null))
        {
            foreach (XAttribute? attribute in hidden)
            {
                attribute!.Remove();
            }

            cNvPr.SetAttributeValue("hidden", "1");
        }

        XElement group = new(P + "grpSp",
            new XElement(P + "nvGrpSpPr", cNvPr, new XElement(P + "cNvGrpSpPr"), new XElement(P + "nvPr")),
            new XElement(P + "grpSpPr", groupXfrm));
        group.Add(children);
        return group;
    }

    /// <summary>A shape with a link (draw:a) on its click.</summary>
    private XElement Linked(XElement shape, string? href)
    {
        if (href is { Length: > 0 } && shape.Descendants(P + "cNvPr").FirstOrDefault() is { } cNvPr && cNvPr.Element(A + "hlinkClick") is null)
        {
            cNvPr.Add(part.Hyperlink(href));
        }

        return shape;
    }

    /// <summary>A notes page's picture of the slide, as the slide image placeholder.</summary>
    private XElement Thumbnail(XElement element)
    {
        XElement shape = new(P + "sp",
            new XElement(P + "nvSpPr", CNvPr(element), new XElement(P + "cNvSpPr", new XElement(A + "spLocks", new XAttribute("noGrp", "1"), new XAttribute("noRot", "1"), new XAttribute("noChangeAspect", "1"))),
                new XElement(P + "nvPr", new XElement(P + "ph", new XAttribute("type", "sldImg")))),
            new XElement(P + "spPr", Transform(element)));
        return shape;
    }

    /// <summary>The non-visual properties of a shape: id, name, description and, for a placeholder, its type and index.</summary>
    private XElement NonVisual(string group, string cNv, XElement element, string? presentationClass, bool textBox)
    {
        XElement cNvShape = new(P + cNv);
        if (textBox && cNv == "cNvSpPr")
        {
            cNvShape.Add(new XAttribute("txBox", "1"));
        }

        XElement nvPr = new(P + "nvPr");
        if (presentationClass is not null && Placeholder(presentationClass) is { } ph)
        {
            nvPr.Add(ph);
            cNvShape.Add(new XElement(A + "spLocks", new XAttribute("noGrp", "1")));
        }

        return new XElement(P + group, CNvPr(element), cNvShape, nvPr);
    }

    private XElement CNvPr(XElement element)
    {
        XElement cNvPr = new(P + "cNvPr", new XAttribute("id", part.NextId()),
            new XAttribute("name", element.Attr(DrawNs, "name") ?? element.Name.LocalName + " " + part.NextId().ToString(CultureInfo.InvariantCulture)));
        if (element.Element(SvgNs + "desc")?.Value is { Length: > 0 } description)
        {
            cNvPr.Add(new XAttribute("descr", description));
        }

        if (element.Element(SvgNs + "title")?.Value is { Length: > 0 } title)
        {
            cNvPr.Add(new XAttribute("title", title));
        }

        if (element.Attr(DrawNs, "display") == "none" || element.Attr(PresentationNs, "visibility") == "hidden"
            || (styles.HiddenLayers.Count > 0 && element.Attr(DrawNs, "layer") is { } layer && styles.HiddenLayers.Contains(layer)))
        {
            cNvPr.Add(new XAttribute("hidden", "1"));
        }

        return cNvPr;
    }

    /// <summary>A placeholder (p:ph) for a presentation class, typed and indexed for the part it is on.</summary>
    private XElement? Placeholder(string presentationClass)
    {
        XElement ph = new(P + "ph");
        void Index(int index) => ph.Add(new XAttribute("idx", index));
        switch (presentationClass)
        {
            case "title" or "vertical_title":
                ph.Add(new XAttribute("type", "title"));
                break;
            case "subtitle":
                ph.Add(new XAttribute("type", "subTitle"));
                Index(1);
                break;
            case "outline" or "vertical_outline" or "text":
                if (kind == PartKind.Master)
                {
                    ph.Add(new XAttribute("type", "body"));
                }

                Index(nextContentIndex++);
                break;
            case "notes":
                ph.Add(new XAttribute("type", "body"));
                Index(kind == PartKind.Notes ? 1 : nextContentIndex++);
                break;
            case "graphic":
                ph.Add(new XAttribute("type", "pic"));
                Index(nextContentIndex++);
                break;
            case "object" or "chart" or "table" or "orgchart":
                Index(nextContentIndex++);
                break;
            case "date-time":
                ph.Add(new XAttribute("type", "dt"));
                Index(kind == PartKind.Master ? 2 : 10);
                break;
            case "footer":
                ph.Add(new XAttribute("type", "ftr"));
                Index(kind == PartKind.Master ? 3 : 11);
                break;
            case "page-number":
                ph.Add(new XAttribute("type", "sldNum"));
                Index(kind == PartKind.Master ? 4 : 12);
                break;
            case "header":
                ph.Add(new XAttribute("type", "hdr"));
                Index(kind == PartKind.Master ? 5 : 13);
                break;
            case "page":
                ph.Add(new XAttribute("type", "sldImg"));
                break;
            default:
                return null;
        }

        if (presentationClass.StartsWith("vertical_", StringComparison.Ordinal))
        {
            ph.Add(new XAttribute("orient", "vert"));
        }

        return ph;
    }

    /// <summary>A shape's style: draw:style-name (graphic) or presentation:style-name (presentation).</summary>
    private static (string Family, string? Name) StyleOf(XElement element)
    {
        return element.Attr(PresentationNs, "style-name") is { } presentation ? ("presentation", presentation) : ("graphic", element.Attr(DrawNs, "style-name"));
    }

    /// <summary>Adds the fill, outline and shadow the graphic properties set to the shape properties.</summary>
    private void AddLook(XElement spPr, IReadOnlyDictionary<XName, string> graphic, bool isText, bool line = false)
    {
        if (!line && OdpGraphics.Fill(graphic, styles, part.Image, reader) is { } fill)
        {
            spPr.Add(fill);
        }
        else if (line)
        {
            spPr.Add(new XElement(A + "noFill"));
        }
        else if (isText)
        {
            spPr.Add(new XElement(A + "noFill"));
        }

        if (OdpGraphics.Line(graphic, styles) is { } outline)
        {
            spPr.Add(outline);
        }
        else if (isText)
        {
            spPr.Add(new XElement(A + "ln", new XElement(A + "noFill")));
        }

        if (OdpGraphics.Shadow(graphic) is { } shadow)
        {
            spPr.Add(shadow);
        }
    }

    /// <summary>A text body: the body properties the graphic properties set, then the paragraphs.</summary>
    private XElement TextBody(XName name, XElement container, string family, string? styleName, IReadOnlyDictionary<XName, string> graphic, string? presentationClass, XElement? geometry = null)
    {
        string? writingMode = styles.Properties(part.Scope, family, styleName, StyleNs + "paragraph-properties").Get(StyleNs, "writing-mode");
        XElement bodyPr = BodyProperties(graphic, geometry, writingMode);
        string? outlinePrefix = presentationClass is "outline" or "vertical_outline" && masterName is not null ? masterName : null;
        List<XElement> paragraphs = text.Paragraphs(container, family, styleName, outlinePrefix);
        return new XElement(name, bodyPr, new XElement(A + "lstStyle"), paragraphs);
    }

    /// <summary>Body properties (a:bodyPr): insets, anchoring, wrapping, autofit and text direction.</summary>
    public static XElement BodyProperties(IReadOnlyDictionary<XName, string> graphic, XElement? geometry = null, string? writingMode = null)
    {
        XElement bodyPr = new(A + "bodyPr");
        if ((graphic.Get(StyleNs, "writing-mode") ?? writingMode) is "tb-rl" or "tb")
        {
            bodyPr.Add(new XAttribute("vert", "vert"));
        }
        else if ((graphic.Get(StyleNs, "writing-mode") ?? writingMode) is "tb-lr" or "bt-lr")
        {
            bodyPr.Add(new XAttribute("vert", "vert270"));
        }

        bodyPr.Add(new XAttribute("wrap", graphic.Get(FoNs, "wrap-option") == "no-wrap" ? "none" : "square"));
        bodyPr.Add(new XAttribute("lIns", Math.Max(0, OdpValues.Emus(graphic.Get(FoNs, "padding-left") ?? graphic.Get(FoNs, "padding")) ?? 0)));
        bodyPr.Add(new XAttribute("tIns", Math.Max(0, OdpValues.Emus(graphic.Get(FoNs, "padding-top") ?? graphic.Get(FoNs, "padding")) ?? 0)));
        bodyPr.Add(new XAttribute("rIns", Math.Max(0, OdpValues.Emus(graphic.Get(FoNs, "padding-right") ?? graphic.Get(FoNs, "padding")) ?? 0)));
        bodyPr.Add(new XAttribute("bIns", Math.Max(0, OdpValues.Emus(graphic.Get(FoNs, "padding-bottom") ?? graphic.Get(FoNs, "padding")) ?? 0)));
        bodyPr.Add(new XAttribute("anchor", graphic.Get(DrawNs, "textarea-vertical-align") switch
        {
            "middle" => "ctr",
            "bottom" => "b",
            "justify" => "just",
            _ => "t",
        }));
        bodyPr.Add(new XAttribute("rtlCol", "0"));
        if (geometry?.Attr(DrawNs, "text-rotate-angle") is { } rotate && OdpValues.Degrees(rotate, tenths: false) is { } degrees && degrees != 0)
        {
            bodyPr.Add(new XAttribute("rot", Angle(-degrees)));
        }

        string? fit = graphic.Get(DrawNs, "fit-to-size");
        if (graphic.Get(StyleNs, "shrink-to-fit") == "true" || fit is "shrink-to-fit")
        {
            bodyPr.Add(new XElement(A + "normAutofit"));
        }
        else if (graphic.Get(DrawNs, "auto-grow-height") == "true")
        {
            bodyPr.Add(new XElement(A + "spAutoFit"));
        }
        else
        {
            bodyPr.Add(new XElement(A + "noAutofit"));
        }

        return bodyPr;
    }

    /// <summary>The position of an element (svg:x, svg:y, svg:width, svg:height and draw:transform) as a:xfrm.</summary>
    private static XElement Transform(XElement element) => TransformAndSize(element).Xfrm;

    private static (XElement Xfrm, long Width, long Height) TransformAndSize(XElement element)
    {
        double x = OdpValues.Points(element.Attr(SvgNs, "x")) ?? 0, y = OdpValues.Points(element.Attr(SvgNs, "y")) ?? 0;
        double width = Math.Max(0, OdpValues.Points(element.Attr(SvgNs, "width")) ?? OdpValues.Points(element.Attr(FoNs, "min-width")) ?? 0);
        double height = Math.Max(0, OdpValues.Points(element.Attr(SvgNs, "height")) ?? OdpValues.Points(element.Attr(FoNs, "min-height")) ?? 0);
        double rotation = 0;
        bool flipH = false, flipV = false;
        if (element.Attr(DrawNs, "transform") is { } transform && OdpTransform.Parse(transform) is { } matrix)
        {
            // The box's centre carried by the transform; its axes give the rotation, scale and mirroring.
            (double cx, double cy) = matrix.Apply(x + (width / 2), y + (height / 2));
            (double ax, double ay) = matrix.Vector(1, 0);
            (double bx, double by) = matrix.Vector(0, 1);
            double sx = Math.Sqrt((ax * ax) + (ay * ay)), sy = Math.Sqrt((bx * bx) + (by * by));
            double determinant = (ax * by) - (ay * bx);
            // DrawingML mirrors before it rotates (M = R·diag(-1, 1)), so a mirroring matrix carries the x axis to
            // -(cos θ, sin θ) and the rotation is read off the negated axis.
            flipH = determinant < 0;
            rotation = (flipH ? Math.Atan2(-ay, -ax) : Math.Atan2(ay, ax)) * 180 / Math.PI;

            width *= sx;
            height *= sy;
            x = cx - (width / 2);
            y = cy - (height / 2);
        }

        return (Xfrm(x, y, width, height, rotation, flipH, flipV), Emu(width), Emu(height));
    }

    /// <summary>An a:xfrm of a box in points and a clockwise rotation in degrees.</summary>
    public static XElement Xfrm(double x, double y, double width, double height, double rotation, bool flipH, bool flipV)
    {
        XElement xfrm = new(A + "xfrm");
        long rot = Angle(rotation);
        if (rot != 0)
        {
            xfrm.Add(new XAttribute("rot", rot));
        }

        if (flipH)
        {
            xfrm.Add(new XAttribute("flipH", "1"));
        }

        if (flipV)
        {
            xfrm.Add(new XAttribute("flipV", "1"));
        }

        xfrm.Add(new XElement(A + "off", new XAttribute("x", Emu(x)), new XAttribute("y", Emu(y))),
            new XElement(A + "ext", new XAttribute("cx", Math.Max(0, Emu(width))), new XAttribute("cy", Math.Max(0, Emu(height)))));
        return xfrm;
    }

    private static void Flip(XElement xfrm, string attribute)
    {
        bool on = PptxNames.Bool(xfrm, attribute);
        xfrm.SetAttributeValue(attribute, on ? null : "1");
    }

    private static long Emu(double points) => (long)Math.Round(Math.Clamp(points, -1e9, 1e9) * OdpValues.Emu);
}

/// <summary>An affine transform of draw:transform (ODF 1.3 Part 3, 19.228): rotate, translate, scale, skewX, skewY and matrix, applied in the order written.</summary>
internal readonly record struct OdpTransform(double A, double B, double C, double D, double E, double F)
{
    private static readonly OdpTransform Identity = new(1, 0, 0, 1, 0, 0);

    /// <summary>A point carried by the transform (points in, points out).</summary>
    public (double X, double Y) Apply(double x, double y) => ((A * x) + (C * y) + E, (B * x) + (D * y) + F);

    /// <summary>A direction carried by the transform, without its translation.</summary>
    public (double X, double Y) Vector(double x, double y) => ((A * x) + (C * y), (B * x) + (D * y));

    /// <summary>The transform of a draw:transform value, or null when it cannot be read.</summary>
    public static OdpTransform? Parse(string value)
    {
        OdpTransform result = Identity;
        int i = 0;
        int count = 0;
        while (i < value.Length)
        {
            while (i < value.Length && (char.IsWhiteSpace(value[i]) || value[i] == ','))
            {
                i++;
            }

            if (i >= value.Length)
            {
                break;
            }

            int nameStart = i;
            while (i < value.Length && char.IsAsciiLetter(value[i]))
            {
                i++;
            }

            string name = value[nameStart..i];
            int open = value.IndexOf('(', i);
            int close = open < 0 ? -1 : value.IndexOf(')', open);
            if (name.Length == 0 || open < 0 || close < 0 || ++count > 64)
            {
                return null;
            }

            string[] parts = value[(open + 1)..close].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            i = close + 1;
            OdpTransform step;
            switch (name)
            {
                case "rotate" when parts.Length >= 1 && Number(parts[0]) is { } angle:
                    {
                        // Counter-clockwise on the page, whose y axis points down.
                        double cos = Math.Cos(angle), sin = Math.Sin(angle);
                        step = new(cos, -sin, sin, cos, 0, 0);
                        break;
                    }

                case "translate" when parts.Length >= 1 && OdpValues.Points(parts[0]) is { } tx:
                    step = new(1, 0, 0, 1, tx, parts.Length > 1 ? OdpValues.Points(parts[1]) ?? 0 : 0);
                    break;
                case "scale" when parts.Length >= 1 && Number(parts[0]) is { } sx:
                    step = new(sx, 0, 0, parts.Length > 1 ? Number(parts[1]) ?? sx : sx, 0, 0);
                    break;
                case "skewX" when parts.Length >= 1 && Number(parts[0]) is { } skewX:
                    step = new(1, 0, Math.Tan(skewX), 1, 0, 0);
                    break;
                case "skewY" when parts.Length >= 1 && Number(parts[0]) is { } skewY:
                    step = new(1, Math.Tan(skewY), 0, 1, 0, 0);
                    break;
                case "matrix" when parts.Length == 6:
                    {
                        double?[] m = [.. parts.Select((p, k) => k < 4 ? Number(p) : OdpValues.Points(p))];
                        if (m.Any(v => v is null))
                        {
                            return null;
                        }

                        step = new(m[0]!.Value, m[1]!.Value, m[2]!.Value, m[3]!.Value, m[4]!.Value, m[5]!.Value);
                        break;
                    }

                default:
                    return null;
            }

            result = step.After(result);
        }

        return result;
    }

    /// <summary>This transform applied after <paramref name="first"/>.</summary>
    private OdpTransform After(OdpTransform first) => new(
        (A * first.A) + (C * first.B),
        (B * first.A) + (D * first.B),
        (A * first.C) + (C * first.D),
        (B * first.C) + (D * first.D),
        (A * first.E) + (C * first.F) + E,
        (B * first.E) + (D * first.F) + F);

    private static double? Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
}
