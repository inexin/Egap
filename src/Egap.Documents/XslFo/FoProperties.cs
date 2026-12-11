namespace Egap.Documents.XslFo;

/// <summary>
/// The XSL 1.1 properties (chapter 7): which exist, which are inherited, their initial values, and how the shorthands
/// (7.31) and compound values expand into the properties they set.
/// </summary>
internal static class FoProperties
{
    /// <summary>Whether <paramref name="name"/> (or the property whose component it names, as in <c>space-before.optimum</c>) is an XSL 1.1 property.</summary>
    public static bool IsKnown(string name)
    {
        int dot = name.IndexOf('.');
        return Known.Contains(dot < 0 ? name : name[..dot]);
    }

    /// <summary>Whether the property is inherited (XSL 1.1, 5.1.4 and the property table in appendix B).</summary>
    public static bool IsInherited(string name)
    {
        int dot = name.IndexOf('.');
        return Inherited.Contains(dot < 0 ? name : name[..dot]);
    }

    /// <summary>A property's initial value, or null when it has none that matters here.</summary>
    public static string? Initial(string name) => Initials.GetValueOrDefault(name);

    /// <summary>
    /// The properties an element's attributes specify, shorthands expanded: a shorthand sets the properties it stands for,
    /// and a property given explicitly wins over the shorthand that also sets it (XSL 1.1, 5.2), whatever their order.
    /// Attributes in other namespaces, and <c>xml:lang</c>'s, are handled here too.
    /// </summary>
    public static Dictionary<string, string> Specified(FoElement element, Action<string>? unknown)
    {
        Dictionary<string, string> specified = new(StringComparer.Ordinal);
        if (element.Attributes.Count == 0)
        {
            return specified;
        }

        // Shorthands first, the broadest first, then the properties named outright.
        foreach (int pass in (ReadOnlySpan<int>)[0, 1, 2])
        {
            foreach ((string ns, string local, string prefix, string value) in element.Attributes)
            {
                if (ns == FoElement.XmlNamespace)
                {
                    if (pass == 0 && local == "lang")
                    {
                        Lang(value, specified);
                    }

                    continue;
                }

                if (ns.Length != 0)
                {
                    // fox:alt-text is read with the image it describes.
                    if (pass == 2 && !(ns == FoReader.FoxNamespace && local == "alt-text"))
                    {
                        unknown?.Invoke(prefix.Length > 0 ? prefix + ":" + local : local);
                    }

                    continue;
                }

                int level = ShorthandLevel(local);
                if (level != pass)
                {
                    continue;
                }

                if (level < 2)
                {
                    Expand(local, value.Trim(), specified);
                }
                else
                {
                    if (!IsKnown(local))
                    {
                        unknown?.Invoke(local);
                    }

                    specified[local] = value.Trim();
                }
            }
        }

        return specified;
    }

    /// <summary>0 for the broadest shorthands, 1 for those that set one side or one aspect, 2 for a property itself.</summary>
    private static int ShorthandLevel(string name) => name switch
    {
        "border" or "margin" or "padding" or "font" or "background" or "white-space" or "page-break-before" or "page-break-after"
            or "page-break-inside" or "vertical-align" or "position" or "size" or "border-spacing" => 0,
        "border-top" or "border-bottom" or "border-left" or "border-right" or "border-width" or "border-style" or "border-color"
            or "border-before" or "border-after" or "border-start" or "border-end" => 1,
        _ => 2,
    };

    private static readonly string[] Sides = ["top", "right", "bottom", "left"];

    private static void Expand(string name, string value, Dictionary<string, string> specified)
    {
        switch (name)
        {
            case "margin" or "padding":
                FourSides(value, side => $"{name}-{side}", specified);
                break;
            case "border-width" or "border-style" or "border-color":
                {
                    string aspect = name[7..];
                    FourSides(value, side => $"border-{side}-{aspect}", specified);
                    break;
                }

            case "border":
                foreach (string side in Sides)
                {
                    BorderSide(side, value, specified);
                }

                break;
            case "border-top" or "border-bottom" or "border-left" or "border-right" or "border-before" or "border-after" or "border-start" or "border-end":
                BorderSide(name[7..], value, specified);
                break;
            case "font":
                Font(value, specified);
                break;
            case "background":
                foreach (string part in Split(value))
                {
                    if (part.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                    {
                        specified["background-image"] = part;
                    }
                    else if (part is "repeat" or "repeat-x" or "repeat-y" or "no-repeat")
                    {
                        specified["background-repeat"] = part;
                    }
                    else if (part is "scroll" or "fixed")
                    {
                        specified["background-attachment"] = part;
                    }
                    else if (IsColor(part))
                    {
                        specified["background-color"] = part;
                    }
                }

                break;
            case "white-space":
                (string? linefeed, string? collapse, string? treatment, string? wrap) = value switch
                {
                    "normal" => ("treat-as-space", "true", "ignore-if-surrounding-linefeed", "wrap"),
                    "pre" => ("preserve", "false", "preserve", "no-wrap"),
                    "nowrap" => ("treat-as-space", "true", "ignore-if-surrounding-linefeed", "no-wrap"),
                    "pre-wrap" => ("preserve", "false", "preserve", "wrap"),
                    "pre-line" => ("preserve", "true", "ignore-if-surrounding-linefeed", "wrap"),
                    "inherit" => ("inherit", "inherit", "inherit", "inherit"),
                    _ => (null, null, null, null),
                };
                if (linefeed is not null)
                {
                    specified["linefeed-treatment"] = linefeed;
                    specified["white-space-collapse"] = collapse!;
                    specified["white-space-treatment"] = treatment!;
                    specified["wrap-option"] = wrap!;
                }

                break;
            case "page-break-before" or "page-break-after":
                {
                    bool before = name == "page-break-before";
                    switch (value)
                    {
                        case "always":
                            specified[before ? "break-before" : "break-after"] = "page";
                            break;
                        case "left":
                            specified[before ? "break-before" : "break-after"] = "even-page";
                            break;
                        case "right":
                            specified[before ? "break-before" : "break-after"] = "odd-page";
                            break;
                        case "avoid":
                            specified[before ? "keep-with-previous" : "keep-with-next"] = "always";
                            break;
                        case "auto":
                            specified[before ? "break-before" : "break-after"] = "auto";
                            break;
                    }

                    break;
                }

            case "page-break-inside":
                specified["keep-together"] = value == "avoid" ? "always" : value;
                break;
            case "vertical-align":
                specified["baseline-shift"] = value switch
                {
                    "sub" or "super" or "baseline" => value,
                    "top" or "text-top" or "middle" or "bottom" or "text-bottom" => "baseline",
                    _ => value,
                };
                break;
            case "position":
                specified["absolute-position"] = value is "absolute" or "fixed" ? value : "auto";
                specified["relative-position"] = value is "relative" ? "relative" : "static";
                break;
            case "size":
                specified["size"] = value;
                break;
            case "border-spacing":
                specified["border-separation"] = value;
                break;
        }
    }

    /// <summary>One to four values for the top, right, bottom and left, as CSS's box shorthands take them.</summary>
    private static void FourSides(string value, Func<string, string> property, Dictionary<string, string> specified)
    {
        List<string> parts = Split(value);
        if (parts.Count is < 1 or > 4)
        {
            return;
        }

        string top = parts[0];
        string right = parts.Count > 1 ? parts[1] : top;
        string bottom = parts.Count > 2 ? parts[2] : top;
        string left = parts.Count > 3 ? parts[3] : right;
        specified[property("top")] = top;
        specified[property("right")] = right;
        specified[property("bottom")] = bottom;
        specified[property("left")] = left;
    }

    /// <summary>A border shorthand's width, style and colour, in any order, for one side; what it leaves out goes back to its initial value.</summary>
    private static void BorderSide(string side, string value, Dictionary<string, string> specified)
    {
        string? width = null, style = null, color = null;
        foreach (string part in Split(value))
        {
            if (BorderStyles.Contains(part))
            {
                style = part;
            }
            else if (part is "thin" or "medium" or "thick" || (part.Length > 0 && (char.IsAsciiDigit(part[0]) || part[0] == '.')))
            {
                width = part;
            }
            else if (part == "inherit")
            {
                width = style = color = "inherit";
            }
            else
            {
                color = part;
            }
        }

        specified[$"border-{side}-width"] = width ?? "medium";
        specified[$"border-{side}-style"] = style ?? "none";
        if (color is not null)
        {
            specified[$"border-{side}-color"] = color;
        }
        else
        {
            specified.Remove($"border-{side}-color");
        }
    }

    /// <summary>The font shorthand: style, variant and weight in any order, the size, a line height after a slash, and the families.</summary>
    private static void Font(string value, Dictionary<string, string> specified)
    {
        List<string> parts = Split(value);
        int i = 0;
        string style = "normal", variant = "normal", weight = "normal";
        for (; i < parts.Count; i++)
        {
            string part = parts[i];
            if (part is "italic" or "oblique" or "backslant")
            {
                style = part;
            }
            else if (part == "small-caps")
            {
                variant = part;
            }
            else if (part is "bold" or "bolder" or "lighter" || (part.Length == 3 && char.IsAsciiDigit(part[0]) && part.EndsWith("00", StringComparison.Ordinal)))
            {
                weight = part;
            }
            else if (part != "normal")
            {
                break;
            }
        }

        if (i >= parts.Count)
        {
            return;
        }

        string size = parts[i++];
        string? lineHeight = null;
        int slash = size.IndexOf('/');
        if (slash > 0)
        {
            lineHeight = size[(slash + 1)..];
            size = size[..slash];
            if (lineHeight.Length == 0 && i < parts.Count)
            {
                lineHeight = parts[i++];
            }
        }
        else if (i < parts.Count && parts[i].StartsWith('/'))
        {
            lineHeight = parts[i].Length > 1 ? parts[i][1..] : i + 1 < parts.Count ? parts[++i] : null;
            i++;
        }

        specified["font-style"] = style;
        specified["font-variant"] = variant;
        specified["font-weight"] = weight;
        specified["font-size"] = size;
        specified["line-height"] = lineHeight ?? "normal";
        if (i < parts.Count)
        {
            specified["font-family"] = string.Join(' ', parts.Skip(i));
        }
    }

    /// <summary><c>xml:lang</c>: a language tag's language and country (XSL 1.1, 7.31.24).</summary>
    private static void Lang(string value, Dictionary<string, string> specified)
    {
        string[] parts = value.Trim().Split('-', '_');
        if (parts[0].Length > 0)
        {
            specified["language"] = parts[0];
        }

        if (parts.Length > 1 && parts[1].Length == 2)
        {
            specified["country"] = parts[1];
        }
    }

    /// <summary>Splits a value at white space outside brackets and quotes.</summary>
    public static List<string> Split(string value)
    {
        List<string> parts = [];
        int depth = 0;
        char quote = '\0';
        int start = -1;
        for (int i = 0; i <= value.Length; i++)
        {
            char c = i < value.Length ? value[i] : ' ';
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                start = start < 0 ? i : start;
                continue;
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth = Math.Max(0, depth - 1);
            }

            if (char.IsWhiteSpace(c) && depth == 0)
            {
                if (start >= 0)
                {
                    parts.Add(value[start..i]);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }

        if (start >= 0 && start < value.Length)
        {
            parts.Add(value[start..]);
        }

        return parts;
    }

    private static bool IsColor(string part)
    {
        return part.StartsWith('#') || part.StartsWith("rgb", StringComparison.OrdinalIgnoreCase) || part.StartsWith("cmyk(", StringComparison.OrdinalIgnoreCase)
            || part.StartsWith("system-color(", StringComparison.OrdinalIgnoreCase) || FoColors.Named(part) is not null;
    }

    public static readonly HashSet<string> BorderStyles = ["none", "hidden", "dotted", "dashed", "solid", "double", "groove", "ridge", "inset", "outset"];

    private static readonly HashSet<string> Inherited =
    [
        "azimuth", "border-collapse", "border-separation", "caption-side", "change-bar-color", "change-bar-offset", "change-bar-placement",
        "change-bar-style", "change-bar-width", "color", "country", "direction", "display-align",
        "elevation", "empty-cells", "end-indent", "font-family", "font-selection-strategy", "font-size", "font-size-adjust",
        "font-stretch", "font-style", "font-variant", "font-weight", "glyph-orientation-horizontal", "glyph-orientation-vertical",
        "hyphenate", "hyphenation-character", "hyphenation-keep", "hyphenation-ladder-count", "hyphenation-push-character-count",
        "hyphenation-remain-character-count", "intrusion-displace", "keep-together", "language", "last-line-end-indent",
        "leader-alignment", "leader-length", "leader-pattern", "leader-pattern-width", "letter-spacing", "line-height",
        "line-height-shift-adjustment", "line-stacking-strategy", "linefeed-treatment", "orphans", "page-break-inside", "pitch",
        "pitch-range", "provisional-distance-between-starts", "provisional-label-separation", "reference-orientation",
        "relative-align", "richness", "rule-style", "rule-thickness", "score-spaces", "script", "speak", "speak-header",
        "speak-numeral", "speak-punctuation", "speech-rate", "start-indent", "stress", "text-align", "text-align-last",
        "text-indent", "text-transform", "visibility", "voice-family", "volume", "white-space-collapse", "white-space-treatment",
        "widows", "word-spacing", "wrap-option", "writing-mode", "xml:lang",
    ];

    private static readonly Dictionary<string, string> Initials = new(StringComparer.Ordinal)
    {
        ["font-family"] = "sans-serif",
        ["font-size"] = "12pt",
        ["font-style"] = "normal",
        ["font-weight"] = "normal",
        ["font-variant"] = "normal",
        ["color"] = "black",
        ["line-height"] = "normal",
        ["text-align"] = "start",
        ["text-align-last"] = "relative",
        ["linefeed-treatment"] = "treat-as-space",
        ["white-space-collapse"] = "true",
        ["white-space-treatment"] = "ignore-if-surrounding-linefeed",
        ["wrap-option"] = "wrap",
        ["hyphenate"] = "false",
        ["hyphenation-character"] = "‐",
        ["hyphenation-push-character-count"] = "2",
        ["hyphenation-remain-character-count"] = "2",
        ["widows"] = "2",
        ["orphans"] = "2",
        ["writing-mode"] = "lr-tb",
        ["provisional-distance-between-starts"] = "24pt",
        ["provisional-label-separation"] = "6pt",
        ["border-collapse"] = "collapse",
        ["border-separation"] = "0pt",
        ["leader-pattern"] = "space",
        ["leader-length.minimum"] = "0pt",
        ["leader-length.optimum"] = "12pt",
        ["leader-length.maximum"] = "100%",
        ["rule-thickness"] = "1pt",
        ["rule-style"] = "solid",
        ["text-transform"] = "none",
        ["column-count"] = "1",
        ["column-gap"] = "12pt",
        ["table-layout"] = "auto",
        ["display-align"] = "auto",
        ["scaling"] = "uniform",
    };

    private static readonly HashSet<string> Known =
    [
        "absolute-position", "active-state", "alignment-adjust", "alignment-baseline", "allowed-height-scale", "allowed-width-scale",
        "auto-restore", "azimuth", "background", "background-attachment", "background-color", "background-image",
        "background-position", "background-position-horizontal", "background-position-vertical", "background-repeat",
        "baseline-shift", "blank-or-not-blank", "block-progression-dimension", "border", "border-after-color",
        "border-after-precedence", "border-after-style", "border-after-width", "border-before-color", "border-before-precedence",
        "border-before-style", "border-before-width", "border-bottom", "border-bottom-color", "border-bottom-style",
        "border-bottom-width", "border-collapse", "border-color", "border-end-color", "border-end-precedence", "border-end-style",
        "border-end-width", "border-left", "border-left-color", "border-left-style", "border-left-width", "border-right",
        "border-right-color", "border-right-style", "border-right-width", "border-separation", "border-spacing",
        "border-start-color", "border-start-precedence", "border-start-style", "border-start-width", "border-style", "border-top",
        "border-top-color", "border-top-style", "border-top-width", "border-width", "bottom", "break-after", "break-before",
        "caption-side", "case-name", "case-title", "change-bar-class", "change-bar-color", "change-bar-offset",
        "change-bar-placement", "change-bar-style", "change-bar-width", "character", "clear", "clip", "color", "color-profile-name",
        "column-count", "column-gap", "column-number", "column-width", "content-height", "content-type", "content-width",
        "country", "cue", "cue-after", "cue-before", "destination-placement-offset", "direction", "display-align",
        "dominant-baseline", "elevation", "empty-cells", "end-indent", "ends-row", "extent", "external-destination", "float",
        "flow-map-name", "flow-map-reference", "flow-name", "flow-name-reference", "font", "font-family", "font-selection-strategy",
        "font-size", "font-size-adjust", "font-stretch", "font-style", "font-variant", "font-weight", "force-page-count", "format",
        "glyph-orientation-horizontal", "glyph-orientation-vertical", "grouping-separator", "grouping-size", "height", "hyphenate",
        "hyphenation-character", "hyphenation-keep", "hyphenation-ladder-count", "hyphenation-push-character-count",
        "hyphenation-remain-character-count", "id", "index-class", "index-key", "indicate-destination", "initial-page-number",
        "inline-progression-dimension", "internal-destination", "intrusion-displace", "keep-together", "keep-with-next",
        "keep-with-previous", "language", "last-line-end-indent", "leader-alignment", "leader-length", "leader-pattern",
        "leader-pattern-width", "left", "letter-spacing", "letter-value", "line-height", "line-height-shift-adjustment",
        "line-stacking-strategy", "linefeed-treatment", "margin", "margin-bottom", "margin-left", "margin-right", "margin-top",
        "marker-class-name", "master-name", "master-reference", "max-height", "max-width", "maximum-repeats", "media-usage",
        "merge-pages-across-index-key-references", "merge-ranges-across-index-key-references", "merge-sequential-page-numbers",
        "min-height", "min-width", "number-columns-repeated", "number-columns-spanned", "number-rows-spanned", "odd-or-even",
        "orphans", "overflow", "padding", "padding-after", "padding-before", "padding-bottom", "padding-end", "padding-left",
        "padding-right", "padding-start", "padding-top", "page-break-after", "page-break-before", "page-break-inside",
        "page-citation-strategy", "page-height", "page-number-treatment", "page-position", "page-width", "pause", "pause-after",
        "pause-before", "pitch", "pitch-range", "play-during", "position", "precedence", "provisional-distance-between-starts",
        "provisional-label-separation", "ref-id", "ref-index-key", "reference-orientation", "region-name", "region-name-reference",
        "relative-align", "relative-position", "rendering-intent", "retrieve-boundary", "retrieve-boundary-within-table",
        "retrieve-class-name", "retrieve-position", "retrieve-position-within-table", "richness", "right", "role", "rule-style",
        "rule-thickness", "scale-option", "scaling", "scaling-method", "score-spaces", "script", "show-destination", "size",
        "source-document", "space-after", "space-before", "space-end", "space-start", "span", "speak", "speak-header",
        "speak-numeral", "speak-punctuation", "speech-rate", "src", "start-indent", "starting-state", "starts-row", "stress",
        "suppress-at-line-break", "switch-to", "table-layout", "table-omit-footer-at-break", "table-omit-header-at-break",
        "target-presentation-context", "target-processing-context", "target-stylesheet", "text-align", "text-align-last",
        "text-altitude", "text-decoration", "text-depth", "text-indent", "text-shadow", "text-transform", "top",
        "treat-as-word-space", "unicode-bidi", "vertical-align", "visibility", "voice-family", "volume", "white-space",
        "white-space-collapse", "white-space-treatment", "widows", "width", "word-spacing", "wrap-option", "writing-mode",
        "z-index",
    ];
}
