using System.Xml.Linq;

using Egap.Documents;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Drawing;

/// <summary>
/// The table styles a deck's tables name (<c>a:tableStyleId</c>, ECMA-376 Part 1, 20.1.4.2): the ones the deck defines in its
/// table styles part (<c>ppt/tableStyles.xml</c>), then PowerPoint's built-in ones, which a deck may name without defining.
/// </summary>
internal static class TableStyles
{
    /// <summary>
    /// The style PowerPoint draws a table in that names none: No Style, Table Grid. The deck's default
    /// (<c>a:tblStyleLst/@def</c>) is the style its new tables are given.
    /// </summary>
    public const string Unnamed = "{5940675A-B579-460E-94D1-54222C63F5DA}";

    /// <summary>No Style, No Grid: text alone, for a table that is to have no lines.</summary>
    public const string Plain = "{2D5ABB26-0587-4C30-8999-92F81FD0307C}";

    private static readonly XNamespace A = PptxNames.A;
    private static readonly Lazy<Dictionary<string, XElement>> BuiltIn = new(ReadBuiltIn);

    /// <summary>The style with id <paramref name="id"/>: the deck's own, else PowerPoint's built-in one; null when neither has it.</summary>
    public static XElement? Find(Presentation presentation, string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        if (Own(presentation) is { } list)
        {
            foreach (XElement style in list.Elements(A + "tblStyle"))
            {
                if (string.Equals((string?)style.Attribute("styleId"), id, StringComparison.OrdinalIgnoreCase))
                {
                    return style;
                }
            }
        }

        return BuiltIn.Value.GetValueOrDefault(id.ToUpperInvariant());
    }

    private static XElement? Own(Presentation presentation)
    {
        if (presentation.Package.Related(presentation.Main.Part.Name, PptxNames.Office + "tableStyles") is not { } part)
        {
            return null;
        }

        try
        {
            XElement root = presentation.Package.Xml(part).Root;
            return root.Name == A + "tblStyleLst" ? root : null;
        }
        catch (DocumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// PowerPoint's built-in styles from the embedded list: each family written once with <c>{A}</c> and <c>{B}</c> for its
    /// accent colours, its <c>ids</c> naming the style for each accent (or for <c>dk1</c> or <c>tx1</c> where the plain style is
    /// the family's with that colour); the styles that follow no family written out whole.
    /// </summary>
    private static Dictionary<string, XElement> ReadBuiltIn()
    {
        Dictionary<string, XElement> styles = new(StringComparer.Ordinal);
        using Stream? stream = typeof(TableStyles).Assembly.GetManifestResourceStream("Egap.Presentations.Drawing.BuiltInTableStyles.xml");
        if (stream is null)
        {
            return styles;
        }

        XElement root = XElement.Load(stream);
        foreach (XElement style in root.Elements("style"))
        {
            string id = (string)style.Attribute("id")!;
            styles[id] = new XElement(A + "tblStyle", new XAttribute("styleId", id), new XAttribute("styleName", (string?)style.Attribute("name") ?? ""), style.Elements());
        }

        foreach (XElement family in root.Elements("family"))
        {
            string template = string.Concat(family.Elements().Select(e => e.ToString(SaveOptions.DisableFormatting)));
            foreach (string entry in ((string?)family.Attribute("ids") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = entry.IndexOf('=', StringComparison.Ordinal);
                string[] accents = entry[..equals].Split('/');
                string id = entry[(equals + 1)..];
                string first = accents[0].Length == 1 ? "accent" + accents[0] : accents[0];
                string second = accents.Length > 1 ? "accent" + accents[1] : first;
                string body = template.Replace("{A}", first, StringComparison.Ordinal).Replace("{B}", second, StringComparison.Ordinal);
                XElement parsed = XElement.Parse($"<a:tblStyle xmlns:a=\"{A.NamespaceName}\" styleId=\"{id}\">{body}</a:tblStyle>");
                styles[id] = parsed;
            }
        }

        return styles;
    }
}
