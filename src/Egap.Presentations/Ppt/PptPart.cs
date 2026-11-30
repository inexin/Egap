using System.Globalization;

using Egap.Documents;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Ppt;

/// <summary>A part being written from a PowerPoint 97-2003 file: its relationships (pictures and links added once) and shape ids.</summary>
internal sealed class PptPart(PptReader reader, string partName)
{
    private readonly Dictionary<object, string> images = [];
    private readonly Dictionary<string, string> links = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> internalLinks = new(StringComparer.Ordinal);
    private int nextRelationship = 1;
    private int nextId = 2;

    public string PartName { get; } = partName;

    public PptReader Reader { get; } = reader;

    /// <summary>A new shape id, unique in the part.</summary>
    public int NextId() => nextId++;

    /// <summary>The shape ids (<c>cNvPr</c>) of the drawing's shapes by their OfficeArt spid, for the animations' targets.</summary>
    public Dictionary<int, int> ShapeIds { get; } = [];

    /// <summary>Adds a relationship to a part of the package; returns its id.</summary>
    public string Relate(string type, string targetName)
    {
        string id = NewId();
        Reader.Package.AddRelationship(PartName, type, targetName, id, external: false);
        return id;
    }

    /// <summary>The relationship id of a picture, adding it to the package once; null when it is not a picture Egap keeps.</summary>
    public string? Image(ImageData image)
    {
        if (images.TryGetValue(image, out string? id))
        {
            return id;
        }

        if (Reader.Media(image.Bytes.ToArray(), image) is not { } name)
        {
            return null;
        }

        id = Relate(PptxNames.ImageRelationship, name);
        images[image] = id;
        return id;
    }

    /// <summary>The relationship id of a picture given by its bytes (from a round-trip part), adding it once; null when it is not a picture.</summary>
    public string? Image(byte[] bytes)
    {
        if (Reader.Media(bytes, bytes) is not { } name)
        {
            return null;
        }

        if (images.TryGetValue(name, out string? id))
        {
            return id;
        }

        id = Relate(PptxNames.ImageRelationship, name);
        images[name] = id;
        return id;
    }

    /// <summary>The relationship id of an external target, such as a linked movie's file.</summary>
    public string Link(string type, string target)
    {
        string id = NewId();
        Reader.Package.AddRelationship(PartName, type, target, id, external: true);
        return id;
    }

    /// <summary>The relationship id of an external hyperlink, adding it once.</summary>
    public string Hyperlink(string url)
    {
        if (links.TryGetValue(url, out string? id))
        {
            return id;
        }

        id = NewId();
        Reader.Package.AddRelationship(PartName, PptxNames.Office + "hyperlink", url, id, external: true);
        links[url] = id;
        return id;
    }

    /// <summary>The relationship id of a link to another slide's part, adding it once.</summary>
    public string SlideLink(string slidePart)
    {
        if (internalLinks.TryGetValue(slidePart, out string? id))
        {
            return id;
        }

        id = Relate(PptxNames.SlideRelationship, slidePart);
        internalLinks[slidePart] = id;
        return id;
    }

    private string NewId()
    {
        string id;
        do
        {
            id = "rId" + (nextRelationship++).ToString(CultureInfo.InvariantCulture);
        }
        while (Reader.Package.Relationship(PartName, id) is not null);

        return id;
    }
}
