using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Doc;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Ppt;

/// <summary>What kind of sheet a drawing belongs to.</summary>
internal enum PptSheetKind
{
    Master,
    Layout,
    Slide,
    Notes,
}

/// <summary>A text body of a sheet ([MS-PPT] 2.9.1 TextContainer): type, text, formatting runs, ruler, fields and link ranges.</summary>
internal sealed class PptTextBlock
{
    public int Type { get; set; } = PptText.Other;

    public string Text { get; set; } = "";

    public PptRecord Style { get; set; }

    public PptRecord Ruler { get; set; }

    /// <summary>The StyleTextProp9Atom of the shape's PowerPoint 2000 extension (its numbering), or empty.</summary>
    public PptRecord Style9 { get; set; }

    public Dictionary<int, string> Fields { get; } = [];

    public List<(int Start, int End, PptRecord Info)> Links { get; } = [];

    /// <summary>The text bodies of a run of records (a ClientTextbox, or a slide's part of a SlideListWithText): each starts at a TextHeaderAtom.</summary>
    public static List<PptTextBlock> Read(IEnumerable<PptRecord> records)
    {
        List<PptTextBlock> blocks = [];
        PptTextBlock? block = null;
        PptRecord pendingInfo = default;
        foreach (PptRecord record in records)
        {
            switch (record.Type)
            {
                case PptTypes.TextHeaderAtom:
                    block = new PptTextBlock { Type = (int)record.U32(0) };
                    blocks.Add(block);
                    break;
                case PptTypes.TextCharsAtom when block is not null:
                    block.Text = record.Utf16();
                    break;
                case PptTypes.TextBytesAtom when block is not null:
                    block.Text = record.Latin1();
                    break;
                case PptTypes.StyleTextPropAtom when block is not null:
                    block.Style = record;
                    break;
                case PptTypes.TextRulerAtom when block is not null:
                    block.Ruler = record;
                    break;
                case PptTypes.SlideNumberMCAtom when block is not null:
                    block.Fields[(int)record.U32(0)] = "slidenum";
                    break;
                case PptTypes.DateTimeMCAtom or PptTypes.GenericDateMCAtom or PptTypes.RtfDateTimeMCAtom when block is not null:
                    block.Fields[(int)record.U32(0)] = "datetime1";
                    break;
                case PptTypes.FooterMCAtom when block is not null:
                    block.Fields[(int)record.U32(0)] = "footer";
                    break;
                case PptTypes.InteractiveInfo:
                    pendingInfo = record;
                    break;
                case PptTypes.TxInteractiveInfoAtom when block is not null && !pendingInfo.IsEmpty:
                    block.Links.Add(((int)record.U32(0), (int)record.U32(4), pendingInfo));
                    pendingInfo = default;
                    break;
            }
        }

        return blocks;
    }
}

/// <summary>What a drawing is drawn for: its kind, text style context, outline text (OutlineTextRefAtom's targets) and slide number.</summary>
internal sealed class PptSheet(PptSheetKind kind, PptStyleContext style)
{
    public PptSheetKind Kind { get; } = kind;

    public PptStyleContext Style { get; } = style;

    public List<PptTextBlock> Outline { get; init; } = [];
}

/// <summary>
/// The shapes of a PowerPoint 97-2003 drawing ([MS-PPT] 2.5.13 DrawingContainer, holding an [MS-ODRAW] OfficeArtDgContainer)
/// as PresentationML: shapes, pictures, connectors and groups with their geometry, fill, line, shadow, text and placeholder,
/// and the drawing's background. A shape that holds the DrawingML a newer PowerPoint saved with it (metroBlob) takes that,
/// placed where the binary anchor says.
/// </summary>
internal sealed class PptShapes(PptPart part, PptSheet sheet)
{
    private const double EmuPerMaster = 914400.0 / 576;
    private const int MaxDepth = 32;

    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace R = PptxNames.R;

    private readonly PptReader reader = part.Reader;

    /// <summary>Whether the reader uses the DrawingML of metroBlob properties (off to measure the binary path alone).</summary>
    public static bool UseRoundTrip { get; set; } = true;

    /// <summary>The drawing's background shape's fill as <c>p:bg</c>, or null.</summary>
    public XElement? Background { get; private set; }

    /// <summary>The drawing's shapes in drawing order.</summary>
    public List<XElement> Shapes(PptRecord drawing)
    {
        List<XElement> shapes = [];
        PptRecord dg = drawing.Child(PptTypes.OfficeArtDgContainer);
        if (dg.IsEmpty)
        {
            return shapes;
        }

        foreach (PptRecord record in dg.Children())
        {
            if (record.Type == PptTypes.OfficeArtSpgrContainer)
            {
                bool first = true;
                foreach (PptRecord child in record.Children())
                {
                    if (first)
                    {
                        // The patriarch: the drawing's own group shape.
                        first = false;
                        continue;
                    }

                    if (Shape(child, 0) is { } shape)
                    {
                        shapes.Add(shape);
                    }
                }
            }
            else if (record.Type == PptTypes.OfficeArtSpContainer)
            {
                BackgroundShape(record);
            }
        }

        return shapes;
    }

    /// <summary>Reads a drawing's <see cref="Background"/> alone, its colours and pictures for this sheet.</summary>
    public void ReadBackground(PptRecord drawing)
    {
        foreach (PptRecord record in drawing.Child(PptTypes.OfficeArtDgContainer).Children())
        {
            if (record.Type == PptTypes.OfficeArtSpContainer)
            {
                BackgroundShape(record);
            }
        }
    }

    private void BackgroundShape(PptRecord record)
    {
        OfficeArtShape background = OfficeArt.Shape(record.Data, record.Start, record.End);
        if ((background.Flags & 0x400) != 0 && Fill(new Props(background, reader.Defaults), placeholder: false, background: true) is { } fill)
        {
            Background = new XElement(P + "bg", new XElement(P + "bgPr", fill, new XElement(A + "effectLst")));
        }
    }

    /// <summary>A shape or group record as a PresentationML element, or null when it is deleted or empty; notes its id by its spid.</summary>
    private XElement? Shape(PptRecord record, int depth)
    {
        XElement? made = ShapeOf(record, depth);
        PptRecord fsp = (record.Type == PptTypes.OfficeArtSpgrContainer ? record.Children().FirstOrDefault() : record).Child(PptTypes.OfficeArtFsp);
        if (made?.Elements().FirstOrDefault()?.Element(P + "cNvPr")?.Attribute("id") is { } id && fsp.Length >= 4
            && int.TryParse(id.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int shapeId))
        {
            part.ShapeIds.TryAdd(fsp.S32(0), shapeId);
        }

        return made;
    }

    private XElement? ShapeOf(PptRecord record, int depth)
    {
        reader.Count();
        if (record.Type == PptTypes.OfficeArtSpgrContainer)
        {
            return depth < MaxDepth ? Group(record, depth) : null;
        }

        if (record.Type != PptTypes.OfficeArtSpContainer)
        {
            return null;
        }

        OfficeArtShape shape = OfficeArt.Shape(record.Data, record.Start, record.End);
        if (shape.IsDeleted || (shape.Flags & 0x400) != 0)
        {
            return null;
        }

        PptRecord anchor = record.Child(PptTypes.OfficeArtClientAnchor);
        PptRecord data = record.Child(PptTypes.OfficeArtClientData);
        PptRecord textbox = record.Child(PptTypes.OfficeArtClientTextbox);
        Props props = new(shape, reader.Defaults);
        (long X, long Y, long W, long H)? box = Box(shape, anchor);

        PptRecord placeholderAtom = data.IsEmpty ? default : data.Child(PptTypes.OEPlaceholderAtom);
        XElement? ph = placeholderAtom.IsEmpty ? null : Placeholder(placeholderAtom);
        PptTextBlock? text = Text(textbox);
        if (text is not null && text.Style9.IsEmpty && !data.IsEmpty && textbox.Child(PptTypes.OutlineTextRefAtom).IsEmpty)
        {
            text.Style9 = Style9(data);
        }

        XElement? click = data.IsEmpty ? null : data.Child(PptTypes.InteractiveInfo) is { IsEmpty: false } info ? reader.Click(info, part, A + "hlinkClick") : null;

        if (UseRoundTrip && shape.Complex.TryGetValue(0x3A9, out byte[]? metro) && Metro(metro, box, text, ph, click, inGroup: depth > 0) is { } fromMetro)
        {
            return fromMetro;
        }

        int id = part.NextId();
        string name = shape.Text(0x380) ?? DefaultName(shape.Type, id);
        XElement cNvPr = new(P + "cNvPr", new XAttribute("id", id), new XAttribute("name", name));
        if (shape.Text(0x381) is { } description)
        {
            cNvPr.Add(new XAttribute("descr", description));
        }

        if (props.Flag(0x3BF, 0x2, false))
        {
            cNvPr.Add(new XAttribute("hidden", "1"));
        }

        if (click is not null)
        {
            cNvPr.Add(click);
        }

        XElement nvPr = new(P + "nvPr");
        if (ph is not null)
        {
            nvPr.Add(ph);
        }

        // A movie or a sound (ExObjRefAtom): its file, linked or embedded, beside the picture that stands for it.
        if (!data.IsEmpty && data.Child(PptTypes.ExObjRefAtom) is { IsEmpty: false } objectRef && reader.MediaFile(part, objectRef.S32(0)) is { } mediaFile)
        {
            nvPr.Add(mediaFile);
        }

        XElement xfrm = Xfrm(shape, props, box, out _);
        uint? pib = shape[0x104];
        bool picture = pib is > 0 && (shape.Type == 75 || (shape.Flags & 0x10) != 0 || text is null);
        if (picture && reader.Blip((int)pib!.Value) is { } image && part.Image(image) is { } rid)
        {
            XElement blip = new(A + "blip", new XAttribute(R + "embed", rid));
            PictureEffects(props, blip);
            XElement blipFill = new(P + "blipFill", blip);
            long l = Crop(shape[0x102]), t = Crop(shape[0x100]), r = Crop(shape[0x103]), b = Crop(shape[0x101]);
            if (l != 0 || t != 0 || r != 0 || b != 0)
            {
                blipFill.Add(new XElement(A + "srcRect", NonZero("l", l), NonZero("t", t), NonZero("r", r), NonZero("b", b)));
            }

            blipFill.Add(new XElement(A + "stretch", new XElement(A + "fillRect")));
            XElement picSpPr = new(P + "spPr", xfrm, PptGeometry.Geometry(shape, shape.Type == 0 ? 0 : shape.Type == 75 ? 1 : shape.Type, xfrm));
            if (Line(props, ph is not null, pictureDefault: false) is { } picLine)
            {
                picSpPr.Add(picLine);
            }

            if (Effects(props) is { } picEffects)
            {
                picSpPr.Add(picEffects);
            }

            return new XElement(P + "pic",
                new XElement(P + "nvPicPr", cNvPr, new XElement(P + "cNvPicPr", new XElement(A + "picLocks", new XAttribute("noChangeAspect", "1"))), nvPr),
                blipFill, picSpPr);
        }

        XElement spPr = new(P + "spPr", xfrm);
        if (ph is null || shape.Complex.ContainsKey(0x145) || (shape.Type is not (1 or 202 or 0)))
        {
            spPr.Add(PptGeometry.Geometry(shape, shape.Type, xfrm));
        }

        bool backgroundFill = props.Raw(0x180) == 9;
        if (Fill(props, ph is not null, background: false) is { } fill)
        {
            spPr.Add(fill);
        }

        if (Line(props, ph is not null, pictureDefault: false) is { } line)
        {
            spPr.Add(line);
        }

        if (Effects(props) is { } effects)
        {
            spPr.Add(effects);
        }

        if (PptGeometry.IsConnector(shape.Type))
        {
            return new XElement(P + "cxnSp", new XElement(P + "nvCxnSpPr", cNvPr, new XElement(P + "cNvCxnSpPr"), nvPr), spPr);
        }

        XElement cNvSpPr = new(P + "cNvSpPr");
        if (shape.Type == 202 && ph is null)
        {
            cNvSpPr.Add(new XAttribute("txBox", "1"));
        }
        else if (ph is not null)
        {
            cNvSpPr.Add(new XElement(A + "spLocks", new XAttribute("noGrp", "1")));
        }

        XElement sp = new(P + "sp", new XElement(P + "nvSpPr", cNvPr, cNvSpPr, nvPr), spPr);
        if (backgroundFill)
        {
            sp.Add(new XAttribute("useBgFill", "1"));
        }

        if (text is not null || ph is not null)
        {
            sp.Add(TextBody(shape, props, text, ph is not null));
        }

        return sp;
    }

    /// <summary>A group container: its first shape is the group itself, with its coordinate space; the rest its members.</summary>
    private XElement? Group(PptRecord record, int depth)
    {
        List<PptRecord> children = [.. record.Children()];
        if (children.Count == 0 || children[0].Type != PptTypes.OfficeArtSpContainer)
        {
            return null;
        }

        OfficeArtShape self = OfficeArt.Shape(children[0].Data, children[0].Start, children[0].End);
        if (self.IsDeleted)
        {
            return null;
        }

        Props props = new(self, reader.Defaults);
        (long X, long Y, long W, long H)? box = Box(self, children[0].Child(PptTypes.OfficeArtClientAnchor));

        // A shape a newer PowerPoint saved as a group of fallbacks (a picture of it and its text) holds its DrawingML: that
        // stands for the whole group.
        if (UseRoundTrip && self.Complex.TryGetValue(0x3A9, out byte[]? metro))
        {
            PptRecord selfData = children[0].Child(PptTypes.OfficeArtClientData);
            XElement? selfClick = !selfData.IsEmpty && selfData.Child(PptTypes.InteractiveInfo) is { IsEmpty: false } selfInfo ? reader.Click(selfInfo, part, A + "hlinkClick") : null;
            if (Metro(metro, box, null, null, selfClick, inGroup: depth > 0) is { } whole)
            {
                return whole;
            }
        }

        XElement xfrm = Xfrm(self, props, box, out _);
        (int left, int top, int right, int bottom) = self.GroupSpace ?? (0, 0, 0, 0);
        xfrm.Add(new XElement(A + "chOff", new XAttribute("x", Emu(left)), new XAttribute("y", Emu(top))),
            new XElement(A + "chExt", new XAttribute("cx", Math.Max(0, Emu(right) - Emu(left))), new XAttribute("cy", Math.Max(0, Emu(bottom) - Emu(top)))));

        int id = part.NextId();
        XElement cNvPr = new(P + "cNvPr", new XAttribute("id", id), new XAttribute("name", self.Text(0x380) ?? "Group " + id.ToString(CultureInfo.InvariantCulture)));
        if (props.Flag(0x3BF, 0x2, false))
        {
            cNvPr.Add(new XAttribute("hidden", "1"));
        }

        PptRecord data = children[0].Child(PptTypes.OfficeArtClientData);
        if (!data.IsEmpty && data.Child(PptTypes.InteractiveInfo) is { IsEmpty: false } info && reader.Click(info, part, A + "hlinkClick") is { } click)
        {
            cNvPr.Add(click);
        }

        XElement group = new(P + "grpSp", new XElement(P + "nvGrpSpPr", cNvPr, new XElement(P + "cNvGrpSpPr"), new XElement(P + "nvPr")), new XElement(P + "grpSpPr", xfrm));
        foreach (PptRecord child in children.Skip(1))
        {
            if (Shape(child, depth + 1) is { } member)
            {
                group.Add(member);
            }
        }

        // A table (tableProperties' fIsTable): its cells and border lines made a DrawingML table.
        if (self[0x39F] is uint table && (table & 1) != 0 && PptTable.From(group, reader) is { } frame)
        {
            return frame;
        }

        return group;
    }

    /// <summary>
    /// The shape's rectangle in EMUs: its child anchor in a group (in the group's space, scaled as the group's is), else its
    /// client anchor ([MS-PPT] 2.7.1 OfficeArtClientAnchor: top, left, right, bottom in master units, 16- or 32-bit).
    /// </summary>
    private static (long X, long Y, long W, long H)? Box(OfficeArtShape shape, PptRecord anchor)
    {
        if (shape.ChildAnchor is { } child)
        {
            return (Emu(child.Left), Emu(child.Top), Math.Max(0, Emu(child.Right) - Emu(child.Left)), Math.Max(0, Emu(child.Bottom) - Emu(child.Top)));
        }

        if (anchor.IsEmpty)
        {
            return null;
        }

        int top, left, right, bottom;
        if (anchor.Length >= 16)
        {
            top = anchor.S32(0);
            left = anchor.S32(4);
            right = anchor.S32(8);
            bottom = anchor.S32(12);
        }
        else
        {
            top = anchor.S16(0);
            left = anchor.S16(2);
            right = anchor.S16(4);
            bottom = anchor.S16(6);
        }

        return (Emu(left), Emu(top), Math.Max(0, Emu(right) - Emu(left)), Math.Max(0, Emu(bottom) - Emu(top)));
    }

    /// <summary>
    /// The shape's <c>a:xfrm</c>: rotation (property 0x4, 16.16 degrees), flips (the FSP's fFlipH and fFlipV) and its box. A
    /// shape turned 45 to 135 degrees, or 225 to 315, keeps its anchor as the turned box's bounds, so its width and height swap
    /// about the centre.
    /// </summary>
    private static XElement Xfrm(OfficeArtShape shape, Props props, (long X, long Y, long W, long H)? box, out double rotation)
    {
        XElement xfrm = new(A + "xfrm");
        rotation = (int)(props.Own(0x4) ?? 0) / 65536.0;
        double normal = ((rotation % 360) + 360) % 360;
        if (normal != 0)
        {
            xfrm.Add(new XAttribute("rot", (long)Math.Round(normal * 60000)));
        }

        if ((shape.Flags & 0x40) != 0)
        {
            xfrm.Add(new XAttribute("flipH", "1"));
        }

        if ((shape.Flags & 0x80) != 0)
        {
            xfrm.Add(new XAttribute("flipV", "1"));
        }

        if (box is { } b)
        {
            (long x, long y, long w, long h) = b;
            if ((normal >= 45 && normal < 135) || (normal >= 225 && normal < 315))
            {
                long cx = x + (w / 2), cy = y + (h / 2);
                (w, h) = (h, w);
                x = cx - (w / 2);
                y = cy - (h / 2);
            }

            xfrm.Add(new XElement(A + "off", new XAttribute("x", x), new XAttribute("y", y)), new XElement(A + "ext", new XAttribute("cx", w), new XAttribute("cy", h)));
        }

        return xfrm;
    }

    /// <summary>
    /// A placeholder ([MS-PPT] 2.5.10 OEPlaceholderAtom: position, PlaceholderEnum, size) as <c>p:ph</c>: its type, and its
    /// index on slides and layouts, which matches the layout's placeholder of the same index.
    /// </summary>
    private XElement? Placeholder(PptRecord atom)
    {
        int position = atom.S32(0);
        int kind = atom.U8(4);
        int size = atom.U8(5);
        (string? type, bool vertical) = kind switch
        {
            1 or 13 => ("title", false),
            2 or 14 => ("body", false),
            3 or 15 => ("ctrTitle", false),
            4 or 16 => ("subTitle", false),
            5 or 11 => ("sldImg", false),
            6 or 12 => ("body", false),
            7 => ("dt", false),
            8 => ("sldNum", false),
            9 => ("ftr", false),
            10 => ("hdr", false),
            17 => ("title", true),
            18 => ("body", true),
            19 => (null, false),
            20 => ("chart", false),
            21 => ("tbl", false),
            22 => ("clipArt", false),
            23 => ("dgm", false),
            24 => ("media", false),
            25 => (null, true),
            26 => ("pic", false),
            _ => ("__none", false),
        };
        if (type == "__none")
        {
            return null;
        }

        XElement ph = new(P + "ph");
        if (type is not null)
        {
            ph.Add(new XAttribute("type", type));
        }

        if (vertical)
        {
            ph.Add(new XAttribute("orient", "vert"));
        }

        if (size is 1 or 2)
        {
            ph.Add(new XAttribute("sz", size == 1 ? "half" : "quarter"));
        }

        if (sheet.Kind == PptSheetKind.Master)
        {
            string? idx = type switch { "body" => "1", "dt" => "2", "ftr" => "3", "sldNum" => "4", "hdr" => "5", _ => null };
            if (idx is not null && sheet.Kind == PptSheetKind.Master)
            {
                ph.Add(new XAttribute("idx", idx));
            }
        }
        else if (type is not ("title" or "ctrTitle") && position >= 0)
        {
            ph.Add(new XAttribute("idx", position));
        }

        return ph;
    }

    /// <summary>The shape's text: the text body in its ClientTextbox, or the outline text an OutlineTextRefAtom there names.</summary>
    /// <summary>
    /// The StyleTextProp9Atom in a shape's client data: in the ProgBinaryTag named ___PPT9 of its ProgTags ([MS-PPT] 2.13.24
    /// PP9ShapeBinaryTagExtension), or empty.
    /// </summary>
    private static PptRecord Style9(PptRecord data)
    {
        foreach (PptRecord tag in data.Child(PptTypes.ProgTags).All(PptTypes.ProgBinaryTag))
        {
            if (tag.Child(PptTypes.CString).Utf16() == "___PPT9" && tag.Child(PptTypes.BinaryTagDataBlob) is { IsEmpty: false } blob)
            {
                return new PptRecord(blob.Data, blob.Start, 0xF, blob.Instance, blob.Type, blob.Length).Child(PptTypes.StyleTextProp9Atom);
            }
        }

        return default;
    }

    private PptTextBlock? Text(PptRecord textbox)
    {
        PptTextBlock? text = Block(textbox);
        if (text is not null)
        {
            // Many shapes may name one outline text: what each takes of it counts.
            reader.Count((text.Text.Length / 256) + text.Links.Count + text.Fields.Count);
        }

        return text;
    }

    private PptTextBlock? Block(PptRecord textbox)
    {
        if (textbox.IsEmpty)
        {
            return null;
        }

        if (textbox.Child(PptTypes.OutlineTextRefAtom) is { IsEmpty: false } reference)
        {
            int index = reference.S32(0);
            return index >= 0 && index < sheet.Outline.Count ? sheet.Outline[index] : null;
        }

        List<PptTextBlock> blocks = PptTextBlock.Read(textbox.Children());
        return blocks.Count > 0 ? blocks[0] : null;
    }

    /// <summary>
    /// The text body: <c>a:bodyPr</c> from the text properties ([MS-ODRAW] 2.3.21: insets, wrap, anchor, flow, fit to text), a
    /// list style from the text ruler, then the paragraphs.
    /// </summary>
    private XElement TextBody(OfficeArtShape shape, Props props, PptTextBlock? text, bool placeholder)
    {
        XElement bodyPr = new(A + "bodyPr");
        void Inset(string name, int id)
        {
            if (props.Own(id) is uint value)
            {
                bodyPr.Add(new XAttribute(name, (int)value));
            }
        }

        if (props.Own(0x88) is uint flow && flow != 0)
        {
            bodyPr.Add(new XAttribute("vert", flow switch { 1 or 3 => "vert", 2 => "vert270", 5 => "eaVert", _ => "horz" }));
        }

        if (props.Own(0x85) is uint wrap)
        {
            bodyPr.Add(new XAttribute("wrap", wrap == 2 ? "none" : "square"));
        }

        Inset("lIns", 0x81);
        Inset("tIns", 0x82);
        Inset("rIns", 0x83);
        Inset("bIns", 0x84);
        if (props.Own(0x87) is uint anchor)
        {
            bodyPr.Add(new XAttribute("anchor", (anchor % 3) switch { 1 => "ctr", 2 => "b", _ => "t" }));
            if (anchor is 3 or 4 or 5 or 8 or 9)
            {
                bodyPr.Add(new XAttribute("anchorCtr", "1"));
            }
        }

        bodyPr.Add(new XAttribute("rtlCol", "0"));
        if (props.Flag(0xBF, 0x2, false, ownOnly: placeholder))
        {
            bodyPr.Add(new XElement(A + "spAutoFit"));
        }
        else if (!placeholder && props.OwnFlag(0xBF, 0x2) == false)
        {
            bodyPr.Add(new XElement(A + "noAutofit"));
        }

        XElement lstStyle = new(A + "lstStyle");
        if (text is not null && !text.Ruler.IsEmpty)
        {
            reader.Count(Ruler(text.Ruler, lstStyle));
        }

        XElement body = new(P + "txBody", bodyPr, lstStyle);
        if (text is null || text.Text.Length == 0 && text.Style.IsEmpty)
        {
            body.Add(new XElement(A + "p", new XElement(A + "endParaRPr", new XAttribute("lang", "en-US"))));
            return body;
        }

        List<(int Start, int End, XElement Link)> links = [];
        foreach ((int start, int end, PptRecord info) in text.Links)
        {
            if (reader.Click(info, part, A + "hlinkClick") is { } link)
            {
                links.Add((start, end, link));
            }
        }

        body.Add(PptText.Write(PptText.Paragraphs(reader, text.Text, text.Style, text.Style9), sheet.Style, Fields(text), links));
        _ = shape;
        return body;
    }

    /// <summary>
    /// A text's fields as DrawingML has them. It has no footer field: the footer's text stands where one was, as literal text
    /// ("="), and counts against the limit each time.
    /// </summary>
    private Dictionary<int, string> Fields(PptTextBlock text)
    {
        if (!text.Fields.ContainsValue("footer"))
        {
            return text.Fields;
        }

        string footer = "=" + reader.FooterText;
        reader.Count((int)(text.Fields.Count(f => f.Value == "footer") * (long)(footer.Length - 1) / 256));
        return text.Fields.ToDictionary(f => f.Key, f => f.Value == "footer" ? footer : f.Value);
    }

    /// <summary>A TextRulerAtom ([MS-PPT] 2.9.57) as the list style's level indents, tab stops and tab size; the number of stops.</summary>
    private static int Ruler(PptRecord ruler, XElement lstStyle)
    {
        ReadOnlySpan<byte> data = ruler.Bytes;
        int at = 0;
        uint masks = PptText.U32(data, ref at);
        if ((masks & 0x2) != 0)
        {
            PptText.U16(data, ref at);
        }

        int? tab = (masks & 0x1) != 0 ? PptText.U16(data, ref at) : null;
        // A list style's level holds 32 tab stops at most.
        List<(int Position, int Kind)> tabs = (masks & 0x4) != 0 ? PptText.Tabs(data, ref at) : [];
        List<XElement> stops = [.. tabs.OrderBy(t => t.Position).Take(32).Select(t => new XElement(A + "tab",
            new XAttribute("pos", PptText.Emu(t.Position)), new XAttribute("algn", t.Kind switch { 1 => "ctr", 2 => "r", 3 => "dec", _ => "l" })))];

        int?[] left = new int?[5], indent = new int?[5];
        for (int level = 0; level < 5; level++)
        {
            if ((masks & (0x8u << level)) != 0)
            {
                left[level] = PptText.U16(data, ref at);
            }

            if ((masks & (0x100u << level)) != 0)
            {
                indent[level] = PptText.U16(data, ref at);
            }
        }

        for (int level = 0; level < 5; level++)
        {
            if (left[level] is null && indent[level] is null && stops.Count == 0 && (tab is null || level > 0))
            {
                continue;
            }

            XElement pPr = new(A + $"lvl{level + 1}pPr");
            // Both are positions from the text box's left edge: the first line's (indent; 0 when left out) and the others'.
            if (left[level] is { } l)
            {
                pPr.Add(new XAttribute("marL", PptText.Emu(l)));
                pPr.Add(new XAttribute("indent", PptText.Emu((indent[level] ?? 0) - l)));
            }
            else if (indent[level] is { } i)
            {
                pPr.Add(new XAttribute("indent", PptText.Emu(i)));
            }

            if (tab is { } t)
            {
                pPr.Add(new XAttribute("defTabSz", PptText.Emu(t)));
            }

            if (stops.Count > 0)
            {
                pPr.Add(new XElement(A + "tabLst", stops));
            }

            lstStyle.Add(pPr);
        }

        return tabs.Count;
    }

    /// <summary>
    /// The shape's fill ([MS-ODRAW] 2.3.7): solid, pattern (its two colours blended), texture or picture, or a gradient; no fill
    /// when fFilled is off. A placeholder that sets none of it takes its layout's.
    /// </summary>
    private XElement? Fill(Props props, bool placeholder, bool background)
    {
        if (placeholder && props.OwnFlag(0x1BF, 0x10) is null && props.Own(0x181) is null && props.Own(0x180) is null)
        {
            return null;
        }

        if (!props.Flag(0x1BF, 0x10, true, ownOnly: placeholder))
        {
            return new XElement(A + "noFill");
        }

        int type = (int)(props.Raw(0x180) ?? 0);
        uint color = props.Raw(0x181) ?? 0xFFFFFF;
        uint back = props.Raw(0x183) ?? 0xFFFFFF;
        double opacity = Fixed(props.Raw(0x182)) ?? 1;
        double backOpacity = Fixed(props.Raw(0x184)) ?? 1;
        switch (type)
        {
            case 1:
                {
                    // A pattern: the preset its bitmap's bits are, else its colours half and half.
                    uint fore = Rgb(color, props), behind = Rgb(back, props);
                    if (props.Raw(0x186) is uint patternPib && reader.Blip((int)patternPib) is { } bitmap && reader.PatternPixels(bitmap) is { } pixels
                        && PatternBits(pixels, fore, behind) is { } bits
                        && Egap.Documents.DrawingML.DrawingPatterns.Find(bits) is { } preset)
                    {
                        return Egap.Documents.DrawingML.DrawingPatterns.FromShape(new XElement(A + "pattFill", new XAttribute("prst", preset),
                            new XElement(A + "fgClr", Srgb(fore, opacity)), new XElement(A + "bgClr", Srgb(behind, backOpacity))));
                    }

                    return new XElement(A + "solidFill", Srgb(Mix(fore, behind), opacity));
                }

            case 2 or 3:
                {
                    if (props.Raw(0x186) is uint pib && reader.Blip((int)pib) is { } image && part.Image(image) is { } rid)
                    {
                        XElement blipFill = new(A + "blipFill", new XAttribute("dpi", 0), new XAttribute("rotWithShape", "1"), new XElement(A + "blip", new XAttribute(R + "embed", rid)));
                        blipFill.Add(type == 2
                            ? new XElement(A + "tile", new XAttribute("tx", 0), new XAttribute("ty", 0), new XAttribute("sx", 100000), new XAttribute("sy", 100000), new XAttribute("flip", "none"), new XAttribute("algn", "tl"))
                            : new XElement(A + "stretch", new XElement(A + "fillRect")));
                        return blipFill;
                    }

                    return new XElement(A + "solidFill", Srgb(Rgb(color, props), opacity));
                }

            case >= 4 and <= 8:
                return Gradient(props, type, color, back, opacity, backOpacity);
            case 9:
                return background ? null : new XElement(A + "noFill");
            default:
                return new XElement(A + "solidFill", Srgb(Rgb(color, props), opacity));
        }
    }

    /// <summary>
    /// A picture's colour settings ([MS-ODRAW] 2.3.23 Blip properties) as blip effects: the colour made transparent, grayscale
    /// or black and white, brightness (a 16-bit fraction either way) and contrast (16.16, 1 unchanged).
    /// </summary>
    private void PictureEffects(Props props, XElement blip)
    {
        if (props.Own(0x107) is uint transparent)
        {
            blip.Add(new XElement(A + "clrChange", new XElement(A + "clrFrom", PptStyleContext.Srgb(Rgb(transparent, props))),
                new XElement(A + "clrTo", Srgb(Rgb(transparent, props), 0))));
        }

        if (props.OwnFlag(0x13F, 0x2) == true)
        {
            blip.Add(new XElement(A + "biLevel", new XAttribute("thresh", 50000)));
        }
        else if (props.OwnFlag(0x13F, 0x4) == true)
        {
            blip.Add(new XElement(A + "grayscl"));
        }

        int brightness = (int)(props.Own(0x109) ?? 0);
        double contrast = (int)(props.Own(0x108) ?? 0x10000) / 65536.0;
        if (brightness != 0 || Math.Abs(contrast - 1) > 1e-4)
        {
            long bright = (long)Math.Round(Math.Clamp(brightness / 32768.0, -1, 1) * 100000);
            double amount = contrast <= 1 ? contrast - 1 : 1 - (1 / contrast);
            blip.Add(new XElement(A + "lum", new XAttribute("bright", bright), new XAttribute("contrast", (long)Math.Round(Math.Clamp(amount, -1, 1) * 100000))));
        }
    }

    /// <summary>The 64 pixels of an 8 by 8 picture, row by row; null when the picture is not 8 by 8 or does not decode.</summary>
    internal static Egami.Pixels.Rgba8[]? PatternPixels(ReadOnlyMemory<byte> picture)
    {
        try
        {
            // The size first: a larger picture is not decoded.
            byte[] bytes = picture.ToArray();
            Egami.Formats.RasterInfo info = Egami.Raster.Probe(bytes, Egap.Documents.Imaging.Context);
            if (info.Width != 8 || info.Height != 8)
            {
                return null;
            }

            using Egami.Raster<Egami.Pixels.Rgba8> raster = Egami.Raster.Load<Egami.Pixels.Rgba8>(bytes, Egap.Documents.Imaging.Context);
            if (raster.Width != 8 || raster.Height != 8)
            {
                return null;
            }

            Egami.Pixels.Rgba8[] pixels = new Egami.Pixels.Rgba8[64];
            for (int y = 0; y < 8; y++)
            {
                raster.Row(y).CopyTo(pixels.AsSpan(y * 8));
            }

            return pixels;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// The 8 rows of a pattern's 8 by 8 picture ([MS-ODRAW] fillBlip of a pattern fill), a bit set where a pixel is nearer the
    /// foreground colour than the background.
    /// </summary>
    private static byte[] PatternBits(Egami.Pixels.Rgba8[] pixels, uint fore, uint behind)
    {
        static int Distance(Egami.Pixels.Rgba8 pixel, uint rgb) =>
            Math.Abs(pixel.R - (int)(rgb & 0xFF)) + Math.Abs(pixel.G - (int)((rgb >> 8) & 0xFF)) + Math.Abs(pixel.B - (int)((rgb >> 16) & 0xFF));

        // A black and white picture: white is the foreground. Otherwise each pixel is the colour it is nearer.
        bool blackAndWhite = true;
        foreach (Egami.Pixels.Rgba8 pixel in pixels)
        {
            if (Distance(pixel, 0) > 48 && Distance(pixel, 0xFFFFFF) > 48)
            {
                blackAndWhite = false;
                break;
            }
        }

        byte[] rows = new byte[8];
        for (int i = 0; i < 64; i++)
        {
            bool foreground = blackAndWhite ? Distance(pixels[i], 0xFFFFFF) < Distance(pixels[i], 0) : Distance(pixels[i], fore) < Distance(pixels[i], behind);
            if (foreground)
            {
                rows[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return rows;
    }

    /// <summary>
    /// A shaded fill ([MS-ODRAW] fillShadeColors, fillAngle, fillFocus): its colour stops (fillColor to fillBackColor, or the
    /// shade colours), mirrored when the focus is inside; linear at its angle, or a path from the centre or the shape.
    /// </summary>
    private XElement Gradient(Props props, int type, uint color, uint back, double opacity, double backOpacity)
    {
        List<(double Position, uint Rgb, double Alpha)> stops = [];
        if (props.Complex(0x197) is { Length: >= 6 } shades)
        {
            int count = BitConverter.ToUInt16(shades, 0);
            for (int i = 0; i < count && 6 + ((i + 1) * 8) <= shades.Length; i++)
            {
                uint shadeColor = BitConverter.ToUInt32(shades, 6 + (i * 8));
                double position = 1 - (BitConverter.ToInt32(shades, 10 + (i * 8)) / 65536.0);
                double alpha = backOpacity + ((opacity - backOpacity) * position);
                stops.Add((position, Rgb(shadeColor, props), alpha));
            }
        }

        stops.Sort((x, y) => x.Position.CompareTo(y.Position));
        if (stops.Count < 2)
        {
            stops = [(0, Rgb(back, props), backOpacity), (1, Rgb(color, props), opacity)];
        }

        int focus = (int)(props.Raw(0x18C) ?? 0);
        List<(double Position, uint Rgb, double Alpha)> placed;
        if (focus is > 0 and < 100 || focus is < 0 and > -100)
        {
            // A focus inside the shape mirrors the shading about it.
            double at = Math.Abs(focus) / 100.0;
            List<(double, uint, double)> ordered = focus > 0 ? stops : [.. stops.Select(s => (1 - s.Position, s.Rgb, s.Alpha)).OrderBy(s => s.Item1)];
            placed = [.. ordered.Select(s => (s.Item1 * at, s.Item2, s.Item3)), .. ordered.Select(s => (1 - ((1 - at) * s.Item1), s.Item2, s.Item3)).Reverse()];
            placed = [.. placed.OrderBy(s => s.Position)];
        }
        else if (focus >= 100 || focus <= -100)
        {
            placed = [.. stops.Select(s => (1 - s.Position, s.Rgb, s.Alpha)).OrderBy(s => s.Item1)];
        }
        else
        {
            placed = stops;
        }

        XElement gsLst = new(A + "gsLst", placed.Select(s => new XElement(A + "gs", new XAttribute("pos", (long)Math.Round(Math.Clamp(s.Position, 0, 1) * 100000)), Srgb(s.Rgb, s.Alpha))));
        XElement gradFill = new(A + "gradFill", new XAttribute("rotWithShape", "1"), gsLst);
        if (type is 5 or 6)
        {
            double l = Fixed(props.Raw(0x18D)) ?? 0, t = Fixed(props.Raw(0x18E)) ?? 0, r = Fixed(props.Raw(0x18F)) ?? 0, b = Fixed(props.Raw(0x190)) ?? 0;
            gradFill.Add(new XElement(A + "path", new XAttribute("path", type == 6 ? "shape" : "rect"),
                new XElement(A + "fillToRect", new XAttribute("l", (long)(l * 100000)), new XAttribute("t", (long)(t * 100000)), new XAttribute("r", (long)((1 - r) * 100000)), new XAttribute("b", (long)((1 - b) * 100000)))));
        }
        else
        {
            double angle = (int)(props.Raw(0x18B) ?? 0) / 65536.0;
            double drawing = (((90 - angle) % 360) + 360) % 360;
            gradFill.Add(new XElement(A + "lin", new XAttribute("ang", (long)Math.Round(drawing * 60000)), new XAttribute("scaled", "0")));
        }

        return gradFill;
    }

    /// <summary>
    /// The shape's line ([MS-ODRAW] 2.3.8): colour, width, dash, compound style, join, cap and arrow heads; no line when fLine is
    /// off. A placeholder that sets none of it takes its layout's.
    /// </summary>
    private XElement? Line(Props props, bool placeholder, bool pictureDefault)
    {
        if (placeholder && props.OwnFlag(0x1FF, 0x8) is null && props.Own(0x1C0) is null && props.Own(0x1CB) is null)
        {
            return null;
        }

        if (!props.Flag(0x1FF, 0x8, !pictureDefault && !placeholder, ownOnly: placeholder))
        {
            return new XElement(A + "ln", new XElement(A + "noFill"));
        }

        long width = props.Raw(0x1CB) ?? 9525;
        XElement ln = new(A + "ln", new XAttribute("w", width));
        int cap = (int)(props.Raw(0x1D7) ?? 2);
        ln.Add(new XAttribute("cap", cap switch { 0 => "rnd", 1 => "sq", _ => "flat" }));
        if (props.Raw(0x1CD) is uint compound && compound != 0)
        {
            ln.Add(new XAttribute("cmpd", compound switch { 1 => "dbl", 2 => "thickThin", 3 => "thinThick", 4 => "tri", _ => "sng" }));
        }

        ln.Add(new XElement(A + "solidFill", Srgb(Rgb(props.Raw(0x1C0) ?? 0, props), Fixed(props.Raw(0x1C1)) ?? 1)));
        int dash = (int)(props.Raw(0x1CE) ?? 0);
        if (dash != 0)
        {
            ln.Add(new XElement(A + "prstDash", new XAttribute("val", dash switch
            {
                1 => "sysDash",
                2 => "sysDot",
                3 => "sysDashDot",
                4 => "sysDashDotDot",
                5 => "dot",
                6 => "dash",
                7 => "lgDash",
                8 => "dashDot",
                9 => "lgDashDot",
                10 => "lgDashDotDot",
                _ => "solid",
            })));
        }

        int join = (int)(props.Raw(0x1D6) ?? 2);
        ln.Add(join switch { 0 => new XElement(A + "bevel"), 1 => new XElement(A + "miter", new XAttribute("lim", 800000)), _ => new XElement(A + "round") });
        XElement? Head(XName name, int type, int widthId, int lengthId)
        {
            int kind = (int)(props.Raw(type) ?? 0);
            if (kind == 0)
            {
                return null;
            }

            string Size(int id) => (int)(props.Raw(id) ?? 1) switch { 0 => "sm", 2 => "lg", _ => "med" };
            return new XElement(name, new XAttribute("type", kind switch { 1 => "triangle", 2 => "stealth", 3 => "diamond", 4 => "oval", 5 => "arrow", _ => "triangle" }),
                new XAttribute("w", Size(widthId)), new XAttribute("len", Size(lengthId)));
        }

        if (Head(A + "headEnd", 0x1D0, 0x1D2, 0x1D3) is { } head)
        {
            ln.Add(head);
        }

        if (Head(A + "tailEnd", 0x1D1, 0x1D4, 0x1D5) is { } tail)
        {
            ln.Add(tail);
        }

        return ln;
    }

    /// <summary>The shape's shadow ([MS-ODRAW] 2.3.13): an outer shadow at its offset, colour and opacity, when fShadow is on.</summary>
    private XElement? Effects(Props props)
    {
        if (props.OwnFlag(0x23F, 0x2) is not true)
        {
            return null;
        }

        int dx = (int)(props.Raw(0x205) ?? 25400), dy = (int)(props.Raw(0x206) ?? 25400);
        double distance = Math.Sqrt(((double)dx * dx) + ((double)dy * dy));
        double direction = ((Math.Atan2(dy, dx) * 180 / Math.PI) + 360) % 360;
        uint color = Rgb(props.Raw(0x201) ?? 0x808080, props);
        return new XElement(A + "effectLst", new XElement(A + "outerShdw", new XAttribute("dist", (long)Math.Round(distance)), new XAttribute("dir", (long)Math.Round(direction * 60000)),
            new XAttribute("algn", "ctr"), new XAttribute("rotWithShape", "0"), Srgb(color, Fixed(props.Raw(0x204)) ?? 1)));
    }

    /// <summary>
    /// A shape from the DrawingML its metroBlob holds: placed at the binary anchor, its pictures and links brought into the
    /// part, its text the binary text when the two differ (an older PowerPoint edited it after the save). Null when the blob is
    /// not one.
    /// </summary>
    private XElement? Metro(byte[] blob, (long X, long Y, long W, long H)? box, PptTextBlock? text, XElement? ph, XElement? click, bool inGroup)
    {
        if (reader.RoundTrip(blob) is not { } trip)
        {
            return null;
        }

        XElement shape = new(trip.Root);
        if (shape.Name == P + "E2oFrame")
        {
            // A graphic frame (a table, chart or diagram), under the name the round-trip package gives it.
            shape.Name = P + "graphicFrame";
        }

        if (shape.Name.Namespace != P || shape.Name.LocalName is not ("sp" or "pic" or "cxnSp" or "grpSp" or "graphicFrame"))
        {
            return null;
        }

        if (!PptReader.Adopt(shape, trip, part))
        {
            return null;
        }

        foreach (XElement cNvPr in shape.Descendants(P + "cNvPr"))
        {
            cNvPr.SetAttributeValue("id", part.NextId());
        }

        XElement? own = shape.Elements().FirstOrDefault()?.Element(P + "cNvPr");
        if (click is not null && own is not null && own.Element(A + "hlinkClick") is null)
        {
            own.AddFirst(click);
        }

        if (ph is not null && shape.Elements().FirstOrDefault()?.Element(P + "nvPr") is { } nvPr && nvPr.Element(P + "ph") is null)
        {
            nvPr.AddFirst(ph);
        }

        XElement? xfrm = shape.Element(P + "spPr")?.Element(A + "xfrm") ?? shape.Element(P + "grpSpPr")?.Element(A + "xfrm") ?? shape.Element(P + "xfrm");
        // The DrawingML's own place: the binary anchor of a shape with effects is the bounds of the picture an older PowerPoint
        // draws instead (turned shapes, reflections), not the shape's. Only a shape without one takes the anchor.
        // A group's member is placed in the group's space as the binary group has it.
        if (box is { } b && xfrm is null && shape.Element(P + "spPr") is { } spPr)
        {
            spPr.AddFirst(new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", b.X), new XAttribute("y", b.Y)), new XElement(A + "ext", new XAttribute("cx", b.W), new XAttribute("cy", b.H))));
        }
        else if (box is { } member && inGroup && xfrm is not null && shape.Name.LocalName != "grpSp")
        {
            xfrm.Element(A + "off")?.Remove();
            xfrm.Element(A + "ext")?.Remove();
            xfrm.AddFirst(new XElement(A + "off", new XAttribute("x", member.X), new XAttribute("y", member.Y)), new XElement(A + "ext", new XAttribute("cx", member.W), new XAttribute("cy", member.H)));
        }

        if (text is not null && shape.Element(P + "txBody") is { } txBody && PlainText(txBody) != text.Text.Replace('\v', '\n'))
        {
            List<(int Start, int End, XElement Link)> links = [];
            foreach ((int start, int end, PptRecord info) in text.Links)
            {
                if (reader.Click(info, part, A + "hlinkClick") is { } link)
                {
                    links.Add((start, end, link));
                }
            }

            // The DrawingML's text is a stand-in (PowerPoint keeps the text in the binary records only), its paragraph
            // properties are not: numbering and indents the binary holds in extensions or rulers. Paragraph by paragraph
            // where the counts match.
            List<XElement?> kept = [.. txBody.Elements(A + "p").Select(p => p.Element(A + "pPr"))];
            txBody.Elements(A + "p").Remove();
            List<XElement> paragraphs = [.. PptText.Write(PptText.Paragraphs(reader, text.Text, text.Style, text.Style9), sheet.Style, Fields(text), links)];
            if (kept.Count == paragraphs.Count)
            {
                for (int i = 0; i < kept.Count; i++)
                {
                    if (kept[i] is { } pPr)
                    {
                        paragraphs[i].Element(A + "pPr")?.Remove();
                        paragraphs[i].AddFirst(new XElement(pPr));
                    }
                }
            }

            txBody.Add(paragraphs);
        }

        return shape;
    }

    /// <summary>A text body's text as the binary holds it: paragraphs end with a carriage return, a line break is a new line.</summary>
    private static string PlainText(XElement txBody)
    {
        StringBuilder text = new();
        bool firstParagraph = true;
        foreach (XElement p in txBody.Elements(A + "p"))
        {
            if (!firstParagraph)
            {
                text.Append('\r');
            }

            firstParagraph = false;
            foreach (XElement run in p.Elements())
            {
                if (run.Name == A + "r" || run.Name == A + "fld")
                {
                    text.Append(run.Name == A + "fld" ? "*" : run.Element(A + "t")?.Value);
                }
                else if (run.Name == A + "br")
                {
                    text.Append('\n');
                }
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// A colour (red low) as a system index's procedure changes it ([MS-ODRAW] 2.2.2): darkened, lightened or shifted by the
    /// blue byte, after gray scale and before inversion.
    /// </summary>
    private static uint Modified(uint color, uint colorRef)
    {
        int how = (int)(colorRef >> 8), parameter = (int)((colorRef >> 16) & 0xFF);
        int red = (int)(color & 0xFF), green = (int)((color >> 8) & 0xFF), blue = (int)((color >> 16) & 0xFF);
        if ((how & 0x80) != 0)
        {
            red = green = blue = ((red * 77) + (green * 151) + (blue * 28)) >> 8;
        }

        uint Channel(int c)
        {
            c = (how & 0x0F) switch
            {
                1 => c * parameter / 255,
                2 => 255 - ((255 - c) * parameter / 255),
                3 => c + parameter,
                4 => c - parameter,
                5 => parameter - c,
                6 => c < parameter ? 0 : 255,
                _ => c,
            };
            c = Math.Clamp(c, 0, 255);
            c = (how & 0x20) != 0 ? 255 - c : c;
            return (uint)((how & 0x40) != 0 ? c ^ 0x80 : c);
        }

        return Channel(red) | (Channel(green) << 8) | (Channel(blue) << 16);
    }

    /// <summary>A COLORREF ([MS-ODRAW] 2.2.2 OfficeArtCOLORREF) as RGB (red low): a scheme index's colour, a reference to another of the shape's colours, or itself.</summary>
    private uint Rgb(uint colorRef, Props props, int depth = 0)
    {
        int flags = (int)(colorRef >> 24);
        int index = (int)(colorRef & 0xFF);
        if ((flags & 0x08) != 0)
        {
            return index < sheet.Style.Scheme.Count ? sheet.Style.Scheme[index] : 0;
        }

        if ((flags & 0x10) != 0)
        {
            if (depth > 2)
            {
                return 0;
            }

            uint? other = index switch
            {
                0xF0 => props.Raw(0x181),
                0xF1 => props.Raw(0x1C0) ?? props.Raw(0x181),
                0xF2 => props.Raw(0x1C0),
                0xF3 => props.Raw(0x201),
                0xF5 => props.Raw(0x183),
                0xF6 => props.Raw(0x1C2),
                0xF7 => props.Raw(0x181) ?? props.Raw(0x1C0),
                _ => null,
            };
            return other is { } value ? Modified(Rgb(value, props, depth + 1), colorRef) : 0;
        }

        return colorRef & 0xFFFFFF;
    }

    private static XElement Srgb(uint rgb, double alpha)
    {
        XElement color = PptStyleContext.Srgb(rgb);
        if (alpha < 0.999)
        {
            color.Add(new XElement(A + "alpha", new XAttribute("val", (long)Math.Round(Math.Clamp(alpha, 0, 1) * 100000))));
        }

        return color;
    }

    private static uint Mix(uint a, uint b)
    {
        uint Channel(int shift) => ((((a >> shift) & 0xFF) + ((b >> shift) & 0xFF)) / 2) << shift;
        return Channel(0) | Channel(8) | Channel(16);
    }

    private static double? Fixed(uint? value) => value is { } v ? (int)v / 65536.0 : null;

    private static long Crop(uint? value) => value is { } v ? (long)Math.Round((int)v / 65536.0 * 100000) : 0;

    private static XAttribute? NonZero(string name, long value) => value != 0 ? new XAttribute(name, value) : null;

    private static long Emu(int master) => (long)Math.Round(master * EmuPerMaster);

    private static string DefaultName(int type, int id) => (type switch
    {
        202 => "TextBox ",
        75 => "Picture ",
        20 or (>= 32 and <= 40) => "Connector ",
        _ => "Shape ",
    }) + id.ToString(CultureInfo.InvariantCulture);

    /// <summary>A shape's properties over the drawing group's defaults.</summary>
    private readonly struct Props(OfficeArtShape shape, OfficeArtShape defaults)
    {
        /// <summary>The shape's own value of a property.</summary>
        public uint? Own(int id) => shape[id];

        /// <summary>The shape's value, else the drawing group's default.</summary>
        public uint? Raw(int id) => shape[id] ?? defaults[id];

        public byte[]? Complex(int id) => shape.Complex.TryGetValue(id, out byte[]? data) ? data : null;

        /// <summary>A flag of a boolean property set (the flag's use bit 16 places up says whether it is set): the shape's, the default's, else <paramref name="fallback"/>.</summary>
        public bool Flag(int id, int bit, bool fallback, bool ownOnly = false)
        {
            if (OwnFlag(id, bit) is { } own)
            {
                return own;
            }

            if (!ownOnly && defaults[id] is uint value && (value & ((uint)bit << 16)) != 0)
            {
                return (value & (uint)bit) != 0;
            }

            return fallback;
        }

        public bool? OwnFlag(int id, int bit) => shape[id] is uint value && (value & ((uint)bit << 16)) != 0 ? (value & (uint)bit) != 0 : null;
    }
}
