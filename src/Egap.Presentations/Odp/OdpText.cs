using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>
/// Text in shapes (ODF 1.3 Part 3, 5 and 6: paragraphs, lists, spans, links, spaces, tabs, breaks and fields) as DrawingML
/// paragraphs (ECMA-376 Part 1, 21.1.2), each paragraph's and run's formatting resolved in full from the shape's style, the
/// paragraph's and the span's, so that a slide draws the same whatever its master holds.
/// </summary>
internal sealed class OdpText(OdpStyles styles, OdpPart part)
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace Presentation = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    private static readonly XNamespace Dr3dNs = "urn:oasis:names:tc:opendocument:xmlns:dr3d:1.0";

    // Names looked up for every run are kept: making one is a lookup of its own.
    private static readonly XName Opacity = LoExtNs + "opacity";
    private static readonly XName TextShadowName = FoNs + "text-shadow";
    private static readonly XName UnderlineColor = StyleNs + "text-underline-color";
    private static readonly XName UnderlineName = "u";

    private static readonly XName FoLanguageName = FoNs + "language";
    private static readonly XName FoCountryName = FoNs + "country";
    private static readonly XName FoFontWeightName = FoNs + "font-weight";
    private static readonly XName FoFontStyleName = FoNs + "font-style";
    private static readonly XName StyleTextLineThroughStyleName = StyleNs + "text-line-through-style";
    private static readonly XName StyleTextLineThroughTypeName = StyleNs + "text-line-through-type";
    private static readonly XName FoFontVariantName = FoNs + "font-variant";
    private static readonly XName FoTextTransformName = FoNs + "text-transform";
    private static readonly XName FoLetterSpacingName = FoNs + "letter-spacing";
    private static readonly XName StyleTextPositionName = StyleNs + "text-position";
    private static readonly XName StyleUseWindowFontColorName = StyleNs + "use-window-font-color";
    private static readonly XName FoColorName = FoNs + "color";
    private static readonly XName FoBackgroundColorName = FoNs + "background-color";

    private const double DefaultSize = 18;

    /// <summary>
    /// The paragraphs of a text container (a draw:text-box, a shape, a table cell): text:p, text:h and text:list, the shape's
    /// style (<paramref name="family"/>, <paramref name="styleName"/>) giving the defaults. Never empty: a container with no
    /// paragraph gives one empty paragraph in the shape's text formatting.
    /// </summary>
    public List<XElement> Paragraphs(XElement container, string family, string? styleName, string? outlinePrefix = null)
    {
        Shape shape = new(family, styleName, outlinePrefix);
        List<XElement> paragraphs = [];
        Walk(container, shape, paragraphs, level: -1, listStyle: null, depth: 0);
        if (paragraphs.Count == 0)
        {
            Dictionary<XName, string> text = TextProperties(shape, null, level: 0);
            paragraphs.Add(new XElement(A + "p", new XElement(A + "pPr", new XElement(A + "buNone")), RunProperties("endParaRPr", text, link: null)));
        }

        return paragraphs;
    }

    /// <summary>The plain text of a container, paragraphs joined by line feeds.</summary>
    public static string PlainText(XElement container)
    {
        StringBuilder text = new();
        foreach (XElement paragraph in container.Descendants().Where(e => e.Name == TextNs + "p" || e.Name == TextNs + "h"))
        {
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            text.Append(paragraph.Value);
        }

        return text.ToString();
    }

    /// <summary>A shape's text defaults: its style's family and name, and the prefix of its master's outline styles, if any.</summary>
    private sealed record Shape(string Family, string? StyleName, string? OutlinePrefix);

    private void Walk(XElement container, Shape shape, List<XElement> paragraphs, int level, XElement? listStyle, int depth)
    {
        if (depth > 32)
        {
            return;
        }

        foreach (XElement child in container.Elements())
        {
            part.Context.Count();
            if (child.Name == TextNs + "p" || child.Name == TextNs + "h")
            {
                paragraphs.Add(Paragraph(child, shape, level, listStyle, bullet: level >= 0));
            }
            else if (child.Name == TextNs + "list")
            {
                List(child, shape, paragraphs, level, listStyle, depth);
            }
            else if (child.Name == TextNs + "section" || child.Name == TextNs + "soft-page-break")
            {
                Walk(child, shape, paragraphs, level, listStyle, depth + 1);
            }
        }
    }

    /// <summary>A list's items, one level deeper than <paramref name="level"/>, in its own list style or the one around it.</summary>
    private void List(XElement list, Shape shape, List<XElement> paragraphs, int level, XElement? listStyle, int depth)
    {
        if (depth > 32)
        {
            return;
        }

        XElement? style = styles.ListStyle(part.Scope, list.Attr(TextNs, "style-name")) ?? listStyle
            ?? styles.StyleElement(part.Scope, shape.Family, shape.StyleName, TextNs + "list-style");
        int itemLevel = level + 1;
        int? start = null;
        foreach (XElement item in list.Elements())
        {
            bool header = item.Name == TextNs + "list-header";
            if (!header && item.Name != TextNs + "list-item")
            {
                continue;
            }

            // An item's own start value numbers it and the items after it (ODF 1.3 Part 3, 19.869.3).
            if (int.TryParse(item.Attr(TextNs, "start-value"), out int value) && value >= 0)
            {
                start = Math.Clamp(value, 1, 32767);
            }

            bool first = true;
            foreach (XElement inner in item.Elements())
            {
                part.Context.Count();
                if (inner.Name == TextNs + "p" || inner.Name == TextNs + "h")
                {
                    paragraphs.Add(Paragraph(inner, shape, itemLevel, style, bullet: first && !header, start));
                    first = false;
                }
                else if (inner.Name == TextNs + "list")
                {
                    List(inner, shape, paragraphs, itemLevel, style, depth + 1);
                    first = false;
                }
            }
        }
    }

    private XElement Paragraph(XElement p, Shape shape, int level, XElement? listStyle, bool bullet, int? start = null)
    {
        string? styleName = p.Attr(TextNs, "style-name");
        int lvl = Math.Clamp(level, 0, 8);
        (Dictionary<XName, string> props, IReadOnlyDictionary<XName, string> own) = ParagraphProperties(shape, styleName, lvl);
        Dictionary<XName, string> text = TextProperties(shape, styleName, lvl);
        XElement? levelStyle = level >= 0 ? LevelStyle(listStyle, lvl) : null;

        XElement pPr = new(A + "pPr");
        if (level > 0)
        {
            pPr.Add(new XAttribute("lvl", lvl));
        }

        long? marginLeft = OdpValues.Emus(props.Get(FoNs, "margin-left"));
        long? textIndent = OdpValues.Emus(props.Get(FoNs, "text-indent"));
        if (levelStyle?.Element(StyleNs + "list-level-properties") is { } levelProperties)
        {
            long? ownLeft = OdpValues.Emus(own.Get(FoNs, "margin-left"));
            long? ownIndent = OdpValues.Emus(own.Get(FoNs, "text-indent"));
            if (levelProperties.Element(StyleNs + "list-level-label-alignment") is { } alignment)
            {
                // Only the paragraph's own style replaces the level's margin and indent (ODF 1.3 Part 3, 17.20).
                marginLeft = ownLeft ?? OdpValues.Emus(alignment.Attr(FoNs, "margin-left")) ?? marginLeft;
                textIndent = ownIndent ?? OdpValues.Emus(alignment.Attr(FoNs, "text-indent")) ?? textIndent;
            }
            else if ((ownLeft ?? 0) == 0 && (ownIndent ?? 0) == 0)
            {
                // The label starts space-before past the paragraph's margin and the text a label's width after that (ODF 1.3
                // Part 3, 20.433 and 20.435). A paragraph style with a margin or indent of its own holds the whole of them, as
                // PowerPoint writes it.
                long before = OdpValues.Emus(levelProperties.Attr(TextNs, "space-before")) ?? 0;
                long label = OdpValues.Emus(levelProperties.Attr(TextNs, "min-label-width")) ?? 0;
                marginLeft = (marginLeft ?? 0) + before + label;
                textIndent = (textIndent ?? 0) - label;
            }
        }

        pPr.Add(new XAttribute("marL", Math.Clamp(marginLeft ?? 0, 0, 51206400)));
        pPr.Add(new XAttribute("indent", Math.Clamp(textIndent ?? 0, -51206400, 51206400)));
        pPr.Add(new XAttribute("algn", Alignment(props.Get(FoNs, "text-align"), props.Get(FoNs, "text-align-last"))));
        if (OdpValues.Emus(props.Get(StyleNs, "tab-stop-distance")) is { } tabDistance && tabDistance > 0)
        {
            pPr.Add(new XAttribute("defTabSz", Math.Min(tabDistance, 51206400)));
        }

        if (props.Get(StyleNs, "writing-mode") is "rl-tb" or "rl")
        {
            pPr.Add(new XAttribute("rtl", "1"));
        }

        string? lineHeight = props.Get(FoNs, "line-height");
        if (OdpValues.Percent(lineHeight) is { } percent)
        {
            pPr.Add(new XElement(A + "lnSpc", new XElement(A + "spcPct", new XAttribute("val", OdpGraphics.Thousandths(percent)))));
        }
        else if (OdpValues.Points(lineHeight) is { } exact)
        {
            pPr.Add(new XElement(A + "lnSpc", new XElement(A + "spcPts", new XAttribute("val", Hundredths(exact)))));
        }

        if (OdpValues.Points(props.Get(FoNs, "margin-top")) is { } above)
        {
            pPr.Add(new XElement(A + "spcBef", new XElement(A + "spcPts", new XAttribute("val", Hundredths(Math.Max(0, above))))));
        }

        if (OdpValues.Points(props.Get(FoNs, "margin-bottom")) is { } below)
        {
            pPr.Add(new XElement(A + "spcAft", new XElement(A + "spcPts", new XAttribute("val", Hundredths(Math.Max(0, below))))));
        }

        if (bullet && levelStyle is not null)
        {
            Bullet(pPr, levelStyle, text);
            if (start is { } number && pPr.Element(A + "buAutoNum") is { } auto)
            {
                auto.SetAttributeValue("startAt", number > 1 ? number : null);
            }
        }
        else
        {
            pPr.Add(new XElement(A + "buNone"));
        }

        if (TabStops(styleName, marginLeft ?? 0) is { } tabs)
        {
            pPr.Add(tabs);
        }

        XElement paragraph = new(A + "p", pPr);
        List<XElement> runs = [];
        if (Inline(p, text, runs, link: null, depth: 0, atStart: true))
        {
            TrimEnd(runs);
        }

        paragraph.Add(runs);
        paragraph.Add(RunProperties("endParaRPr", text, link: null));

        // ODF's least line height only takes effect above the text's own, about 1.2 times its largest size; DrawingML's
        // line spacing in points is exact, so a smaller one is left out.
        if (OdpValues.Points(props.Get(StyleNs, "line-height-at-least")) is { } least && pPr.Element(A + "lnSpc") is null)
        {
            long largest = paragraph.Elements().Select(e => e.Name == A + "endParaRPr" ? e : e.Element(A + "rPr"))
                .Max(r => r is null ? 0 : (long?)r.Attribute("sz") ?? 0);
            if (least * 100 > largest * 1.2)
            {
                pPr.AddFirst(new XElement(A + "lnSpc", new XElement(A + "spcPts", new XAttribute("val", Hundredths(least)))));
            }
        }

        return paragraph;
    }

    /// <summary>Removes the collapsed space that ends a paragraph (ODF 1.3 Part 3, 6.1.2).</summary>
    private static void TrimEnd(List<XElement> runs)
    {
        if (runs.Count == 0 || runs[^1].Name != A + "r" || runs[^1].Element(A + "t") is not { } text || !text.Value.EndsWith(' '))
        {
            return;
        }

        text.Value = text.Value[..^1];
        if (text.Value.Length == 0)
        {
            runs.RemoveAt(runs.Count - 1);
        }
    }

    /// <summary>The runs of a paragraph's content, in order: text, spans, links, spaces, tabs, breaks and fields.</summary>
    private bool Inline(XElement element, Dictionary<XName, string> text, List<XElement> runs, XElement? link, int depth, bool atStart)
    {
        if (depth > 32)
        {
            return atStart;
        }

        foreach (XNode node in element.Nodes())
        {
            if (node is XText literal)
            {
                string value = Collapse(literal.Value, ref atStart);
                if (value.Length > 0)
                {
                    runs.Add(Run(value, text, link));
                }

                continue;
            }

            if (node is not XElement child)
            {
                continue;
            }

            part.Context.Count();
            XName name = child.Name;
            if (name == TextNs + "span")
            {
                Dictionary<XName, string> spanText = Layer(text, styles.Own(part.Scope, "text", child.Attr(TextNs, "style-name"), StyleNs + "text-properties"));
                atStart = Inline(child, spanText, runs, link, depth + 1, atStart);
            }
            else if (name == TextNs + "a")
            {
                string? href = child.Attr(XLinkNs, "href");
                atStart = Inline(child, text, runs, href is { Length: > 0 } ? part.Hyperlink(href) : link, depth + 1, atStart);
            }
            else if (name == DrawNs + "frame" && child.Element(DrawNs + "object") is { } embedded && part.Formula(embedded) is { } formula)
            {
                // An equation object set in the line: an equation (a14:m) in the text's formatting.
                XElement math = Egap.Documents.OfficeMath.Omml.Write(formula);
                foreach (XElement mathRun in math.DescendantsAndSelf().Where(e => e.Name.LocalName == "r" && e.Name.Namespace != A).ToList())
                {
                    XElement rPr = RunProperties("rPr", text, link: null);
                    if (mathRun.Elements().FirstOrDefault(e => e.Name.LocalName == "rPr") is { } mathProperties)
                    {
                        mathProperties.AddAfterSelf(rPr);
                    }
                    else
                    {
                        mathRun.AddFirst(rPr);
                    }
                }

                runs.Add(new XElement(PptxNames.A14 + "m", math));
                atStart = false;
            }
            else if (name == TextNs + "s")
            {
                int count = Math.Clamp(int.TryParse(child.Attr(TextNs, "c"), out int c) ? c : 1, 1, 1000);
                runs.Add(Run(new string(' ', count), text, link));
                atStart = false;
            }
            else if (name == TextNs + "tab")
            {
                runs.Add(Run("\t", text, link));
                atStart = false;
            }
            else if (name == TextNs + "line-break")
            {
                runs.Add(new XElement(A + "br", RunProperties("rPr", text, link)));
                atStart = true;
            }
            else if (name == TextNs + "page-number")
            {
                runs.Add(Field("slidenum", part.SlideNumber is { } number ? number.ToString(CultureInfo.InvariantCulture) : "‹#›", text, link));
                atStart = false;
            }
            else if (name == TextNs + "date" || name == TextNs + "time" || name == Presentation + "date-time")
            {
                string shown = child.Value.Length > 0 ? child.Value : part.DateTimeText ?? "";
                runs.Add(Field(part.SlideNumber is null ? "datetimeFigureOut" : "datetime1", shown, text, link));
                atStart = false;
            }
            else if (name == Presentation + "footer")
            {
                if (part.FooterText is { Length: > 0 } footer)
                {
                    runs.Add(Run(footer, text, link));
                    atStart = false;
                }
            }
            else if (name == Presentation + "header")
            {
                if (part.HeaderText is { Length: > 0 } header)
                {
                    runs.Add(Run(header, text, link));
                    atStart = false;
                }
            }
            else if (name.Namespace == TextNs && name.LocalName is "bookmark" or "bookmark-start" or "bookmark-end" or "reference-mark" or "reference-mark-start"
                or "reference-mark-end" or "soft-page-break" or "note" or "annotation" or "annotation-end" or "change" or "change-start" or "change-end" or "toc-mark"
                or "alphabetical-index-mark" or "user-index-mark" || name.Namespace == OfficeNs)
            {
                continue;
            }
            else if (name.Namespace == DrawNs || name.Namespace == SvgNs || name.Namespace == Dr3dNs)
            {
                part.Context.Warn("Pictures and shapes set in a line of text are left out.");
            }
            else
            {
                // Other fields and wrappers show the text they hold.
                atStart = Inline(child, text, runs, link, depth + 1, atStart);
            }
        }

        return atStart;
    }

    /// <summary>
    /// White space collapsed to single spaces, as ODF's text does (ODF 1.3 Part 3, 6.1.2); none at a paragraph's start.
    /// <paramref name="atStart"/> says whether a space here would add to one already there, and then whether the text
    /// ends in one.
    /// </summary>
    private static string Collapse(string value, ref bool atStart)
    {
        StringBuilder text = new(value.Length);
        bool space = atStart;
        foreach (char c in value)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                if (!space)
                {
                    text.Append(' ');
                    space = true;
                }

                continue;
            }

            text.Append(char.IsControl(c) ? ' ' : c);
            space = false;
        }

        atStart = space;
        return text.ToString();
    }

    private XElement Run(string value, Dictionary<XName, string> text, XElement? link) =>
        new(A + "r", RunProperties("rPr", text, link), new XElement(A + "t", value));

    private XElement Field(string type, string value, Dictionary<XName, string> text, XElement? link) =>
        new(A + "fld", new XAttribute("id", "{" + FieldId(type) + "}"), new XAttribute("type", type), RunProperties("rPr", text, link), new XElement(A + "t", value));

    private static string FieldId(string type) => type == "slidenum" ? "6A3B9E21-4C0D-4F7A-9B8E-2D5C1F0A7E31" : "B2E5C8D4-7A1F-4E39-8C6B-0F3D9A2E5B17";

    /// <summary>A run's properties (a:rPr, a:endParaRPr) from resolved text properties.</summary>
    private XElement RunProperties(string elementName, Dictionary<XName, string> text, XElement? link)
    {
        XElement rPr = new(A + elementName);
        if (text.GetValueOrDefault(FoLanguageName) is { Length: > 0 } language && language != "zxx" && language != "none")
        {
            string country = text.GetValueOrDefault(FoCountryName) is { Length: > 0 } c && c != "none" ? "-" + c : "";
            rPr.Add(new XAttribute("lang", language + country));
        }

        double size = Size(text);
        rPr.Add(new XAttribute("sz", Math.Clamp((long)Math.Round(size * 100), 100, 400000)));
        if (text.GetValueOrDefault(FoFontWeightName) is { } weight)
        {
            rPr.Add(new XAttribute("b", weight is "bold" || (int.TryParse(weight, out int w) && w >= 600) ? "1" : "0"));
        }

        if (text.GetValueOrDefault(FoFontStyleName) is { } style)
        {
            rPr.Add(new XAttribute("i", style is "italic" or "oblique" ? "1" : "0"));
        }

        if (Underline(text) is { } underline)
        {
            rPr.Add(new XAttribute("u", underline));
        }

        if (text.GetValueOrDefault(StyleTextLineThroughStyleName) is { } strike)
        {
            rPr.Add(new XAttribute("strike", strike == "none" ? "noStrike" : text.GetValueOrDefault(StyleTextLineThroughTypeName) == "double" ? "dblStrike" : "sngStrike"));
        }

        if (text.GetValueOrDefault(FoFontVariantName) == "small-caps")
        {
            rPr.Add(new XAttribute("cap", "small"));
        }
        else if (text.GetValueOrDefault(FoTextTransformName) == "uppercase")
        {
            rPr.Add(new XAttribute("cap", "all"));
        }

        if (OdpValues.Points(text.GetValueOrDefault(FoLetterSpacingName)) is { } spacing && spacing != 0)
        {
            rPr.Add(new XAttribute("spc", Math.Clamp((long)Math.Round(spacing * 100), -400000, 400000)));
        }

        if (Baseline(text.GetValueOrDefault(StyleTextPositionName)) is { } baseline && baseline != 0)
        {
            rPr.Add(new XAttribute("baseline", baseline));
        }

        // The window's colour is opaque: LibreOffice writes an opacity of 0 % beside it.
        bool window = text.GetValueOrDefault(StyleUseWindowFontColorName) == "true";
        string color = !window ? OdpValues.Hex(text.GetValueOrDefault(FoColorName)) ?? "000000" : "000000";
        rPr.Add(OdpGraphics.Solid(color, window ? null : OdpValues.Percent(text.GetValueOrDefault(Opacity))));
        if (TextShadow(text.GetValueOrDefault(TextShadowName)) is { } shadow)
        {
            rPr.Add(shadow);
        }

        if (OdpValues.Hex(text.GetValueOrDefault(FoBackgroundColorName)) is { } highlight)
        {
            rPr.Add(new XElement(A + "highlight", OdpGraphics.Color(highlight)));
        }

        if (rPr.Attribute(UnderlineName) is { Value: not "none" } && OdpValues.Hex(text.GetValueOrDefault(UnderlineColor)) is { } underlineColor)
        {
            rPr.Add(new XElement(A + "uFill", OdpGraphics.Solid(underlineColor)));
        }

        if (Font(text, "") is { } latin)
        {
            rPr.Add(new XElement(A + "latin", new XAttribute("typeface", latin)));
        }

        if (Font(text, "-asian") is { } asian)
        {
            rPr.Add(new XElement(A + "ea", new XAttribute("typeface", asian)));
        }

        if (Font(text, "-complex") is { } complex)
        {
            rPr.Add(new XElement(A + "cs", new XAttribute("typeface", complex)));
        }

        if (link is not null && elementName == "rPr")
        {
            rPr.Add(new XElement(link));
        }

        return rPr;
    }

    /// <summary>
    /// A text shadow (fo:text-shadow: "x y", with a colour or a blur, XSL 7.17.5) as an outer shadow; the first of several.
    /// </summary>
    private static XElement? TextShadow(string? value)
    {
        if (value is null or "none")
        {
            return null;
        }

        string? color = null;
        List<double> lengths = [];
        foreach (string token in value.Split(',')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (OdpValues.Hex(token) is { } hex)
            {
                color = hex;
            }
            else if (OdpValues.Points(token) is { } length && lengths.Count < 3)
            {
                lengths.Add(Math.Clamp(length, -4000, 4000));
            }
        }

        if (lengths.Count < 2)
        {
            return null;
        }

        double distance = Math.Sqrt((lengths[0] * lengths[0]) + (lengths[1] * lengths[1]));
        double direction = distance == 0 ? 0 : (Math.Atan2(lengths[1], lengths[0]) * 180 / Math.PI + 360) % 360;
        return new XElement(A + "effectLst", new XElement(A + "outerShdw",
            new XAttribute("blurRad", (long)Math.Round(Math.Max(0, lengths.Count > 2 ? lengths[2] : 0) * OdpValues.Emu)),
            new XAttribute("dist", (long)Math.Round(distance * OdpValues.Emu)),
            new XAttribute("dir", (long)Math.Round(direction * 60000) % 21600000),
            new XAttribute("algn", "tl"), new XAttribute("rotWithShape", "0"),
            OdpGraphics.Color(color ?? "000000", color is null ? 40 : null)));
    }

    /// <summary>A bullet or number for a list level style (text:list-level-style-bullet, -number or -image).</summary>
    private void Bullet(XElement pPr, XElement level, Dictionary<XName, string> paragraphText)
    {
        XElement? bulletText = level.Element(StyleNs + "text-properties");
        if (OdpValues.Hex(bulletText?.Attr(FoNs, "color")) is { } color && bulletText?.Attr(StyleNs, "use-window-font-color") != "true")
        {
            pPr.Add(new XElement(A + "buClr", OdpGraphics.Color(color)));
        }

        double? relative = OdpValues.Percent(level.Attr(TextNs, "bullet-relative-size")) ?? OdpValues.Percent(bulletText?.Attr(FoNs, "font-size"));
        if (relative is { } share && share > 0)
        {
            pPr.Add(new XElement(A + "buSzPct", new XAttribute("val", OdpGraphics.Thousandths(Math.Clamp(share, 25, 400)))));
        }

        switch (level.Name.LocalName)
        {
            case "list-level-style-number":
                {
                    string format = level.Attr(StyleNs, "num-format") ?? "1";
                    if (format.Length == 0)
                    {
                        pPr.Add(new XElement(A + "buNone"));
                        return;
                    }

                    AddBulletFont(pPr, bulletText, null);
                    string prefix = level.Attr(StyleNs, "num-prefix") ?? "";
                    string suffix = level.Attr(StyleNs, "num-suffix") ?? "";
                    string kind = format switch
                    {
                        "a" => "alphaLc",
                        "A" => "alphaUc",
                        "i" => "romanLc",
                        "I" => "romanUc",
                        _ => "arabic",
                    };
                    string punctuation = (prefix, suffix) switch
                    {
                        ("(", ")") => "ParenBoth",
                        (_, ")") => "ParenR",
                        (_, "") when kind == "arabic" => "Plain",
                        (_, "-") when kind == "arabic" => "Plain",
                        _ => "Period",
                    };
                    XElement number = new(A + "buAutoNum", new XAttribute("type", kind + punctuation));
                    if (int.TryParse(level.Attr(TextNs, "start-value"), out int start) && start > 1)
                    {
                        number.Add(new XAttribute("startAt", Math.Min(start, 32767)));
                    }

                    pPr.Add(number);
                    return;
                }

            case "list-level-style-bullet":
                {
                    string character = level.Attr(TextNs, "bullet-char") is { Length: > 0 } c ? c : "•";
                    AddBulletFont(pPr, bulletText, paragraphText);
                    pPr.Add(new XElement(A + "buChar", new XAttribute("char", character)));
                    return;
                }

            case "list-level-style-image":
                if (level.Attr(XLinkNs, "href") is { } href && part.Image(href) is { } id)
                {
                    pPr.Add(new XElement(A + "buBlip", new XElement(A + "blip", new XAttribute(PptxNames.R + "embed", id))));
                    return;
                }

                pPr.Add(new XElement(A + "buChar", new XAttribute("char", "•")));
                return;
            default:
                pPr.Add(new XElement(A + "buNone"));
                return;
        }
    }

    private void AddBulletFont(XElement pPr, XElement? bulletText, Dictionary<XName, string>? fallback)
    {
        string? family = bulletText?.Attr(FoNs, "font-family") is { } explicitFamily ? OdpStyles.Unquote(explicitFamily)
            : bulletText?.Attr(StyleNs, "font-name") is { } fontName ? styles.FontFamily(fontName) : null;
        if (family is null && fallback is not null)
        {
            family = Font(fallback, "");
        }

        if (family is not null)
        {
            pPr.Add(new XElement(A + "buFont", new XAttribute("typeface", family)));
        }
    }

    /// <summary>
    /// The paragraph's tab stops (style:tab-stops), or null when it sets none. ODF counts them from the paragraph's margin,
    /// DrawingML from the text box's edge.
    /// </summary>
    private XElement? TabStops(string? styleName, long marginLeft)
    {
        XElement? stops = styles.StyleElement(part.Scope, "paragraph", styleName, StyleNs + "tab-stops");
        if (stops is null || !stops.HasElements)
        {
            return null;
        }

        XElement list = new(A + "tabLst");
        foreach (XElement stop in stops.Elements(StyleNs + "tab-stop").Take(32))
        {
            if (OdpValues.Emus(stop.Attr(StyleNs, "position")) is not { } position)
            {
                continue;
            }

            string align = stop.Attr(StyleNs, "type") switch
            {
                "center" => "ctr",
                "right" => "r",
                "char" => "dec",
                _ => "l",
            };
            list.Add(new XElement(A + "tab", new XAttribute("pos", Math.Clamp(position + Math.Clamp(marginLeft, 0, 51206400), 0, 51206400)), new XAttribute("algn", align)));
        }

        return list.HasElements ? list : null;
    }

    /// <summary>
    /// A paragraph's properties: the paragraph defaults, the shape's style, its outline level's style, then the paragraph's own,
    /// which are also returned by themselves.
    /// </summary>
    private (Dictionary<XName, string> All, IReadOnlyDictionary<XName, string> Own) ParagraphProperties(Shape shape, string? styleName, int level)
    {
        XName kind = StyleNs + "paragraph-properties";
        Dictionary<XName, string> props = new(styles.Properties(part.Scope, "paragraph", null, kind));
        Copy(props, styles.Properties(part.Scope, shape.Family, shape.StyleName, kind));
        if (OutlineStyle(shape, level) is { } outline)
        {
            Copy(props, styles.Own(part.Scope, "presentation", outline, kind));
        }

        IReadOnlyDictionary<XName, string> own = styles.Own(part.Scope, "paragraph", styleName, kind);
        Copy(props, own);
        return (props, own);
    }

    /// <summary>A paragraph's text properties, in the same order; font sizes in percent taken against what they override.</summary>
    private Dictionary<XName, string> TextProperties(Shape shape, string? styleName, int level)
    {
        XName kind = StyleNs + "text-properties";
        Dictionary<XName, string> text = Layer([], styles.Properties(part.Scope, "paragraph", null, kind));
        text = Layer(text, styles.Properties(part.Scope, shape.Family, shape.StyleName, kind));
        if (OutlineStyle(shape, level) is { } outline)
        {
            text = Layer(text, styles.Own(part.Scope, "presentation", outline, kind));
        }

        return Layer(text, styles.Own(part.Scope, "paragraph", styleName, kind));
    }

    /// <summary>The master's outline style for a level of an outline placeholder (such as "Default-outline2"), or null.</summary>
    private string? OutlineStyle(Shape shape, int level)
    {
        if (shape.OutlinePrefix is not { } prefix || level <= 0)
        {
            return null;
        }

        string name = prefix + "-outline" + (level + 1).ToString(CultureInfo.InvariantCulture);
        return styles.Style(part.Scope, "presentation", name) is not null ? name : null;
    }

    /// <summary>Text properties with another layer over them, a percent font size taken against the size below.</summary>
    private static Dictionary<XName, string> Layer(Dictionary<XName, string> below, IReadOnlyDictionary<XName, string> above)
    {
        Dictionary<XName, string> result = new(below);
        OdpStyles.Override(result, (ns, local) => above.ContainsKey(ns + local));
        foreach ((XName name, string value) in above)
        {
            if (name == FoNs + "font-size" && OdpValues.Percent(value) is { } percent)
            {
                double baseSize = OdpValues.Points(below.Get(FoNs, "font-size")) ?? DefaultSize;
                result[name] = (baseSize * percent / 100).ToString("0.###", CultureInfo.InvariantCulture) + "pt";
                continue;
            }

            result[name] = value;
        }

        return result;
    }

    private static void Copy(Dictionary<XName, string> into, IReadOnlyDictionary<XName, string> from)
    {
        foreach ((XName name, string value) in from)
        {
            into[name] = value;
        }
    }

    private static double Size(Dictionary<XName, string> text) => Math.Clamp(OdpValues.Points(text.Get(FoNs, "font-size")) ?? DefaultSize, 1, 4000);

    private string? Font(Dictionary<XName, string> text, string script)
    {
        if (text.Get(FoNs, "font-family" + script) is { Length: > 0 } family && script.Length == 0)
        {
            return OdpStyles.Unquote(family);
        }

        if (script.Length > 0 && text.Get(StyleNs, "font-family" + script) is { Length: > 0 } scriptFamily)
        {
            return OdpStyles.Unquote(scriptFamily);
        }

        return text.Get(StyleNs, "font-name" + script) is { Length: > 0 } name ? styles.FontFamily(name) : null;
    }

    private static string? Underline(Dictionary<XName, string> text)
    {
        string? style = text.Get(StyleNs, "text-underline-style");
        if (style is null)
        {
            return null;
        }

        if (style == "none")
        {
            return "none";
        }

        bool bold = text.Get(StyleNs, "text-underline-width") is "bold" or "thick";
        bool doubled = text.Get(StyleNs, "text-underline-type") == "double";
        return style switch
        {
            "dotted" => bold ? "dottedHeavy" : "dotted",
            "dash" => bold ? "dashHeavy" : "dash",
            "long-dash" => bold ? "dashLongHeavy" : "dashLong",
            "dot-dash" => bold ? "dotDashHeavy" : "dotDash",
            "dot-dot-dash" => bold ? "dotDotDashHeavy" : "dotDotDash",
            "wave" => doubled ? "wavyDbl" : bold ? "wavyHeavy" : "wavy",
            _ => doubled ? "dbl" : bold ? "heavy" : "sng",
        };
    }

    /// <summary>A text position (style:text-position: "super", "sub" or a percent raise, then a size) as a baseline shift in thousandths of a percent.</summary>
    private static long? Baseline(string? position)
    {
        if (string.IsNullOrWhiteSpace(position))
        {
            return null;
        }

        string first = position.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        double? raise = first switch
        {
            "super" => 30,
            "sub" => -25,
            _ => OdpValues.Percent(first),
        };
        return raise is { } value ? (long)Math.Round(Math.Clamp(value, -100, 100) * 1000) : null;
    }

    private static string Alignment(string? align, string? last) => align switch
    {
        "center" => "ctr",
        "end" or "right" => "r",
        "justify" => last == "justify" ? "dist" : "just",
        _ => "l",
    };

    private static long Hundredths(double points) => Math.Clamp((long)Math.Round(points * 100), 0, 158400);

    /// <summary>The level element (1-based text:level) of a list style for a 0-based level, or the nearest level it has.</summary>
    private static XElement? LevelStyle(XElement? listStyle, int level)
    {
        if (listStyle is null)
        {
            return null;
        }

        XElement? best = null;
        foreach (XElement candidate in listStyle.Elements())
        {
            if (!candidate.Name.LocalName.StartsWith("list-level-style-", StringComparison.Ordinal))
            {
                continue;
            }

            int number = int.TryParse(candidate.Attr(TextNs, "level"), out int n) ? n : 1;
            if (number == level + 1)
            {
                return candidate;
            }

            if (number <= level + 1)
            {
                best = candidate;
            }
        }

        return best;
    }
}
