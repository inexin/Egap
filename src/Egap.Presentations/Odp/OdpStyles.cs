using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Odf;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>
/// The styles of an OpenDocument presentation (ODF 1.3 Part 3, 16): the common styles and the default styles, the automatic
/// styles of styles.xml (which master pages use) and of content.xml (which slides use), list styles, the named fills, dashes
/// and markers, font faces, page layouts and master pages. A style's properties resolve through its parents to the family's
/// default style.
/// </summary>
internal sealed class OdpStyles
{
    /// <summary>The scope of the styles.xml automatic styles, which master pages and their shapes name.</summary>
    public const int MasterScope = 0;

    /// <summary>The scope of the content.xml automatic styles, which slides and their shapes name.</summary>
    public const int ContentScope = 1;

    private const int MaxDepth = 32;

    private readonly Dictionary<(string Family, string Name), XElement> common = [];
    private readonly Dictionary<(string Family, string Name), XElement>[] automatic = [[], []];
    private readonly Dictionary<string, XElement> defaults = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> commonLists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement>[] automaticLists = [new(StringComparer.Ordinal), new(StringComparer.Ordinal)];
    private readonly Dictionary<string, string> fontFaces = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Kind, string Name), XElement> named = [];
    private readonly Dictionary<string, XElement> pageLayouts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> presentationLayouts = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Scope, string Family, string Name, XName Properties), Dictionary<XName, string>> cache = [];

    public OdpStyles(OdfPackage package)
        : this(package.Styles, package.Content, package.IsFlat)
    {
    }

    /// <summary>The styles of a styles.xml and a content.xml (or of one flat file, both in <paramref name="content"/>).</summary>
    public OdpStyles(XElement? stylesRoot, XElement content, bool flat)
    {
        foreach (XElement root in new[] { stylesRoot, content }.OfType<XElement>().Distinct())
        {
            foreach (XElement faces in root.Elements(OfficeNs + "font-face-decls"))
            {
                foreach (XElement face in faces.Elements(StyleNs + "font-face"))
                {
                    if (face.Attr(StyleNs, "name") is { } name && face.Attr(SvgNs, "font-family") is { } family)
                    {
                        fontFaces.TryAdd(name, Unquote(family));
                    }
                }
            }
        }

        if (stylesRoot?.Element(OfficeNs + "styles") is { } styles)
        {
            foreach (XElement element in styles.Elements())
            {
                AddStyle(element, common, commonLists);
            }
        }

        if (flat)
        {
            // A flat file holds both sets of automatic styles in one element: masters and slides share it.
            if (content.Element(OfficeNs + "automatic-styles") is { } all)
            {
                foreach (XElement element in all.Elements())
                {
                    AddStyle(element, automatic[MasterScope], automaticLists[MasterScope]);
                    AddStyle(element, automatic[ContentScope], automaticLists[ContentScope]);
                }
            }
        }
        else
        {
            if (stylesRoot?.Element(OfficeNs + "automatic-styles") is { } masterAutomatic)
            {
                foreach (XElement element in masterAutomatic.Elements())
                {
                    AddStyle(element, automatic[MasterScope], automaticLists[MasterScope]);
                }
            }

            if (content.Element(OfficeNs + "automatic-styles") is { } contentAutomatic)
            {
                foreach (XElement element in contentAutomatic.Elements())
                {
                    AddStyle(element, automatic[ContentScope], automaticLists[ContentScope]);
                }
            }
        }

        if ((stylesRoot ?? content).Element(OfficeNs + "master-styles") is { } masters)
        {
            foreach (XElement layer in masters.Elements(DrawNs + "layer-set").Elements(DrawNs + "layer"))
            {
                if (layer.Attr(DrawNs, "display") == "none" && layer.Attr(DrawNs, "name") is { } hidden)
                {
                    HiddenLayers.Add(hidden);
                }
            }

            MasterPages = [.. masters.Elements(StyleNs + "master-page")];
            if (masters.Element(StyleNs + "handout-master") is { } handout)
            {
                HandoutMaster = handout;
            }
        }
    }

    /// <summary>The master pages, in document order.</summary>
    public IReadOnlyList<XElement> MasterPages { get; } = [];

    /// <summary>The layers that are not shown (draw:layer with draw:display="none").</summary>
    public HashSet<string> HiddenLayers { get; } = new(StringComparer.Ordinal);

    /// <summary>The handout master, or null.</summary>
    public XElement? HandoutMaster { get; }

    /// <summary>A page layout (style:page-layout) by name, or null.</summary>
    public XElement? PageLayout(string? name) => name is not null && pageLayouts.TryGetValue(name, out XElement? layout) ? layout : null;

    /// <summary>A presentation page layout (style:presentation-page-layout) by name, or null.</summary>
    public XElement? PresentationLayout(string? name) => name is not null && presentationLayouts.TryGetValue(name, out XElement? layout) ? layout : null;

    /// <summary>A named gradient, hatch, fill image, dash, marker or opacity gradient (draw:gradient and the like), or null.</summary>
    public XElement? Named(string kind, string? name) => name is not null && named.TryGetValue((kind, name), out XElement? element) ? element : null;

    /// <summary>A data style (number:number-style, number:date-style and the like) by name, or null.</summary>
    public XElement? DataStyle(string? name) => Named("data-style", name);

    /// <summary>The family a font face declaration names, or the name itself when there is no declaration.</summary>
    public string FontFamily(string name) => fontFaces.TryGetValue(name, out string? family) ? family : name;

    /// <summary>A style element by family and name, automatic first in its scope, then common; or null.</summary>
    public XElement? Style(int scope, string family, string? name)
    {
        if (name is null)
        {
            return null;
        }

        return automatic[scope].TryGetValue((family, name), out XElement? style) ? style
            : common.TryGetValue((family, name), out style) ? style : null;
    }

    /// <summary>A list style (text:list-style) by name, automatic first in its scope, then common; or null.</summary>
    public XElement? ListStyle(int scope, string? name)
    {
        if (name is null)
        {
            return null;
        }

        return automaticLists[scope].TryGetValue(name, out XElement? style) ? style : commonLists.GetValueOrDefault(name);
    }

    /// <summary>The family's default style element (style:default-style), or null.</summary>
    public XElement? Default(string family) => defaults.GetValueOrDefault(family);

    /// <summary>
    /// The properties of one kind (style:graphic-properties, style:paragraph-properties, style:text-properties and the like)
    /// that a style sets, through its parents and then the family's default style, the nearest winning.
    /// </summary>
    public IReadOnlyDictionary<XName, string> Properties(int scope, string family, string? name, XName properties)
    {
        if (name is null)
        {
            return DefaultProperties(family, properties);
        }

        if (cache.TryGetValue((scope, family, name, properties), out Dictionary<XName, string>? cached))
        {
            return cached;
        }

        List<XElement> chain = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        string? current = name;
        while (current is not null && chain.Count < MaxDepth && seen.Add(current) && Style(scope, family, current) is { } style)
        {
            chain.Add(style);
            current = style.Attr(StyleNs, "parent-style-name");
        }

        Dictionary<XName, string> merged = new(DefaultProperties(family, properties));
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            Merge(merged, chain[i].Element(properties));
        }

        cache[(scope, family, name, properties)] = merged;
        return merged;
    }

    /// <summary>The properties a style and its parents set, without the family's default style.</summary>
    public IReadOnlyDictionary<XName, string> Own(int scope, string family, string? name, XName properties)
    {
        Dictionary<XName, string> merged = [];
        if (name is null)
        {
            return merged;
        }

        List<XElement> chain = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        string? current = name;
        while (current is not null && chain.Count < MaxDepth && seen.Add(current) && Style(scope, family, current) is { } style)
        {
            chain.Add(style);
            current = style.Attr(StyleNs, "parent-style-name");
        }

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            Merge(merged, chain[i].Element(properties));
        }

        return merged;
    }

    /// <summary>The style's own and inherited value of an attribute on the style element itself (such as style:list-style-name).</summary>
    public string? StyleAttribute(int scope, string family, string? name, XName attribute)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        string? current = name;
        while (current is not null && seen.Count < MaxDepth && seen.Add(current) && Style(scope, family, current) is { } style)
        {
            if (style.Attribute(attribute)?.Value is { } value)
            {
                return value;
            }

            current = style.Attr(StyleNs, "parent-style-name");
        }

        return null;
    }

    /// <summary>The first element of a kind inside a style or its parents, such as the text:list-style an outline style holds.</summary>
    public XElement? StyleElement(int scope, string family, string? name, XName element)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        string? current = name;
        while (current is not null && seen.Count < MaxDepth && seen.Add(current) && Style(scope, family, current) is { } style)
        {
            if (style.Descendants(element).FirstOrDefault() is { } found)
            {
                return found;
            }

            current = style.Attr(StyleNs, "parent-style-name");
        }

        return null;
    }

    /// <summary>Copies a properties element's attributes into <paramref name="into"/>, overwriting what is there.</summary>
    public static void Merge(Dictionary<XName, string> into, XElement? properties)
    {
        if (properties is null)
        {
            return;
        }

        Override(into, (ns, local) => properties.Attribute(ns + local) is not null);
        foreach (XAttribute attribute in properties.Attributes())
        {
            if (!attribute.IsNamespaceDeclaration)
            {
                into[attribute.Name] = attribute.Value;
            }
        }
    }

    /// <summary>
    /// Drops what a layer of properties replaces under another name, before it is merged over <paramref name="below"/>: a colour
    /// of its own ends the use of the window's font colour and the opacity written beside that, and a font face of its own ends
    /// an inherited font family.
    /// </summary>
    public static void Override(Dictionary<XName, string> below, Func<XNamespace, string, bool> sets)
    {
        if (below.Count == 0)
        {
            return;
        }

        if (sets(FoNs, "color") && !sets(StyleNs, "use-window-font-color"))
        {
            if (below.GetValueOrDefault(StyleNs + "use-window-font-color") == "true" && !sets(LoExtNs, "opacity"))
            {
                below.Remove(LoExtNs + "opacity");
            }

            below.Remove(StyleNs + "use-window-font-color");
        }

        if (sets(StyleNs, "font-name") && !sets(FoNs, "font-family"))
        {
            below.Remove(FoNs + "font-family");
        }

        if (sets(StyleNs, "font-name-asian") && !sets(StyleNs, "font-family-asian"))
        {
            below.Remove(StyleNs + "font-family-asian");
        }

        if (sets(StyleNs, "font-name-complex") && !sets(StyleNs, "font-family-complex"))
        {
            below.Remove(StyleNs + "font-family-complex");
        }
    }

    /// <summary>A font family as written in svg:font-family or fo:font-family, without the quotes a family with spaces may carry.</summary>
    public static string Unquote(string family)
    {
        string first = family.Split(',')[0].Trim();
        return first.Length >= 2 && first[0] is '\'' or '"' && first[^1] == first[0] ? first[1..^1] : first;
    }

    private Dictionary<XName, string> DefaultProperties(string family, XName properties)
    {
        if (cache.TryGetValue((-1, family, "", properties), out Dictionary<XName, string>? cached))
        {
            return cached;
        }

        Dictionary<XName, string> merged = [];
        Merge(merged, Default(family)?.Element(properties));

        // A presentation style's defaults are the graphic family's.
        if (family == "presentation")
        {
            Merge(merged, Default("graphic")?.Element(properties));
        }

        cache[(-1, family, "", properties)] = merged;
        return merged;
    }

    private void AddStyle(XElement element, Dictionary<(string, string), XElement> styles, Dictionary<string, XElement> lists)
    {
        string? name = element.Attr(StyleNs, "name") ?? element.Attr(DrawNs, "name");
        switch (element.Name.LocalName)
        {
            case "style" when element.Name.Namespace == StyleNs:
                if (name is not null && element.Attr(StyleNs, "family") is { } family)
                {
                    styles.TryAdd((family, name), element);
                }

                break;
            case "default-style" when element.Name.Namespace == StyleNs:
                if (element.Attr(StyleNs, "family") is { } defaultFamily)
                {
                    defaults.TryAdd(defaultFamily, element);
                }

                break;
            case "list-style" when element.Name.Namespace == TextNs:
                if (name is not null)
                {
                    lists.TryAdd(name, element);
                }

                break;
            case "page-layout" when element.Name.Namespace == StyleNs:
                if (name is not null)
                {
                    pageLayouts.TryAdd(name, element);
                }

                break;
            case "presentation-page-layout" when element.Name.Namespace == StyleNs:
                if (name is not null)
                {
                    presentationLayouts.TryAdd(name, element);
                }

                break;
            case "number-style" or "percentage-style" or "date-style" or "time-style" or "currency-style" or "text-style" or "boolean-style" when element.Name.Namespace == NumberNs:
                if (name is not null)
                {
                    named.TryAdd(("data-style", name), element);
                }

                break;
            case "gradient" or "hatch" or "fill-image" or "stroke-dash" or "marker" or "opacity" when element.Name.Namespace == DrawNs:
                if (name is not null)
                {
                    named.TryAdd((element.Name.LocalName, name), element);
                }

                break;
        }
    }
}

/// <summary>Reading ODF values for the presentation reader.</summary>
internal static class OdpValues
{
    /// <summary>EMUs to the point.</summary>
    public const double Emu = 12700;

    /// <summary>A length in EMUs, or null.</summary>
    public static long? Emus(string? value) => OdfUnits.Length(value) is { } points ? (long)Math.Round(points * Emu) : null;

    /// <summary>A length in points, or null.</summary>
    public static double? Points(string? value) => OdfUnits.Length(value);

    /// <summary>A percentage as a number (150 for "150%"), or null.</summary>
    public static double? Percent(string? value) => OdfUnits.Percent(value);

    /// <summary>A colour as six hex digits ("RRGGBB"), or null.</summary>
    public static string? Hex(string? value)
    {
        if (value is not { Length: 7 } || value[0] != '#')
        {
            return null;
        }

        foreach (char c in value.AsSpan(1))
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return null;
            }
        }

        return value[1..].ToUpperInvariant();
    }

    /// <summary>An attribute of a properties set, or null.</summary>
    public static string? Get(this IReadOnlyDictionary<XName, string> properties, XNamespace ns, string name) =>
        properties.TryGetValue(ns + name, out string? value) ? value : null;

    /// <summary>An angle in degrees: a number in ODF 1.2's tenths of a degree for gradients, or with a deg, rad or grad unit.</summary>
    public static double? Degrees(string? value, bool tenths)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string text = value.Trim();
        double scale = 1;
        if (text.EndsWith("deg", StringComparison.Ordinal))
        {
            text = text[..^3];
        }
        else if (text.EndsWith("grad", StringComparison.Ordinal))
        {
            text = text[..^4];
            scale = 0.9;
        }
        else if (text.EndsWith("rad", StringComparison.Ordinal))
        {
            text = text[..^3];
            scale = 180 / Math.PI;
        }
        else if (tenths)
        {
            scale = 0.1;
        }

        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number) && double.IsFinite(number)
            ? number * scale
            : null;
    }
}

/// <summary>A reader's warnings and limits, shared by its parts.</summary>
internal sealed class OdpContext(DocumentLimits limits)
{
    private long elements;
    private long points;

    public DocumentLimits Limits { get; } = limits;

    public List<string> Warnings { get; } = [];

    /// <summary>Counts an element read, against the limit on entries.</summary>
    /// <exception cref="DocumentLimitException">Past the limit.</exception>
    public void Count()
    {
        if (++elements > Limits.MaxEntries * 64L)
        {
            throw new DocumentLimitException($"The presentation has more than {Limits.MaxEntries * 64L} elements.");
        }
    }

    /// <summary>Counts chart data read from a chart's table or written into its chart part, against a limit set by the one on entries.</summary>
    /// <exception cref="DocumentLimitException">Past the limit.</exception>
    public void CountChartData(int count = 1)
    {
        points += count;
        if (points > Limits.MaxEntries * 400L)
        {
            throw new DocumentLimitException($"The presentation's charts hold more than {Limits.MaxEntries * 400L} points and cells.");
        }
    }

    public void Warn(string message)
    {
        if (!Warnings.Contains(message))
        {
            Warnings.Add(message);
        }
    }
}
