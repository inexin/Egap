using System.Globalization;
using System.Xml.Linq;

using Egami.Pixels;

using Egap.Documents.Charts;
using Egap.Documents.DrawingML;

namespace Egap.Documents.Docx;

/// <summary>Drawings: DrawingML pictures and shapes, VML pictures and text boxes, OLE objects, and islands for the rest.</summary>
internal sealed partial class DocxReader
{
    private const string PictureUri = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private const string ShapeUri = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
    private const string GroupUri = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";
    private const string ChartUri = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private const string DiagramUri = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    private const string InkUri = "http://schemas.microsoft.com/office/drawing/2010/ink";

    private void ReadDrawing(XElement drawing, NodeCollection<Inline> inlines, InlineState state)
    {
        XElement? frame = drawing.Element(Ns.Wp + "inline") ?? drawing.Element(Ns.Wp + "anchor");
        if (frame is null)
        {
            AddIsland(IslandKind.Other, drawing, 0, 0, null);
            return;
        }

        XElement? extent = frame.Element(Ns.Wp + "extent");
        double width = Size(extent, "cx");
        double height = Size(extent, "cy");
        FloatingPlacement? floating = frame.Name.LocalName == "anchor" ? ReadAnchor(frame) : null;
        XElement? docPr = frame.Element(Ns.Wp + "docPr");
        XElement? graphicData = frame.Element(Ns.A + "graphic")?.Element(Ns.A + "graphicData");
        string uri = (string?)graphicData?.Attribute("uri") ?? "";

        switch (uri)
        {
            case PictureUri when graphicData!.Element(Ns.Pic + "pic") is { } pic:
                {
                    XElement? blipFill = pic.Element(Ns.Pic + "blipFill");
                    XElement? blip = blipFill?.Element(Ns.A + "blip");
                    Picture picture = Add(inlines, NewPicture(blip, width, height), state, drawing);
                    picture.Title = (string?)docPr?.Attribute("title");
                    picture.Description = (string?)docPr?.Attribute("descr");
                    picture.Floating = floating;
                    if (blipFill?.Element(Ns.A + "srcRect") is { } crop)
                    {
                        picture.Crop = (Fraction(crop, "l"), Fraction(crop, "t"), Fraction(crop, "r"), Fraction(crop, "b"));
                    }

                    DocxExtension.Of(picture).Snapshot = PictureState.Of(picture);

                    break;
                }

            case ShapeUri when graphicData!.Element(Ns.Wps + "wsp") is { } wsp:
                {
                    XElement? spPr = wsp.Element(Ns.Wps + "spPr");
                    Shape shape = Add(inlines, new Shape(document, ShapeKindOf(spPr), width, height), state, drawing);
                    shape.Title = (string?)docPr?.Attribute("title");
                    shape.Description = (string?)docPr?.Attribute("descr");
                    shape.Floating = floating;
                    ReadShapeProperties(spPr, shape);
                    if (wsp.Element(Ns.Wps + "txbx")?.Element(Ns.W + "txbxContent") is { } content)
                    {
                        ReadTextBox(content, shape);
                    }

                    ReadBodyProperties(wsp.Element(Ns.Wps + "bodyPr"), shape);
                    KeepImages(drawing, shape);

                    DocxExtension.Of(shape).Snapshot = ShapeState.Of(shape);

                    break;
                }

            default:
                {
                    IslandKind kind = uri switch
                    {
                        GroupUri => IslandKind.ShapeGroup,
                        ChartUri or ChartNs.ExtendedUri => IslandKind.Chart,
                        DiagramUri => IslandKind.SmartArt,
                        InkUri => IslandKind.Ink,
                        _ => IslandKind.Other,
                    };
                    (XElement? diagram, Dictionary<string, ImageData>? images, string text) = kind == IslandKind.SmartArt ? ReadDiagram(drawing) : (null, null, "");
                    Island island = AddIsland(kind, drawing, width, height, floating, text);
                    if (kind == IslandKind.ShapeGroup)
                    {
                        KeepImages(drawing, island);
                    }
                    else if (diagram is not null)
                    {
                        DocxDrawings.KeepDiagram(island, diagram, images);
                    }

                    break;
                }
        }

        Island AddIsland(IslandKind kind, XElement element, double w, double h, FloatingPlacement? placement, string text = "")
        {
            return Add(inlines, new Island(document, kind, DocxExtension.Format, element.ToString(SaveOptions.DisableFormatting))
            {
                Width = w,
                Height = h,
                Floating = placement,
                Text = text.Length > 0 ? text : IslandText(element),
                ChartPart = kind == IslandKind.Chart ? ChartPartOf(element) : null,
                Fallback = kind == IslandKind.Chart ? ChartPicture(element) : null,
            }, state, element);
        }
    }

    /// <summary>Keeps the pictures a shape's or group's blips name (picture fills, pictures in groups) for the shape engine.</summary>
    private void KeepImages(XElement drawing, Node node)
    {
        foreach (XElement blip in drawing.Descendants(Ns.A + "blip"))
        {
            if ((string?)blip.Attribute(Ns.R + "embed") is { } id && ImageOf(id) is { } image)
            {
                DocxDrawings.KeepImage(node, id, image);
            }
        }
    }

    private OpcPart? ChartPartOf(XElement drawing)
    {
        string? id = (string?)(drawing.Descendants(ChartNs.C + "chart").FirstOrDefault() ?? drawing.Descendants(ChartNs.Cx + "chart").FirstOrDefault())?.Attribute(Ns.R + "id");
        OpcRelationship? relationship = id is null ? null : currentPart.GetRelationship(id);
        return relationship is { External: false } ? package.GetPart(relationship.TargetName) : null;
    }

    /// <summary>The picture saved with a chart of a newer kind, in the other branch of its markup compatibility choice; for a chart that does not draw.</summary>
    private ImageData? ChartPicture(XElement drawing)
    {
        XElement? other = drawing.Ancestors(MarkupCompatibility.Mc + "AlternateContent").FirstOrDefault()?.Element(MarkupCompatibility.Mc + "Fallback");
        return (string?)other?.Descendants(Ns.A + "blip").FirstOrDefault()?.Attribute(Ns.R + "embed") is { } embed ? ImageOf(embed) : null;
    }

    /// <summary>The text an island holds: its Word text (text boxes in groups), else its DrawingML text (charts, diagrams).</summary>
    private static string IslandText(XElement element)
    {
        string text = string.Concat(element.Descendants(Ns.W + "t").Select(t => t.Value));
        return text.Length > 0 ? text : string.Concat(element.Descendants(Ns.A + "t").Select(t => t.Value));
    }

    private Picture NewPicture(XElement? blip, double width, double height)
    {
        ImageData image = new(ReadOnlyMemory<byte>.Empty, "application/octet-stream");
        string? link = null;
        if ((string?)blip?.Attribute(Ns.R + "embed") is { } embed && ImageOf(embed) is { } data)
        {
            image = data;
        }
        else if ((string?)blip?.Attribute(Ns.R + "link") is { } linkId && currentPart.GetRelationship(linkId) is { } relationship)
        {
            link = relationship.Target;
        }

        // An SVG picture as Word writes it: the SVG in an extension, the blip itself its raster stand-in.
        ImageData? fallback = null;
        if (blip?.Element(Ns.A + "extLst")?.Elements(Ns.A + "ext").Select(e => e.Element(Ns.Asvg + "svgBlip")).FirstOrDefault(e => e is not null) is { } svgBlip
            && (string?)svgBlip.Attribute(Ns.R + "embed") is { } svgEmbed && ImageOf(svgEmbed) is { } svg && image.Bytes.Length > 0)
        {
            fallback = image;
            image = svg;
        }
        else if (blip?.Element(Ns.A + "extLst")?.Elements(Ns.A + "ext").Select(e => e.Element(Ns.EgapPdf + "pdfBlip")).FirstOrDefault(e => e is not null) is { } pdfBlip
            && (string?)pdfBlip.Attribute(Ns.R + "embed") is { } pdfEmbed && PdfOf(pdfEmbed, (string?)pdfBlip.Attribute("type")) is { } pdf)
        {
            // A PDF picture Egap wrote: the PDF in Egap's extension, the blip its PNG.
            fallback = image.Bytes.Length > 0 ? image : null;
            image = pdf;
        }

        return new Picture(document, image, width, height) { SourceUrl = link, Fallback = fallback };
    }

    private ImageData? ImageOf(string relationshipId)
    {
        if (currentPart.GetRelationship(relationshipId) is not { External: false } relationship || package.GetPart(relationship.TargetName) is not { } part)
        {
            return null;
        }

        if (Layout.PictureDrawers.StartsAsPdf(part.Data) && Layout.PictureDrawers.PdfFromBytes(part.Data) is { } pdf)
        {
            // A blip that is a PDF file: a PDF picture of its first page.
            return pdf;
        }

        string type = part.ContentType;
        if (!type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            type = ImageData.GuessContentType(part.Data);
        }

        return new ImageData(part.Data, type);
    }

    /// <summary>
    /// The PDF picture a relationship leads to, showing the page and box <paramref name="type"/> names when the file has that
    /// page, else its first; null when the part is not a PDF.
    /// </summary>
    private ImageData? PdfOf(string relationshipId, string? type)
    {
        if (currentPart.GetRelationship(relationshipId) is not { External: false } relationship || package.GetPart(relationship.TargetName) is not { } part
            || Layout.PictureDrawers.PdfFromBytes(part.Data) is not { } first)
        {
            return null;
        }

        if (type is not null && Layout.PictureDrawers.IsPdf(type))
        {
            ImageData named = new(part.Data, type);
            if (Layout.PictureDrawers.PdfPageSize(named) is not null)
            {
                return named;
            }
        }

        return first;
    }

    private void ReadTextBox(XElement content, Shape shape)
    {
        TextBoxStory story = shape.AddTextBox();
        DocxExtension.Of(story).Original = content;
        DocxExtension.Of(story).PartName = currentPart.Name;
        List<Inline> outerMarks = [.. pendingMarks];
        pendingMarks.Clear();
        Paragraph? outerLast = lastParagraph;
        lastParagraph = null;
        XElement? outerRunProperties = runProperties;
        runProperties = null;
        noteDepth++;
        try
        {
            ReadBlocks(content, story.Blocks);
            FlushMarksToLast();
        }
        finally
        {
            noteDepth--;
            runProperties = outerRunProperties;
            pendingMarks.Clear();
            pendingMarks.AddRange(outerMarks);
            lastParagraph = outerLast;
        }
    }

    private static ShapeKind ShapeKindOf(XElement? spPr)
    {
        return (string?)spPr?.Element(Ns.A + "prstGeom")?.Attribute("prst") switch
        {
            "rect" => ShapeKind.Rectangle,
            "roundRect" => ShapeKind.RoundedRectangle,
            "ellipse" => ShapeKind.Ellipse,
            "line" or "straightConnector1" => ShapeKind.Line,
            "triangle" => ShapeKind.Triangle,
            "rightArrow" => ShapeKind.RightArrow,
            null when spPr?.Element(Ns.A + "custGeom") is null => ShapeKind.Rectangle,
            _ => ShapeKind.Other,
        };
    }

    private static void ReadShapeProperties(XElement? spPr, Shape shape)
    {
        if (spPr is null)
        {
            return;
        }

        if (spPr.Element(Ns.A + "xfrm") is { } xfrm && DocxUnits.Int((string?)xfrm.Attribute("rot")) is int rotation)
        {
            shape.Rotation = rotation / 60000.0;
        }

        if (spPr.Element(Ns.A + "solidFill") is { } fill && DrawingColor(fill) is { } fillColor)
        {
            shape.Fill = fillColor;
        }

        ReadEffects(spPr, shape);

        if (spPr.Element(Ns.A + "ln") is { } line)
        {
            if (line.Element(Ns.A + "noFill") is not null)
            {
                shape.Outline = null;
            }
            else
            {
                double lineWidth = Math.Clamp((DocxUnits.Int((string?)line.Attribute("w")) ?? 9525) * DocxUnits.Emu, 0.25, 12);
                DocumentColor color = line.Element(Ns.A + "solidFill") is { } lineFill && DrawingColor(lineFill) is { } c ? c : DocumentColor.Auto;
                shape.Outline = new Border(BorderStyle.Single, lineWidth, color, 0, false, false);
            }
        }
    }

    /// <summary>
    /// A text box's insets (lIns, tIns, rIns, bIns) where the file gives any, where its text sits (anchor), and whether it
    /// resizes to fit its text (spAutoFit).
    /// </summary>
    private static void ReadBodyProperties(XElement? bodyPr, Shape shape)
    {
        if (bodyPr is null || shape.TextBox is null)
        {
            return;
        }

        double? Inset(string name) => DocxUnits.Int((string?)bodyPr.Attribute(name)) is int emu ? Math.Max(0, emu * DocxUnits.Emu) : null;
        (double? left, double? top, double? right, double? bottom) = (Inset("lIns"), Inset("tIns"), Inset("rIns"), Inset("bIns"));
        if (left is not null || top is not null || right is not null || bottom is not null)
        {
            shape.TextInsets = (left ?? 7.2, top ?? 3.6, right ?? 7.2, bottom ?? 3.6);
        }

        shape.TextVerticalAlignment = (string?)bodyPr.Attribute("anchor") switch
        {
            "ctr" => VerticalAlignment.Center,
            "b" => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Top,
        };
        if (bodyPr.Element(Ns.A + "spAutoFit") is not null)
        {
            shape.FitToText = true;
        }
    }

    /// <summary>A rounded rectangle's corner radius from its adj guide (a share of the shorter side, in 100 000ths), and an outer shadow.</summary>
    private static void ReadEffects(XElement spPr, Shape shape)
    {
        if (shape.Kind == ShapeKind.RoundedRectangle && spPr.Element(Ns.A + "prstGeom")?.Element(Ns.A + "avLst")?.Elements(Ns.A + "gd")
            .FirstOrDefault(g => (string?)g.Attribute("name") == "adj") is { } adjust
            && ((string?)adjust.Attribute("fmla"))?.Split(' ') is ["val", var number] && int.TryParse(number, out int adj))
        {
            shape.CornerRadius = Math.Clamp(adj, 0, 50000) / 100000.0 * Math.Min(shape.Width, shape.Height);
        }

        if (spPr.Element(Ns.A + "effectLst")?.Element(Ns.A + "outerShdw") is { } shadow)
        {
            double distance = (DocxUnits.Int((string?)shadow.Attribute("dist")) ?? 0) * DocxUnits.Emu;
            double angle = (DocxUnits.Int((string?)shadow.Attribute("dir")) ?? 0) / 60000.0 * Math.PI / 180;
            XElement? color = shadow.Elements().FirstOrDefault();
            double opacity = color?.Element(Ns.A + "alpha") is { } alpha && DrawingNs.Percent((string?)alpha.Attribute("val")) is double value ? Math.Clamp(value / 100000.0, 0, 1) : 1;
            shape.Shadow = new BoxShadow(distance * Math.Cos(angle), distance * Math.Sin(angle), (DocxUnits.Int((string?)shadow.Attribute("blurRad")) ?? 0) * DocxUnits.Emu)
            {
                Color = DrawingColor(shadow) ?? DocumentColor.FromRgb(new Rgba8(0, 0, 0, 255)),
                Opacity = opacity,
            };
        }
    }

    private static DocumentColor? DrawingColor(XElement fill)
    {
        XElement? color = fill.Elements().FirstOrDefault();
        return color?.Name.LocalName switch
        {
            "srgbClr" when DocxProperties.ParseHex((string?)color.Attribute("val")) is Rgba8 rgb => DocumentColor.FromRgb(rgb),
            "schemeClr" when DocxProperties.ThemeColorOf(SchemeName((string?)color.Attribute("val"))) is { } theme => ThemeColorWith(color, theme),
            _ => null,
        };

        // lumMod and lumOff as a tint and a shade: l(1 - shade)(1 - tint) + tint.
        static DocumentColor ThemeColorWith(XElement color, ThemeColor theme)
        {
            double? mod = Share(color.Element(Ns.A + "lumMod")), off = Share(color.Element(Ns.A + "lumOff"));
            double tint = Math.Clamp(off ?? 0, 0, 1);
            double shade = mod is double m && tint < 1 ? Math.Clamp(Math.Round(1 - (m / (1 - tint)), 5), 0, 1) : 0;
            return DocumentColor.FromTheme(theme, tint, shade, default);
        }

        static double? Share(XElement? change) => DrawingNs.Percent((string?)change?.Attribute("val")) is double value ? value / 100000.0 : null;

        static string SchemeName(string? value)
        {
            return value switch
            {
                "tx1" => "text1",
                "tx2" => "text2",
                "bg1" => "background1",
                "bg2" => "background2",
                "hlink" => "hyperlink",
                "folHlink" => "followedHyperlink",
                _ => value ?? "",
            };
        }
    }

    private static FloatingPlacement ReadAnchor(XElement anchor)
    {
        XElement? positionH = Position(anchor, Ns.Wp + "positionH");
        XElement? positionV = Position(anchor, Ns.Wp + "positionV");
        (WrapMode wrap, WrapSide side, IReadOnlyList<(double X, double Y)>? polygon) = ReadWrap(anchor);
        return new FloatingPlacement
        {
            HorizontalAnchor = (string?)positionH?.Attribute("relativeFrom") switch
            {
                "page" => HorizontalAnchor.Page,
                "margin" => HorizontalAnchor.Margin,
                "character" => HorizontalAnchor.Character,
                "leftMargin" => HorizontalAnchor.LeftMargin,
                "rightMargin" => HorizontalAnchor.RightMargin,
                "insideMargin" => HorizontalAnchor.InsideMargin,
                "outsideMargin" => HorizontalAnchor.OutsideMargin,
                _ => HorizontalAnchor.Column,
            },
            HorizontalAlignment = Alignment(positionH?.Element(Ns.Wp + "align")?.Value),
            HorizontalOffset = Offset(positionH),
            VerticalAnchor = (string?)positionV?.Attribute("relativeFrom") switch
            {
                "page" => VerticalAnchor.Page,
                "margin" => VerticalAnchor.Margin,
                "line" => VerticalAnchor.Line,
                "topMargin" => VerticalAnchor.TopMargin,
                "bottomMargin" => VerticalAnchor.BottomMargin,
                "insideMargin" => VerticalAnchor.InsideMargin,
                "outsideMargin" => VerticalAnchor.OutsideMargin,
                _ => VerticalAnchor.Paragraph,
            },
            VerticalAlignment = Alignment(positionV?.Element(Ns.Wp + "align")?.Value),
            VerticalOffset = Offset(positionV),
            Wrap = wrap,
            WrapSide = side,
            WrapPolygon = polygon,
            DistanceTop = Distance(anchor, "distT"),
            DistanceBottom = Distance(anchor, "distB"),
            DistanceLeft = Distance(anchor, "distL"),
            DistanceRight = Distance(anchor, "distR"),
            ZOrder = long.TryParse((string?)anchor.Attribute("relativeHeight"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long z) ? z : 0,
            AllowOverlap = (string?)anchor.Attribute("allowOverlap") is not ("0" or "false"),
            LayoutInCell = (string?)anchor.Attribute("layoutInCell") is not ("0" or "false"),
            Locked = (string?)anchor.Attribute("locked") is "1" or "true",
        };

        static FloatingAlignment Alignment(string? value)
        {
            return value?.Trim() switch
            {
                "left" or "top" => FloatingAlignment.Start,
                "center" => FloatingAlignment.Center,
                "right" or "bottom" => FloatingAlignment.End,
                "inside" => FloatingAlignment.Inside,
                "outside" => FloatingAlignment.Outside,
                _ => FloatingAlignment.None,
            };
        }

        static double Offset(XElement? position)
        {
            return position?.Element(Ns.Wp + "posOffset") is { } offset && long.TryParse(offset.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long emu)
                ? Math.Clamp(emu * DocxUnits.Emu, -1e6, 1e6) : 0;
        }

        static double Distance(XElement element, string name)
        {
            return long.TryParse((string?)element.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long emu) ? Math.Clamp(emu * DocxUnits.Emu, 0, 1e5) : 0;
        }
    }

    /// <summary>
    /// An anchor's position, directly or in an <c>mc:AlternateContent</c>: the first branch that gives an offset or an
    /// alignment (Word puts a percentage in its choice and the offset in the fallback), else the first branch's.
    /// </summary>
    private static XElement? Position(XElement anchor, XName name)
    {
        if (anchor.Element(name) is { } direct)
        {
            return direct;
        }

        XElement? first = null;
        foreach (XElement alternate in anchor.Elements(MarkupCompatibility.Mc + "AlternateContent"))
        {
            foreach (XElement candidate in alternate.Elements().Elements(name))
            {
                if (candidate.Element(Ns.Wp + "posOffset") is not null || candidate.Element(Ns.Wp + "align") is not null)
                {
                    return candidate;
                }

                first ??= candidate;
            }
        }

        return first;
    }

    private static (WrapMode Wrap, WrapSide Side, IReadOnlyList<(double X, double Y)>? Polygon) ReadWrap(XElement anchor)
    {
        bool behind = (string?)anchor.Attribute("behindDoc") is "1" or "true";
        foreach (XElement e in anchor.Elements())
        {
            if (e.Name.Namespace != Ns.Wp)
            {
                continue;
            }

            WrapSide side = (string?)e.Attribute("wrapText") switch
            {
                "left" => WrapSide.Left,
                "right" => WrapSide.Right,
                "largest" => WrapSide.Largest,
                _ => WrapSide.Both,
            };
            switch (e.Name.LocalName)
            {
                case "wrapNone":
                    return (behind ? WrapMode.BehindText : WrapMode.InFrontOfText, WrapSide.Both, null);
                case "wrapSquare":
                    return (WrapMode.Square, side, null);
                case "wrapTopAndBottom":
                    return (WrapMode.TopAndBottom, WrapSide.Both, null);
                case "wrapTight" or "wrapThrough":
                    return (e.Name.LocalName == "wrapTight" ? WrapMode.Tight : WrapMode.Through, side, Polygon(e.Element(Ns.Wp + "wrapPolygon")));
            }
        }

        return (WrapMode.Square, WrapSide.Both, null);

        static IReadOnlyList<(double X, double Y)>? Polygon(XElement? polygon)
        {
            if (polygon is null)
            {
                return null;
            }

            // Points are in 21600ths of the drawing's size.
            List<(double X, double Y)> points = [];
            foreach (XElement point in polygon.Elements())
            {
                if (DocxUnits.Int((string?)point.Attribute("x")) is int x && DocxUnits.Int((string?)point.Attribute("y")) is int y)
                {
                    points.Add((x / 21600.0, y / 21600.0));
                }
            }

            return points.Count >= 3 ? points : null;
        }
    }

    /// <summary>VML in w:pict or w:object: a picture, a text box, or an island with the picture the file stores for it.</summary>
    private void ReadVml(XElement element, NodeCollection<Inline> inlines, InlineState state, IslandKind kind)
    {
        XElement? shape = element.Elements().FirstOrDefault(e => e.Name.Namespace == Ns.V && e.Name.LocalName is "shape" or "rect" or "roundrect" or "oval" or "group");
        string? style = (string?)shape?.Attribute("style");
        double width = Math.Max(0, CssLength(style, "width") ?? 0);
        double height = Math.Max(0, CssLength(style, "height") ?? 0);
        XElement? imageData = shape?.Element(Ns.V + "imagedata");
        ImageData? fallback = (string?)imageData?.Attribute(Ns.R + "id") is { } id ? ImageOf(id) : null;

        if (kind == IslandKind.Vml && shape is not null && element.Elements().Count(e => e.Name.Namespace == Ns.V && e.Name.LocalName != "shapetype") == 1)
        {
            if (fallback is not null && shape.Element(Ns.V + "textbox") is null)
            {
                Picture picture = Add(inlines, new Picture(document, fallback, width, height), state, element);
                picture.Floating = VmlPlacement(style, shape);
                picture.Title = (string?)shape.Attribute(Ns.O + "title") ?? (string?)imageData?.Attribute(Ns.O + "title");
                picture.Description = (string?)shape.Attribute("alt");
                DocxExtension.Of(picture).Snapshot = PictureState.Of(picture);
                return;
            }

            if (shape.Element(Ns.V + "textbox")?.Element(Ns.W + "txbxContent") is { } content)
            {
                Shape box = Add(inlines, new Shape(document, shape.Name.LocalName switch
                {
                    "oval" => ShapeKind.Ellipse,
                    "roundrect" => ShapeKind.RoundedRectangle,
                    _ => ShapeKind.Rectangle,
                }, width, height), state, element);
                box.Floating = VmlPlacement(style, shape);
                box.TextVerticalAlignment = (style is null ? null : CssValue(style, "v-text-anchor")) switch
                {
                    "middle" or "middle-center" or "middle-baseline" => VerticalAlignment.Center,
                    "bottom" or "bottom-center" or "bottom-baseline" or "bottom-center-baseline" => VerticalAlignment.Bottom,
                    _ => VerticalAlignment.Top,
                };
                ReadTextBox(content, box);
                DocxExtension.Of(box).Snapshot = ShapeState.Of(box);
                return;
            }
        }

        Add(inlines, new Island(document, kind, DocxExtension.Format, element.ToString(SaveOptions.DisableFormatting))
        {
            Width = width,
            Height = height,
            Fallback = fallback,
            Text = string.Concat(element.Descendants(Ns.W + "t").Select(t => t.Value)),

            // A positioned shape (a watermark's WordArt, a drawing) floats, so it takes no room in its line.
            Floating = shape is null ? null : VmlPlacement(style, shape),
        }, state, element);
    }

    /// <summary>
    /// Where a VML shape floats, from its style (position:absolute with margins and mso-position settings) and its w10:wrap;
    /// null for a shape in the line.
    /// </summary>
    private static FloatingPlacement? VmlPlacement(string? style, XElement shape)
    {
        if (style is null || !string.Equals(CssValue(style, "position"), "absolute", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // An mso-position alignment wins over the margin offset, as in Word.
        bool alignedH = CssValue(style, "mso-position-horizontal") is { } h && h != "absolute";
        bool alignedV = CssValue(style, "mso-position-vertical") is { } v && v != "absolute";
        int z = int.TryParse(CssValue(style, "z-index"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int zIndex) ? zIndex : 0;
        XElement? wrap = shape.Element(Ns.W10 + "wrap");
        WrapMode mode = (string?)wrap?.Attribute("type") switch
        {
            "square" => WrapMode.Square,
            "tight" => WrapMode.Tight,
            "through" => WrapMode.Through,
            "topAndBottom" => WrapMode.TopAndBottom,
            _ => z < 0 ? WrapMode.BehindText : WrapMode.InFrontOfText,
        };
        return new FloatingPlacement
        {
            HorizontalAnchor = CssValue(style, "mso-position-horizontal-relative") switch
            {
                "page" => HorizontalAnchor.Page,
                "margin" => HorizontalAnchor.Margin,
                "char" => HorizontalAnchor.Character,
                "left-margin-area" => HorizontalAnchor.LeftMargin,
                "right-margin-area" => HorizontalAnchor.RightMargin,
                "inner-margin-area" => HorizontalAnchor.InsideMargin,
                "outer-margin-area" => HorizontalAnchor.OutsideMargin,
                _ => HorizontalAnchor.Column,
            },
            HorizontalAlignment = CssValue(style, "mso-position-horizontal") switch
            {
                "left" => FloatingAlignment.Start,
                "center" => FloatingAlignment.Center,
                "right" => FloatingAlignment.End,
                "inside" => FloatingAlignment.Inside,
                "outside" => FloatingAlignment.Outside,
                _ => FloatingAlignment.None,
            },
            HorizontalOffset = alignedH ? 0 : (CssLength(style, "margin-left") ?? 0) + (CssLength(style, "left") ?? 0),
            VerticalAnchor = CssValue(style, "mso-position-vertical-relative") switch
            {
                "page" => VerticalAnchor.Page,
                "margin" => VerticalAnchor.Margin,
                "line" => VerticalAnchor.Line,
                "top-margin-area" => VerticalAnchor.TopMargin,
                "bottom-margin-area" => VerticalAnchor.BottomMargin,
                "inner-margin-area" => VerticalAnchor.InsideMargin,
                "outer-margin-area" => VerticalAnchor.OutsideMargin,
                _ => VerticalAnchor.Paragraph,
            },
            VerticalAlignment = CssValue(style, "mso-position-vertical") switch
            {
                "top" => FloatingAlignment.Start,
                "center" => FloatingAlignment.Center,
                "bottom" => FloatingAlignment.End,
                "inside" => FloatingAlignment.Inside,
                "outside" => FloatingAlignment.Outside,
                _ => FloatingAlignment.None,
            },
            VerticalOffset = alignedV ? 0 : (CssLength(style, "margin-top") ?? 0) + (CssLength(style, "top") ?? 0),
            Wrap = mode,
            ZOrder = Math.Abs((long)z),
        };
    }

    /// <summary>A property's value in a VML style attribute, or null.</summary>
    private static string? CssValue(string style, string property)
    {
        foreach (string declaration in style.Split(';'))
        {
            int colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0 && declaration[..colon].Trim().Equals(property, StringComparison.OrdinalIgnoreCase))
            {
                return declaration[(colon + 1)..].Trim();
            }
        }

        return null;
    }

    /// <summary>A length in a VML style attribute (width:100pt;height:2in), in points.</summary>
    private static double? CssLength(string? style, string property)
    {
        if (style is null || CssValue(style, property) is not { } value)
        {
            return null;
        }

        if (value.EndsWith("px", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(value[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double pixels) && double.IsFinite(pixels))
        {
            return Math.Clamp(pixels * 0.75, -1e6, 1e6);
        }

        return DocxUnits.Points(value, unit: 1) is double points ? Math.Clamp(points, -1e6, 1e6) : null;
    }

    private static double Size(XElement? extent, string name)
    {
        return extent is not null && long.TryParse((string?)extent.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long emu)
            ? Math.Clamp(emu * DocxUnits.Emu, 0, 1e6) : 0;
    }

    private static double Fraction(XElement rect, string name)
    {
        return DrawingNs.Percent((string?)rect.Attribute(name)) is double value ? Math.Clamp(value / 100000.0, -10, 1) : 0;
    }
}
