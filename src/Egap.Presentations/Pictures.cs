using System.Xml.Linq;

using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>Changing a picture's image.</summary>
public sealed partial class PictureShape
{
    /// <summary>
    /// Shows <paramref name="image"/> in the picture instead (a PNG, JPEG, GIF, BMP or TIFF file), keeping its position, size,
    /// crop, outline and effects, as PowerPoint's Change Picture does. An image the presentation already holds byte for
    /// byte is shared; the old image's part goes when nothing else shows it. An SVG or HD Photo kept beside the old image
    /// goes with it.
    /// </summary>
    /// <exception cref="ArgumentException">The bytes are not an image of a kind PowerPoint shows.</exception>
    /// <exception cref="InvalidOperationException">The picture has no image of its own to change (<c>a:blip</c>), such as a linked one.</exception>
    public void ReplaceImage(ReadOnlyMemory<byte> image)
    {
        XElement blip = Element.Element(PptxNames.P + "blipFill")?.Element(PptxNames.A + "blip")
            ?? throw new InvalidOperationException("The picture has no image to change.");
        PptxPackage package = Owner.Presentation.Package;
        (string partName, _, _) = SlideShapeCollection.MediaPart(package, image);
        List<string> old = [];
        if ((string?)blip.Attribute(PptxNames.R + "embed") is { } embed)
        {
            old.Add(embed);
        }

        // An SVG, HD Photo or other copy of the old image kept in the blip's extensions would be shown instead of the new.
        foreach (XElement extension in blip.Element(PptxNames.A + "extLst")?.Elements(PptxNames.A + "ext").ToList() ?? [])
        {
            List<string> ids = [.. extension.DescendantsAndSelf().SelectMany(e => e.Attributes()).Where(a => a.Name.Namespace == PptxNames.R).Select(a => a.Value)];
            if (ids.Count > 0)
            {
                old.AddRange(ids);
                extension.Remove();
            }
        }

        if (blip.Element(PptxNames.A + "extLst") is { HasElements: false } empty)
        {
            empty.Remove();
        }

        blip.Attribute(PptxNames.R + "link")?.Remove();
        string rid = package.AddRelationship(Owner.PartName, PptxNames.ImageRelationship, partName);
        blip.SetAttributeValue(PptxNames.R + "embed", rid);
        Changed();

        // The old relationships go when nothing else on the page uses them, and their parts when nothing else shows them.
        HashSet<string> used = [.. Owner.Xml.Root.Descendants().SelectMany(e => e.Attributes()).Where(a => a.Name.Namespace == PptxNames.R).Select(a => a.Value)];
        List<string> parts = [];
        foreach (string id in old.Distinct(StringComparer.Ordinal))
        {
            if (!used.Contains(id) && package.Relationship(Owner.PartName, id) is { External: false } relationship)
            {
                parts.Add(relationship.TargetName);
                package.RemoveRelationship(Owner.PartName, id);
            }
        }

        package.RemoveUnreferenced(parts);
    }
}

/// <summary>Alternative text: a shape marked as decorative.</summary>
public abstract partial class SlideShape
{
    private const string DecorativeUri = "{C183D7F6-B498-43B3-948B-1728B52AA6E4}";
    private static readonly XNamespace Adec = "http://schemas.microsoft.com/office/drawing/2017/decorative";

    /// <summary>
    /// Whether the shape is marked as decorative, as PowerPoint's Mark as decorative does: screen readers pass it by, and
    /// accessibility checks do not ask for its <see cref="Description"/>.
    /// </summary>
    public bool Decorative
    {
        get => Properties?.Element(PptxNames.A + "extLst")?.Elements(PptxNames.A + "ext")
            .Any(e => (string?)e.Attribute("uri") == DecorativeUri && PptxNames.Bool(e.Element(Adec + "decorative"), "val")) == true;
        set
        {
            if (value == Decorative || Properties is not { } properties)
            {
                return;
            }

            XElement? list = properties.Element(PptxNames.A + "extLst");
            list?.Elements(PptxNames.A + "ext").Where(e => (string?)e.Attribute("uri") == DecorativeUri).Remove();
            if (value)
            {
                if (list is null)
                {
                    list = new XElement(PptxNames.A + "extLst");
                    properties.Add(list);
                }

                list.Add(new XElement(PptxNames.A + "ext", new XAttribute("uri", DecorativeUri),
                    new XElement(Adec + "decorative", new XAttribute(XNamespace.Xmlns + "adec", Adec.NamespaceName), new XAttribute("val", "1"))));
            }
            else if (list is { HasElements: false })
            {
                list.Remove();
            }

            Changed();
        }
    }
}
