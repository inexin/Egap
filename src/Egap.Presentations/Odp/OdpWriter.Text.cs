using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egami.Pixels;

using Egap.Documents.DrawingML;
using Egap.Presentations.Drawing;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

using Theme = Egap.Documents.Theme;

namespace Egap.Presentations.Odp;

/// <summary>
/// The writer's text: each paragraph with its properties written out in full (margins, indent, alignment, spacing, tab stops),
/// each run with its own (fonts, size, weight, slant, lines, colour, position), and each bullet or number as a list of its own.
/// </summary>
internal sealed partial class OdpWriter
{
    private const double DefaultInsetSide = 91440, DefaultInsetEnd = 45720;

    /// <summary>A text frame's paragraphs as ODF paragraphs, each bulleted or numbered one inside a text:list.</summary>
    private List<XElement> TextContent(TextFrame frame, Sheet sheet)
    {
        List<XElement> result = [];
        int[] counts = new int[9];
        string?[] schemes = new string?[9];
        int[] starts = new int[9];
        foreach (XElement p in frame.Paragraphs)
        {
            XElement? pPr = p.Element(A + "pPr");
            int level = Math.Clamp((int)(PptxNames.Long(pPr, "lvl") ?? 0), 0, 8);
            XElement?[] chain = frame.Chain(pPr, level);
            RunLook mark = TextRuns.Look(p.Element(A + "endParaRPr"), chain, frame, 1);
            RunLook? first = null;
            XElement paragraph = new(TextNs + "p");
            bool hasText = Inline(p, chain, frame, sheet, paragraph, ref first);
            KeepLastSpace(paragraph);
            RunLook lead = first ?? mark;
            paragraph.Add(new XAttribute(TextNs + "style-name", sheet.Styles.Style("paragraph",
                ParagraphProperties(chain, lead, level), TextProperties(mark, frame.Theme))));

            XElement? kind = hasText ? Bullets.Kind(chain) : null;
            for (int deeper = level + 1; deeper < 9; deeper++)
            {
                if (hasText)
                {
                    counts[deeper] = 0;
                    schemes[deeper] = null;
                }
            }

            if (kind is null)
            {
                if (hasText)
                {
                    counts[level] = 0;
                    schemes[level] = null;
                }

                if (level == 0)
                {
                    result.Add(paragraph);
                    continue;
                }

                // A paragraph below the first level without a bullet: in its nested lists as a header, which shows none.
                XElement header = new(TextNs + "list-header", paragraph);
                for (int depth = level; depth > 0; depth--)
                {
                    header = new XElement(TextNs + "list-item", new XElement(TextNs + "list", header));
                }

                result.Add(new XElement(TextNs + "list", header));
                continue;
            }

            int number = 1;
            if (kind.Name.LocalName == "buAutoNum")
            {
                string scheme = (string?)kind.Attribute("type") ?? "arabicPeriod";
                int start = (int)Math.Clamp(PptxNames.Long(kind, "startAt") ?? 1, 0, 32767);
                // A new scheme or a new start begins the numbers again, as when the slide is drawn.
                counts[level] = schemes[level] == scheme && starts[level] == start ? counts[level] + 1 : start;
                schemes[level] = scheme;
                starts[level] = start;
                number = counts[level];
            }
            else
            {
                counts[level] = 0;
                schemes[level] = null;
            }

            XElement levelStyle = ListLevel(kind, chain, lead, frame, sheet, level, number);
            string listStyle = sheet.Styles.List([levelStyle]);

            // A paragraph at level n sits in n + 1 nested lists, as PowerPoint writes it.
            XElement inner = new(TextNs + "list-item", paragraph);
            for (int depth = level; depth > 0; depth--)
            {
                inner = new XElement(TextNs + "list-item", new XElement(TextNs + "list", inner));
            }

            result.Add(new XElement(TextNs + "list", new XAttribute(TextNs + "style-name", listStyle), inner));
        }

        return result;
    }

    /// <summary>A paragraph's runs, breaks and fields into <paramref name="paragraph"/>; true when it has any text.</summary>
    private bool Inline(XElement p, XElement?[] chain, TextFrame frame, Sheet sheet, XElement paragraph, ref RunLook? first)
    {
        bool hasText = false;
        foreach (XElement child in p.Elements())
        {
            if (child.Name == PptxNames.A14 + "m")
            {
                // An equation: its text, in its runs' look; ODF's formula objects are left for later.
                RunLook mathLook = TextRuns.Look(child.Descendants(A + "rPr").FirstOrDefault(), chain, frame, 1);
                string mathText = string.Concat(child.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
                if (mathText.Length > 0)
                {
                    paragraph.Add(Span(mathText, mathLook, frame, sheet));
                    first ??= mathLook;
                    hasText = true;
                }

                continue;
            }

            if (child.Name.Namespace != A)
            {
                continue;
            }

            switch (child.Name.LocalName)
            {
                case "br":
                    paragraph.Add(new XElement(TextNs + "line-break"));
                    break;
                case "r":
                    {
                        RunLook look = TextRuns.Look(child.Element(A + "rPr"), chain, frame, 1);
                        string text = (string?)child.Element(A + "t") ?? "";
                        first ??= look;
                        hasText |= text.Length > 0;
                        XElement span = Span(text, look, frame, sheet);
                        paragraph.Add(Linked(span, child.Element(A + "rPr")?.Element(A + "hlinkClick"), sheet));
                        break;
                    }

                case "fld":
                    {
                        RunLook look = TextRuns.Look(child.Element(A + "rPr"), chain, frame, 1);
                        string type = (string?)child.Attribute("type") ?? "";
                        string text = Fields.Text(type, (string?)child.Element(A + "t") ?? "", frame.Fields, TextRuns.Culture(look.Language));
                        first ??= look;
                        hasText |= text.Length > 0;
                        XElement span = new(TextNs + "span", new XAttribute(TextNs + "style-name", sheet.Styles.Style("text", TextProperties(look, frame.Theme))));
                        if (type == "slidenum")
                        {
                            span.Add(new XElement(TextNs + "page-number", new XAttribute(TextNs + "select-page", "current"), text));
                        }
                        else if (type.StartsWith("datetime", StringComparison.Ordinal))
                        {
                            span.Add(new XElement(TextNs + "date", new XAttribute(TextNs + "fixed", "false"), text));
                        }
                        else
                        {
                            Characters(span, text);
                        }

                        paragraph.Add(span);
                        break;
                    }
            }
        }

        return hasText;
    }

    /// <summary>A run as text:span in its own text style.</summary>
    private XElement Span(string text, RunLook look, TextFrame frame, Sheet sheet)
    {
        XElement span = new(TextNs + "span", new XAttribute(TextNs + "style-name", sheet.Styles.Style("text", TextProperties(look, frame.Theme))));
        Characters(span, text);
        return span;
    }

    /// <summary>A run inside text:a when it links to an address or a slide.</summary>
    private XElement Linked(XElement span, XElement? link, Sheet sheet)
    {
        return LinkTarget(sheet.Page.PartName, link) is { } href
            ? new XElement(TextNs + "a", new XAttribute(XLinkNs + "type", "simple"), new XAttribute(XLinkNs + "href", href), span)
            : span;
    }

    /// <summary>A space a paragraph ends with as text:s: written as a character, it would be dropped (ODF 1.3 Part 3, 6.1.2).</summary>
    private static void KeepLastSpace(XElement paragraph)
    {
        if (paragraph.DescendantNodes().LastOrDefault() is XText { Value: [.., ' '] } text)
        {
            text.AddAfterSelf(new XElement(TextNs + "s"));
            if (text.Value.Length == 1)
            {
                text.Remove();
            }
            else
            {
                text.Value = text.Value[..^1];
            }
        }
    }

    /// <summary>Text as ODF characters: runs of spaces as text:s, tabs as text:tab and line breaks as text:line-break.</summary>
    private static void Characters(XElement target, string text)
    {
        StringBuilder plain = new();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == ' ')
            {
                int run = 1;
                while (i + run < text.Length && text[i + run] == ' ')
                {
                    run++;
                }

                // One space stays a space when it follows other text; the rest (and any at the start) are text:s.
                int kept = i > 0 && plain.Length > 0 ? 1 : 0;
                plain.Append(' ', kept);
                if (run - kept > 0)
                {
                    Flush();
                    XElement spaces = new(TextNs + "s");
                    if (run - kept > 1)
                    {
                        spaces.Add(new XAttribute(TextNs + "c", run - kept));
                    }

                    target.Add(spaces);
                }

                i += run;
                continue;
            }

            if (c == '\t')
            {
                Flush();
                target.Add(new XElement(TextNs + "tab"));
            }
            else if (c is '\n' or '\v' or '\r')
            {
                Flush();
                target.Add(new XElement(TextNs + "line-break"));
            }
            else if (!char.IsControl(c) || c == '­')
            {
                plain.Append(c);
            }

            i++;
        }

        Flush();

        void Flush()
        {
            if (plain.Length > 0)
            {
                target.Add(new XText(plain.ToString()));
                plain.Clear();
            }
        }
    }

    /// <summary>A paragraph's properties as style:paragraph-properties.</summary>
    private static XElement ParagraphProperties(XElement?[] chain, RunLook lead, int level)
    {
        _ = level;
        XElement properties = new(StyleNs + "paragraph-properties");
        double marL = Number(chain, "marL") ?? 0, indent = Number(chain, "indent") ?? 0, marR = Number(chain, "marR") ?? 0;
        properties.Add(new XAttribute(FoNs + "margin-left", In(marL)), new XAttribute(FoNs + "margin-right", In(marR)), new XAttribute(FoNs + "text-indent", In(indent)));

        string algn = Attribute(chain, "algn") ?? "l";
        properties.Add(new XAttribute(FoNs + "text-align", algn switch
        {
            "ctr" => "center",
            "r" => "end",
            "just" or "justLow" or "dist" or "thaiDist" => "justify",
            _ => "start",
        }));
        if (algn is "dist" or "thaiDist")
        {
            properties.Add(new XAttribute(FoNs + "text-align-last", "justify"));
        }

        XElement? lineSpacing = Bullets.First(chain, "lnSpc");
        if (PptxNames.Long(lineSpacing?.Element(A + "spcPts"), "val") is long points)
        {
            properties.Add(new XAttribute(FoNs + "line-height", Pt(points / 100.0)));
        }
        else if (PptxNames.Percent(lineSpacing?.Element(A + "spcPct"), "val") is double percent)
        {
            properties.Add(new XAttribute(FoNs + "line-height", Percent(percent / 100000.0)));
        }
        else
        {
            properties.Add(new XAttribute(FoNs + "line-height", "100%"));
        }

        properties.Add(new XAttribute(FoNs + "margin-top", Pt(Spacing(chain, "spcBef", lead))));
        properties.Add(new XAttribute(FoNs + "margin-bottom", Pt(Spacing(chain, "spcAft", lead))));
        if (Attribute(chain, "rtl") is "1" or "true")
        {
            properties.Add(new XAttribute(StyleNs + "writing-mode", "rl-tb"));
        }

        if (Number(chain, "defTabSz") is double tabSize && tabSize > 0)
        {
            properties.Add(new XAttribute(StyleNs + "tab-stop-distance", In(tabSize)));
        }

        if (Bullets.First(chain, "tabLst") is { } tabList && tabList.Elements(A + "tab").Any())
        {
            // ODF measures tab stops from the paragraph's left margin, DrawingML from the text box's edge.
            XElement stops = new(StyleNs + "tab-stops");
            foreach (XElement tab in tabList.Elements(A + "tab"))
            {
                double position = (PptxNames.Long(tab, "pos") ?? 0) - marL;
                if (position < 0)
                {
                    continue;
                }

                XElement stop = new(StyleNs + "tab-stop", new XAttribute(StyleNs + "position", In(position)));
                switch ((string?)tab.Attribute("algn"))
                {
                    case "ctr":
                        stop.Add(new XAttribute(StyleNs + "type", "center"));
                        break;
                    case "r":
                        stop.Add(new XAttribute(StyleNs + "type", "right"));
                        break;
                    case "dec":
                        stop.Add(new XAttribute(StyleNs + "type", "char"), new XAttribute(StyleNs + "char", "."));
                        break;
                }

                stops.Add(stop);
            }

            if (stops.HasElements)
            {
                properties.Add(stops);
            }
        }

        return properties;
    }

    /// <summary>Space before or after a paragraph in points: given in points, or as a share of its first run's line.</summary>
    private static double Spacing(XElement?[] chain, string name, RunLook lead)
    {
        if (Bullets.First(chain, name) is not { } spacing)
        {
            return 0;
        }

        if (PptxNames.Long(spacing.Element(A + "spcPts"), "val") is long points)
        {
            return Math.Max(0, points / 100.0);
        }

        if (PptxNames.Percent(spacing?.Element(A + "spcPct"), "val") is double percent)
        {
            return Math.Max(0, percent / 100000.0 * lead.Size * 1.2);
        }

        return 0;
    }

    /// <summary>A run's look as style:text-properties, every property written out.</summary>
    private XElement TextProperties(RunLook look, Theme theme)
    {
        _ = theme;
        XElement properties = new(StyleNs + "text-properties");
        Font(look.Latin);
        properties.Add(new XAttribute(StyleNs + "font-name", look.Latin));
        string asian = look.EastAsian ?? look.Latin, complex = look.Complex ?? look.Latin;
        Font(asian);
        Font(complex);
        properties.Add(new XAttribute(StyleNs + "font-name-asian", asian), new XAttribute(StyleNs + "font-name-complex", complex));

        string size = Pt(look.Size);
        properties.Add(new XAttribute(FoNs + "font-size", size), new XAttribute(StyleNs + "font-size-asian", size), new XAttribute(StyleNs + "font-size-complex", size));
        string weight = look.Bold ? "bold" : "normal", slant = look.Italic ? "italic" : "normal";
        properties.Add(new XAttribute(FoNs + "font-weight", weight), new XAttribute(StyleNs + "font-weight-asian", weight), new XAttribute(StyleNs + "font-weight-complex", weight));
        properties.Add(new XAttribute(FoNs + "font-style", slant), new XAttribute(StyleNs + "font-style-asian", slant), new XAttribute(StyleNs + "font-style-complex", slant));

        Rgba8 color = look.Color;
        properties.Add(new XAttribute(FoNs + "color", Hex(color)));
        if (color.A < 255)
        {
            properties.Add(new XAttribute(LoExtNs + "opacity", Percent(color.A / 255.0)));
        }

        (string? lineStyle, string? lineType, string? lineWidth) = look.Underline switch
        {
            "none" or "" => (null, null, null),
            "dbl" => ("solid", "double", null),
            "heavy" => ("solid", "single", "bold"),
            "dotted" => ("dotted", "single", null),
            "dottedHeavy" => ("dotted", "single", "bold"),
            "dash" => ("dash", "single", null),
            "dashHeavy" => ("dash", "single", "bold"),
            "dashLong" => ("long-dash", "single", null),
            "dashLongHeavy" => ("long-dash", "single", "bold"),
            "dotDash" => ("dot-dash", "single", null),
            "dotDashHeavy" => ("dot-dash", "single", "bold"),
            "dotDotDash" => ("dot-dot-dash", "single", null),
            "dotDotDashHeavy" => ("dot-dot-dash", "single", "bold"),
            "wavy" => ("wave", "single", null),
            "wavyHeavy" => ("wave", "single", "bold"),
            "wavyDbl" => ("wave", "double", null),
            _ => ("solid", "single", null),
        };
        if (lineStyle is not null)
        {
            properties.Add(new XAttribute(StyleNs + "text-underline-style", lineStyle), new XAttribute(StyleNs + "text-underline-type", lineType!),
                new XAttribute(StyleNs + "text-underline-width", lineWidth ?? "auto"),
                new XAttribute(StyleNs + "text-underline-color", look.UnderlineColor is { } underlineColor ? Hex(underlineColor) : "font-color"));
            if (look.Underline == "words")
            {
                properties.Add(new XAttribute(StyleNs + "text-underline-mode", "skip-white-space"));
            }
        }

        if (look.Strike is "sngStrike" or "dblStrike")
        {
            properties.Add(new XAttribute(StyleNs + "text-line-through-style", "solid"),
                new XAttribute(StyleNs + "text-line-through-type", look.Strike == "dblStrike" ? "double" : "single"));
        }

        if (look.Baseline != 0)
        {
            properties.Add(new XAttribute(StyleNs + "text-position", $"{Number(look.Baseline * 100, 1)}% 67%"));
        }

        if (look.Caps == "all")
        {
            properties.Add(new XAttribute(FoNs + "text-transform", "uppercase"));
        }
        else if (look.Caps == "small")
        {
            properties.Add(new XAttribute(FoNs + "font-variant", "small-caps"));
        }

        if (look.Spacing != 0)
        {
            properties.Add(new XAttribute(FoNs + "letter-spacing", Pt(look.Spacing)));
        }

        properties.Add(new XAttribute(StyleNs + "letter-kerning", look.KernFrom is float kern && kern <= look.Size ? "true" : "false"));
        if (look.Outline is not null)
        {
            properties.Add(new XAttribute(StyleNs + "text-outline", "true"));
        }

        if (look.Highlight is { } highlight)
        {
            properties.Add(new XAttribute(FoNs + "background-color", Hex(highlight)));
        }

        if (look.Effects?.Element(A + "outerShdw") is { } shadow)
        {
            double distance = (PptxNames.Long(shadow, "dist") ?? 0) / ShapeTransform.EmusPerPoint;
            double direction = (PptxNames.Long(shadow, "dir") ?? 0) / 60000.0 * Math.PI / 180;
            properties.Add(new XAttribute(FoNs + "text-shadow",
                $"{Pt(distance * Math.Cos(direction))} {Pt(distance * Math.Sin(direction))}"));
        }

        if (look.Language is { Length: > 0 } language)
        {
            string[] parts = language.Split('-', 2);
            properties.Add(new XAttribute(FoNs + "language", parts[0]));
            if (parts.Length > 1)
            {
                properties.Add(new XAttribute(FoNs + "country", parts[1]));
            }
        }

        return properties;
    }

    /// <summary>The list level style of a bulleted or numbered paragraph, its bullet's font, colour and size, and its number.</summary>
    private XElement ListLevel(XElement kind, XElement?[] chain, RunLook lead, TextFrame frame, Sheet sheet, int level, int number)
    {
        double marL = Number(chain, "marL") ?? 0, indent = Number(chain, "indent") ?? 0;
        // The label placed by the paragraph's own margin and indent (ODF 1.3 Part 3, 19.906): a reader that adds a list's
        // space before the label to the paragraph's margin would indent twice.
        XElement levelProperties = new(StyleNs + "list-level-properties",
            new XAttribute(TextNs + "list-level-position-and-space-mode", "label-alignment"),
            new XElement(StyleNs + "list-level-label-alignment",
                new XAttribute(TextNs + "label-followed-by", "listtab"),
                new XAttribute(TextNs + "list-tab-stop-position", In(Math.Max(0, marL))),
                new XAttribute(FoNs + "text-indent", In(indent)),
                new XAttribute(FoNs + "margin-left", In(Math.Max(0, marL)))));
        bool character = kind.Name.LocalName == "buChar";
        RunLook bullet = Bullets.Look(chain, lead, frame, 1, character);
        double relative = lead.Size > 0 ? bullet.Size / lead.Size : 1;
        XElement text = new(StyleNs + "text-properties");
        if (Bullets.First(chain, "buClr", "buClrTx") is { Name.LocalName: "buClr" })
        {
            text.Add(new XAttribute(FoNs + "color", Hex(bullet.Color)));
        }
        else
        {
            text.Add(new XAttribute(StyleNs + "use-window-font-color", "true"));
        }

        string levelNumber = (level + 1).ToString(CultureInfo.InvariantCulture);
        switch (kind.Name.LocalName)
        {
            case "buAutoNum":
                {
                    Font(bullet.Latin);
                    text.Add(new XAttribute(FoNs + "font-family", Quote(bullet.Latin)));
                    (string format, string prefix, string suffix) = NumberFormat((string?)kind.Attribute("type") ?? "arabicPeriod");
                    return new XElement(TextNs + "list-level-style-number",
                        new XAttribute(TextNs + "level", levelNumber),
                        new XAttribute(StyleNs + "num-format", format),
                        new XAttribute(StyleNs + "num-prefix", prefix),
                        new XAttribute(StyleNs + "num-suffix", suffix),
                        new XAttribute(TextNs + "start-value", Math.Max(1, number)),
                        new XAttribute(TextNs + "bullet-relative-size", Percent(relative)),
                        levelProperties, text);
                }

            case "buBlip" when kind.Element(A + "blip") is { } blip && (string?)blip.Attribute(R + "embed") is { } id
                && Media(deck.Package.Target(BulletOwner(kind, sheet.Page), id)) is { } href:
                {
                    double size = bullet.Size;
                    levelProperties.Add(new XAttribute(FoNs + "width", Pt(size)), new XAttribute(FoNs + "height", Pt(size)));
                    return new XElement(TextNs + "list-level-style-image",
                        new XAttribute(TextNs + "level", levelNumber),
                        new XAttribute(XLinkNs + "href", href), new XAttribute(XLinkNs + "type", "simple"), new XAttribute(XLinkNs + "show", "embed"), new XAttribute(XLinkNs + "actuate", "onLoad"),
                        levelProperties);
                }

            default:
                {
                    string glyph = character ? (string?)kind.Attribute("char") ?? "•" : "•";
                    if (glyph.Length == 0)
                    {
                        glyph = "•";
                    }

                    Font(bullet.Latin);
                    text.Add(new XAttribute(FoNs + "font-family", Quote(bullet.Latin)));
                    if (Bullets.IsSymbolFont(bullet.Latin))
                    {
                        text.Add(new XAttribute(StyleNs + "font-charset", "x-symbol"));
                    }

                    return new XElement(TextNs + "list-level-style-bullet",
                        new XAttribute(TextNs + "level", levelNumber),
                        new XAttribute(TextNs + "bullet-char", glyph[..(char.IsSurrogatePair(glyph, 0) ? 2 : 1)]),
                        new XAttribute(TextNs + "bullet-relative-size", Percent(relative)),
                        levelProperties, text);
                }
        }
    }

    /// <summary>The part a bullet's relationship id belongs to: the page, layout or master its element stands in.</summary>
    private string BulletOwner(XElement kind, SlideBase page)
    {
        SlideBase? layout = page switch { Slide slide => slide.Layout, SlideLayout own => own, _ => null };
        SlideBase? master = page switch
        {
            Slide slide => slide.Layout?.Master,
            SlideLayout own => own.Master,
            NotesSlide notes => notes.Master,
            _ => page,
        };
        foreach (SlideBase? owner in (ReadOnlySpan<SlideBase?>)[page, layout, master])
        {
            if (owner is not null && kind.Document == owner.Xml.Root.Document)
            {
                return owner.PartName;
            }
        }

        return kind.Document == deck.Main.Root.Document ? deck.Main.Part.Name : page.PartName;
    }

    /// <summary>A DrawingML numbering scheme (<c>arabicPeriod</c>, <c>romanUcParenR</c> and the rest) as ODF's number format, prefix and suffix.</summary>
    private static (string Format, string Prefix, string Suffix) NumberFormat(string scheme)
    {
        string format = scheme switch
        {
            _ when scheme.StartsWith("alphaLc", StringComparison.Ordinal) => "a",
            _ when scheme.StartsWith("alphaUc", StringComparison.Ordinal) => "A",
            _ when scheme.StartsWith("romanLc", StringComparison.Ordinal) => "i",
            _ when scheme.StartsWith("romanUc", StringComparison.Ordinal) => "I",
            _ => "1",
        };
        (string prefix, string suffix) = scheme switch
        {
            _ when scheme.EndsWith("ParenBoth", StringComparison.Ordinal) => ("(", ")"),
            _ when scheme.EndsWith("ParenR", StringComparison.Ordinal) => ("", ")"),
            _ when scheme.EndsWith("Plain", StringComparison.Ordinal) => ("", ""),
            _ when scheme.EndsWith("Minus", StringComparison.Ordinal) => ("-", "-"),
            _ => ("", "."),
        };
        return (format, prefix, suffix);
    }

    /// <summary>A text frame's body properties on its graphic style: insets, anchor, wrapping, autofit, direction and columns.</summary>
    private static void BodyProperties(XElement graphic, TextFrame frame)
    {
        graphic.Add(new XAttribute(FoNs + "padding-left", In(frame.BodyNumber("lIns") ?? DefaultInsetSide)));
        graphic.Add(new XAttribute(FoNs + "padding-top", In(frame.BodyNumber("tIns") ?? DefaultInsetEnd)));
        graphic.Add(new XAttribute(FoNs + "padding-right", In(frame.BodyNumber("rIns") ?? DefaultInsetSide)));
        graphic.Add(new XAttribute(FoNs + "padding-bottom", In(frame.BodyNumber("bIns") ?? DefaultInsetEnd)));
        string anchor = frame.BodyAttribute("anchor") ?? "t";
        string? vertical = Vertical(frame);
        if (vertical is null)
        {
            graphic.Add(new XAttribute(DrawNs + "textarea-vertical-align", anchor switch { "ctr" => "middle", "b" => "bottom", _ => "top" }));
            if (frame.BodyAttribute("anchorCtr") is "1" or "true")
            {
                graphic.Add(new XAttribute(DrawNs + "textarea-horizontal-align", "center"));
            }
        }
        else
        {
            // Text running down: the anchor is across the box, from its right edge for top to bottom lines (as PowerPoint
            // writes it), from its left for bottom to top.
            bool down = vertical == "tb-rl";
            graphic.Add(new XAttribute(DrawNs + "textarea-vertical-align", frame.BodyAttribute("anchorCtr") is "1" or "true" ? "middle" : "top"));
            graphic.Add(new XAttribute(DrawNs + "textarea-horizontal-align", anchor switch
            {
                "ctr" => "center",
                "b" => down ? "left" : "right",
                _ => down ? "right" : "left",
            }));
        }

        graphic.Add(new XAttribute(FoNs + "wrap-option", frame.BodyAttribute("wrap") == "none" ? "no-wrap" : "wrap"));
        string? fit = frame.Autofit?.Name.LocalName;
        graphic.Add(new XAttribute(DrawNs + "auto-grow-height", fit == "spAutoFit" ? "true" : "false"));
        graphic.Add(new XAttribute(DrawNs + "auto-grow-width", "false"));
        if (fit == "normAutofit")
        {
            graphic.Add(new XAttribute(StyleNs + "shrink-to-fit", "true"));
        }

        if (frame.BodyNumber("numCol") is double columns && columns > 1)
        {
            graphic.Add(new XElement(StyleNs + "columns",
                new XAttribute(FoNs + "column-count", (int)Math.Min(columns, 16)),
                new XAttribute(FoNs + "column-gap", In(frame.BodyNumber("spcCol") ?? 0))));
        }
    }

    /// <summary>
    /// Paragraph defaults for a shape's own graphic or presentation style: the direction its text runs in, where PowerPoint
    /// writes and reads it; every paragraph carries its other settings itself.
    /// </summary>
    private static XElement? ParagraphDefaults(TextFrame? frame) =>
        frame is not null && Vertical(frame) is { } mode ? new XElement(StyleNs + "paragraph-properties", new XAttribute(StyleNs + "writing-mode", mode)) : null;

    /// <summary>The ODF writing mode of a frame whose text runs down (<c>tb-rl</c>) or up (<c>bt-lr</c>); null for lines across.</summary>
    private static string? Vertical(TextFrame frame) => frame.BodyAttribute("vert") switch
    {
        "vert" or "eaVert" or "wordArtVertRtl" or "mongolianVert" => "tb-rl",
        "vert270" => "bt-lr",
        _ => null,
    };

    private static string? Attribute(XElement?[] chain, string name)
    {
        foreach (XElement? element in chain)
        {
            if ((string?)element?.Attribute(name) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    private static double? Number(XElement?[] chain, string name) =>
        double.TryParse(Attribute(chain, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;
}
