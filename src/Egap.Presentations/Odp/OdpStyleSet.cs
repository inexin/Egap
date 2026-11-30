using System.Globalization;
using System.Xml.Linq;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>
/// The automatic styles of one ODF part (content.xml or styles.xml), each written once: a style is found by what it holds, so
/// that shapes, paragraphs and runs that look alike share one.
/// </summary>
internal sealed class OdpStyleSet(string prefix)
{
    private readonly Dictionary<string, string> byKey = new(StringComparer.Ordinal);
    private int next = 1;

    /// <summary>The styles in the order they were made.</summary>
    public List<XElement> Styles { get; } = [];

    /// <summary>
    /// The name of a <c>style:style</c> of <paramref name="family"/> holding <paramref name="content"/> (property elements),
    /// made when there is none yet. Elements without attributes or children are left out.
    /// </summary>
    public string Style(string family, params XElement?[] content) => Add(new XElement(StyleNs + "style", new XAttribute(StyleNs + "family", family), Clean(content)));

    /// <summary>As <see cref="Style"/>, with a <c>style:data-style-name</c> naming a data style of this set.</summary>
    public string StyleWithData(string family, string dataStyle, params XElement?[] content) => Add(new XElement(StyleNs + "style",
        new XAttribute(StyleNs + "family", family), new XAttribute(StyleNs + "data-style-name", dataStyle), Clean(content)));

    /// <summary>The name of a <c>text:list-style</c> holding <paramref name="levels"/>.</summary>
    public string List(IEnumerable<XElement> levels) => Add(new XElement(TextNs + "list-style", levels));

    /// <summary>The name of a <c>number:date-style</c> or other data style holding the element given (with no name yet).</summary>
    public string DataStyle(XElement style) => Add(style);

    private string Add(XElement style)
    {
        string key = style.ToString(SaveOptions.DisableFormatting);
        if (!byKey.TryGetValue(key, out string? name))
        {
            name = prefix + next.ToString(CultureInfo.InvariantCulture);
            next++;
            byKey[key] = name;
            XElement named = new(style);
            named.SetAttributeValue(StyleNs + "name", name);
            Styles.Add(named);
        }

        return name;
    }

    private static IEnumerable<XElement> Clean(XElement?[] content) =>
        content.OfType<XElement>().Where(e => e.HasAttributes || e.HasElements);
}

/// <summary>
/// The named drawing styles of a presentation (<c>office:styles</c> in styles.xml): gradients, hatches, bitmaps, markers,
/// dashes and transparency gradients, each written once and named by what it holds.
/// </summary>
internal sealed class OdpNamedStyles
{
    private readonly Dictionary<string, string> byKey = new(StringComparer.Ordinal);
    private int next = 1;

    public List<XElement> Styles { get; } = [];

    /// <summary>The name of a <paramref name="element"/> (a draw:gradient, draw:hatch, draw:fill-image, draw:marker, draw:stroke-dash or draw:opacity without a name).</summary>
    public string Add(XElement element, string prefix)
    {
        string key = element.ToString(SaveOptions.DisableFormatting);
        if (!byKey.TryGetValue(key, out string? name))
        {
            name = prefix + next.ToString(CultureInfo.InvariantCulture);
            next++;
            byKey[key] = name;
            XElement named = new(element);
            named.SetAttributeValue(DrawNs + "name", name);
            named.SetAttributeValue(DrawNs + "display-name", name);
            Styles.Add(named);
        }

        return name;
    }
}
