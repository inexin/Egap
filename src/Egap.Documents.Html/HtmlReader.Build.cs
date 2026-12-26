using System.Globalization;
using System.Text;

using Egami.Css;

namespace Egap.Documents.Html;

/// <summary>The walk from boxes to blocks and inlines.</summary>
internal sealed partial class HtmlReader
{
    /// <summary>A story being filled (the body or a table cell): its open paragraph and what waits for the next one.</summary>
    private sealed class Flow(BlockContainer container, double width)
    {
        public BlockContainer Container { get; } = container;

        /// <summary>The width the flow's blocks get, in points, for percentages.</summary>
        public double Width { get; } = width;

        /// <summary>The widest a picture may be: the flow's width, but in a table cell the table's, as a cell grows to fit.</summary>
        public double Room { get; init; } = width;

        public Paragraph? Current { get; set; }

        /// <summary>The paragraph's inlines new content goes to (the paragraph's, or a link's in it).</summary>
        public NodeCollection<Inline>? Target { get; set; }

        /// <summary>The link href the target belongs to.</summary>
        public string? TargetLink { get; set; }

        /// <summary>Collapsed vertical margins waiting for the next paragraph.</summary>
        public double PendingSpace { get; set; }

        public bool PendingPageBreak { get; set; }

        public List<string> PendingBookmarks { get; } = [];

        /// <summary>Positioned boxes waiting for a paragraph to anchor them.</summary>
        public List<Shape> PendingFloats { get; } = [];

        /// <summary>Whether collapsible white space is dropped here: at a line's start or after a space.</summary>
        public bool AtLineStart { get; set; } = true;

        public Paragraph? Last { get; set; }
    }

    /// <summary>The nearest block box: its style and indents, and the paragraphs made in it, for borders and list labels.</summary>
    private sealed class Frame(HtmlElement element, HtmlStyle style, Frame? parent)
    {
        public HtmlElement Element { get; } = element;

        public HtmlStyle Style { get; } = style;

        public Frame? Parent { get; } = parent;

        public double Left { get; set; }

        public double Right { get; set; }

        public List<Paragraph> Paragraphs { get; } = [];

        /// <summary>The list item whose first paragraph takes the label: list, level, value.</summary>
        public (List List, int Level)? Item { get; set; }

        public bool KeepTogether { get; set; }

        public Shading? Background { get; set; }

        public int? HeadingLevel { get; set; }

        public ListState? Lists { get; set; }

        /// <summary>Whether a box inside has taken this one's label or heading with its first paragraph.</summary>
        public bool Started { get; set; }
    }

    /// <summary>The list an ol or ul belongs to (one model list per outermost list) and the level it is at.</summary>
    private sealed class ListState(List list, int level, ListState? outer)
    {
        public List List { get; set; } = list;

        public int Level { get; } = level;

        public ListState? Outer { get; } = outer;

        /// <summary>Whether the list's first item has settled which list it is.</summary>
        public bool Chosen { get; set; }
    }

    private bool quirks;

    /// <summary>The paragraphs read, each with whether CSS hyphenates it automatically.</summary>
    private readonly List<(Paragraph Paragraph, bool Auto)> hyphenated = [];

    private void Build(HtmlDocument dom)
    {
        Section section = document.AddSection();
        if (dom.DocumentElement is not { } html)
        {
            ApplyPage(section, null);
            return;
        }

        quirks = dom.QuirksMode == HtmlQuirksMode.Quirks;
        ReadProperties(html);
        HtmlStyle rootStyle = StyleOf(html, null);
        string? pageName = FirstPageName(html, rootStyle, 0);
        ApplyPage(section, pageName);
        double width = (section.PageSetup.PageWidth ?? 612) - (section.PageSetup.MarginLeft ?? 72) - (section.PageSetup.MarginRight ?? 72);
        Flow flow = new(section.Body, width);
        Frame frame = new(html, rootStyle, null);
        rootFrame = frame;
        Children(html, rootStyle, flow, frame);
        Close(flow);
        FinishFlow(flow);

        // After the body, so the running elements the margin boxes show are known.
        ReadMarginBoxes(section, pageName, rootStyle);
        FinishHyphenation();
    }

    /// <summary>
    /// CSS turns hyphenation on per element (<c>hyphens: auto</c>), Word for the document with paragraphs that suppress it:
    /// when a paragraph asks for it, the document hyphenates, with no hyphenation zone (browsers have none), and every other
    /// paragraph read suppresses it, as do paragraphs already in the document (EPUB's earlier chapters) that say nothing.
    /// </summary>
    private void FinishHyphenation()
    {
        if (!hyphenated.Exists(p => p.Auto) && !document.Settings.AutoHyphenation)
        {
            return;
        }

        if (!document.Settings.AutoHyphenation)
        {
            HashSet<Paragraph> read = new(hyphenated.Select(p => p.Paragraph), ReferenceEqualityComparer.Instance);
            foreach (Paragraph earlier in document.Descendants<Paragraph>())
            {
                if (!read.Contains(earlier) && earlier.Format.SuppressAutoHyphens is null)
                {
                    earlier.Format.SuppressAutoHyphens = true;
                }
            }

            document.Settings.AutoHyphenation = true;
            document.Settings.HyphenationZone = 0;
        }

        foreach ((Paragraph paragraph, bool auto) in hyphenated)
        {
            paragraph.Format.SuppressAutoHyphens = !auto;
        }
    }

    /// <summary>A paragraph's CSS hyphenation: <c>hyphens</c>, <c>hyphenate-character</c> and <c>hyphenate-limit-chars</c>.</summary>
    private void ReadHyphenation(Paragraph paragraph, HtmlStyle style)
    {
        ParagraphFormat format = paragraph.Format;
        string? hyphens = style.Keyword("hyphens") ?? style.Keyword("-webkit-hyphens");
        hyphenated.Add((paragraph, hyphens == "auto"));

        // hyphenate-character: auto, or a string such as "0".
        if ((CssString(style, "hyphenate-character") ?? CssString(style, "-webkit-hyphenate-character")) is { Length: > 0 } hyphen)
        {
            format.HyphenCharacter = hyphen;
        }

        // hyphenate-limit-chars: up to three integers or auto, for the word, the letters before and the letters after.
        if (style.Text("hyphenate-limit-chars") is { } limits)
        {
            string[] parts = limits.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            int? Part(int i) => i < parts.Length && int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n > 0 ? n : null;
            if (parts.Length is >= 1 and <= 3)
            {
                format.HyphenationMinWordLength = Part(0);

                // A missing third value is the second's (CSS Text 4).
                format.HyphenationMinBefore = Part(1);
                format.HyphenationMinAfter = parts.Length == 2 ? Part(1) : Part(2);
            }
        }
    }

    /// <summary>A property's value when it is one CSS string, unquoted; null otherwise (auto, none or nothing).</summary>
    private static string? CssString(HtmlStyle style, string property)
    {
        if (!style.Computed.TryGetValue(property, out IReadOnlyList<CssComponentValue>? value))
        {
            return null;
        }

        CssComponentValue? first = value.FirstOrDefault(v => v is not CssTokenValue { Token.Kind: CssTokenKind.Whitespace });
        return first is CssTokenValue { Token.Kind: CssTokenKind.String } text ? text.Token.Value : null;
    }

    /// <summary>The title and author in the head, as the writer puts them there.</summary>
    private void ReadProperties(HtmlElement html)
    {
        foreach (HtmlElement element in html.Descendants().OfType<HtmlElement>())
        {
            if (element.IsHtml("title") && document.Properties.Title is null)
            {
                string title = string.Join(' ', string.Concat(element.Descendants().OfType<HtmlText>().Select(t => t.Data)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (title.Length > 0)
                {
                    document.Properties.Title = title;
                }
            }
            else if (element.IsHtml("meta") && document.Properties.Author is null && string.Equals(element.GetAttribute("name", null), "author", StringComparison.OrdinalIgnoreCase)
                && element.GetAttribute("content", null) is { Length: > 0 } author)
            {
                document.Properties.Author = author;
            }
            else if (element.IsHtml("body"))
            {
                break;
            }
        }
    }

    /// <summary>
    /// The page name the first content asks for (the CSS page property, as Word's HTML puts on its "Section1" division), so
    /// the @page rules for that name apply, as Chromium applies them.
    /// </summary>
    private string? FirstPageName(HtmlElement element, HtmlStyle style, int level)
    {
        if (level >= options.Limits.MaxDepth)
        {
            return null;
        }

        // Page names are case-sensitive, so the value is read as written.
        if (style.Text("page")?.Trim() is { Length: > 0 } name && !name.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        foreach (HtmlNode child in element.Children)
        {
            if (child is HtmlText text && !string.IsNullOrWhiteSpace(text.Data))
            {
                // Content before any named box: the first page is unnamed.
                return null;
            }

            if (child is not HtmlElement childElement || childElement.NamespaceUri != HtmlElement.HtmlNamespace || childElement.IsHtml("head"))
            {
                continue;
            }

            HtmlStyle childStyle = StyleOf(childElement, style);
            if (childStyle.Keyword("display") == "none")
            {
                continue;
            }

            if (FirstPageName(childElement, childStyle, level + 1) is { } found)
            {
                return found;
            }

            if (childElement.Descendants().Any(d => d is HtmlText t && !string.IsNullOrWhiteSpace(t.Data)) || childElement.IsHtml("img"))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>The @page rules for a first page (of the given name): size and margins.</summary>
    private void ApplyPage(Section section, string? name)
    {
        // A browser's print defaults where the page sets nothing: Letter with 0.4 inch margins (Chromium's print to PDF).
        section.PageSetup.PageWidth = 612;
        section.PageSetup.PageHeight = 792;
        section.PageSetup.MarginTop = 28.8;
        section.PageSetup.MarginBottom = 28.8;
        section.PageSetup.MarginLeft = 28.8;
        section.PageSetup.MarginRight = 28.8;
        section.PageSetup.HeaderDistance = 0;
        section.PageSetup.FooterDistance = 0;

        CssPageStyle page = cascade.CascadePage(new CssPage(name, IsFirst: true, IsLeft: false));
        if (page.Page.TryGetDeclaration("size", out CssDeclaration? size) && CssPageSize.TryParse(size!.Value, out CssPageSize pageSize) && !pageSize.IsAuto)
        {
            (double width, double height) = pageSize.Name?.ToLowerInvariant() switch
            {
                "a5" => (419.53, 595.28),
                "a4" => (595.28, 841.89),
                "a3" => (841.89, 1190.55),
                "b5" => (498.9, 708.66),
                "b4" => (708.66, 1000.63),
                "letter" => (612.0, 792.0),
                "legal" => (612.0, 1008.0),
                "ledger" => (792.0, 1224.0),
                _ => (pageSize.Width is { } w ? HtmlStyle.ToPoints(w, 12, 12) : 612, pageSize.Height is { } h ? HtmlStyle.ToPoints(h, 12, 12) : pageSize.Width is { } w2 ? HtmlStyle.ToPoints(w2, 12, 12) : 792),
            };
            if (pageSize.Orientation == CssPageOrientation.Landscape || (pageSize.Orientation == CssPageOrientation.Portrait && width > height))
            {
                (width, height) = (height, width);
            }

            section.PageSetup.PageWidth = width;
            section.PageSetup.PageHeight = height;
            section.PageSetup.Orientation = width > height ? PageOrientation.Landscape : PageOrientation.Portrait;
        }

        double pageWidth = section.PageSetup.PageWidth ?? 612;
        foreach ((string property, Action<double> set) in (ReadOnlySpan<(string, Action<double>)>)
            [
                ("margin-top", v => section.PageSetup.MarginTop = v),
                ("margin-bottom", v => section.PageSetup.MarginBottom = v),
                ("margin-left", v => section.PageSetup.MarginLeft = v),
                ("margin-right", v => section.PageSetup.MarginRight = v),
            ])
        {
            if (page.Page.TryGetDeclaration(property, out CssDeclaration? declaration) && declaration is not null)
            {
                CssComponentValue[] items = [.. declaration.Value.Where(v => v is not CssTokenValue { Token.Kind: CssTokenKind.Whitespace })];
                if (items.Length == 1)
                {
                    double? points = items[0] is CssTokenValue { Token: { Kind: CssTokenKind.Percentage } token } ? HtmlStyle.Finite(token.Number / 100 * pageWidth)
                        : CssLength.TryParse(items[0], out CssLength length) ? HtmlStyle.ToPoints(length, 12, 12)
                        : items[0] is CssTokenValue { Token: { Kind: CssTokenKind.Number, Number: 0 } } ? 0 : null;
                    if (points is { } value)
                    {
                        // Negative page margins (bleed) are not something a page setup holds.
                        set(Math.Max(0, value));
                    }
                }
            }
        }
    }

    /// <summary>How deep the walk is in elements, against <see cref="DocumentLimits.MaxDepth"/>.</summary>
    private int depth;

    private void Children(HtmlNode parent, HtmlStyle parentStyle, Flow flow, Frame frame)
    {
        if (depth >= options.Limits.MaxDepth)
        {
            // Hostile nesting: what lies deeper is kept as its text, without walking it as structure.
            Warn(ConversionWarningKind.LayoutApproximated, "Elements nested deeper than the limit, read as plain text");
            AddText(string.Concat(parent.Descendants().OfType<HtmlText>().Select(t => t.Data)), parentStyle, flow, frame);
            return;
        }

        depth++;
        try
        {
            ChildrenWithin(parent, parentStyle, flow, frame);
        }
        finally
        {
            depth--;
        }
    }

    private void ChildrenWithin(HtmlNode parent, HtmlStyle parentStyle, Flow flow, Frame frame)
    {
        foreach (HtmlNode child in parent.Children)
        {
            switch (child)
            {
                case HtmlText text:
                    AddText(text.Data, parentStyle, flow, frame);
                    break;
                case HtmlElement element:
                    Element(element, parentStyle, flow, frame);
                    break;
            }
        }
    }

    /// <summary>A MathML equation (<c>&lt;math&gt;</c>): an equation island that lays out, and writes back, as math.</summary>
    private void Equation(HtmlElement element, Flow flow, Frame frame)
    {
        bool flattened = false, cut = false;
        System.Xml.Linq.XElement math = ToXml(element, 0);
        if (flattened)
        {
            Warn(ConversionWarningKind.FormattingDropped, "HTML formatting inside equations, kept as its text");
        }

        if (cut)
        {
            Warn(ConversionWarningKind.LayoutApproximated, "Equations nested deeper than they are read, kept as their text");
        }

        Island island = new(document, IslandKind.Math, "html", math.ToString(System.Xml.Linq.SaveOptions.DisableFormatting))
        {
            Text = Documents.OfficeMath.UnicodeMath.Write(Documents.OfficeMath.MathMLReader.Read(math)),
        };
        Target(flow, frame, currentLink).Add(island);
        flow.AtLineStart = false;

        System.Xml.Linq.XElement ToXml(HtmlElement element, int depth)
        {
            System.Xml.Linq.XElement xml = new(System.Xml.Linq.XNamespace.Get(element.NamespaceUri) + element.LocalName);
            foreach (CssAttribute attribute in element.AttributeList)
            {
                // Event handlers are script, which the reader keeps none of.
                if (attribute.NamespaceUri is null or "" && IsName(attribute.LocalName) && !attribute.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase)
                    && xml.Attribute(attribute.LocalName) is null)
                {
                    xml.SetAttributeValue(attribute.LocalName, XmlText(attribute.Value));
                }
            }

            foreach (HtmlNode child in element.Children)
            {
                switch (child)
                {
                    case HtmlText text:
                        xml.Add(XmlText(text.Data));
                        break;
                    case HtmlElement inner when depth < 64 && inner.NamespaceUri == HtmlElement.MathMLNamespace && IsName(inner.LocalName):
                        xml.Add(ToXml(inner, depth + 1));
                        break;
                    case HtmlElement inner:
                        // HTML elements (in mtext, mi and the like) and what lies too deep: their text is the equation's.
                        if (inner.NamespaceUri == HtmlElement.MathMLNamespace)
                        {
                            cut = true;
                        }
                        else
                        {
                            flattened = true;
                        }

                        AddTextOf(xml, inner);
                        break;
                }
            }

            return xml;
        }

        // The text under an element, in order, scripts and styles left out; with a stack of its own, however deep it is.
        static void AddTextOf(System.Xml.Linq.XElement xml, HtmlElement element)
        {
            StringBuilder text = new();
            Stack<HtmlNode> work = new([element]);
            while (work.Count > 0)
            {
                switch (work.Pop())
                {
                    case HtmlText t:
                        text.Append(t.Data);
                        break;
                    case HtmlElement { LocalName: not ("script" or "style") } e:
                        for (int i = e.Children.Count - 1; i >= 0; i--)
                        {
                            work.Push(e.Children[i]);
                        }

                        break;
                }
            }

            xml.Add(XmlText(text.ToString()));
        }

        // What XML cannot hold (control characters, lone surrogates) is left out.
        static string XmlText(string text) => text.All(System.Xml.XmlConvert.IsXmlChar) ? text : System.Xml.XmlConvert.VerifyXmlChars(Clean(text));

        static string Clean(string text)
        {
            StringBuilder clean = new(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    clean.Append(text[i]).Append(text[++i]);
                }
                else if (System.Xml.XmlConvert.IsXmlChar(text[i]))
                {
                    clean.Append(text[i]);
                }
            }

            return clean.ToString();
        }

        static bool IsName(string name) =>
            name.Length > 0 && System.Xml.XmlConvert.IsStartNCNameChar(name[0]) && name.All(System.Xml.XmlConvert.IsNCNameChar);
    }

    private void Element(HtmlElement element, HtmlStyle parentStyle, Flow flow, Frame frame)
    {
        // A link keeps its address however it is shown: what is read inside it goes into the link.
        string? outer = EnterLink(element);
        ElementInLink(element, parentStyle, flow, frame);
        currentLink = outer;
    }

    /// <summary>Takes the element's address as the current link when it is one; returns the link to restore.</summary>
    private string? EnterLink(HtmlElement element)
    {
        string? outer = currentLink;
        if (element.IsHtml("a") && element.GetAttribute("href", null) is { } href)
        {
            currentLink = href;
        }

        return outer;
    }

    private void ElementInLink(HtmlElement element, HtmlStyle parentStyle, Flow flow, Frame frame)
    {
        if (element.NamespaceUri != HtmlElement.HtmlNamespace)
        {
            if (element.LocalName == "svg")
            {
                Warn(ConversionWarningKind.DrawingDropped, "Inline SVG drawings");
            }
            else if (element.NamespaceUri == HtmlElement.MathMLNamespace && element.LocalName == "math")
            {
                Equation(element, flow, frame);
            }

            return;
        }

        HtmlStyle style = StyleOf(element, parentStyle);
        string display = style.Keyword("display") ?? "inline";
        if (display == "none")
        {
            if (IsHiddenText(element))
            {
                // Text hidden in a line, as Word writes its hidden text: kept as hidden text, as Word reads it.
                InlineElement(element, style, flow, frame);
            }

            return;
        }

        if (element != placingRunning && RunningName(style) is { } running)
        {
            // A running element leaves the flow; the margin boxes that name it show it.
            if (!runningElements.TryAdd(running, (element, parentStyle)))
            {
                Warn(ConversionWarningKind.PageLayoutDropped, "Running elements after the first of a name, which show on every page");
            }

            return;
        }

        if (element.GetAttribute("data-toc", null) is not null)
        {
            // A placeholder for a table of contents (nav data-toc): a TOC field in a paragraph of its own, built on update.
            Close(flow);
            NodeCollection<Inline> inlines = Target(flow, frame);
            inlines.Add(new FieldStart(document) { IsDirty = true });
            inlines.Add(new Run(document, " TOC \\o \"1-3\" \\h \\z \\u "));
            inlines.Add(new FieldSeparator(document));
            inlines.Add(new FieldEnd(document));
            Close(flow);
            return;
        }

        if (element.GetAttribute("id", null) is { Length: > 0 } id)
        {
            flow.PendingBookmarks.Add(id);
            if (flow.Current is not null && !IsBlockDisplay(display))
            {
                FlushBookmarks(flow);
            }
        }

        if (IsPositioned(style))
        {
            Positioned(element, style, flow, frame);
            return;
        }

        switch (element.LocalName)
        {
            case "ruby" when display is "ruby" or "inline":
                RubyElement(element, style, flow, frame);
                return;
            case "br":
                Target(flow, frame).Add(new Break(document, BreakKind.Line));
                flow.AtLineStart = true;
                return;
            case "img":
                Image(element, element.GetAttribute("src", null), element.GetAttribute("alt", null), style, flow, frame, pdfOnly: false);
                return;
            case "input" or "select" or "textarea" when FormControl(element, style, flow, frame):
                return;
            case "iframe" or "embed" when Image(element, element.GetAttribute("src", null), element.GetAttribute("title", null), style, flow, frame, pdfOnly: true):
                return;
            case "object" when Image(element, element.GetAttribute("data", null), element.GetAttribute("title", null), style, flow, frame, pdfOnly: true):
                return;
            case "input" or "select" or "button" or "textarea" or "iframe" or "object" or "embed" or "video" or "audio" or "canvas":
                if (element.LocalName is "button")
                {
                    break;
                }

                Warn(ConversionWarningKind.DrawingDropped, "Form controls and embedded content");
                return;
        }

        if (display == "contents")
        {
            Children(element, style, flow, frame);
            return;
        }

        if (display is "table" or "inline-table")
        {
            BuildTable(element, style, flow, frame);
            return;
        }

        if (display is "flex" or "grid")
        {
            LayoutContainer(element, style, display, flow, frame);
            return;
        }

        if (IsBlockDisplay(display))
        {
            Block(element, style, display, flow, frame);
            return;
        }

        InlineElement(element, style, flow, frame);
    }

    /// <summary>Moves the blocks from <paramref name="first"/> on into a group kept on one page.</summary>
    private void Group(NodeCollection<Block> blocks, int first)
    {
        ContentControl group = new(document) { Paging = new GroupPaging { KeepTogether = true } };
        group.Properties.Kind = ContentControlKind.Group;
        MoveBlocks(blocks, first, group.Blocks);
        blocks.Add(group);
    }

    /// <summary>Moves the blocks from <paramref name="first"/> on, taken from the end so that none is shifted along.</summary>
    private static void MoveBlocks(NodeCollection<Block> from, int first, NodeCollection<Block> to)
    {
        List<Block> moved = [.. from.Skip(first)];
        for (int i = from.Count - 1; i >= first; i--)
        {
            from.RemoveAt(i);
        }

        foreach (Block block in moved)
        {
            to.Add(block);
        }
    }

    /// <summary>
    /// Whether a hidden element is text in a line: a phrasing element such as a span, in a paragraph or another phrasing
    /// element, holding only text and phrasing elements.
    /// </summary>
    private static bool IsHiddenText(HtmlElement element)
    {
        return element.NamespaceUri == HtmlElement.HtmlNamespace && HiddenTextElements.Contains(element.LocalName)
            && element.Parent is HtmlElement { LocalName: var parent } && (HiddenTextElements.Contains(parent) || HiddenTextParents.Contains(parent))
            && element.Descendants().All(d => d is HtmlText || (d is HtmlElement e && e.NamespaceUri == HtmlElement.HtmlNamespace && HiddenTextElements.Contains(e.LocalName)));
    }

    private static readonly HashSet<string> HiddenTextElements =
        ["span", "font", "a", "b", "i", "u", "s", "em", "strong", "small", "sub", "sup", "code", "mark", "ins", "del"];

    private static readonly HashSet<string> HiddenTextParents =
        ["p", "li", "h1", "h2", "h3", "h4", "h5", "h6", "dt", "dd", "td", "th", "pre", "caption"];

    private static bool IsBlockDisplay(string display)
    {
        return display is "block" or "list-item" or "flow-root" or "flex" or "grid" or "table-caption" or "table-row-group"
            or "table-header-group" or "table-footer-group" or "table-row" or "table-cell" or "table-column-group" or "table-column"
            or "run-in" or "ruby-base-container";
    }

    // ---- Blocks -------------------------------------------------------------------------------------------------------

    private void Block(HtmlElement element, HtmlStyle style, string display, Flow flow, Frame parent)
    {
        options.Limits.Cancellation.ThrowIfCancellationRequested();
        Close(flow);
        if (display != "list-item" && NeedsBox(style))
        {
            BoxedBlock(element, style, flow, parent);
            return;
        }

        double width = flow.Width;
        double marginTop = style.Length("margin-top", width) ?? 0;
        double marginBottom = style.Length("margin-bottom", width) ?? 0;

        // The margin collapsing quirk (HTML Standard 15.3.10): in quirks mode, a body's or cell's first child loses its default
        // top margin, and its last child its default bottom margin.
        if (quirks && element.Parent is HtmlElement container && container.LocalName is "body" or "td" or "th")
        {
            if (style.FromUserAgent("margin-top") && !Substantial(element, -1))
            {
                marginTop = 0;
            }

            if (style.FromUserAgent("margin-bottom") && !Substantial(element, 1))
            {
                marginBottom = 0;
            }
        }
        double marginLeft = style.Length("margin-left", width) ?? 0;
        double marginRight = style.Length("margin-right", width) ?? 0;
        double paddingTop = Math.Max(0, style.Length("padding-top", width) ?? 0);
        double paddingBottom = Math.Max(0, style.Length("padding-bottom", width) ?? 0);
        double paddingLeft = Math.Max(0, style.Length("padding-left", width) ?? 0);
        double paddingRight = Math.Max(0, style.Length("padding-right", width) ?? 0);
        Border? borderTop = BorderOf(style, "top");
        Border? borderBottom = BorderOf(style, "bottom");
        Border? borderLeft = BorderOf(style, "left");
        Border? borderRight = BorderOf(style, "right");

        // The user agent sheet indents lists and descriptions from the left; right to left they indent from the right.
        if (element.LocalName is "ol" or "ul" or "menu" or "dir" or "dd" && style.Keyword("direction") == "rtl")
        {
            if (element.LocalName == "dd" && style.FromUserAgent("margin-left") && marginRight == 0)
            {
                (marginLeft, marginRight) = (0, marginLeft);
            }
            else if (style.FromUserAgent("padding-left") && paddingRight == 0)
            {
                (paddingLeft, paddingRight) = (0, paddingLeft);
            }
        }

        Frame frame = new(element, style, parent)
        {
            Left = parent.Left + marginLeft + paddingLeft + (borderLeft?.Width ?? 0),
            Right = parent.Right + marginRight + paddingRight + (borderRight?.Width ?? 0),
            KeepTogether = parent.KeepTogether || style.Keyword("break-inside") is "avoid" or "avoid-page" || style.Keyword("page-break-inside") == "avoid",
            Background = style.Color("background-color") is { } background ? Shading.Solid(background) : parent.Background,
            Lists = parent.Lists,
            HeadingLevel = element.LocalName is ['h', >= '1' and <= '6'] ? element.LocalName[1] - '0' : null,
        };

        // Lists: an ol or ul starts a level; a list item's first paragraph takes the label.
        frame.Lists = StartList(element, parent.Lists);
        if (display == "list-item")
        {
            ListItem(style, frame);
        }

        if (style.Keyword("break-before") is "page" or "always" or "left" or "right" or "recto" or "verso"
            || style.Keyword("page-break-before") is "always" or "left" or "right")
        {
            flow.PendingPageBreak = true;
        }

        flow.PendingSpace = Collapse(flow.PendingSpace, marginTop) + (borderTop is null ? paddingTop : 0);
        double above = flow.PendingSpace;
        int firstBlock = flow.Container.Blocks.Count;
        Children(element, style, flow, frame);
        Close(flow);

        // break-inside: avoid on a box of several blocks keeps them on one page, as a group.
        if (frame.KeepTogether && !parent.KeepTogether && flow.Container.Blocks.Count - firstBlock > 1)
        {
            Group(flow.Container.Blocks, firstBlock);
        }
        // The last child's bottom margin goes through the box where nothing separates it from the box's own (CSS 2 8.3.1),
        // and stays inside its bottom padding or border otherwise. An empty box with a border keeps its margins apart.
        double trailing = flow.PendingSpace;
        bool through = frame.Paragraphs.Count > 0 || firstBlock < flow.Container.Blocks.Count || (borderTop is null && borderBottom is null);
        double inside = through && borderBottom is not null ? Math.Max(0, trailing) : 0;
        flow.PendingSpace = !through || borderBottom is not null ? marginBottom
            : paddingBottom > 0 ? Math.Max(0, trailing) + paddingBottom + marginBottom
            : Collapse(trailing, marginBottom);

        // The box's borders on its paragraphs: top on the first, bottom on the last, the sides on all.
        if (frame.Paragraphs.Count > 0)
        {
            if (borderTop is not null)
            {
                frame.Paragraphs[0].Format.BorderTop = borderTop with { Space = paddingTop };
            }

            if (borderBottom is not null)
            {
                frame.Paragraphs[^1].Format.BorderBottom = borderBottom with { Space = paddingBottom + inside };
            }

            foreach (Paragraph paragraph in frame.Paragraphs)
            {
                if (borderLeft is not null)
                {
                    paragraph.Format.BorderLeft = borderLeft with { Space = paddingLeft };
                }

                if (borderRight is not null)
                {
                    paragraph.Format.BorderRight = borderRight with { Space = paddingRight };
                }
            }

            if (style.Keyword("page-break-after") == "avoid" || style.Keyword("break-after") is "avoid" or "avoid-page")
            {
                frame.Paragraphs[^1].Format.KeepWithNext = true;
            }
        }
        else if (borderTop is not null || borderBottom is not null)
        {
            // An empty box with a border (a rule): one empty paragraph that shows it.
            // The rule sits between its own top and bottom margins.
            double below = flow.PendingSpace;
            flow.PendingSpace = above;
            Paragraph rule = NewParagraph(flow, frame);
            rule.Format.BorderBottom = (borderBottom ?? borderTop)! with { Space = 0 };
            rule.Format.LineSpacingRule = LineSpacingRule.Exactly;
            rule.Format.LineSpacing = 0.01;
            Close(flow);
            flow.PendingSpace = below;
        }

        if (style.Keyword("break-after") is "page" or "always" or "left" or "right" or "recto" or "verso"
            || style.Keyword("page-break-after") is "always" or "left" or "right")
        {
            flow.PendingPageBreak = true;
        }
    }

    /// <summary>The list state inside an element: a level further in for an ol, ul, menu or dir, else the one around it.</summary>
    private ListState? StartList(HtmlElement element, ListState? outer)
    {
        if (element.LocalName is not ("ol" or "ul" or "menu" or "dir"))
        {
            return outer;
        }

        int level = outer is null ? 0 : Math.Min(outer.Level + 1, 8);
        List list = outer?.List ?? (element.LocalName == "ol" ? document.Lists.AddNumbered() : document.Lists.AddBulleted());
        if (element.LocalName == "ol" && level == 0 && element.GetAttribute("start", null) is { } start
            && int.TryParse(start, NumberStyles.Integer, CultureInfo.InvariantCulture, out int startAt))
        {
            if (startAt < 0)
            {
                Warn(ConversionWarningKind.FormattingDropped, "Lists starting below 0, numbered from 0");
            }

            // Held well under the largest number, which counting on from here would pass.
            list.Definition.Levels[0].StartAt = Math.Clamp(startAt, 0, int.MaxValue / 2);
        }

        return new ListState(list, level, outer);
    }

    /// <summary>Makes a list item's box take the label: its first paragraph is numbered or bulleted.</summary>
    private void ListItem(HtmlStyle style, Frame frame)
    {
        ListState lists = frame.Lists ?? new ListState(document.Lists.AddBulleted(), 0, null);
        frame.Lists = lists;
        string type = style.Keyword("list-style-type") ?? "disc";
        if (type != "none")
        {
            ConfigureLevel(lists, type);
            frame.Item = (lists.List, lists.Level);
        }
    }

    /// <summary>Whether the element has a substantial sibling before (-1) or after (1) it: an element or text with more than white space.</summary>
    private static bool Substantial(HtmlElement element, int direction)
    {
        IReadOnlyList<HtmlNode> siblings = element.Parent!.Children;
        for (int i = element.Index + direction; i >= 0 && i < siblings.Count; i += direction)
        {
            switch (siblings[i])
            {
                case HtmlElement:
                    return true;
                case HtmlText text when !string.IsNullOrWhiteSpace(text.Data):
                    return true;
            }
        }

        return false;
    }

    private static double Collapse(double pending, double margin)
    {
        return margin >= 0 ? Math.Max(pending, margin) : pending + margin;
    }

    private static Border? BorderOf(HtmlStyle style, string side)
    {
        string? kind = style.Keyword($"border-{side}-style");
        if (kind is null or "none" or "hidden")
        {
            return null;
        }

        double width = style.Length($"border-{side}-width") ?? (style.Keyword($"border-{side}-width") switch
        {
            "thin" => 0.75,
            "thick" => 3.75,
            _ => 2.25,
        });
        if (width <= 0)
        {
            return null;
        }

        BorderStyle line = kind switch
        {
            "dotted" => BorderStyle.Dotted,
            "dashed" => BorderStyle.Dashed,
            "double" => BorderStyle.Double,
            "groove" or "ridge" or "inset" or "outset" => BorderStyle.Single,
            _ => BorderStyle.Single,
        };
        return new Border(line, width, style.Color($"border-{side}-color") ?? style.Color("color") ?? default);
    }

    /// <summary>The kind of label each list level was given.</summary>
    private readonly Dictionary<(ListDefinition List, int Level), (NumberStyle Number, string Text)> listLevels = [];

    /// <summary>The list that stands in for another from a level on, where a nested list there is of another kind.</summary>
    private readonly Dictionary<(ListDefinition List, int Level, NumberStyle Number, string Text), List> otherKinds = [];

    private void ConfigureLevel(ListState lists, string type)
    {
        (NumberStyle number, string text, string? font) = type switch
        {
            "decimal" => (NumberStyle.Decimal, $"%{lists.Level + 1}.", null),
            "decimal-leading-zero" => (NumberStyle.DecimalZero, $"%{lists.Level + 1}.", null),
            "lower-alpha" or "lower-latin" => (NumberStyle.LowerLetter, $"%{lists.Level + 1}.", null),
            "upper-alpha" or "upper-latin" => (NumberStyle.UpperLetter, $"%{lists.Level + 1}.", null),
            "lower-roman" => (NumberStyle.LowerRoman, $"%{lists.Level + 1}.", null),
            "upper-roman" => (NumberStyle.UpperRoman, $"%{lists.Level + 1}.", null),
            "circle" => (NumberStyle.Bullet, "o", "Courier New"),
            "square" => (NumberStyle.Bullet, "▪", null),
            _ => (NumberStyle.Bullet, "•", null),
        };

        // Nested lists share the outer list's levels. The first item of a list decides which list it is in: one of another
        // kind than the level already has gets a list of its own, so bullets stay bullets and numbers stay numbers.
        bool first = !lists.Chosen;
        lists.Chosen = true;
        if (listLevels.TryGetValue((lists.List.Definition, lists.Level), out (NumberStyle Number, string Text) had))
        {
            if (!first || had == (number, text))
            {
                return;
            }

            (ListDefinition, int, NumberStyle, string) key = (lists.List.Definition, lists.Level, number, text);
            if (!otherKinds.TryGetValue(key, out List? other))
            {
                other = number == NumberStyle.Bullet ? document.Lists.AddBulleted() : document.Lists.AddNumbered();
                otherKinds[key] = other;
            }
            else if (number != NumberStyle.Bullet)
            {
                // Each nested list numbers from 1: the stand-in's counters go on until a list restarts them.
                other = document.Lists.Add(other.Definition);
                other.Overrides[lists.Level].StartAt = 1;
            }

            lists.List = other;
            if (listLevels.ContainsKey((other.Definition, lists.Level)))
            {
                return;
            }
        }

        listLevels[(lists.List.Definition, lists.Level)] = (number, text);
        ListLevel level = lists.List.Definition.Levels[lists.Level];
        level.NumberStyle = number;
        level.LevelText = text;
        if (font is not null)
        {
            level.RunFormat.FontAscii = font;
            level.RunFormat.FontHighAnsi = font;
        }
    }

    // ---- Paragraphs ---------------------------------------------------------------------------------------------------

    /// <summary>The open paragraph's inlines, opening a paragraph (and a link in it) when there is none.</summary>
    private NodeCollection<Inline> Target(Flow flow, Frame frame, string? link = null)
    {
        if (flow.Current is null)
        {
            NewParagraph(flow, frame);
        }

        // A ruby holds no link: the whole ruby is in one (see AddRuby).
        if (link != flow.TargetLink && flow.Target != rubyBase)
        {
            if (link is null)
            {
                flow.Target = flow.Current!.Inlines;
            }
            else
            {
                Hyperlink hyperlink = new(document);
                if (link.StartsWith('#'))
                {
                    hyperlink.Anchor = link[1..];
                }
                else
                {
                    hyperlink.Address = link;
                }

                flow.Current!.Inlines.Add(hyperlink);
                flow.Target = hyperlink.Inlines;
            }

            flow.TargetLink = link;
        }

        return flow.Target!;
    }

    private Paragraph NewParagraph(Flow flow, Frame frame)
    {
        Paragraph paragraph = new(document);
        flow.Container.Blocks.Add(paragraph);
        flow.Current = paragraph;
        flow.Target = paragraph.Inlines;
        flow.TargetLink = null;
        flow.AtLineStart = true;
        flow.Last = paragraph;

        HtmlStyle style = frame.Style;
        ParagraphFormat format = paragraph.Format;
        format.SpaceBefore = Math.Max(0, flow.PendingSpace);
        format.SpaceAfter = 0;
        flow.PendingSpace = 0;
        // The model's left and right are a paragraph's start and end, which a right-to-left paragraph has the other way round.
        bool rtl = style.Keyword("direction") == "rtl";
        if (rtl)
        {
            format.Bidi = true;
        }

        format.Alignment = style.Keyword("text-align") switch
        {
            "center" or "-webkit-center" => ParagraphAlignment.Center,
            "right" or "-webkit-right" => rtl ? ParagraphAlignment.Left : ParagraphAlignment.Right,
            "left" or "-webkit-left" => rtl ? ParagraphAlignment.Right : ParagraphAlignment.Left,
            "end" => ParagraphAlignment.Right,
            "justify" => ParagraphAlignment.Justify,
            _ => ParagraphAlignment.Left,
        };
        if (format.Alignment == ParagraphAlignment.Justify && options.Kashida != KashidaLevel.None)
        {
            format.Kashida = options.Kashida;
        }

        double start = rtl ? frame.Right : frame.Left;
        format.LeftIndent = start;
        format.RightIndent = rtl ? frame.Left : frame.Right;
        if (style.Length("text-indent", flow.Width) is { } indent && indent != 0)
        {
            format.FirstLineIndent = indent;
        }

        LineHeight(style, format);
        WordBreak? wordBreak = style.Keyword("word-break") switch
        {
            "break-all" => WordBreak.BreakAll,
            "keep-all" => WordBreak.KeepAll,
            "break-word" => WordBreak.Anywhere,
            _ => (style.Keyword("overflow-wrap") ?? style.Keyword("word-wrap")) is "anywhere" or "break-word" ? WordBreak.Anywhere : null,
        };
        if (wordBreak is not null)
        {
            format.WordBreak = wordBreak;
        }

        ReadHyphenation(paragraph, style);

        // text-wrap: pretty (or text-wrap-style) is optimal line filling, balance balanced lines.
        Egami.Fonts.Layout.LineFill? fill = (style.Keywords("text-wrap-style") is { Count: > 0 } wrapStyle ? wrapStyle : style.Keywords("text-wrap")) switch
        {
            var k when k.Contains("pretty") => Egami.Fonts.Layout.LineFill.Optimal,
            var k when k.Contains("balance") => Egami.Fonts.Layout.LineFill.Balanced,
            _ => null,
        };
        if (fill is not null)
        {
            format.LineFill = fill;
        }

        if (style.Integer(style.Computed.TryGetValue("-webkit-line-clamp", out _) ? "-webkit-line-clamp" : "line-clamp") is > 0 and int maxLines)
        {
            format.MaxLines = maxLines;
        }

        if (flow.PendingPageBreak)
        {
            format.PageBreakBefore = true;
            flow.PendingPageBreak = false;
        }

        if (frame.KeepTogether)
        {
            format.KeepTogether = true;
        }

        if (frame.Background is { } shading)
        {
            format.Shading = shading;
        }

        format.WidowControl = true;

        // The nearest heading or list item among the boxes it is in.
        for (Frame? f = frame; f is not null; f = f.Parent)
        {
            if (f.HeadingLevel is { } level && f.Paragraphs.Count == 0 && !f.Started)
            {
                paragraph.Style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading1 + (level - 1));
                format.OutlineLevel = level - 1;
                break;
            }
        }

        for (Frame? f = frame; f is not null; f = f.Parent)
        {
            if (f.Item is { } item)
            {
                if (f.Paragraphs.Count == 0 && !f.Started)
                {
                    paragraph.SetList(item.List, item.Level);
                    format.LeftIndent = start;
                    format.FirstLineIndent = -Math.Min(18, start);
                }

                break;
            }
        }

        for (Frame? f = frame; f is not null; f = f.Parent)
        {
            f.Paragraphs.Add(paragraph);
        }

        paragraph.Extensions.Set(HtmlExtension.Format, new HtmlExtension(frame.Element.LocalName, frame.Element.Id, frame.Element.GetAttribute("class", null), frame.Element.GetAttribute("style", null)));
        FlushBookmarks(flow);
        if (flow.PendingFloats.Count > 0)
        {
            AnchorPendingFloats(flow, paragraph);
        }

        return paragraph;
    }

    private static void LineHeight(HtmlStyle style, ParagraphFormat format)
    {
        if (!style.Computed.TryGetValue("line-height", out IReadOnlyList<CssComponentValue>? value))
        {
            return;
        }

        CssComponentValue[] items = [.. value.Where(v => v is not CssTokenValue { Token.Kind: CssTokenKind.Whitespace })];
        if (items is [CssTokenValue { Token: { Kind: CssTokenKind.Ident } ident }] && ident.Value.Equals("normal", StringComparison.OrdinalIgnoreCase))
        {
            format.LineSpacingRule = LineSpacingRule.Multiple;
            format.LineSpacing = 1;
            return;
        }

        double? points = items is [CssTokenValue { Token: { Kind: CssTokenKind.Number } number }] ? HtmlStyle.Finite(number.Number * style.FontSize) : style.Length(value, style.FontSize);
        if (points is { } height && height > 0)
        {
            // A taller line than the font's own takes the height; the text sets the line where it is taller (an image).
            format.LineSpacingRule = LineSpacingRule.AtLeastCentered;
            format.LineSpacing = height;
        }
    }

    private static void FlushBookmarks(Flow flow)
    {
        if (flow.Current is null || flow.PendingBookmarks.Count == 0)
        {
            return;
        }

        foreach (string name in flow.PendingBookmarks)
        {
            flow.Target!.Add(new BookmarkStart(flow.Current.Document, name));
        }

        flow.PendingBookmarks.Clear();
    }

    /// <summary>Ends the open paragraph: collapsible white space at its end is dropped.</summary>
    private void Close(Flow flow)
    {
        if (flow.Current is not { } paragraph)
        {
            return;
        }

        TrimEnd(paragraph.Inlines);
        BrowserNormalLineHeight(paragraph);
        if (paragraph.Inlines is [Run { Text: " " } space] && space.Format.Hidden != true)
        {
            // A paragraph of one no-break space is how Word and others write an empty paragraph, as an empty one would take no
            // room in a browser: read as the empty paragraph, its look kept on the mark.
            paragraph.MarkFormat.CopyRaw(space.Format);
            space.Remove();
        }

        flow.Current = null;
        flow.Target = null;
        flow.TargetLink = null;
        flow.AtLineStart = true;
    }

    /// <summary>
    /// line-height: normal as browsers make it: the font's ascent, descent and line gap each rounded to whole CSS pixels
    /// (Blink's font metrics), so lines are a little shorter than the unrounded single spacing Word uses. Set exactly where
    /// every run is text, so nothing taller is cut.
    /// </summary>
    private void BrowserNormalLineHeight(Paragraph paragraph)
    {
        if (paragraph.Format is not { LineSpacingRule: LineSpacingRule.Multiple, LineSpacing: 1 })
        {
            return;
        }

        double pixels = 0;
        foreach (Inline inline in paragraph.Descendants<Inline>())
        {
            switch (inline)
            {
                case Run run:
                    if (run.Format.Size is not { } size || run.Format.FontAscii is not { } family)
                    {
                        return;
                    }

                    metricsFonts ??= new Layout.FontProvider(document, new Layout.FontSettings { UseSystemFonts = false });
                    Egami.Fonts.Typeface face = metricsFonts.Resolve(family, default).Typeface;
                    Egami.Fonts.VerticalMetrics hhea = face.HheaMetrics;
                    double em = size / HtmlStyle.PointsPerPixel / face.UnitsPerEm;
                    pixels = Math.Max(pixels, Math.Round(hhea.Ascent * em) + Math.Round(-hhea.Descent * em) + Math.Round(Math.Max(0, hhea.LineGap) * em));
                    break;
                case Hyperlink or BookmarkStart or Break:
                    break;
                default:
                    return;
            }
        }

        if (pixels > 0)
        {
            paragraph.Format.LineSpacingRule = LineSpacingRule.Exactly;
            paragraph.Format.LineSpacing = pixels * HtmlStyle.PointsPerPixel;
        }
    }

    private Layout.FontProvider? metricsFonts;

    private static void TrimEnd(NodeCollection<Inline> inlines)
    {
        for (int i = inlines.Count - 1; i >= 0; i--)
        {
            switch (inlines[i])
            {
                case Run run when run.Format.Hidden != true:
                    string trimmed = run.Text.TrimEnd(' ');
                    if (trimmed.Length > 0)
                    {
                        run.Text = trimmed;
                        return;
                    }

                    run.Remove();
                    continue;
                case Hyperlink link:
                    TrimEnd(link.Inlines);
                    return;
                case BookmarkStart:
                    continue;
                case Break { Kind: BreakKind.Line } trailing when i > 0:
                    // A line break that ends a block opens no further line in a browser (a pre's last newline, a final br).
                    trailing.Remove();
                    return;
                default:
                    return;
            }
        }
    }

    /// <summary>At the end of a story: its last margin goes on its last paragraph, and an empty story gets one paragraph.</summary>
    private void FinishFlow(Flow flow)
    {
        if (flow.Container.Blocks.Count == 0)
        {
            flow.Container.Blocks.Add(new Paragraph(flow.Container.Document));
        }

        if (flow.PendingFloats.Count > 0)
        {
            AnchorPendingFloats(flow, flow.Container.Descendants<Paragraph>().LastOrDefault() ?? flow.Container.AddParagraph());
        }
    }
}
