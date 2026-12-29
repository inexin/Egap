using System.Globalization;
using System.Text;

using Egami.Css;

namespace Egap.Documents.Html;

/// <summary>Inline content, pictures and tables.</summary>
internal sealed partial class HtmlReader
{
    /// <summary>The href of the link the walk is in, which new runs go into.</summary>
    private string? currentLink;

    private void InlineElement(HtmlElement element, HtmlStyle style, Flow flow, Frame frame)
    {
        string? outer = EnterLink(element);
        if (style.Keyword("display") is "inline-flex" or "inline-grid")
        {
            Warn(ConversionWarningKind.LayoutApproximated, "Flexbox and grid containers, laid out as stacked blocks");
        }

        if (element.IsHtml("q"))
        {
            AddText("“", style, flow, frame);
        }

        Children(element, style, flow, frame);
        if (element.IsHtml("q"))
        {
            AddText("”", style, flow, frame);
        }

        currentLink = outer;
    }

    /// <summary>
    /// A <c>&lt;ruby&gt;</c>: each base (the content before an <c>&lt;rt&gt;</c>, in <c>&lt;rb&gt;</c> or not) in a
    /// <see cref="Ruby"/> with the <c>&lt;rt&gt;</c>'s text, its <c>ruby-position</c> and <c>ruby-align</c>, and its format
    /// where it differs from the base's; <c>&lt;rp&gt;</c> fallback parentheses are dropped, and a base without an annotation
    /// is plain content.
    /// </summary>
    private void RubyElement(HtmlElement element, HtmlStyle style, Flow flow, Frame frame)
    {
        if (depth >= options.Limits.MaxDepth)
        {
            // Rubies nest like any other elements: what lies deeper is kept as its text.
            Warn(ConversionWarningKind.LayoutApproximated, "Elements nested deeper than the limit, read as plain text");
            AddText(string.Concat(element.Descendants().OfType<HtmlText>().Select(t => t.Data)), style, flow, frame);
            return;
        }

        depth++;
        try
        {
            RubyContent(element, style, flow, frame);
        }
        finally
        {
            depth--;
        }
    }

    /// <summary>The ruby base being filled, where no further ruby or link can go.</summary>
    private NodeCollection<Inline>? rubyBase;

    private void RubyContent(HtmlElement element, HtmlStyle style, Flow flow, Frame frame)
    {
        List<HtmlNode> bases = [];
        foreach (HtmlNode child in element.Children)
        {
            if (child is HtmlElement { NamespaceUri: HtmlElement.HtmlNamespace } e && e.LocalName is "rt" or "rtc" or "rp")
            {
                if (e.LocalName != "rp")
                {
                    AddRuby(bases, e, style, flow, frame);
                    bases.Clear();
                }

                continue;
            }

            bases.Add(child);
        }

        foreach (HtmlNode node in bases)
        {
            Node(node, style, flow, frame);
        }
    }

    private void AddRuby(List<HtmlNode> bases, HtmlElement annotation, HtmlStyle style, Flow flow, Frame frame)
    {
        if (!bases.Any(n => n is HtmlElement || (n is HtmlText text && !string.IsNullOrWhiteSpace(text.Data))))
        {
            return;
        }

        if (rubyBase is not null)
        {
            // A ruby in another's base (annotations on both sides): the base is kept, with the outer annotation alone.
            Warn(ConversionWarningKind.FormattingDropped, "Ruby annotations inside another ruby's base");
            foreach (HtmlNode node in bases)
            {
                Node(node, style, flow, frame);
            }

            return;
        }

        HtmlStyle rtStyle = StyleOf(annotation, style);
        Ruby ruby = new(document, string.Concat(annotation.Descendants().OfType<HtmlText>().Select(t => t.Data)).Trim())
        {
            Position = rtStyle.Keyword("ruby-position") == "under" ? RubyPosition.Under : RubyPosition.Over,
            Alignment = rtStyle.Keyword("ruby-align") switch
            {
                "start" => RubyAlignment.Left,
                "space-between" => RubyAlignment.DistributeLetter,
                "space-around" => RubyAlignment.DistributeSpace,
                _ => RubyAlignment.Center,
            },
        };
        RunFormat baseFormat = RunFormatOf(style), rubyFormat = RunFormatOf(rtStyle);
        // A size of nothing (font-size: 0%, which hides the annotation) is held to 1 point, as a length of 0 is.
        ruby.FontSize = rubyFormat.Size is { } annotated ? annotated > 0 ? annotated : 1 : null;
        for (int id = 0; id < RunFormat.Count; id++)
        {
            if (id != RunFormat.SizeId && rubyFormat.GetRaw(id) is { } value && !Equals(value, baseFormat.GetRaw(id)))
            {
                ruby.TextFormat.SetRawSilently(id, value);
            }
        }

        // A link in the base links the whole ruby, as a ruby's base holds none of its own.
        string? link = currentLink;
        if (link is null && LinkIn(bases) is (string href, bool partly))
        {
            link = href;
            if (partly)
            {
                Warn(ConversionWarningKind.FormattingDropped, "Links on part of a ruby base, made to cover all of it");
            }
        }

        NodeCollection<Inline> outer = Target(flow, frame, link);
        outer.Add(ruby);
        Paragraph? paragraph = flow.Current;
        flow.Target = ruby.Inlines;
        rubyBase = ruby.Inlines;
        foreach (HtmlNode node in bases)
        {
            Node(node, style, flow, frame);
        }

        rubyBase = null;

        if (flow.Current == paragraph && flow.Target == ruby.Inlines)
        {
            flow.Target = outer;
        }
    }

    /// <summary>The address of the first link in a ruby's base, and whether text of the base lies outside it.</summary>
    private static (string Href, bool Partly)? LinkIn(List<HtmlNode> bases)
    {
        HtmlElement? link = bases.OfType<HtmlElement>().SelectMany(e => e.Descendants().OfType<HtmlElement>().Prepend(e))
            .FirstOrDefault(e => e.IsHtml("a") && e.GetAttribute("href", null) is not null);
        return link is null ? null : (link.GetAttribute("href", null)!, TextOf(bases) != TextOf([link]));

        static string TextOf(IEnumerable<HtmlNode> nodes) => string.Concat(nodes
            .SelectMany(n => n is HtmlElement e ? e.Descendants().OfType<HtmlText>() : n is HtmlText t ? [t] : [])
            .Select(t => t.Data)).Trim();
    }

    private void Node(HtmlNode node, HtmlStyle style, Flow flow, Frame frame)
    {
        switch (node)
        {
            case HtmlText text:
                AddText(text.Data, style, flow, frame);
                break;
            case HtmlElement element:
                Element(element, style, flow, frame);
                break;
        }
    }

    /// <summary>
    /// A form control as an inline content control holding its value, so it keeps its place in the text and an export can
    /// make a PDF form field of it: text inputs and text areas as plain or rich text, check boxes and radio buttons as check
    /// boxes (radio buttons in a <see cref="ContentControlProperties.RadioGroup"/>), selects as drop-down lists. An empty
    /// control holds no-break spaces as wide as its <c>size</c> or <c>cols</c> and as tall as its <c>rows</c>. False for
    /// buttons, files and hidden inputs, which are left to the caller.
    /// </summary>
    private bool FormControl(HtmlElement element, HtmlStyle style, Flow flow, Frame frame)
    {
        string type = element.IsHtml("input") ? (element.GetAttribute("type", null) ?? "text").Trim().ToLowerInvariant() : element.LocalName;
        if (type is "hidden")
        {
            return true;
        }

        if (type is "submit" or "reset" or "button" or "image" or "file" or "range" or "color")
        {
            return false;
        }

        InlineContentControl control = new(document);
        ContentControlProperties properties = control.Properties;
        properties.Tag = element.GetAttribute("name", null) ?? element.Id;
        properties.Title = element.GetAttribute("title", null) ?? element.GetAttribute("placeholder", null);
        List<string> lines = [];
        switch (type)
        {
            case "checkbox" or "radio":
                properties.Kind = ContentControlKind.CheckBox;
                properties.IsChecked = element.GetAttribute("checked", null) is not null;
                if (type == "radio")
                {
                    properties.RadioGroup = properties.Tag ?? "radio";
                    properties.Tag = element.GetAttribute("value", null) ?? "on";
                }

                lines.Add("\u2002\u2002");
                break;
            case "select":
                properties.Kind = ContentControlKind.DropDownList;
                List<HtmlElement> options = [.. element.Descendants().OfType<HtmlElement>().Where(e => e.IsHtml("option"))];
                properties.Items = [.. options.Select(OptionText)];
                HtmlElement? selected = options.FirstOrDefault(o => o.GetAttribute("selected", null) is not null) ?? options.FirstOrDefault();
                string shown = selected is null ? string.Empty : OptionText(selected);
                int width = Math.Max(4, properties.Items.Count > 0 ? properties.Items.Max(i => i.Length) + 2 : 4);
                lines.Add(shown.Length >= width ? shown : shown + new string('\u00A0', width - shown.Length));
                break;
            case "textarea":
                properties.Kind = ContentControlKind.RichText;
                int cols = int.TryParse(element.GetAttribute("cols", null), out int c) && c > 0 ? Math.Min(c, 200) : 20;
                int rows = int.TryParse(element.GetAttribute("rows", null), out int r) && r > 0 ? Math.Min(r, 100) : 2;
                lines.AddRange(TextOf(element).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'));
                while (lines.Count < rows)
                {
                    lines.Add(string.Empty);
                }

                // Only as many lines as the rows attribute can ask for are padded: a text may have millions.
                for (int i = 0; i < Math.Min(lines.Count, 100); i++)
                {
                    lines[i] = lines[i].Length >= cols ? lines[i] : lines[i] + new string('\u00A0', cols - lines[i].Length);
                }

                break;
            default:
                properties.Kind = type == "date" ? ContentControlKind.Date : ContentControlKind.PlainText;
                string value = type == "password" ? string.Empty : element.GetAttribute("value", null) ?? string.Empty;
                int size = int.TryParse(element.GetAttribute("size", null), out int n) && n > 0 ? Math.Min(n, 200) : 20;
                lines.Add(value.Length >= size ? value : value + new string('\u00A0', size - value.Length));
                break;
        }

        properties.ShowingPlaceholder = lines.All(l => l.Trim('\u00A0', '\u2002', ' ').Length == 0) && type is not ("checkbox" or "radio");
        RunFormat format = RunFormatOf(style);
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                control.Inlines.Add(new Break(document, BreakKind.Line));
            }

            // An empty line past the padded ones is its break alone.
            if (lines[i].Length == 0 && i >= 100)
            {
                continue;
            }

            Run run = new(document, lines[i].Length == 0 ? "\u00A0" : lines[i]);
            run.Format.CopyRaw(format);
            control.Inlines.Add(run);
        }

        Target(flow, frame, currentLink).Add(control);
        flow.AtLineStart = false;
        return true;

        static string OptionText(HtmlElement option) => (option.GetAttribute("label", null) ?? TextOf(option)).Trim();

        static string TextOf(HtmlElement e) => string.Concat(e.Descendants().OfType<HtmlText>().Select(t => t.Data));
    }

    /// <summary>Text with CSS white-space rules: collapsed (normal, nowrap), kept with line breaks (pre, pre-wrap), or pre-line.</summary>
    private void AddText(string data, HtmlStyle style, Flow flow, Frame frame)
    {
        string space = style.Keyword("white-space") ?? "normal";
        bool keepSpaces = space is "pre" or "pre-wrap" or "break-spaces";
        bool keepNewlines = keepSpaces || space == "pre-line";
        StringBuilder text = new(data.Length);
        foreach (char c in data)
        {
            if (c == '\n' && keepNewlines)
            {
                Flush();
                Target(flow, frame, currentLink).Add(new Break(document, BreakKind.Line));
                flow.AtLineStart = true;
                continue;
            }

            if (!keepSpaces && c is ' ' or '\t' or '\n' or '\r' or '\f')
            {
                if (!flow.AtLineStart)
                {
                    text.Append(' ');
                    flow.AtLineStart = true;
                }

                continue;
            }

            text.Append(c == '\t' && keepSpaces ? '\t' : c);
            flow.AtLineStart = keepSpaces && c == ' ';
            if (!keepSpaces)
            {
                flow.AtLineStart = false;
            }
        }

        Flush();

        void Flush()
        {
            if (text.Length == 0)
            {
                return;
            }

            string value = style.Keyword("text-transform") switch
            {
                "lowercase" => text.ToString().ToLowerInvariant(),
                "capitalize" => Capitalize(text.ToString()),
                _ => text.ToString(),
            };
            text.Clear();
            Run run = new(document, value);
            run.Format.CopyRaw(RunFormatOf(style));

            // Starting a paragraph marks the flow at a line start; the text just written decides that instead.
            bool atLineStart = flow.AtLineStart;
            Target(flow, frame, currentLink).Add(run);
            flow.AtLineStart = atLineStart;
        }
    }

    /// <summary>
    /// The OpenType features CSS asks for: <c>font-variant-ligatures</c> and <c>font-variant-numeric</c> first, then
    /// <c>font-feature-settings</c> (<c>"liga" 0, "tnum"</c>), which wins.
    /// </summary>
    private FontFeatures? FeaturesOf(HtmlStyle style)
    {
        List<(string, int)> features = [];
        foreach (string ligatures in style.Keywords("font-variant-ligatures"))
        {
            switch (ligatures)
            {
                case "none":
                    features.AddRange([("liga", 0), ("clig", 0), ("dlig", 0), ("hlig", 0), ("calt", 0)]);
                    break;
                case "no-common-ligatures":
                    features.AddRange([("liga", 0), ("clig", 0)]);
                    break;
                case "common-ligatures":
                    features.AddRange([("liga", 1), ("clig", 1)]);
                    break;
                case "discretionary-ligatures":
                    features.Add(("dlig", 1));
                    break;
                case "historical-ligatures":
                    features.Add(("hlig", 1));
                    break;
            }
        }

        foreach (string numeric in style.Keywords("font-variant-numeric"))
        {
            switch (numeric)
            {
                case "lining-nums": features.Add(("lnum", 1)); break;
                case "oldstyle-nums": features.Add(("onum", 1)); break;
                case "proportional-nums": features.Add(("pnum", 1)); break;
                case "tabular-nums": features.Add(("tnum", 1)); break;
                case "slashed-zero": features.Add(("zero", 1)); break;
                case "diagonal-fractions": features.Add(("frac", 1)); break;
                case "ordinal": features.Add(("ordn", 1)); break;
            }
        }

        if (style.Text("font-feature-settings") is { } settings && settings.Trim() != "normal")
        {
            features.AddRange(FeatureSettings(settings));
        }

        try
        {
            return features.Count == 0 ? null : FontFeatures.Of(features);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The tags and values of a <c>font-feature-settings</c> value, each tag once, up to 256 of them (fonts have a few dozen).
    /// Read once for each value, as every element inherits it.
    /// </summary>
    private List<(string, int)> FeatureSettings(string settings)
    {
        const int Most = 256;
        if (featureSettings.TryGetValue(settings, out List<(string, int)>? read))
        {
            return read;
        }

        Dictionary<string, int> at = new(StringComparer.Ordinal);
        read = [];
        foreach (string item in settings.Split(','))
        {
            string[] parts = item.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts[0].Trim('"', '\'').Length != 4)
            {
                continue;
            }

            string tag = parts[0].Trim('"', '\'');
            int value = parts.Length < 2 ? 1 : parts[1] switch
            {
                "on" => 1,
                "off" => 0,
                _ => int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 0 ? n : 1,
            };
            if (at.TryGetValue(tag, out int index))
            {
                read[index] = (tag, value);
            }
            else if (read.Count < Most)
            {
                at.Add(tag, read.Count);
                read.Add((tag, value));
            }
        }

        featureSettings.Add(settings, read);
        return read;
    }

    private static string Capitalize(string text)
    {
        char[] chars = text.ToCharArray();
        bool start = true;
        for (int i = 0; i < chars.Length; i++)
        {
            if (char.IsLetter(chars[i]))
            {
                if (start)
                {
                    chars[i] = char.ToUpperInvariant(chars[i]);
                }

                start = false;
            }
            else
            {
                start = char.IsWhiteSpace(chars[i]) || chars[i] is '-' or '(';
            }
        }

        return new string(chars);
    }

    /// <summary>The direct formatting an element's computed style gives its text.</summary>
    /// <summary>Whether the style or one it inherits from hides its element: text kept as hidden text.</summary>
    private static bool HiddenByDisplay(HtmlStyle style)
    {
        for (HtmlStyle? at = style; at is not null; at = at.Parent)
        {
            if (at.Keyword("display") == "none")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The emphasis marks of <c>text-emphasis-style</c> and <c>text-emphasis-position</c> (or their shorthand and prefixed
    /// forms) as Word's marks: sesame as its comma, open marks as its circle, filled ones as its dot (under the text when
    /// the position says under); null for none.
    /// </summary>
    private static EmphasisMark? EmphasisOf(HtmlStyle style)
    {
        IReadOnlyList<string> marks = style.Keywords("text-emphasis-style") is { Count: > 0 } s ? s
            : style.Keywords("-webkit-text-emphasis-style") is { Count: > 0 } w ? w
            : style.Keywords("text-emphasis") is { Count: > 0 } t ? t : style.Keywords("-webkit-text-emphasis");
        if (marks.Count == 0 && style.Computed.GetValueText("text-emphasis-style") is { Length: > 0 } custom && custom[0] is '"' or '\'')
        {
            return EmphasisMark.Dot;
        }

        if (marks.Count == 0 || marks.Contains("none"))
        {
            return null;
        }

        IReadOnlyList<string> position = style.Keywords("text-emphasis-position") is { Count: > 0 } p ? p : style.Keywords("-webkit-text-emphasis-position");
        return marks.Contains("sesame") ? EmphasisMark.Comma
            : marks.Contains("open") ? EmphasisMark.Circle
            : marks.Any(m => m is "filled" or "dot" or "circle" or "double-circle" or "triangle") ? (position.Contains("under") ? EmphasisMark.UnderDot : EmphasisMark.Dot)
            : null;
    }

    private RunFormat RunFormatOf(HtmlStyle style)
    {
        if (runFormats.TryGetValue(style, out RunFormat? cached))
        {
            return cached;
        }

        RunFormat format = new();
        if (style.FontFamily() is { } family)
        {
            format.FontAscii = family;
            format.FontHighAnsi = family;
            format.FontComplexScript = family;
        }

        format.Size = Math.Round(style.FontSize * 2) / 2;

        // Browsers kern text (font-kerning: auto); Word's runs kern only from the size w:kern gives.
        if (style.Keyword("font-kerning") != "none")
        {
            format.Kerning = 1;
        }
        format.Bold = style.Bold;
        format.Italic = style.Italic;
        if (style.Color("color") is { } color)
        {
            format.Color = color;
        }

        HtmlStyle.Decorations lines = style.TextDecorations;
        if (lines.Underline is { } underline)
        {
            format.Underline = underline;
        }

        if (lines.LineThrough)
        {
            format.Strikethrough = true;
        }

        if (lines.Overline)
        {
            format.Overline = true;
        }

        if (style.Keyword("word-spacing") != "normal" && style.Length("word-spacing") is { } wordSpacing && wordSpacing != 0)
        {
            format.WordSpacing = wordSpacing;
        }

        if (FeaturesOf(style) is { Count: > 0 } features)
        {
            format.Features = features;
        }

        // A raised or lowered inline element, and a highlighted one, take the elements inside them along.
        for (HtmlStyle? at = style; at is not null; at = InlineParent(at))
        {
            if (at.Keyword("vertical-align") is "super" or "sub" && (ReferenceEquals(at, style) || IsInline(at)))
            {
                format.VerticalPosition = at.Keyword("vertical-align") == "super" ? VerticalTextPosition.Superscript : VerticalTextPosition.Subscript;

                // Word draws it smaller itself: the size is the one around the raised element, in the text's proportion to it.
                double around = at.Parent?.FontSize ?? at.FontSize;
                format.Size = Math.Round(ReferenceEquals(at, style) || at.FontSize <= 0 ? around : around * style.FontSize / at.FontSize);
                break;
            }
        }

        for (HtmlStyle? at = style; at is not null; at = InlineParent(at))
        {
            if (at.Keyword("display") is not ("block" or "list-item" or "table-cell") && (ReferenceEquals(at, style) || IsInline(at) || IsInlineBox(at)) && at.Color("background-color") is { } background)
            {
                format.Shading = Shading.Solid(background);
                break;
            }
        }

        if (style.Keyword("text-transform") == "uppercase")
        {
            format.AllCaps = true;
        }

        if (style.Keyword("font-variant-caps") is "small-caps" or "all-small-caps" || style.Keyword("font-variant") == "small-caps")
        {
            format.SmallCaps = true;
        }

        if (style.Length("letter-spacing") is { } spacing && spacing != 0)
        {
            format.Spacing = spacing;
        }

        if (style.Keyword("visibility") == "hidden" || HiddenByDisplay(style))
        {
            format.Hidden = true;
        }

        if (EmphasisOf(style) is { } emphasis)
        {
            format.Emphasis = emphasis;
        }

        if ((style.Keyword("text-combine-upright") ?? style.Keyword("-webkit-text-combine")) is { } combine && combine != "none")
        {
            format.CombineUpright = true;
        }

        if (style.Computed.GetValueText("direction") is "rtl")
        {
            format.RightToLeft = true;
        }

        if (style.Computed.GetValueText("-egap-lang") is null && LanguageOf(style) is { } language)
        {
            format.Language = language;
        }

        runFormats[style] = format;
        return format;
    }

    private static bool IsInline(HtmlStyle style) => (style.Keyword("display") ?? "inline") is "inline" or "contents" or "ruby" or "ruby-text";

    /// <summary>A box that sits in a line, whose background is behind the text in it as an inline element's is.</summary>
    private static bool IsInlineBox(HtmlStyle style) => style.Keyword("display") is "inline-block" or "inline-flex" or "inline-grid" or "inline-table";

    /// <summary>The element around an inline one, or null when the element is a box of its own.</summary>
    private static HtmlStyle? InlineParent(HtmlStyle style) => IsInline(style) ? style.Parent : null;

    private static string? LanguageOf(HtmlStyle style) => style.Element is ICssElement element ? element.Language : null;

    // ---- Pictures -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Adds the picture <paramref name="source"/> names. With <paramref name="pdfOnly"/> (object, embed and iframe) it adds
    /// only a PDF file, and returns false for anything else, which stays as those elements always were.
    /// </summary>
    private bool Image(HtmlElement element, string? source, string? alt, HtmlStyle style, Flow flow, Frame frame, bool pdfOnly)
    {
        // A PDF opens at the page its #page=N fragment names, as in a browser's viewer.
        (string? target, string? fragment) = source is null ? (null, null) : Layout.PictureDrawers.SplitFragment(source.Trim());
        if (pdfOnly && (target is null || !NamesPdf(element, target)))
        {
            // Only a PDF is fetched for object, embed and iframe: any other page or plug-in stays out, as before.
            return false;
        }

        byte[]? bytes = target is null ? null : Fetch(options, target);
        ImageData? pdf = bytes is null ? null : Layout.PictureDrawers.PdfFromBytes(bytes, fragment);
        if (pdfOnly && pdf is null)
        {
            return false;
        }

        if (bytes is null)
        {
            if (source is not null)
            {
                Warn(ConversionWarningKind.ResourceNotLoaded, "Style sheets and pictures the resolver did not give");
            }

            // A picture that cannot be shown shows its alternative text, as browsers do.
            if (!string.IsNullOrEmpty(alt))
            {
                AddText(alt, style, flow, frame);
            }

            return true;
        }

        ImageData image = pdf ?? new ImageData(bytes, ContentTypeOf(bytes, source!));
        double? width = style.Length("width", flow.Width);
        // A height in per cent is of the container's height, and counts as auto where that is not set (CSS 2 10.5).
        double? height = Percent(style, "height") is not double share ? style.Length("height")
            : style.Parent is { } around && Percent(around, "height") is null && around.Length("height") is double set ? set * share / 100 : null;
        (double intrinsicWidth, double intrinsicHeight) = ImageSize.Intrinsic(image);
        if (width is null && height is null)
        {
            (width, height) = (intrinsicWidth, intrinsicHeight);
        }
        else if (width is null)
        {
            width = intrinsicHeight > 0 ? height!.Value * intrinsicWidth / intrinsicHeight : height;
        }
        else if (height is null)
        {
            height = intrinsicWidth > 0 ? width.Value * intrinsicHeight / intrinsicWidth : width;
        }

        double maxWidth = Math.Max(1, flow.Room - frame.Left - frame.Right);
        if (style.Length("max-width", flow.Width) is { } max)
        {
            maxWidth = Math.Min(maxWidth, max);
        }

        if (width > maxWidth && width > 0)
        {
            height = height * maxWidth / width;
            width = maxWidth;
        }

        Picture picture = new(document, image, Math.Max(1, width ?? 1), Math.Max(1, height ?? 1))
        {
            Description = alt,
            Title = element.GetAttribute("title", null),
            SourceUrl = source!.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? null : source,
        };
        if (style.Keyword("float") is "left" or "right")
        {
            picture.Floating = new FloatingPlacement
            {
                HorizontalAnchor = HorizontalAnchor.Column,
                HorizontalAlignment = style.Keyword("float") == "left" ? FloatingAlignment.Start : FloatingAlignment.End,
                VerticalAnchor = VerticalAnchor.Paragraph,
                Wrap = WrapMode.Square,
                DistanceLeft = Math.Max(0, style.Length("margin-left", flow.Width) ?? 0),
                DistanceRight = Math.Max(0, style.Length("margin-right", flow.Width) ?? 0),
                DistanceTop = Math.Max(0, style.Length("margin-top", flow.Width) ?? 0),
                DistanceBottom = Math.Max(0, style.Length("margin-bottom", flow.Width) ?? 0),
            };
        }

        Target(flow, frame, currentLink).Add(picture);
        flow.AtLineStart = false;
        return true;
    }

    /// <summary>Whether an object, embed or iframe names a PDF: by its type attribute, a data URL's media type, or a path ending in .pdf.</summary>
    private static bool NamesPdf(HtmlElement element, string target)
    {
        if (element.GetAttribute("type", null) is { } type && type.Split(';')[0].Trim().Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (target.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return target.AsSpan(5).TrimStart().StartsWith("application/pdf", StringComparison.OrdinalIgnoreCase);
        }

        int end = target.IndexOfAny(['?', '#']);
        return (end < 0 ? target : target[..end]).EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
    }

    private static string ContentTypeOf(byte[] bytes, string source)
    {
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            DecodeDataUrl(source, out string type);
            return type;
        }

        ReadOnlySpan<byte> head = bytes;
        return head switch
        {
            [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => "image/png",
            [0xFF, 0xD8, ..] => "image/jpeg",
            [(byte)'G', (byte)'I', (byte)'F', ..] => "image/gif",
            [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => "image/webp",
            [(byte)'B', (byte)'M', ..] => "image/bmp",
            _ when source.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) => "image/svg+xml",
            _ => "application/octet-stream",
        };
    }

    // ---- Tables -------------------------------------------------------------------------------------------------------

    // Each nested table adds several frames to cell layout. The HTML element limit alone allows too many table levels.
    private const int MaxTableDepth = 32;
    private int tableDepth;

    private void BuildTable(HtmlElement element, HtmlStyle style, Flow flow, Frame frame)
    {
        if (tableDepth >= MaxTableDepth)
        {
            Close(flow);
            Warn(ConversionWarningKind.LayoutApproximated, "Tables nested deeper than the limit, read as plain text");
            AddText(string.Concat(element.Descendants().OfType<HtmlText>().Select(t => t.Data)), style, flow, frame);
            Close(flow);
            return;
        }

        tableDepth++;
        try
        {
            BuildTableWithinLimit(element, style, flow, frame);
        }
        finally
        {
            tableDepth--;
        }
    }

    private void BuildTableWithinLimit(HtmlElement element, HtmlStyle style, Flow flow, Frame frame)
    {
        Close(flow);
        HtmlElement[] children = [.. element.Children.OfType<HtmlElement>()];
        foreach (HtmlElement caption in children.Where(c => c.IsHtml("caption")))
        {
            HtmlStyle captionStyle = StyleOf(caption, style);
            Block(caption, captionStyle, "block", flow, frame);
        }

        // The margin above the table (collapsed with the one before it) as a group's margin, and a page break waiting for it.
        double above = Math.Max(0, Collapse(flow.PendingSpace, style.Length("margin-top", flow.Width) ?? 0));
        flow.PendingSpace = 0;
        BreakBefore(style, flow);
        Table table = new(document);
        if (above > 0 && flow.Container.Blocks.Count > 0 && flow.Container.Blocks[^1] is Paragraph previous)
        {
            // After a paragraph, the space is the paragraph's: the table stays a plain block, which breaks between rows.
            previous.Format.SpaceAfter = (previous.Format.SpaceAfter ?? 0) + above;
            flow.Container.Blocks.Add(table);
        }
        else if (above > 0)
        {
            ContentControl spaced = new(document) { Box = new BoxStyle { MarginTop = above } };
            spaced.Properties.Kind = ContentControlKind.Group;
            flow.Container.Blocks.Add(spaced);
            spaced.Blocks.Add(table);
        }
        else
        {
            flow.Container.Blocks.Add(table);
        }

        double available = Math.Max(1, flow.Width - frame.Left - frame.Right);
        FormatTable(table, style, flow, frame, available, above);
        FillRows(table, element, TableRows(element, style), available);

        if (table.Rows.Count == 0)
        {
            (table.Parent as ContentControl ?? (Node)table).Remove();
        }

        flow.PendingSpace = Math.Max(0, style.Length("margin-bottom", flow.Width) ?? 0);
        BreakAfter(style, flow);
    }

    /// <summary>The table's own width, position, borders and background.</summary>
    private static void FormatTable(Table table, HtmlStyle style, Flow flow, Frame frame, double available, double above)
    {
        TableFormat format = table.Format;
        if (style.Computed.TryGetValue("width", out IReadOnlyList<CssComponentValue>? widthValue)
            && widthValue.FirstOrDefault(v => v is CssTokenValue { Token.Kind: not CssTokenKind.Whitespace }) is CssTokenValue { Token: { Kind: CssTokenKind.Percentage } percent })
        {
            format.Width = TableWidth.Percent(Math.Max(0, HtmlStyle.Finite(percent.Number)));
        }
        else if (style.Length("width", available) is { } width)
        {
            // A table wider than the page is fitted to it, as print shrinks a page to fit. A cell grows to fit a table in it
            // where the outer table has room, so in a cell the limit here is the outer table's width; the layout holds the
            // table to its cell where there is no such room.
            format.Width = TableWidth.Points(Math.Clamp(width, 0, Math.Max(1, flow.Room - frame.Left - frame.Right)));
        }

        // A right-to-left table has its columns from the right, and the model's left and right are its start and end.
        bool rtl = style.Keyword("direction") == "rtl";
        if (rtl)
        {
            format.Bidi = true;
        }

        (string start, string end, string startMargin, string endMargin) = rtl
            ? ("right", "left", "margin-right", "margin-left") : ("left", "right", "margin-left", "margin-right");
        bool autoStart = style.Keyword(startMargin) == "auto";
        bool autoEnd = style.Keyword(endMargin) == "auto";
        format.Alignment = autoStart && autoEnd ? TableAlignment.Center : autoStart ? TableAlignment.Right : TableAlignment.Left;
        format.Indent = (rtl ? frame.Right : frame.Left) + (style.Length(startMargin, flow.Width) ?? 0);
        format.CellMarginLeft = 0;
        format.CellMarginRight = 0;
        format.CellMarginTop = 0;
        format.CellMarginBottom = 0;
        if (style.Keyword("border-collapse") != "collapse" && style.Length("border-spacing") is { } spacing && spacing > 0)
        {
            format.CellSpacing = spacing / 2;
        }

        Border? tableBorder = BorderOf(style, "top");
        if (tableBorder is not null)
        {
            format.BorderTop = tableBorder;
            format.BorderBottom = BorderOf(style, "bottom");
            format.BorderLeft = BorderOf(style, start);
            format.BorderRight = BorderOf(style, end);
        }

        if (style.Color("background-color") is { } background)
        {
            format.Shading = Shading.Solid(background);
        }

        // A floated table floats at its side of the column, the text wrapping on the other side, as a browser lays it out.
        if (style.Keyword("float") is "left" or "right")
        {
            format.Position = new TablePosition
            {
                HorizontalAnchor = HorizontalAnchor.Column,
                HorizontalAlignment = style.Keyword("float") == "left" ? FloatingAlignment.Start : FloatingAlignment.End,
                VerticalAnchor = VerticalAnchor.Paragraph,
                DistanceLeft = Math.Max(0, style.Length("margin-left", flow.Width) ?? 0),
                DistanceRight = Math.Max(0, style.Length("margin-right", flow.Width) ?? 0),
                DistanceTop = above,
                DistanceBottom = Math.Max(0, style.Length("margin-bottom", flow.Width) ?? 0),
                OneSided = true,
            };
        }
    }

    /// <summary>The table's rows in the order they are shown, with their cells.</summary>
    private List<TableRow> TableRows(HtmlElement element, HtmlStyle style)
    {
        // Rows in rendering order: header groups first, then bodies and loose rows, then footers.
        List<TableRow> rows = [];
        List<TableRow> footers = [];
        List<TableRow> headers = [];
        List<HtmlNode> loose = [];
        foreach (HtmlNode node in element.Children)
        {
            if (node is not HtmlElement child)
            {
                Loose(loose, node);
                continue;
            }

            if (child.IsHtml("caption"))
            {
                continue;
            }

            HtmlStyle childStyle = StyleOf(child, style);
            string display = childStyle.Keyword("display") ?? "inline";
            switch (display)
            {
                case "table-row":
                    AnonymousRow(rows, loose, element, style, false);
                    rows.Add(RowOf(child, childStyle, false));
                    break;
                case "table-header-group" or "table-row-group" or "table-footer-group":
                    AnonymousRow(rows, loose, element, style, false);
                    bool head = display == "table-header-group";
                    List<TableRow> target = head ? headers : display == "table-footer-group" ? footers : rows;
                    List<HtmlNode> strays = [];
                    foreach (HtmlNode inner in child.Children)
                    {
                        if (inner is HtmlElement row && StyleOf(row, childStyle) is var rowStyle && rowStyle.Keyword("display") == "table-row")
                        {
                            AnonymousRow(target, strays, child, childStyle, head, child);
                            target.Add(RowOf(row, rowStyle, head) with { Group = child });
                        }
                        else
                        {
                            Loose(strays, inner);
                        }
                    }

                    AnonymousRow(target, strays, child, childStyle, head, child);
                    break;
                case "table-column" or "table-column-group" or "table-caption" or "none":
                    break;
                default:
                    loose.Add(child);
                    break;
            }
        }

        AnonymousRow(rows, loose, element, style, false);

        return [.. headers, .. rows, .. footers];
    }

    /// <summary>
    /// Makes the rows and cells. Tables in cells come back through here, so this and <see cref="BuildTable"/> keep little on
    /// the stack: the depth limit is reached before the stack runs out.
    /// </summary>
    private void FillRows(Table table, HtmlElement element, List<TableRow> sources, double available)
    {
        // The columns row spans still cover, each with its width and the last row it reaches, in its row group.
        SortedDictionary<int, (int Span, int Last)> spans = [];
        double tableWidth = table.Format.Width is { Unit: WidthUnit.Points } fixedWidth ? fixedWidth.Value
            : table.Format.Width is { Unit: WidthUnit.Percent } share ? available * share.Value / 100 : available;
        int columns = Math.Max(1, sources.Count == 0 ? 1 : sources.Max(s => s.Cells.Sum(c => ColumnSpanOf(c.Element))));
        HtmlElement? group = null;
        for (int index = 0; index < sources.Count; index++)
        {
            TableRow source = sources[index];
            if (source.Group != group)
            {
                spans.Clear();
                group = source.Group;
            }

            Row row = new(document);
            table.Rows.Add(row);
            if (source.Header)
            {
                row.Format.IsHeader = true;
            }

            HtmlStyle rowStyle = source.Style;
            if (source.Element is not null)
            {
                if (rowStyle.Length("height") is { } rowHeight && rowHeight > 0)
                {
                    row.Format.Height = rowHeight;
                    row.Format.HeightRule = RowHeightRule.AtLeast;
                }

                if (rowStyle.Keyword("break-inside") is "avoid" or "avoid-page" || rowStyle.Keyword("page-break-inside") == "avoid")
                {
                    row.Format.CantSplit = true;
                }
            }

            int column = 0;
            foreach (TableCell content in source.Cells)
            {
                column = FillSpans(row, spans, column, index);
                HtmlElement? cellElement = content.Element;
                int colspan = ColumnSpanOf(cellElement);
                int rowspan = cellElement is null ? 1 : Math.Clamp(IntAttribute(cellElement, "rowspan") ?? 1, 0, 65534);
                Cell cell = new(document);
                row.Cells.Add(cell);
                if (colspan > 1)
                {
                    cell.Format.GridSpan = colspan;
                }

                if (rowspan != 1)
                {
                    cell.Format.VerticalMerge = VerticalMerge.Restart;
                    spans[column] = (colspan, rowspan == 0 ? int.MaxValue : index + rowspan - 1);
                }

                if (cellElement is not null)
                {
                    FillCell(cell, cellElement, content.Style, available, tableWidth * colspan / columns, tableWidth);
                }
                else
                {
                    FillAnonymousCell(cell, source.Element ?? element, content.Style, content.Nodes!, available);
                }

                if (table.Format.Bidi == true)
                {
                    MirrorSides(cell.Format);
                }

                column += colspan;
            }

            EndRow(row, spans, column, index);

            if (row.Cells.Count == 0)
            {
                row.Cells.Add(new Cell(document)).AddParagraph();
            }
        }
    }

    /// <summary>A cell of a right-to-left table: the style's left and right are the cell's end and start.</summary>
    private static void MirrorSides(CellFormat format)
    {
        (format.MarginLeft, format.MarginRight) = (format.MarginRight, format.MarginLeft);
        (format.BorderLeft, format.BorderRight) = (format.BorderRight, format.BorderLeft);
    }

    /// <summary>The most cells row spans add to the tables of one page; spans past it end at their first row.</summary>
    private const int MaxSpannedCells = 100_000;

    private int spannedCells;

    /// <summary>
    /// Continuation cells for the row spans that cover <paramref name="column"/> and the columns straight after them; the
    /// next free column.
    /// </summary>
    private int FillSpans(Row row, SortedDictionary<int, (int Span, int Last)> spans, int column, int index)
    {
        while (spans.TryGetValue(column, out (int Span, int Last) spanned) && spanned.Last >= index)
        {
            if (spannedCells >= MaxSpannedCells)
            {
                Warn(ConversionWarningKind.FormattingDropped, "Row spans past the most cells they may add");
                spans.Clear();
                break;
            }

            spannedCells++;
            Cell continuation = new(document);
            row.Cells.Add(continuation);
            continuation.Format.VerticalMerge = VerticalMerge.Continue;
            if (spanned.Span > 1)
            {
                continuation.Format.GridSpan = spanned.Span;
            }

            continuation.AddParagraph();
            column += spanned.Span;
        }

        return column;
    }

    /// <summary>
    /// The end of a row: the columns row spans cover past its last cell are filled, with empty cells up to them, and the
    /// spans that have ended (or that a cell of this row covered) are let go.
    /// </summary>
    private void EndRow(Row row, SortedDictionary<int, (int Span, int Last)> spans, int column, int index)
    {
        column = FillSpans(row, spans, column, index);
        if (spannedCells >= MaxSpannedCells && spans.Count > 0)
        {
            // No span adds a cell from here on: kept, each further row would walk them all for nothing.
            if (spans.Values.Any(s => s.Last > index))
            {
                Warn(ConversionWarningKind.FormattingDropped, "Row spans past the most cells they may add");
            }

            spans.Clear();
        }

        if (spans.Count == 0)
        {
            return;
        }

        List<int> ended = [];
        foreach ((int at, (int Span, int Last) spanned) in spans.ToList())
        {
            if (at >= column && spanned.Last >= index && spannedCells < MaxSpannedCells)
            {
                spannedCells++;
                Cell gap = new(document);
                row.Cells.Add(gap);
                if (at - column > 1)
                {
                    gap.Format.GridSpan = at - column;
                }

                gap.AddParagraph();
                column = FillSpans(row, spans, at, index);
            }

            if (spanned.Last <= index)
            {
                ended.Add(at);
            }
        }

        foreach (int at in ended)
        {
            spans.Remove(at);
        }
    }

    private static int ColumnSpanOf(HtmlElement? cell) => cell is null ? 1 : Math.Clamp(IntAttribute(cell, "colspan") ?? 1, 1, 1000);

    /// <summary>A row of a table: its element (null for one CSS makes around loose content) and its cells.</summary>
    private readonly record struct TableRow(HtmlElement? Element, HtmlStyle Style, bool Header, List<TableCell> Cells, HtmlElement? Group = null);

    /// <summary>A cell: a cell element, or the loose content of an anonymous cell with the style around it.</summary>
    private readonly record struct TableCell(HtmlElement? Element, HtmlStyle Style, List<HtmlNode>? Nodes);

    /// <summary>A row element's cells: its table cells, and anonymous cells around whatever else it holds (CSS 2 17.2.1).</summary>
    private TableRow RowOf(HtmlElement row, HtmlStyle style, bool header)
    {
        List<TableCell> cells = [];
        List<HtmlNode> loose = [];
        foreach (HtmlNode node in row.Children)
        {
            if (node is HtmlElement child && StyleOf(child, style) is var childStyle && childStyle.Keyword("display") == "table-cell")
            {
                AnonymousCell(cells, loose, style);
                cells.Add(new TableCell(child, childStyle, null));
            }
            else
            {
                Loose(loose, node);
            }
        }

        AnonymousCell(cells, loose, style);
        return new TableRow(row, style, header, cells);
    }

    /// <summary>Keeps an element or text for an anonymous box; white space between rows and cells is not content.</summary>
    private static void Loose(List<HtmlNode> loose, HtmlNode node)
    {
        if (node is HtmlElement || (node is HtmlText text && !string.IsNullOrWhiteSpace(text.Data)))
        {
            loose.Add(node);
        }
    }

    private void AnonymousCell(List<TableCell> cells, List<HtmlNode> loose, HtmlStyle style)
    {
        if (loose.Exists(n => Shows(n, style)))
        {
            cells.Add(new TableCell(null, style, [.. loose]));
        }

        loose.Clear();
    }

    /// <summary>A row around the loose content of a table or a row group.</summary>
    private void AnonymousRow(List<TableRow> rows, List<HtmlNode> loose, HtmlElement parent, HtmlStyle style, bool header, HtmlElement? group = null)
    {
        if (loose.Count == 0)
        {
            return;
        }

        List<TableCell> cells = [];
        List<HtmlNode> anonymous = [];
        foreach (HtmlNode node in loose)
        {
            if (node is HtmlElement child && StyleOf(child, style) is var childStyle && childStyle.Keyword("display") == "table-cell")
            {
                AnonymousCell(cells, anonymous, style);
                cells.Add(new TableCell(child, childStyle, null));
            }
            else
            {
                anonymous.Add(node);
            }
        }

        AnonymousCell(cells, anonymous, style);
        loose.Clear();
        if (cells.Count > 0)
        {
            rows.Add(new TableRow(null, style, header, cells, group));
        }
    }

    /// <summary>Whether loose content puts anything on the page: text, or an element with text, a picture or a control.</summary>
    private bool Shows(HtmlNode node, HtmlStyle parentStyle)
    {
        if (node is HtmlText text)
        {
            return !string.IsNullOrWhiteSpace(text.Data);
        }

        if (node is not HtmlElement element || StyleOf(element, parentStyle).Keyword("display") == "none")
        {
            return false;
        }

        return IsReplaced(element) || element.Descendants().Any(d => d is HtmlText t ? !string.IsNullOrWhiteSpace(t.Data) : d is HtmlElement e && IsReplaced(e));

        static bool IsReplaced(HtmlElement e) => e.LocalName is "img" or "input" or "select" or "textarea" or "hr" or "br" or "object" or "embed" or "iframe" or "math";
    }

    private void FillAnonymousCell(Cell cell, HtmlElement element, HtmlStyle style, List<HtmlNode> nodes, double tableWidth)
    {
        Flow flow = new(cell, Math.Max(1, tableWidth));
        Frame frame = new(element, style, null);
        string? outerLink = currentLink;
        if (depth >= options.Limits.MaxDepth)
        {
            Warn(ConversionWarningKind.LayoutApproximated, "Elements nested deeper than the limit, read as plain text");
            AddText(string.Concat(nodes.SelectMany(n => n is HtmlElement e ? e.Descendants().OfType<HtmlText>() : n is HtmlText t ? [t] : []).Select(t => t.Data)), style, flow, frame);
        }
        else
        {
            depth++;
            foreach (HtmlNode node in nodes)
            {
                Node(node, style, flow, frame);
            }

            depth--;
        }

        currentLink = outerLink;
        Close(flow);
        FinishFlow(flow);
    }

    private static int? IntAttribute(HtmlElement element, string name)
    {
        return element.GetAttribute(name, null) is { } value && int.TryParse(value.Trim(), out int number) ? number : null;
    }

    private void FillCell(Cell cell, HtmlElement element, HtmlStyle style, double tableWidth, double share, double room)
    {
        CellFormat format = cell.Format;
        // calc() may give less than 0 where a plain padding cannot.
        format.MarginLeft = Math.Max(0, style.Length("padding-left", tableWidth) ?? 0);
        format.MarginRight = Math.Max(0, style.Length("padding-right", tableWidth) ?? 0);
        format.MarginTop = Math.Max(0, style.Length("padding-top", tableWidth) ?? 0);
        format.MarginBottom = Math.Max(0, style.Length("padding-bottom", tableWidth) ?? 0);
        format.BorderTop = BorderOf(style, "top");
        format.BorderBottom = BorderOf(style, "bottom");
        format.BorderLeft = BorderOf(style, "left");
        format.BorderRight = BorderOf(style, "right");

        // A cell's top and bottom borders add to its height in CSS: all of each where they are separate; where borders
        // collapse onto the lines between rows, half of the line above and half of the one below, the neighbour's line
        // taken to be the cell's own where the cell draws only one (rows ruled by bottom borders alone).
        double top = format.BorderTop?.Width ?? 0, bottom = format.BorderBottom?.Width ?? 0;
        if (style.Keyword("border-collapse") == "collapse")
        {
            (top, bottom) = (top > 0 ? top : bottom, bottom > 0 ? bottom : top);
            top /= 2;
            bottom /= 2;
        }

        format.MarginTop += top;
        format.MarginBottom += bottom;
        if (style.Color("background-color") is { } background)
        {
            format.Shading = Shading.Solid(background);
        }

        format.VerticalAlignment = style.Keyword("vertical-align") switch
        {
            "top" => VerticalAlignment.Top,
            "bottom" => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Center,
        };
        if (style.Computed.TryGetValue("width", out IReadOnlyList<CssComponentValue>? widthValue)
            && widthValue.FirstOrDefault(v => v is CssTokenValue { Token.Kind: not CssTokenKind.Whitespace }) is CssTokenValue { Token: { Kind: CssTokenKind.Percentage } percent })
        {
            format.Width = TableWidth.Percent(Math.Max(0, HtmlStyle.Finite(percent.Number)));
        }
        else if (style.Length("width", tableWidth) is { } width)
        {
            format.Width = TableWidth.Points(Math.Max(0, width));
        }

        if (style.Keyword("white-space") == "nowrap")
        {
            format.NoWrap = true;
        }

        // Percentages inside the cell are of the cell: its own width where given, else its columns' share of the table.
        double content = format.Width is { Unit: WidthUnit.Points } given ? given.Value
            : format.Width is { Unit: WidthUnit.Percent } part ? room * part.Value / 100 : share;
        content -= format.MarginLeft.GetValueOrDefault() + format.MarginRight.GetValueOrDefault();
        Flow flow = new(cell, Math.Max(1, content)) { Room = Math.Max(1, tableWidth) };
        Frame frame = new(element, style, null);
        string? outerLink = currentLink;
        Children(element, style, flow, frame);
        currentLink = outerLink;
        Close(flow);
        FinishFlow(flow);
    }
}
