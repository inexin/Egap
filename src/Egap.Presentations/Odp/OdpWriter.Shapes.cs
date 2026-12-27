using System.Globalization;
using System.Numerics;
using System.Text;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.DrawingML;
using Egap.Documents.Odf;
using Egap.Presentations.Drawing;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>The writer's shapes: custom shapes with their geometry, text frames, pictures, groups and graphic frames.</summary>
internal sealed partial class OdpWriter
{
    /// <summary>Which shapes of a tree are written: all of them, or those that are not placeholders.</summary>
    private enum ShapeFilter
    {
        Everything,
        Decoration,
    }

    /// <summary>A shape's box on the page in EMUs, its clockwise turn in degrees and its flips.</summary>
    private readonly record struct Box(double X, double Y, double Width, double Height, double Rotation, bool FlipH, bool FlipV)
    {
        public double CenterX => X + (Width / 2);

        public double CenterY => Y + (Height / 2);
    }

    /// <summary>
    /// How a shape's own box (in its group's child coordinates) comes onto the page: the page's own placement leaves it as it
    /// is; a group's scales and moves it from the group's child area to the group's box, then flips and turns it with the group.
    /// </summary>
    private sealed class Placement(Func<Box, Box> map)
    {
        public static readonly Placement Page = new(b => b);

        public Box Map(Box box) => map(box);

        /// <summary>The placement of the children of a group whose own box, placed, is <paramref name="group"/>.</summary>
        public static Placement Group(Box group, double childX, double childY, double childWidth, double childHeight)
        {
            double sx = childWidth > 0 ? group.Width / childWidth : 1;
            double sy = childHeight > 0 ? group.Height / childHeight : 1;
            double gx = group.CenterX, gy = group.CenterY;
            double turn = group.Rotation * Math.PI / 180;
            return new Placement(child =>
            {
                // A child turned a quarter takes the other axis's scale for its width.
                double quarter = ((child.Rotation % 180) + 180) % 180;
                bool across = quarter is > 45 and < 135;
                double width = child.Width * (across ? sy : sx), height = child.Height * (across ? sx : sy);
                double cx = group.X + ((child.CenterX - childX) * sx), cy = group.Y + ((child.CenterY - childY) * sy);
                double rotation = child.Rotation;
                bool flipH = child.FlipH, flipV = child.FlipV;
                if (group.FlipH)
                {
                    cx = (2 * gx) - cx;
                    rotation = -rotation;
                    flipH = !flipH;
                }

                if (group.FlipV)
                {
                    cy = (2 * gy) - cy;
                    rotation = -rotation;
                    flipV = !flipV;
                }

                if (group.Rotation != 0)
                {
                    double dx = cx - gx, dy = cy - gy;
                    cx = gx + (dx * Math.Cos(turn)) - (dy * Math.Sin(turn));
                    cy = gy + (dx * Math.Sin(turn)) + (dy * Math.Cos(turn));
                    rotation += group.Rotation;
                }

                return new Box(cx - (width / 2), cy - (height / 2), width, height, rotation, flipH, flipV);
            });
        }
    }

    /// <summary>A box from an <c>a:xfrm</c> or <c>p:xfrm</c>; null when it has no offset or extent.</summary>
    private static Box? ReadBox(XElement? xfrm)
    {
        if (xfrm?.Element(A + "off") is not { } off || xfrm.Element(A + "ext") is not { } ext)
        {
            return null;
        }

        return new Box(
            PptxNames.Long(off, "x") ?? 0, PptxNames.Long(off, "y") ?? 0,
            Math.Max(0, PptxNames.Long(ext, "cx") ?? 0), Math.Max(0, PptxNames.Long(ext, "cy") ?? 0),
            (PptxNames.Long(xfrm, "rot") ?? 0) / 60000.0,
            PptxNames.Bool(xfrm, "flipH"), PptxNames.Bool(xfrm, "flipV"));
    }

    /// <summary>Writes a tree of shapes back to front.</summary>
    private List<XElement> Shapes(SlideShapeCollection shapes, Sheet sheet, Placement place, ShapeFilter filter, XElement? groupFill = null)
    {
        List<XElement> result = [];
        foreach (SlideShape shape in shapes)
        {
            if (filter == ShapeFilter.Decoration && shape.PlaceholderElement is not null)
            {
                continue;
            }

            XElement? element = shape switch
            {
                GroupShape group => Group(group, sheet, place, groupFill),
                PictureShape picture => Picture(picture, sheet, place),
                GraphicFrame frame => GraphicFrame(frame, sheet, place),
                InkShape ink => Rendered(ink, sheet, place, ReadBox(ink.Element.Element(P + "spPr")?.Element(A + "xfrm"))),
                _ => AutoShapeElement(shape, sheet, place, groupFill),
            };
            if (element is not null)
            {
                if (shape.Hidden)
                {
                    Hide(element);
                }

                AddLink(element, shape);
                result.Add(element);
            }
        }

        return result;
    }

    /// <summary>Puts a shape on the layer that is not shown: a group, which cannot be on a layer, has each of its shapes put there.</summary>
    private void Hide(XElement element)
    {
        if (element.Name == DrawNs + "g" || element.Name == DrawNs + "a")
        {
            foreach (XElement child in element.Elements().Where(e => e.Name.Namespace != SvgNs && e.Name.Namespace != OfficeNs && e.Name != DrawNs + "glue-point"))
            {
                Hide(child);
            }

            return;
        }

        element.SetAttributeValue(DrawNs + "layer", HiddenLayer);
        hidesShapes = true;
    }

    /// <summary>
    /// A shape's click link (a:hlinkClick on its properties) as office:event-listeners, as PowerPoint writes it: after a
    /// frame's content, or after the title and description of another shape.
    /// </summary>
    private void AddLink(XElement element, SlideShape shape)
    {
        if (element.Name == DrawNs + "page-thumbnail" || LinkTarget(shape.Owner.PartName, shape.Properties?.Element(A + "hlinkClick")) is not { } href)
        {
            return;
        }

        XElement listeners = new(OfficeNs + "event-listeners", new XElement(PresentationNs + "event-listener",
            new XAttribute(ScriptNs + "event-name", "dom:click"), new XAttribute(PresentationNs + "action", "show"),
            new XAttribute(XLinkNs + "href", href), new XAttribute(XLinkNs + "type", "simple"), new XAttribute(XLinkNs + "show", "embed"), new XAttribute(XLinkNs + "actuate", "onRequest")));
        if (element.Name == DrawNs + "frame")
        {
            if ((element.Element(SvgNs + "title") ?? element.Element(SvgNs + "desc")) is { } titles)
            {
                titles.AddBeforeSelf(listeners);
            }
            else
            {
                element.Add(listeners);
            }
        }
        else if (element.Elements().LastOrDefault(e => e.Name.Namespace == SvgNs) is { } last)
        {
            last.AddAfterSelf(listeners);
        }
        else
        {
            element.AddFirst(listeners);
        }
    }

    /// <summary>Where a link goes: its external address, or "#" and the page of the slide it jumps to; null otherwise.</summary>
    private string? LinkTarget(string partName, XElement? link)
    {
        if ((string?)link?.Attribute(R + "id") is not { Length: > 0 } id || deck.Package.Relationship(partName, id) is not { } relationship)
        {
            return null;
        }

        if (relationship.External)
        {
            return relationship.Target;
        }

        return deck.Package.Target(partName, id) is { } target && pageNames.TryGetValue(target.Name, out string? page) ? "#" + page : null;
    }

    /// <summary>A group (<c>p:grpSp</c>) as draw:g, its children placed on the page.</summary>
    private XElement? Group(GroupShape group, Sheet sheet, Placement place, XElement? outerFill)
    {
        XElement? xfrm = group.Element.Element(P + "grpSpPr")?.Element(A + "xfrm");
        Placement inner = place;
        if (ReadBox(xfrm) is { } own)
        {
            Box box = place.Map(own);
            XElement? chOff = xfrm!.Element(A + "chOff"), chExt = xfrm.Element(A + "chExt");
            inner = Placement.Group(box,
                PptxNames.Long(chOff, "x") ?? own.X, PptxNames.Long(chOff, "y") ?? own.Y,
                PptxNames.Long(chExt, "cx") ?? own.Width, PptxNames.Long(chExt, "cy") ?? own.Height);
        }

        // A group's own fill is what its children's group fill (a:grpFill) paints with; a group fill of its own takes the outer one.
        XElement? ownFill = group.Element.Element(P + "grpSpPr")?.Elements().FirstOrDefault(DrawingFills.IsFill);
        XElement? fill = ownFill is null || ownFill.Name == A + "grpFill" ? outerFill : ownFill;
        List<XElement> children = Shapes(group.Shapes, sheet, inner, ShapeFilter.Everything, fill);
        if (children.Count == 0)
        {
            return null;
        }

        return new XElement(DrawNs + "g", new XAttribute(DrawNs + "name", group.Name), Titles(group), children);
    }

    /// <summary>The shape's alternative text as svg:title and svg:desc.</summary>
    private static IEnumerable<XElement> Titles(SlideShape shape)
    {
        if ((string?)shape.Properties?.Attribute("title") is { Length: > 0 } title)
        {
            yield return new XElement(SvgNs + "title", title);
        }

        if (shape.Description.Length > 0)
        {
            yield return new XElement(SvgNs + "desc", shape.Description);
        }
    }

    /// <summary>
    /// Places an element: svg:x and svg:y for a shape that does not turn, else draw:transform turning it about its centre as
    /// PowerPoint writes it (translate to the centre, rotate, translate to the page).
    /// </summary>
    private static void Position(XElement element, Box box, double rotation)
    {
        element.Add(new XAttribute(SvgNs + "width", In(box.Width)), new XAttribute(SvgNs + "height", In(box.Height)));
        double turn = ((rotation % 360) + 360) % 360;
        if (Math.Abs(turn) < 1e-6 || Math.Abs(turn - 360) < 1e-6)
        {
            element.Add(new XAttribute(SvgNs + "x", In(box.X)), new XAttribute(SvgNs + "y", In(box.Y)));
            return;
        }

        // ODF turns counter-clockwise, DrawingML clockwise.
        double radians = -turn * Math.PI / 180;
        element.Add(new XAttribute(DrawNs + "transform",
            $"translate({In(-box.Width / 2)} {In(-box.Height / 2)}) rotate({Number(radians, 6)}) translate({In(box.CenterX)} {In(box.CenterY)})"));
    }

    /// <summary>
    /// A shape (<c>p:sp</c> or <c>p:cxnSp</c>): a placeholder or a text box as draw:frame with draw:text-box, any other shape
    /// as draw:custom-shape with its geometry as an enhanced path at its size.
    /// </summary>
    private XElement? AutoShapeElement(SlideShape shape, Sheet sheet, Placement place, XElement? groupFill)
    {
        ShapeLook look = ShapeLook.Of(shape);
        if (ReadBox(look.Properties.Element(A + "xfrm")) is not { } own)
        {
            return null;
        }

        Box box = place.Map(own);
        if (look.PlaceholderType == "sldImg")
        {
            XElement thumbnail = new(DrawNs + "page-thumbnail", new XAttribute(PresentationNs + "class", "page"));
            Position(thumbnail, box, 0);
            return thumbnail;
        }

        TextFrame? frame = look.TextBodies.Count > 0 && shape is AutoShape ? Frame(look, sheet) : null;
        if (frame?.Warp is not null)
        {
            // WordArt bent along a path: ODF's fontwork shapes differ, so the shape goes as a picture of itself.
            return Rendered(shape, sheet, place, own);
        }

        XElement graphic = new(StyleNs + "graphic-properties");
        (XElement? fill, Rgba8? fillPlaceholder) = ShapePainter.FillOf(look.Properties, look.Style, sheet.Theme);
        if (fill?.Name == A + "grpFill")
        {
            fill = groupFill;
        }

        (XElement? line, Rgba8? linePlaceholder) = ShapePainter.LineOf(look.Properties, look.Style, sheet.Theme);
        (XElement? effects, Rgba8? effectPlaceholder) = ShapePainter.EffectsOf(look.Properties, look.Style, sheet.Theme);
        Fill(graphic, fill, fillPlaceholder, sheet, look.FillPart ?? shape.Owner.PartName, size: new Vector2((float)(box.Width / ShapeTransform.EmusPerPoint), (float)(box.Height / ShapeTransform.EmusPerPoint)));
        Line(graphic, line, linePlaceholder, sheet);
        Shadow(graphic, effects, effectPlaceholder, sheet);

        string? presentationClass = shape.PlaceholderElement is null ? null : PresentationClass(look.PlaceholderType, sheet);
        ShapeGeometry geometry = ShapeGeometry.Read(look.Properties) ?? ShapeGeometry.Preset("rect")!;
        string? preset = (string?)look.Properties.Element(A + "prstGeom")?.Attribute("prst");
        bool plainBox = look.Properties.Element(A + "custGeom") is null && preset is null or "rect";
        bool asFrame = presentationClass is not null || (plainBox && shape is AutoShape { IsTextBox: true });

        List<XElement> text = frame is null ? [] : TextContent(frame, sheet);
        if (frame is not null)
        {
            BodyProperties(graphic, frame);
        }

        if (asFrame)
        {
            // A frame turns its text with it: a shape flipped upside down shows its text upside down, as a half turn does.
            double rotation = box.Rotation + (box.FlipV ? 180 : 0);
            XElement element = new(DrawNs + "frame");
            if (presentationClass is not null)
            {
                element.Add(new XAttribute(PresentationNs + "style-name", sheet.Styles.Style("presentation", graphic, ParagraphDefaults(frame))));
            }
            else
            {
                element.Add(new XAttribute(DrawNs + "style-name", sheet.Styles.Style("graphic", graphic, ParagraphDefaults(frame))));
            }

            element.Add(new XAttribute(DrawNs + "name", shape.Name), new XAttribute(DrawNs + "id", NewId()));
            Position(element, box, rotation);
            bool empty = text.Count == 0 || (frame is not null && !frame.Paragraphs.Any(p => p.Elements().Any(e => e.Name == A + "r" || e.Name == A + "fld" || e.Name == A + "br"
                || (e.Name == PptxNames.A14 + "m" && e.Descendants().Any(t => t.Name.LocalName == "t" && t.Value.Length > 0)))));
            if (presentationClass is not null)
            {
                element.Add(new XAttribute(PresentationNs + "class", presentationClass));
                element.Add(new XAttribute(PresentationNs + "placeholder", empty && !sheet.IsMaster ? "true" : "false"));
                if (empty && !sheet.IsMaster)
                {
                    text = [];
                }
            }

            element.Add(new XElement(DrawNs + "text-box", text), Titles(shape));
            return element;
        }

        // A custom shape: a vertical flip is a half turn and a mirror across, so that the text turns as DrawingML turns it.
        double turn = box.Rotation;
        bool mirror = box.FlipH;
        if (box.FlipV)
        {
            turn += 180;
            mirror = !mirror;
        }

        XElement? avList = look.Properties.Element(A + "prstGeom")?.Element(A + "avLst");
        (string path, string viewBox, string? areas) = EnhancedPath(geometry, avList, box.Width / ShapeTransform.EmusPerPoint, box.Height / ShapeTransform.EmusPerPoint, mirror);
        XElement custom = new(DrawNs + "custom-shape",
            new XAttribute(DrawNs + "style-name", sheet.Styles.Style("graphic", graphic, ParagraphDefaults(frame))),
            new XAttribute(DrawNs + "name", shape.Name),
            new XAttribute(DrawNs + "id", NewId()));
        Position(custom, box, turn);
        custom.Add(Titles(shape), text);
        XElement enhanced = new(DrawNs + "enhanced-geometry",
            new XAttribute(SvgNs + "viewBox", viewBox),
            new XAttribute(DrawNs + "type", preset is null ? "non-primitive" : "ooxml-" + preset),
            new XAttribute(DrawNs + "enhanced-path", path));
        if (areas is not null)
        {
            enhanced.Add(new XAttribute(DrawNs + "text-areas", areas));
        }

        custom.Add(enhanced);
        return custom;
    }

    /// <summary>The presentation:class of a placeholder type, as the page it is on allows it.</summary>
    private static string? PresentationClass(string? type, Sheet sheet)
    {
        bool slide = sheet.Page is Slide;
        return type switch
        {
            "title" or "ctrTitle" => "title",
            "subTitle" => "subtitle",
            "body" when sheet.Page is NotesSlide or NotesMaster => "notes",
            "body" or "obj" => "outline",
            "pic" => "graphic",
            "chart" => "chart",
            "tbl" => "table",
            "dgm" => "orgchart",
            "media" or "clipArt" => "object",

            // On a slide the date, footer, number and header are text of their own; on a master page they are templates.
            "dt" => slide || sheet.Page is NotesSlide ? null : "date-time",
            "ftr" => slide || sheet.Page is NotesSlide ? null : "footer",
            "sldNum" => slide || sheet.Page is NotesSlide ? null : "page-number",
            "hdr" => slide || sheet.Page is NotesSlide ? null : "header",
            _ => "outline",
        };
    }

    /// <summary>The text frame of a shape, with the master's text style its placeholder type starts from.</summary>
    private TextFrame Frame(ShapeLook look, Sheet sheet) =>
        new(look, MasterTextStyle(look, sheet.Page), deck.Main.Root.Element(P + "defaultTextStyle"), sheet.Theme, slideFonts, sheet.Fields);

    /// <summary>The master text style a placeholder's text starts from: the title, body or other style, as the renderer takes it.</summary>
    private static XElement? MasterTextStyle(ShapeLook look, SlideBase page)
    {
        SlideBase? master = page switch
        {
            Slide slide => slide.Layout?.Master,
            SlideLayout layout => layout.Master,
            SlideMaster own => own,
            NotesSlide notes => notes.Master,
            NotesMaster notesMaster => notesMaster,
            _ => null,
        };
        XElement? root = master?.Xml.Root;
        if (root is null || look.PlaceholderType is null)
        {
            return null;
        }

        if (root.Name == P + "notesMaster")
        {
            return root.Element(P + "notesStyle");
        }

        XElement? styles = root.Element(P + "txStyles");
        return look.PlaceholderType switch
        {
            "title" or "ctrTitle" => styles?.Element(P + "titleStyle"),
            "body" or "subTitle" or "obj" or "chart" or "tbl" or "clipArt" or "dgm" or "media" or "pic" => styles?.Element(P + "bodyStyle"),
            _ => styles?.Element(P + "otherStyle"),
        };
    }

    /// <summary>
    /// A geometry laid out at a size in points as an enhanced path in hundredths of a point: its view box, its path (each of
    /// DrawingML's paths a subpath set of its own, unfilled or unstroked as it says) and its text area.
    /// </summary>
    private static (string Path, string ViewBox, string? Areas) EnhancedPath(ShapeGeometry geometry, XElement? adjusts, double width, double height, bool mirror)
    {
        GeometryLayout layout = geometry.Layout((float)Math.Max(width, 0.01), (float)Math.Max(height, 0.01), adjusts);
        double w = Math.Max(1, Math.Round(width * 100)), h = Math.Max(1, Math.Round(height * 100));
        double sx = w / Math.Max(width, 0.01), sy = h / Math.Max(height, 0.01);
        StringBuilder path = new();
        foreach (GeometryPath sub in layout.Paths)
        {
            ReadOnlySpan<PathVerb> verbs = sub.Path.Verbs;
            ReadOnlySpan<Vector2> points = sub.Path.Points;
            int at = 0;
            bool any = false;
            foreach (PathVerb verb in verbs)
            {
                switch (verb)
                {
                    case PathVerb.Move:
                        Command('M', points.Slice(at, 1), path);
                        at += 1;
                        break;
                    case PathVerb.Line:
                        Command('L', points.Slice(at, 1), path);
                        at += 1;
                        break;
                    case PathVerb.Quad:
                        Command('Q', points.Slice(at, 2), path);
                        at += 2;
                        break;
                    case PathVerb.Cubic:
                        Command('C', points.Slice(at, 3), path);
                        at += 3;
                        break;
                    case PathVerb.Close:
                        path.Append("Z ");
                        break;
                }

                any = true;
            }

            if (!any)
            {
                continue;
            }

            if (sub.Fill == PathFill.None)
            {
                path.Append("F ");
            }

            if (!sub.Stroke)
            {
                path.Append("S ");
            }

            path.Append("N ");
        }

        RectF text = layout.TextRect;
        double left = text.X * sx, right = (text.X + text.Width) * sx;
        if (mirror)
        {
            (left, right) = (w - right, w - left);
        }

        string areas = $"{Number(left, 0)} {Number(text.Y * sy, 0)} {Number(right, 0)} {Number((text.Y + text.Height) * sy, 0)}";
        return (path.ToString().TrimEnd(), $"0 0 {Number(w, 0)} {Number(h, 0)}", areas);

        void Command(char letter, ReadOnlySpan<Vector2> span, StringBuilder into)
        {
            into.Append(letter);
            foreach (Vector2 point in span)
            {
                double x = point.X * sx, y = point.Y * sy;
                if (mirror)
                {
                    x = w - x;
                }

                into.Append(' ').Append(Number(x, 0)).Append(' ').Append(Number(y, 0));
            }

            into.Append(' ');
        }
    }

    /// <summary>
    /// A picture (<c>p:pic</c>) as draw:frame with draw:image: cropped by fo:clip, mirrored as it is flipped, with its outline
    /// and shadow. A picture in a shape other than a rectangle is that shape filled with the picture.
    /// </summary>
    private XElement? Picture(PictureShape picture, Sheet sheet, Placement place)
    {
        ShapeLook look = ShapeLook.Of(picture);
        if (ReadBox(look.Properties.Element(A + "xfrm")) is not { } own)
        {
            return null;
        }

        XElement? blipFill = picture.Element.Element(P + "blipFill");
        XElement? blip = blipFill?.Element(A + "blip");
        if (blip?.Elements().Any(e => e.Name.LocalName is not ("alphaModFix" or "grayscl" or "lum" or "extLst")) == true
            || blipFill?.Element(A + "tile") is not null)
        {
            // Colour changes ODF has no form for (duotone, recolouring, two-level and the rest), and tiled pictures: the
            // picture as Egap draws it.
            return Rendered(picture, sheet, place, own);
        }

        Box box = place.Map(own);
        string? id = (string?)blip?.Attribute(R + "embed");
        PackagePart? part = id is null ? null : deck.Package.Target(picture.Owner.PartName, id);
        string? href = Media(part);
        if (href is null)
        {
            return null;
        }

        XElement graphic = new(StyleNs + "graphic-properties", new XAttribute(DrawNs + "fill", "none"));
        (XElement? line, Rgba8? linePlaceholder) = ShapePainter.LineOf(look.Properties, look.Style, sheet.Theme);
        (XElement? effects, Rgba8? effectPlaceholder) = ShapePainter.EffectsOf(look.Properties, look.Style, sheet.Theme);
        Line(graphic, line, linePlaceholder, sheet);
        Shadow(graphic, effects, effectPlaceholder, sheet);

        string? preset = (string?)look.Properties.Element(A + "prstGeom")?.Attribute("prst");
        if ((preset is not null and not "rect") || look.Properties.Element(A + "custGeom") is not null)
        {
            // A picture fill holds the whole picture as it is: one that is cropped or adjusted is drawn as Egap shows it.
            if (IsCroppedOrAdjusted(blipFill!, blip!))
            {
                return Rendered(picture, sheet, place, own);
            }

            // A picture cut to a shape: the shape, filled with the picture stretched over it.
            graphic.SetAttributeValue(DrawNs + "fill", "bitmap");
            graphic.SetAttributeValue(DrawNs + "fill-image-name", named.Add(FillImage(href), "Bitmap"));
            graphic.SetAttributeValue(StyleNs + "repeat", "stretch");
            ShapeGeometry geometry = ShapeGeometry.Read(look.Properties) ?? ShapeGeometry.Preset("rect")!;
            double turn = box.Rotation + (box.FlipV ? 180 : 0);
            bool mirror = box.FlipH ^ box.FlipV;
            (string path, string viewBox, _) = EnhancedPath(geometry, look.Properties.Element(A + "prstGeom")?.Element(A + "avLst"), box.Width / ShapeTransform.EmusPerPoint, box.Height / ShapeTransform.EmusPerPoint, mirror);
            XElement custom = new(DrawNs + "custom-shape",
                new XAttribute(DrawNs + "style-name", sheet.Styles.Style("graphic", graphic)),
                new XAttribute(DrawNs + "name", picture.Name),
                new XAttribute(DrawNs + "id", NewId()));
            Position(custom, box, turn);
            custom.Add(Titles(picture), new XElement(DrawNs + "enhanced-geometry",
                new XAttribute(SvgNs + "viewBox", viewBox), new XAttribute(DrawNs + "type", "non-primitive"), new XAttribute(DrawNs + "enhanced-path", path)));
            return custom;
        }

        if (blipFill?.Element(A + "srcRect") is { } crop && part is not null && Clip(crop, part) is { } clip)
        {
            graphic.Add(new XAttribute(FoNs + "clip", clip));
        }

        if (box.FlipH || box.FlipV)
        {
            graphic.Add(new XAttribute(StyleNs + "mirror", (box.FlipH, box.FlipV) switch
            {
                (true, true) => "horizontal vertical",
                (true, false) => "horizontal",
                _ => "vertical",
            }));
        }

        ImageAdjustments(graphic, blip!);
        XElement frame = new(DrawNs + "frame",
            new XAttribute(DrawNs + "style-name", sheet.Styles.Style("graphic", graphic)),
            new XAttribute(DrawNs + "name", picture.Name),
            new XAttribute(DrawNs + "id", NewId()));
        Position(frame, box, box.Rotation);
        frame.Add(new XElement(DrawNs + "image",
            new XAttribute(XLinkNs + "href", href), new XAttribute(XLinkNs + "type", "simple"), new XAttribute(XLinkNs + "show", "embed"), new XAttribute(XLinkNs + "actuate", "onLoad"),
            new XElement(TextNs + "p")), Titles(picture));
        return frame;
    }

    /// <summary>Whether a picture is cropped (<c>a:srcRect</c>), transparent, grey or brightened.</summary>
    private static bool IsCroppedOrAdjusted(XElement blipFill, XElement blip)
    {
        static bool Set(XElement? element, string attribute, double unchanged = 0) =>
            DrawingNs.Percent((string?)element?.Attribute(attribute)) is double value && value != unchanged;

        XElement? crop = blipFill.Element(A + "srcRect");
        XElement? lum = blip.Element(A + "lum");
        return Set(crop, "l") || Set(crop, "t") || Set(crop, "r") || Set(crop, "b")
            || Set(blip.Element(A + "alphaModFix"), "amt", 100000) || blip.Element(A + "grayscl") is not null || Set(lum, "bright") || Set(lum, "contrast");
    }

    /// <summary>A picture's crop (<c>a:srcRect</c>, thousandths of a percent) as fo:clip: rect(top, right, bottom, left) on the picture at its own size.</summary>
    private string? Clip(XElement crop, PackagePart picture)
    {
        (double width, double height) = OdfUnits.NaturalSize(new ImageData(picture.CurrentData, picture.ContentType), naturalSizes);
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        double Side(string name) => (DrawingNs.Percent((string?)crop.Attribute(name)) ?? 0) / 100000;
        double l = Side("l"), t = Side("t"), r = Side("r"), b = Side("b");
        if (l == 0 && t == 0 && r == 0 && b == 0)
        {
            return null;
        }

        return $"rect({Pt(t * height)}, {Pt(r * width)}, {Pt(b * height)}, {Pt(l * width)})";
    }

    /// <summary>A picture's colour changes: transparency, grey scale, brightness and contrast.</summary>
    private static void ImageAdjustments(XElement graphic, XElement blip)
    {
        if (blip.Element(A + "alphaModFix") is { } alpha && DrawingNs.Percent((string?)alpha.Attribute("amt")) is double amount && amount < 100000)
        {
            graphic.Add(new XAttribute(DrawNs + "image-opacity", Percent(amount / 100000)));
        }

        if (blip.Element(A + "grayscl") is not null)
        {
            graphic.Add(new XAttribute(DrawNs + "color-mode", "greyscale"));
        }

        if (blip.Element(A + "lum") is { } lum)
        {
            if (DrawingNs.Percent((string?)lum.Attribute("bright")) is double bright && bright != 0)
            {
                graphic.Add(new XAttribute(DrawNs + "luminance", Number(bright / 1000, 1) + "%"));
            }

            if (DrawingNs.Percent((string?)lum.Attribute("contrast")) is double contrast && contrast != 0)
            {
                graphic.Add(new XAttribute(DrawNs + "contrast", Number(contrast / 1000, 1) + "%"));
            }
        }
    }

    /// <summary>A graphic frame: a table, a chart, or anything else as a picture of itself.</summary>
    private XElement? GraphicFrame(GraphicFrame frame, Sheet sheet, Placement place)
    {
        if (ReadBox(frame.Element.Element(P + "xfrm")) is not { } own)
        {
            return null;
        }

        return frame.Kind switch
        {
            GraphicFrameKind.Table when frame.Table is { } table => Table(frame, table, sheet, place.Map(own)),
            GraphicFrameKind.Chart => ChartFrame(frame, sheet, place, own) ?? Rendered(frame, sheet, place, own),
            _ => Rendered(frame, sheet, place, own),
        };
    }

    /// <summary>
    /// A shape ODF has no form for (WordArt bent along a path, ink, an embedded object, a chart that cannot be read) as a
    /// picture of itself drawn by Egap's renderer, with its alternative text.
    /// </summary>
    private XElement? Rendered(SlideShape shape, Sheet sheet, Placement place, Box? own)
    {
        if (own is not { } ownBox || ownBox.Width <= 0 || ownBox.Height <= 0)
        {
            return null;
        }

        // The picture covers the shape as it turns: its box turned, and the bounds of that.
        double turn = ownBox.Rotation * Math.PI / 180;
        double cos = Math.Abs(Math.Cos(turn)), sin = Math.Abs(Math.Sin(turn));
        double boundsWidth = (ownBox.Width * cos) + (ownBox.Height * sin), boundsHeight = (ownBox.Width * sin) + (ownBox.Height * cos);
        Box bounds = new(ownBox.CenterX - (boundsWidth / 2), ownBox.CenterY - (boundsHeight / 2), boundsWidth, boundsHeight, 0, false, false);
        Box box = place.Map(bounds);
        byte[]? png = SlideRenderer.RenderAlone(shape, bounds.X, bounds.Y, bounds.Width, bounds.Height, 2);
        if (png is null)
        {
            return null;
        }

        string href = AddPicture(png, ".png", "image/png");
        XElement frame = new(DrawNs + "frame",
            new XAttribute(DrawNs + "style-name", sheet.Styles.Style("graphic", new XElement(StyleNs + "graphic-properties",
                new XAttribute(DrawNs + "fill", "none"), new XAttribute(DrawNs + "stroke", "none")))),
            new XAttribute(DrawNs + "name", shape.Name),
            new XAttribute(DrawNs + "id", NewId()));
        Position(frame, box, box.Rotation);
        frame.Add(new XElement(DrawNs + "image",
            new XAttribute(XLinkNs + "href", href), new XAttribute(XLinkNs + "type", "simple"), new XAttribute(XLinkNs + "show", "embed"), new XAttribute(XLinkNs + "actuate", "onLoad"),
            FallbackText(shape)), Titles(shape));
        return frame;
    }

    /// <summary>The text of a shape drawn as a picture, as plain paragraphs under its image: one text:p per paragraph, line breaks kept.</summary>
    private static IEnumerable<XElement> FallbackText(SlideShape shape)
    {
        if (shape is not AutoShape { TextBody: { } body } || body.Text.Length == 0)
        {
            yield break;
        }

        foreach (string line in body.Text.Split('\r'))
        {
            XElement paragraph = new(TextNs + "p");
            Characters(paragraph, line);
            KeepLastSpace(paragraph);
            yield return paragraph;
        }
    }
}
