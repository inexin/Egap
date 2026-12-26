using System.Globalization;
using System.Xml.Linq;

using Egap.Presentations.Pptx;

namespace Egap.Presentations.Odp;

/// <summary>
/// One part the reader writes (a master, layout, slide or notes page): its name, the style scope its shapes name, its
/// relationships as they are added (pictures, links, the layout and the like), its shape ids, and the slide's number and
/// header, footer and date texts for the fields it shows.
/// </summary>
internal sealed class OdpPart(OdpReader reader, string partName, int scope)
{
    private readonly Dictionary<string, string> images = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> links = new(StringComparer.Ordinal);
    private int nextRelationship = 1;
    private int nextId = 2;

    public string PartName { get; } = partName;

    public int Scope { get; } = scope;

    public OdpContext Context => reader.Context;

    /// <summary>The slide's number for page number fields, or null on masters and layouts.</summary>
    public int? SlideNumber { get; init; }

    public string? FooterText { get; init; }

    public string? HeaderText { get; init; }

    public string? DateTimeText { get; init; }

    /// <summary>A new shape id, unique in the part.</summary>
    public int NextId() => nextId++;

    /// <summary>Adds a relationship to a part of the package; returns its id.</summary>
    public string Relate(string type, string targetName)
    {
        string id = NewId();
        reader.Package.AddRelationship(PartName, type, targetName, id, external: false);
        return id;
    }

    /// <summary>The relationship id of a picture in the ODF package (by its href), adding the picture once; null when it is missing or not a picture.</summary>
    public string? Image(string href)
    {
        if (images.TryGetValue(href, out string? id))
        {
            return id;
        }

        if (reader.Media(href) is not { } media)
        {
            return null;
        }

        id = Relate(PptxNames.ImageRelationship, media);
        images[href] = id;
        return id;
    }

    /// <summary>The equation of an embedded formula object (draw:object holding MathML), or null when it is not one.</summary>
    public Egap.Documents.OfficeMath.MathNode? Formula(XElement embedded) => reader.Formula(embedded);

    /// <summary>
    /// A click's link (a:hlinkClick) to an address, its relationship added once: "#" and a page's name jumps to that
    /// page's slide, anything else is an external address.
    /// </summary>
    public XElement Hyperlink(string url)
    {
        if (!links.TryGetValue(url, out XElement? link))
        {
            string id = NewId();
            string? slide = url.StartsWith('#') ? reader.SlideOfPage(url[1..]) : null;
            link = new XElement(PptxNames.A + "hlinkClick", new XAttribute(PptxNames.R + "id", id));
            if (slide is null)
            {
                reader.Package.AddRelationship(PartName, PptxNames.Office + "hyperlink", url, id, external: true);
            }
            else
            {
                reader.Package.AddRelationship(PartName, PptxNames.SlideRelationship, slide, id, external: false);
                link.Add(new XAttribute("action", "ppaction://hlinksldjump"));
            }

            links[url] = link;
        }

        return new XElement(link);
    }

    private string NewId()
    {
        string id;
        do
        {
            id = "rId" + (nextRelationship++).ToString(CultureInfo.InvariantCulture);
        }
        while (reader.Package.Relationship(PartName, id) is not null);

        return id;
    }
}
