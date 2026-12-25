using Egami.Css;

namespace Egap.Documents.Html;

/// <summary>
/// An element's computed style with the Word mappings the reader adds to Egami.Css's typed getters: lengths in points (a CSS
/// pixel is 0.75 points and the viewport is a Letter page), font sizes in points, colours as document colours, and generic
/// font families as the faces Word documents use.
/// </summary>
internal sealed class HtmlStyle
{
    /// <summary>Points per CSS pixel.</summary>
    public const double PointsPerPixel = ImageSize.PointsPerPixel;

    /// <summary>The medium font size: 16 CSS pixels.</summary>
    public const double MediumSize = 12;

    /// <summary>The longest length read, in points: 33,554,428 CSS pixels, about where browsers stop too.</summary>
    public const double MaxLength = 33_554_428 * PointsPerPixel;

    /// <summary>The largest font size read, in points.</summary>
    private const double MaxFontSize = 10_000;

    /// <summary>A number from a style sheet as one the model holds: within <see cref="MaxLength"/> either way, and 0 for no number.</summary>
    public static double Finite(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, -MaxLength, MaxLength);

    public HtmlStyle(CssComputedStyle computed, HtmlStyle? parent, double rootSize, CssCascadedStyle? cascaded = null)
    {
        Computed = computed;
        Cascaded = cascaded;
        Parent = parent;
        FontSize = Math.Clamp(Finite(ResolveFontSize(computed, parent?.FontSize ?? MediumSize, rootSize)), 0, MaxFontSize);
        RootSize = parent is null ? FontSize : rootSize;
    }

    public CssComputedStyle Computed { get; }

    /// <summary>The element the style is of; null for a page margin box's.</summary>
    public HtmlElement? Element { get; init; }

    /// <summary>The cascaded style, for where a value came from (the quirks look for the user agent's own margins).</summary>
    public CssCascadedStyle? Cascaded { get; }

    /// <summary>Whether a property's value is the user agent style sheet's (or the initial value).</summary>
    public bool FromUserAgent(string property)
    {
        return Cascaded is null || !Cascaded.TryGetDeclaration(property, out _, out CssOrigin origin) || origin == CssOrigin.UserAgent;
    }

    public HtmlStyle? Parent { get; }

    /// <summary>The font size in points.</summary>
    public double FontSize { get; }

    /// <summary>The root element's font size in points, for rem.</summary>
    public double RootSize { get; }

    /// <summary>
    /// A keyword property's value, lowercased; for a value of several words, its first (<c>display: block flow</c> reads as
    /// block); null when it has none or does not start with an identifier.
    /// </summary>
    public string? Keyword(string property)
    {
        if (Computed.TryGetKeyword(property, out string? keyword))
        {
            return keyword;
        }

        if (!Computed.TryGetValue(property, out IReadOnlyList<CssComponentValue>? value))
        {
            return null;
        }

        for (int i = 0; i < value.Count; i++)
        {
            if (value[i] is not CssTokenValue { Token.Kind: CssTokenKind.Whitespace })
            {
                return value[i] is CssTokenValue { Token: { Kind: CssTokenKind.Ident } ident } ? ident.Value.ToLowerInvariant() : null;
            }
        }

        return null;
    }

    /// <summary>A property's identifiers, lowercased (for text-decoration-line and the like).</summary>
    public IReadOnlyList<string> Keywords(string property)
    {
        return Computed.GetKeywords(property);
    }

    public string? Text(string property)
    {
        return Computed.GetValueText(property);
    }

    /// <summary>An integer property such as z-index; null for auto, none or no value.</summary>
    public int? Integer(string property)
    {
        return Computed.TryGetInteger(property, out int value) ? value : null;
    }

    /// <summary>A length property in points; percentages of <paramref name="percentBase"/>; null for auto, none or no value.</summary>
    public double? Length(string property, double percentBase = 0)
    {
        if (Computed.TryGetLength(property, out CssLength length))
        {
            return Points(length, percentBase);
        }

        // Unitless numbers (quirks) and calc() with one term.
        return Computed.TryGetValue(property, out IReadOnlyList<CssComponentValue>? value) ? Length(value, percentBase) : null;
    }

    public double? Length(IReadOnlyList<CssComponentValue> value, double percentBase = 0)
    {
        CssComponentValue? single = null;
        for (int i = 0; i < value.Count; i++)
        {
            if (value[i] is CssTokenValue { Token.Kind: CssTokenKind.Whitespace })
            {
                continue;
            }

            if (single is not null)
            {
                return null;
            }

            single = value[i];
        }

        return single is null ? null : Length(single, percentBase);
    }

    public double? Length(CssComponentValue item, double percentBase)
    {
        if (CssLength.TryParse(item, out CssLength length))
        {
            return Points(length, percentBase);
        }

        if (item is CssFunction { Name: var name } function && name.Equals("calc", StringComparison.OrdinalIgnoreCase))
        {
            // calc() with one term is common enough ("calc(100% - 2em)" is not); the rest counts as no value.
            return Length(function.Arguments, percentBase);
        }

        return null;
    }

    private double Points(CssLength length, double percentBase)
    {
        return length.Unit switch
        {
            CssUnit.Percent => Finite(length.Value / 100 * percentBase),
            CssUnit.None when length.Value == 0 => 0,
            _ => ToPoints(length, FontSize, RootSize),
        };
    }

    public static double ToPoints(CssLength length, double fontSize, double rootSize)
    {
        double v = length.Value;
        return Finite(length.Unit switch
        {
            CssUnit.Px => v * PointsPerPixel,
            CssUnit.Pt => v,
            CssUnit.Pc => v * 12,
            CssUnit.In => v * 72,
            CssUnit.Cm => v * 72 / 2.54,
            CssUnit.Mm => v * 72 / 25.4,
            CssUnit.Q => v * 72 / 101.6,
            CssUnit.Em => v * fontSize,
            CssUnit.Rem => v * rootSize,
            CssUnit.Ex or CssUnit.Ch or CssUnit.Rex or CssUnit.Rch => v * fontSize / 2,
            CssUnit.Lh or CssUnit.Rlh => v * fontSize * 1.2,
            CssUnit.Cap or CssUnit.Rcap => v * fontSize * 0.7,
            CssUnit.Ic or CssUnit.Ric => v * fontSize,

            // Viewport units of a printed page: a Letter page's 816 by 1056 CSS pixels.
            CssUnit.Vw or CssUnit.Svw or CssUnit.Lvw or CssUnit.Dvw or CssUnit.Vi => v * 816 / 100 * PointsPerPixel,
            CssUnit.Vh or CssUnit.Svh or CssUnit.Lvh or CssUnit.Dvh or CssUnit.Vb => v * 1056 / 100 * PointsPerPixel,
            CssUnit.Vmin => v * 816 / 100 * PointsPerPixel,
            CssUnit.Vmax => v * 1056 / 100 * PointsPerPixel,
            _ => v * PointsPerPixel,
        });
    }

    /// <summary>
    /// A colour property, with currentcolor resolved; null for transparent or none. The model's colours are opaque: a
    /// translucent one is mixed with the background it shows over.
    /// </summary>
    public DocumentColor? Color(string property)
    {
        if (!Computed.TryGetColor(property, out CssColor color))
        {
            return null;
        }

        (byte r, byte g, byte b, byte a) = color.ToRgba8();
        if (a < 8)
        {
            return null;
        }

        if (a < 255)
        {
            // A background shows over what is behind its element; other colours over the element's own background.
            (r, g, b) = Over((r, g, b, a), property == "background-color" ? Parent?.Backdrop ?? White : Backdrop);
        }

        return DocumentColor.FromRgb(new Egami.Pixels.Rgba8(r, g, b, 255));
    }

    private static readonly (byte, byte, byte) White = (255, 255, 255);

    private (byte, byte, byte)? backdrop;

    /// <summary>The colour behind this element's content: its background over its ancestors', over white paper.</summary>
    private (byte, byte, byte) Backdrop
    {
        get
        {
            if (backdrop is { } known)
            {
                return known;
            }

            // The ancestors' first, from the top: asking the parent would go a call deeper for each of them.
            for (HtmlStyle? at = Parent; at is not null && at.backdrop is null; at = Parent)
            {
                HtmlStyle highest = at;
                while (highest.Parent is { backdrop: null } above)
                {
                    highest = above;
                }

                _ = highest.Backdrop;
                if (ReferenceEquals(highest, at))
                {
                    break;
                }
            }

            (byte, byte, byte) behind = Parent?.Backdrop ?? White;
            if (Computed.TryGetColor("background-color", out CssColor color) && color.ToRgba8() is { A: >= 8 } own)
            {
                behind = Over((own.R, own.G, own.B, own.A), behind);
            }

            backdrop = behind;
            return behind;
        }
    }

    private static (byte, byte, byte) Over((byte R, byte G, byte B, byte A) top, (byte R, byte G, byte B) under)
    {
        byte Mix(byte over, byte back) => (byte)(((over * top.A) + (back * (255 - top.A)) + 127) / 255);
        return (Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    private Decorations? decorations;

    /// <summary>
    /// The lines through or under this element's text: its own <c>text-decoration</c> and those of the elements around it,
    /// which act on everything inside them (an inline block, a float or a positioned box starts afresh).
    /// </summary>
    public Decorations TextDecorations
    {
        get
        {
            if (decorations is { } known)
            {
                return known;
            }

            // The ancestors' first, from the top, as for the backdrop.
            for (HtmlStyle? at = Parent; at is not null && at.decorations is null; at = Parent)
            {
                HtmlStyle highest = at;
                while (highest.Parent is { decorations: null } above)
                {
                    highest = above;
                }

                _ = highest.TextDecorations;
                if (ReferenceEquals(highest, at))
                {
                    break;
                }
            }

            // Only an element with lines around it need ask whether it starts afresh.
            Decorations result = Parent?.TextDecorations ?? default;
            if (result != default
                && (Keyword("display") is "inline-block" or "inline-table" || Keyword("float") is "left" or "right" || Keyword("position") is "absolute" or "fixed"))
            {
                result = default;
            }

            IReadOnlyList<string> lines = Keywords("text-decoration-line") is { Count: > 0 } longhand ? longhand : Keywords("text-decoration");
            if (lines.Contains("underline"))
            {
                UnderlineStyle underline = Keywords("text-decoration-style") switch
                {
                    var s when s.Contains("double") => UnderlineStyle.Double,
                    var s when s.Contains("dotted") || Keywords("text-decoration").Contains("dotted") => UnderlineStyle.Dotted,
                    var s when s.Contains("dashed") => UnderlineStyle.Dash,
                    var s when s.Contains("wavy") => UnderlineStyle.Wave,
                    _ => UnderlineStyle.Single,
                };
                result = result with { Underline = underline };
            }

            result = result with { LineThrough = result.LineThrough || lines.Contains("line-through"), Overline = result.Overline || lines.Contains("overline") };
            decorations = result;
            return result;
        }
    }

    /// <summary>The decoration lines on an element's text.</summary>
    public readonly record struct Decorations(UnderlineStyle? Underline, bool LineThrough, bool Overline);

    /// <summary>The first font family, a generic family mapped to the face Word documents use.</summary>
    public string? FontFamily()
    {
        if (!Computed.TryGetFontFamilies(out CssFontFamilyList? families) || families.Families.Count == 0)
        {
            return null;
        }

        CssFontFamily entry = families.Families[0];
        string family = entry.Name;
        string? generic = !entry.IsGeneric ? null : family.ToLowerInvariant() switch
        {
            "serif" or "ui-serif" => "Times New Roman",
            "sans-serif" or "ui-sans-serif" or "system-ui" or "-apple-system" => "Arial",
            "monospace" or "ui-monospace" => "Courier New",
            "cursive" => "Comic Sans MS",
            "fantasy" => "Impact",
            _ => null,
        };
        return generic ?? family;
    }

    public bool Bold => Computed.GetFontWeight() >= 600;

    public bool Italic => Keyword("font-style") is "italic" or "oblique";

    // The absolute-size keywords in CSS pixels. These are the sizes Egap has always used (small is 13px); CSS Fonts 4's
    // scaling factors, which CssComputedStyle.GetFontSize uses, give other sizes for all but medium and the largest three.
    private static readonly Dictionary<string, double> SizeKeywords = new(StringComparer.Ordinal)
    {
        ["xx-small"] = 9 * PointsPerPixel,
        ["x-small"] = 10 * PointsPerPixel,
        ["small"] = 13 * PointsPerPixel,
        ["medium"] = 16 * PointsPerPixel,
        ["large"] = 18 * PointsPerPixel,
        ["x-large"] = 24 * PointsPerPixel,
        ["xx-large"] = 32 * PointsPerPixel,
        ["xxx-large"] = 48 * PointsPerPixel,
    };

    private static double ResolveFontSize(CssComputedStyle computed, double parentSize, double rootSize)
    {
        if (!computed.IsSetOnElement("font-size") && computed.Parent is not null)
        {
            return parentSize;
        }

        if (computed.TryGetKeyword("font-size", out string? keyword))
        {
            return keyword switch
            {
                "larger" => parentSize * 1.2,
                "smaller" => parentSize / 1.2,
                _ => SizeKeywords.TryGetValue(keyword, out double size) ? size : parentSize,
            };
        }

        if (computed.TryGetLength("font-size", out CssLength length))
        {
            // em and ex in font-size are of the parent's size.
            return length.Unit == CssUnit.Percent ? parentSize * length.Value / 100 : Math.Max(1, ToPoints(length, parentSize, rootSize));
        }

        // A unitless number (quirks) reads as pixels.
        return computed.TryGetValue("font-size", out IReadOnlyList<CssComponentValue>? value) && CssLength.TryParse(value, out length)
            ? Math.Max(1, ToPoints(length, parentSize, rootSize))
            : parentSize;
    }
}
