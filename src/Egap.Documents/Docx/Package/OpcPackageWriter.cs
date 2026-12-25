using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Egap.Documents.Docx;

/// <summary>
/// Writes an OPC package: [Content_Types].xml first (defaults for rels, xml and media extensions, an override for each other
/// part), then the package relationships and every part with its relationships, in the order added.
/// </summary>
internal sealed class OpcPackageWriter
{
    private static readonly Dictionary<string, string> MediaDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["png"] = "image/png",
        ["jpeg"] = "image/jpeg",
        ["jpg"] = "image/jpeg",
        ["gif"] = "image/gif",
        ["bmp"] = "image/bmp",
        ["tif"] = "image/tiff",
        ["tiff"] = "image/tiff",
        ["emf"] = "image/x-emf",
        ["wmf"] = "image/x-wmf",
        ["svg"] = "image/svg+xml",
        ["webp"] = "image/webp",
        ["eps"] = "application/postscript",
        ["odttf"] = "application/vnd.openxmlformats-officedocument.obfuscatedFont",
        ["bin"] = "application/vnd.ms-office.vbaProject",
    };

    private readonly List<(string Name, string ContentType, byte[] Data)> parts = [];
    private readonly Dictionary<string, List<OpcRelationship>> relationships = new(StringComparer.OrdinalIgnoreCase);

    // The names in parts, so that a package of thousands of pictures is not scanned for each name tried.
    private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The relationship ids used from each source, so that a new id is found without scanning them all.</summary>
    private readonly Dictionary<string, HashSet<string>> usedIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds a part; its name must be unique.</summary>
    public void AddPart(string name, string contentType, byte[] data)
    {
        string normalized = OpcPackage.NormalizeName(name);
        if (!names.Add(normalized))
        {
            parts.RemoveAll(p => string.Equals(p.Name, normalized, StringComparison.OrdinalIgnoreCase));
        }

        parts.Add((normalized, contentType, data));
    }

    /// <summary>Adds an XML part, written as UTF-8 with a standalone declaration as Word does.</summary>
    public void AddXmlPart(string name, string contentType, XDocument xml)
    {
        AddPart(name, contentType, Serialize(xml));
    }

    /// <summary>Removes a part and its own relationships.</summary>
    public void RemovePart(string name)
    {
        string normalized = OpcPackage.NormalizeName(name);
        if (names.Remove(normalized))
        {
            parts.RemoveAll(p => string.Equals(p.Name, normalized, StringComparison.OrdinalIgnoreCase));
        }

        relationships.Remove(normalized);
        usedIds.Remove(normalized);
    }

    /// <summary>The relationships added from <paramref name="sourceName"/>.</summary>
    public IReadOnlyList<OpcRelationship> RelationshipsOf(string sourceName)
    {
        return relationships.TryGetValue(sourceName, out List<OpcRelationship>? list) ? list : [];
    }

    /// <summary>Removes the relationships from <paramref name="sourceName"/> that <paramref name="match"/> picks.</summary>
    public void RemoveRelationships(string sourceName, Predicate<OpcRelationship> match)
    {
        if (relationships.TryGetValue(sourceName, out List<OpcRelationship>? list))
        {
            list.RemoveAll(match);
            usedIds.Remove(sourceName);
        }
    }

    /// <summary>Whether a part of this name was added.</summary>
    public bool HasPart(string name)
    {
        return names.Contains(OpcPackage.NormalizeName(name));
    }

    /// <summary>Adds a relationship from <paramref name="sourceName"/> ("/" for the package).</summary>
    public void AddRelationship(string sourceName, string id, string type, string target, bool external = false)
    {
        if (!relationships.TryGetValue(sourceName, out List<OpcRelationship>? list))
        {
            list = [];
            relationships[sourceName] = list;
        }

        list.Add(new OpcRelationship(id, type, target, external, target));
        if (usedIds.TryGetValue(sourceName, out HashSet<string>? used))
        {
            used.Add(id);
        }
    }

    /// <summary>A relationship id not yet used from <paramref name="sourceName"/>.</summary>
    public string NextRelationshipId(string sourceName)
    {
        if (!usedIds.TryGetValue(sourceName, out HashSet<string>? used))
        {
            used = relationships.TryGetValue(sourceName, out List<OpcRelationship>? list) ? [.. list.Select(r => r.Id)] : [];
            usedIds[sourceName] = used;
        }

        for (int i = used.Count + 1; ; i++)
        {
            string id = "rId" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!used.Contains(id))
            {
                return id;
            }
        }
    }

    public void Save(Stream stream)
    {
        using ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true);
        Write(zip, "[Content_Types].xml", Serialize(ContentTypes()));
        if (relationships.TryGetValue("/", out List<OpcRelationship>? packageRels))
        {
            Write(zip, "_rels/.rels", Serialize(Relationships(packageRels)));
        }

        foreach ((string name, _, byte[] data) in parts)
        {
            Write(zip, name[1..], data);
            if (relationships.TryGetValue(name, out List<OpcRelationship>? partRels) && partRels.Count > 0)
            {
                Write(zip, OpcPackage.RelationshipsPartName(name)[1..], Serialize(Relationships(partRels)));
            }
        }
    }

    internal static byte[] Serialize(XDocument xml)
    {
        try
        {
            return SerializeAsIs(xml);
        }
        catch (ArgumentException)
        {
            // A name or text from the model holds characters XML cannot (control characters, lone surrogates): they are
            // left out, rather than the part.
            foreach (XElement element in xml.Descendants())
            {
                foreach (XAttribute attribute in element.Attributes())
                {
                    attribute.Value = XmlSafe(attribute.Value);
                }

                foreach (XText text in element.Nodes().OfType<XText>())
                {
                    text.Value = XmlSafe(text.Value);
                }
            }

            return SerializeAsIs(xml);
        }
    }

    /// <summary>Text with the characters XML 1.0 cannot hold left out; surrogate pairs are kept.</summary>
    internal static string XmlSafe(string text)
    {
        StringBuilder clean = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                clean.Append(text, i++, 2);
            }
            else if (XmlConvert.IsXmlChar(text[i]))
            {
                clean.Append(text[i]);
            }
        }

        return clean.Length == text.Length ? text : clean.ToString();
    }

    private static byte[] SerializeAsIs(XDocument xml)
    {
        using MemoryStream output = new();
        XmlWriterSettings settings = new() { Encoding = new UTF8Encoding(false), Indent = false, NewLineHandling = NewLineHandling.Entitize };
        using (XmlWriter writer = XmlWriter.Create(output, settings))
        {
            writer.WriteStartDocument(standalone: true);
            xml.Root?.WriteTo(writer);
        }

        return output.ToArray();
    }

    private static void Write(ZipArchive zip, string name, byte[] data)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using Stream output = entry.Open();
        output.Write(data);
    }

    private XDocument ContentTypes()
    {
        XNamespace ns = "http://schemas.openxmlformats.org/package/2006/content-types";
        XElement types = new(ns + "Types");
        types.Add(new XElement(ns + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")));
        types.Add(new XElement(ns + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")));
        HashSet<string> extensions = new(StringComparer.OrdinalIgnoreCase) { "rels", "xml" };
        foreach ((string name, string contentType, _) in parts)
        {
            string extension = Path.GetExtension(name).TrimStart('.');
            if (MediaDefaults.TryGetValue(extension, out string? media) && media == contentType && extensions.Add(extension))
            {
                types.Add(new XElement(ns + "Default", new XAttribute("Extension", extension.ToLowerInvariant()), new XAttribute("ContentType", contentType)));
            }
        }

        foreach ((string name, string contentType, _) in parts)
        {
            string extension = Path.GetExtension(name).TrimStart('.');
            bool byDefault = (extension.Equals("xml", StringComparison.OrdinalIgnoreCase) && contentType == "application/xml")
                || (MediaDefaults.TryGetValue(extension, out string? media) && media == contentType);
            if (!byDefault)
            {
                types.Add(new XElement(ns + "Override", new XAttribute("PartName", name), new XAttribute("ContentType", contentType)));
            }
        }

        return new XDocument(types);
    }

    private static XDocument Relationships(List<OpcRelationship> list)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/package/2006/relationships";
        XElement root = new(ns + "Relationships");
        foreach (OpcRelationship relationship in list)
        {
            XElement element = new(ns + "Relationship", new XAttribute("Id", relationship.Id), new XAttribute("Type", relationship.Type), new XAttribute("Target", relationship.Target));
            if (relationship.External)
            {
                element.Add(new XAttribute("TargetMode", "External"));
            }

            root.Add(element);
        }

        return new XDocument(root);
    }
}
