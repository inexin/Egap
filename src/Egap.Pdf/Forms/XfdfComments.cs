using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Egap.Pdf.Forms;

/// <summary>
/// XFDF's <c>&lt;annots&gt;</c> (ISO 19444-1): one element per annotation subtype, named after it in lower case, with the
/// annotation's entries as attributes and child elements. Read into and written from annotation dictionaries.
/// </summary>
internal static class XfdfComments
{
    private static readonly Dictionary<string, string> Subtypes = new(StringComparer.Ordinal)
    {
        ["text"] = "Text",
        ["freetext"] = "FreeText",
        ["line"] = "Line",
        ["square"] = "Square",
        ["circle"] = "Circle",
        ["polygon"] = "Polygon",
        ["polyline"] = "PolyLine",
        ["highlight"] = "Highlight",
        ["underline"] = "Underline",
        ["squiggly"] = "Squiggly",
        ["strikeout"] = "StrikeOut",
        ["caret"] = "Caret",
        ["stamp"] = "Stamp",
        ["ink"] = "Ink",
        ["redact"] = "Redact",
    };

    /// <summary>The annotation flags (12.5.3) by bit, from bit 1.</summary>
    private static readonly string[] Flags = ["invisible", "hidden", "print", "nozoom", "norotate", "noview", "readonly", "locked", "togglenoview", "lockedcontents"];

    private static readonly (string Xfdf, string Pdf)[] BorderStyles = [("solid", "S"), ("dash", "D"), ("bevelled", "B"), ("inset", "I"), ("underline", "U")];

    private static readonly (string Xfdf, int Pdf)[] Justifications = [("left", 0), ("centered", 1), ("right", 2)];

    /// <summary>Plain text attributes and the entries they hold.</summary>
    private static readonly (string Xfdf, string Pdf)[] TextAttributes =
        [("name", "NM"), ("title", "T"), ("subject", "Subj"), ("date", "M"), ("creationdate", "CreationDate"), ("state", "State"), ("statemodel", "StateModel"), ("overlay-text", "OverlayText")];

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static void Read(XElement annots, PdfFormData data)
    {
        // A name (/NM) is unique on its page only, and a reply is on the page of the comment it replies to.
        Dictionary<(int Page, string Name), PdfFormComment> named = [];
        List<(PdfFormComment Comment, string Parent)> replies = [];
        int skipped = 0;
        foreach (XElement element in annots.Elements())
        {
            if (!Subtypes.TryGetValue(element.Name.LocalName, out string? subtype) || data.Comments.Count >= PdfFormData.MaxComments
                || !int.TryParse(Attribute(element, "page"), NumberStyles.None, Invariant, out int page)
                || Numbers(Attribute(element, "rect")) is not [double left, double bottom, double right, double top])
            {
                skipped++;
                continue;
            }

            PdfDictionary dictionary = new()
            {
                ["Type"] = PdfName.Get("Annot"),
                ["Subtype"] = PdfName.Get(subtype),
                ["Rect"] = new PdfRectangle(left, bottom, right, top).Normalize().ToArray(),
            };
            ReadEntries(element, subtype, dictionary);
            PdfFormComment comment = new(page, (PdfMarkupAnnotation)PdfAnnotation.FromDictionary(dictionary));
            if (element.Elements().FirstOrDefault(e => e.Name.LocalName == "popup") is XElement popup
                && Numbers(Attribute(popup, "rect")) is [double pl, double pb, double pr, double pt])
            {
                PdfRectangle rectangle = new PdfRectangle(pl, pb, pr, pt).Normalize();
                if (!rectangle.IsEmpty)
                {
                    comment.PopupRectangle = rectangle;
                    comment.PopupOpen = Yes(Attribute(popup, "open"));
                }
            }

            data.Comments.Add(comment);
            if (comment.Annotation.Name is string name)
            {
                named.TryAdd((page, name), comment);
            }

            if (Attribute(element, "inreplyto") is string parent)
            {
                replies.Add((comment, parent));
            }
        }

        foreach ((PdfFormComment comment, string parent) in replies)
        {
            if (named.TryGetValue((comment.PageIndex, parent), out PdfFormComment? target) && !ReferenceEquals(target, comment))
            {
                comment.InReplyTo = target;
            }
            else
            {
                comment.InReplyToName = parent;
            }
        }

        if (skipped > 0)
        {
            data.Warn(PdfWarningCode.FormDataIgnored, $"{skipped} of the XFDF's annotations were not read: file attachments, links and others that are not comments, and any without a page or a rectangle.");
        }
    }

    /// <summary>
    /// The comments' names: each one's own, and a new one for a comment without that is replied to, as a reply points at the
    /// comment by its name.
    /// </summary>
    public static Dictionary<PdfFormComment, string> Names(IList<PdfFormComment> comments)
    {
        HashSet<string> used = new(comments.Select(c => c.Annotation.Name).OfType<string>(), StringComparer.Ordinal);
        HashSet<PdfFormComment> parents = new(comments.Select(c => c.InReplyTo).OfType<PdfFormComment>(), ReferenceEqualityComparer.Instance);
        Dictionary<PdfFormComment, string> names = new(ReferenceEqualityComparer.Instance);
        int next = 1;
        foreach (PdfFormComment comment in comments)
        {
            if (comment.Annotation.Name is string name)
            {
                names.TryAdd(comment, name);
            }
            else if (parents.Contains(comment) && !names.ContainsKey(comment))
            {
                string made;
                do
                {
                    made = string.Create(Invariant, $"egap-comment-{next++}");
                }
                while (!used.Add(made));
                names[comment] = made;
            }
        }

        return names;
    }

    public static XElement Write(IList<PdfFormComment> comments, XNamespace ns)
    {
        Dictionary<PdfFormComment, string> names = Names(comments);
        XElement annots = new(ns + "annots");
        HashSet<PdfFormComment> written = new(ReferenceEqualityComparer.Instance);
        foreach (PdfFormComment comment in comments)
        {
            if (written.Add(comment) && CommentCopy.Copy(comment.Annotation.Dictionary) is PdfMarkupAnnotation copy
                && Subtypes.FirstOrDefault(s => s.Value == copy.Subtype).Key is string element)
            {
                string? parent = comment.InReplyTo is PdfFormComment target ? names.GetValueOrDefault(target) : comment.InReplyToName;
                annots.Add(WriteElement(ns + element, comment, copy.Dictionary, names.GetValueOrDefault(comment), parent));
            }
        }

        return annots;
    }

    private static void ReadEntries(XElement element, string subtype, PdfDictionary dictionary)
    {
        foreach ((string xfdf, string pdf) in TextAttributes)
        {
            if (Attribute(element, xfdf) is string text)
            {
                dictionary[pdf] = PdfString.FromText(text);
            }
        }

        if (Color(Attribute(element, "color")) is PdfArray color)
        {
            dictionary["C"] = color;
        }

        if (Color(Attribute(element, "interior-color")) is PdfArray interior)
        {
            dictionary["IC"] = interior;
        }

        if (Attribute(element, "flags") is string flags)
        {
            int bits = 0;
            foreach (string flag in flags.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int bit = Array.IndexOf(Flags, flag.ToLowerInvariant());
                bits |= bit >= 0 ? 1 << bit : 0;
            }

            dictionary["F"] = new PdfInteger(bits);
        }

        if (Number(Attribute(element, "opacity")) is double opacity)
        {
            dictionary["CA"] = new PdfReal(Math.Clamp(opacity, 0, 1));
        }

        PdfDictionary border = [];
        if (Number(Attribute(element, "width")) is double width && width >= 0)
        {
            border["W"] = new PdfReal(width);
        }

        string? style = Attribute(element, "style");
        if (BorderStyles.FirstOrDefault(s => s.Xfdf == style).Pdf is string bs)
        {
            border["S"] = PdfName.Get(bs);
        }
        else if (style == "cloudy")
        {
            dictionary["BE"] = new PdfDictionary { ["S"] = PdfName.Get("C"), ["I"] = new PdfReal(Math.Clamp(Number(Attribute(element, "intensity")) ?? 1, 0, 2)) };
        }

        if (Numbers(Attribute(element, "dashes")) is { Length: > 0 } dashes)
        {
            border["D"] = Reals(dashes);
        }

        if (border.Count > 0)
        {
            dictionary["BS"] = border;
        }

        if (Attribute(element, "intent") is string intent && intent.Length > 0)
        {
            dictionary["IT"] = PdfName.Get(intent);
        }

        if (Attribute(element, "replyType") is "group")
        {
            dictionary["RT"] = PdfName.Get("Group");
        }

        if (Numbers(Attribute(element, "fringe")) is { Length: 4 } fringe)
        {
            dictionary["RD"] = Reals(fringe);
        }

        if (Attribute(element, "icon") is string icon && icon.Length > 0 && subtype is "Text" or "Stamp")
        {
            dictionary["Name"] = PdfName.Get(icon);
        }

        if (subtype == "Text" && Yes(Attribute(element, "open")))
        {
            dictionary["Open"] = PdfBoolean.True;
        }

        if (Numbers(Attribute(element, "coords")) is { Length: > 0 } coords && coords.Length % 8 == 0)
        {
            dictionary["QuadPoints"] = Reals(coords);
        }

        switch (subtype)
        {
            case "Line":
                if (Numbers(Attribute(element, "start")) is [double x1, double y1] && Numbers(Attribute(element, "end")) is [double x2, double y2])
                {
                    dictionary["L"] = Reals([x1, y1, x2, y2]);
                }

                dictionary["LE"] = Endings(element);
                if (Yes(Attribute(element, "caption")))
                {
                    dictionary["Cap"] = PdfBoolean.True;
                }

                break;
            case "PolyLine":
                dictionary["LE"] = Endings(element);
                break;
            case "FreeText":
                if (Justifications.FirstOrDefault(j => j.Xfdf == Attribute(element, "justification")) is { Xfdf: not null } justification && justification.Pdf != 0)
                {
                    dictionary["Q"] = new PdfInteger(justification.Pdf);
                }

                if (Numbers(Attribute(element, "callout")) is { Length: 4 or 6 } callout)
                {
                    dictionary["CL"] = Reals(callout);
                }

                if (Attribute(element, "head") is string head && head.Length > 0)
                {
                    dictionary["LE"] = PdfName.Get(head);
                }

                break;
            case "Caret" when Attribute(element, "symbol") is "paragraph" or "P":
                dictionary["Sy"] = PdfName.Get("P");
                break;
        }

        foreach (XElement child in element.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "contents":
                    dictionary["Contents"] = PdfString.FromText(child.Value);
                    break;
                case "contents-richtext" when child.HasElements:
                    string rich = string.Concat(child.Elements().Select(e => e.ToString(SaveOptions.DisableFormatting)));
                    dictionary["RC"] = PdfString.FromText(rich);
                    if (!dictionary.ContainsKey("Contents") && element.Elements().All(e => e.Name.LocalName != "contents"))
                    {
                        dictionary["Contents"] = PdfString.FromText(RichText.ToPlain(child.Nodes()));
                    }

                    break;
                case "defaultappearance":
                    dictionary["DA"] = PdfString.FromText(child.Value);
                    break;
                case "defaultstyle":
                    dictionary["DS"] = PdfString.FromText(child.Value);
                    break;
                case "vertices" when subtype is "Polygon" or "PolyLine" && Numbers(child.Value) is { Length: >= 4 } vertices && vertices.Length % 2 == 0:
                    dictionary["Vertices"] = Reals(vertices);
                    break;
                case "inklist" when subtype == "Ink":
                    PdfArray strokes = [];
                    foreach (XElement gesture in child.Elements().Where(e => e.Name.LocalName == "gesture"))
                    {
                        if (Numbers(gesture.Value) is { Length: >= 2 } points && points.Length % 2 == 0)
                        {
                            strokes.Add(Reals(points));
                        }
                    }

                    dictionary["InkList"] = strokes;
                    break;
            }
        }
    }

    private static XElement WriteElement(XName name, PdfFormComment comment, PdfDictionary dictionary, string? ownName, string? parent)
    {
        XElement element = new(name, new XAttribute("page", comment.PageIndex.ToString(Invariant)));
        PdfRectangle rect = PdfRectangle.FromArray(dictionary.Get<PdfArray>("Rect"))?.Normalize() ?? default;
        element.Add(new XAttribute("rect", Join([rect.Left, rect.Bottom, rect.Right, rect.Top])));
        dictionary["NM"] = ownName is null ? null : PdfString.FromText(ownName);
        foreach ((string xfdf, string pdf) in TextAttributes)
        {
            if (dictionary.GetText(pdf) is string text)
            {
                element.Add(new XAttribute(xfdf, XmlFormData.Clean(text)));
            }
        }

        if (Hex(dictionary.Get<PdfArray>("C")) is string color)
        {
            element.Add(new XAttribute("color", color));
        }

        if (Hex(dictionary.Get<PdfArray>("IC")) is string interior)
        {
            element.Add(new XAttribute("interior-color", interior));
        }

        if (dictionary.GetInt("F") is long bits && bits != 0)
        {
            element.Add(new XAttribute("flags", string.Join(",", Flags.Where((_, i) => (bits & (1L << i)) != 0))));
        }

        if (dictionary.GetNumber("CA") is double opacity && opacity != 1)
        {
            element.Add(new XAttribute("opacity", Format(opacity)));
        }

        // A cloudy border (/BE) takes the style's place: there is one attribute for both.
        PdfDictionary? effect = dictionary.Get<PdfDictionary>("BE") is PdfDictionary be && be.GetName("S")?.Value == "C" ? be : null;
        if (dictionary.Get<PdfDictionary>("BS") is PdfDictionary border)
        {
            if (border.GetNumber("W") is double width)
            {
                element.Add(new XAttribute("width", Format(width)));
            }

            string? s = border.GetName("S")?.Value;
            if (effect is null && BorderStyles.FirstOrDefault(b => b.Pdf == s).Xfdf is string style)
            {
                element.Add(new XAttribute("style", style));
            }

            if (border.Get<PdfArray>("D") is PdfArray dashes && Numbers(dashes) is { Length: > 0 } d)
            {
                element.Add(new XAttribute("dashes", Join(d)));
            }
        }
        else if (dictionary.Get<PdfArray>("Border") is { Count: >= 3 } old && old.GetNumber(2) is double oldWidth)
        {
            element.Add(new XAttribute("width", Format(oldWidth)));
        }

        if (effect is not null)
        {
            element.Add(new XAttribute("style", "cloudy"), new XAttribute("intensity", Format(effect.GetNumber("I") ?? 0)));
        }

        if (dictionary.GetName("IT")?.Value is string intent)
        {
            element.Add(new XAttribute("intent", XmlFormData.Clean(intent)));
        }

        if (parent is not null)
        {
            element.Add(new XAttribute("inreplyto", XmlFormData.Clean(parent)));
            element.Add(new XAttribute("replyType", dictionary.GetName("RT")?.Value == "Group" ? "group" : "reply"));
        }

        if (dictionary.Get<PdfArray>("RD") is PdfArray rd && Numbers(rd) is { Length: 4 } fringe)
        {
            element.Add(new XAttribute("fringe", Join(fringe)));
        }

        string subtype = dictionary.GetName("Subtype")?.Value ?? "";
        if (subtype is "Text" or "Stamp" && dictionary.GetName("Name")?.Value is string icon)
        {
            element.Add(new XAttribute("icon", XmlFormData.Clean(icon)));
        }

        if (subtype == "Text" && dictionary.GetBool("Open") == true)
        {
            element.Add(new XAttribute("open", "yes"));
        }

        if (dictionary.Get<PdfArray>("QuadPoints") is PdfArray quads && Numbers(quads) is { Length: > 0 } coords && coords.Length % 8 == 0)
        {
            element.Add(new XAttribute("coords", Join(coords)));
        }

        switch (subtype)
        {
            case "Line":
                if (dictionary.Get<PdfArray>("L") is PdfArray line && Numbers(line) is [double x1, double y1, double x2, double y2])
                {
                    element.Add(new XAttribute("start", Join([x1, y1])), new XAttribute("end", Join([x2, y2])));
                }

                WriteEndings(dictionary, element);
                if (dictionary.GetBool("Cap") == true)
                {
                    element.Add(new XAttribute("caption", "yes"));
                }

                break;
            case "PolyLine":
                WriteEndings(dictionary, element);
                break;
            case "FreeText":
                int q = (int)(dictionary.GetInt("Q") ?? 0);
                if (Justifications.FirstOrDefault(j => j.Pdf == q).Xfdf is string justification)
                {
                    element.Add(new XAttribute("justification", justification));
                }

                if (dictionary.Get<PdfArray>("CL") is PdfArray cl && Numbers(cl) is { Length: 4 or 6 } callout)
                {
                    element.Add(new XAttribute("callout", Join(callout)));
                }

                if (dictionary.GetName("LE")?.Value is string head)
                {
                    element.Add(new XAttribute("head", XmlFormData.Clean(head)));
                }

                break;
            case "Caret":
                element.Add(new XAttribute("symbol", dictionary.GetName("Sy")?.Value == "P" ? "paragraph" : "none"));
                break;
        }

        if (dictionary.GetText("Contents") is string contents)
        {
            element.Add(new XElement(name.Namespace + "contents", XmlFormData.Clean(contents)));
        }

        if (dictionary.GetText("RC") is string rich && RichElements(rich) is List<XElement> body)
        {
            // The empty text makes the element's content mixed, so the writer indents nothing inside it: white space there
            // would be read as part of the words.
            element.Add(new XElement(name.Namespace + "contents-richtext", new XText(""), body));
        }

        if (comment.PopupRectangle is PdfRectangle popup)
        {
            PdfRectangle p = popup.Normalize();
            XElement popupElement = new(name.Namespace + "popup", new XAttribute("page", comment.PageIndex.ToString(Invariant)), new XAttribute("rect", Join([p.Left, p.Bottom, p.Right, p.Top])));
            if (comment.PopupOpen)
            {
                popupElement.Add(new XAttribute("open", "yes"));
            }

            element.Add(popupElement);
        }

        if (subtype == "FreeText")
        {
            if (dictionary.GetText("DA") is string da)
            {
                element.Add(new XElement(name.Namespace + "defaultappearance", XmlFormData.Clean(da)));
            }

            if (dictionary.GetText("DS") is string ds)
            {
                element.Add(new XElement(name.Namespace + "defaultstyle", XmlFormData.Clean(ds)));
            }
        }

        if (subtype is "Polygon" or "PolyLine" && dictionary.Get<PdfArray>("Vertices") is PdfArray v && Numbers(v) is { Length: >= 4 } vertices && vertices.Length % 2 == 0)
        {
            element.Add(new XElement(name.Namespace + "vertices", Pairs(vertices)));
        }

        if (subtype == "Ink" && dictionary.Get<PdfArray>("InkList") is PdfArray ink)
        {
            XElement list = new(name.Namespace + "inklist");
            for (int i = 0; i < ink.Count; i++)
            {
                if (ink.Get<PdfArray>(i) is PdfArray stroke && Numbers(stroke) is { Length: >= 2 } points && points.Length % 2 == 0)
                {
                    list.Add(new XElement(name.Namespace + "gesture", Pairs(points)));
                }
            }

            element.Add(list);
        }

        return element;
    }

    /// <summary>Rich text (12.7.4.3.4) as XML elements, or <see langword="null"/> when it is not well-formed.</summary>
    private static List<XElement>? RichElements(string rich)
    {
        XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, ConformanceLevel = ConformanceLevel.Fragment };
        try
        {
            using StringReader text = new(rich);
            using XmlReader reader = XmlReader.Create(text, settings);
            List<XElement> elements = [];
            reader.MoveToContent();
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    elements.Add((XElement)XNode.ReadFrom(reader));
                }
                else
                {
                    reader.Read();
                }
            }

            return elements.Count > 0 ? elements : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static PdfArray Endings(XElement element)
    {
        string head = Attribute(element, "head") is { Length: > 0 } h ? h : "None";
        string tail = Attribute(element, "tail") is { Length: > 0 } t ? t : "None";
        return new PdfArray([PdfName.Get(head), PdfName.Get(tail)]);
    }

    private static void WriteEndings(PdfDictionary dictionary, XElement element)
    {
        if (dictionary.Get<PdfArray>("LE") is { Count: 2 } endings)
        {
            if (endings.Get<PdfName>(0)?.Value is string head && head != "None")
            {
                element.Add(new XAttribute("head", XmlFormData.Clean(head)));
            }

            if (endings.Get<PdfName>(1)?.Value is string tail && tail != "None")
            {
                element.Add(new XAttribute("tail", XmlFormData.Clean(tail)));
            }
        }
    }

    private static string? Attribute(XElement element, string name)
    {
        return element.Attribute(name)?.Value;
    }

    private static bool Yes(string? value)
    {
        return value is "yes" or "true" or "1";
    }

    private static double? Number(string? text)
    {
        return text is not null && double.TryParse(text, NumberStyles.Float, Invariant, out double value) && double.IsFinite(value) ? value : null;
    }

    /// <summary>Numbers separated by commas, semicolons or white space; <see langword="null"/> when one is not a number.</summary>
    private static double[]? Numbers(string? text)
    {
        if (text is null)
        {
            return null;
        }

        string[] parts = text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        double[] numbers = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (Number(parts[i]) is not double value)
            {
                return null;
            }

            numbers[i] = value;
        }

        return numbers;
    }

    private static double[]? Numbers(PdfArray array)
    {
        double[] numbers = new double[array.Count];
        for (int i = 0; i < array.Count; i++)
        {
            if (array.GetNumber(i) is not double value || !double.IsFinite(value))
            {
                return null;
            }

            numbers[i] = value;
        }

        return numbers;
    }

    private static PdfArray Reals(IEnumerable<double> numbers)
    {
        return new PdfArray(numbers.Select(n => (PdfObject)new PdfReal(n)));
    }

    private static string Format(double value)
    {
        return Math.Round(value, 4).ToString("0.####", Invariant);
    }

    private static string Join(IEnumerable<double> numbers)
    {
        return string.Join(",", numbers.Select(Format));
    }

    /// <summary>Points as <c>x,y;x,y</c>, as XFDF writes vertices and ink strokes.</summary>
    private static string Pairs(double[] numbers)
    {
        StringBuilder text = new();
        for (int i = 0; i + 1 < numbers.Length; i += 2)
        {
            text.Append(i == 0 ? "" : ";").Append(Format(numbers[i])).Append(',').Append(Format(numbers[i + 1]));
        }

        return text.ToString();
    }

    /// <summary>An XFDF colour, <c>#RRGGBB</c>, as an RGB array; <see langword="null"/> when it is not one.</summary>
    private static PdfArray? Color(string? text)
    {
        if (text is not { Length: 7 } || text[0] != '#' || !int.TryParse(text.AsSpan(1), NumberStyles.HexNumber, Invariant, out int rgb))
        {
            return null;
        }

        return Reals([((rgb >> 16) & 0xFF) / 255.0, ((rgb >> 8) & 0xFF) / 255.0, (rgb & 0xFF) / 255.0]);
    }

    /// <summary>A gray, RGB or CMYK colour array as <c>#RRGGBB</c>; <see langword="null"/> for none.</summary>
    private static string? Hex(PdfArray? array)
    {
        if (array is null || Numbers(array) is not double[] c)
        {
            return null;
        }

        double[]? rgb = c.Length switch
        {
            1 => [c[0], c[0], c[0]],
            3 => c,
            4 => [(1 - c[0]) * (1 - c[3]), (1 - c[1]) * (1 - c[3]), (1 - c[2]) * (1 - c[3])],
            _ => null,
        };
        return rgb is null ? null : string.Create(Invariant, $"#{Byte(rgb[0]):X2}{Byte(rgb[1]):X2}{Byte(rgb[2]):X2}");

        static int Byte(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);
    }
}
