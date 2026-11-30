using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

using Egap.Documents;

namespace Egap.Presentations.Ppt;

/// <summary>
/// A round-trip part of a PowerPoint 97-2003 file ([MS-PPT] 2.11, the RoundTrip*12Atom records and the metroBlob shape
/// property of [MS-ODRAW]): a small Open Packaging package that holds the PresentationML or DrawingML a newer PowerPoint
/// saved beside the binary records, with the parts it relates to (its pictures).
/// </summary>
internal sealed class PptRoundTrip
{
    private const string RelationshipsNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    private readonly Dictionary<string, byte[]> parts;

    private PptRoundTrip(Dictionary<string, byte[]> parts, string mainName, XElement root)
    {
        this.parts = parts;
        MainName = mainName;
        Root = root;
    }

    /// <summary>The name of the package's main part (the target of its root relationship).</summary>
    public string MainName { get; }

    /// <summary>The main part's root element.</summary>
    public XElement Root { get; }

    /// <summary>
    /// Opens a round-trip package; null when the bytes are not one, are damaged, or a part goes past the limits. A record
    /// that holds plain XML rather than a package (RoundTripColorMapping12Atom) opens as a package of that one part.
    /// </summary>
    public static PptRoundTrip? Open(ReadOnlySpan<byte> bytes, DocumentLimits limits)
    {
        if (bytes.Length < 4)
        {
            return null;
        }

        try
        {
            if (bytes[0] != 'P' || bytes[1] != 'K')
            {
                return Parse(bytes.ToArray()) is { } plain ? new PptRoundTrip([], "", plain) : null;
            }

            Dictionary<string, byte[]> parts = new(StringComparer.OrdinalIgnoreCase);
            using ZipArchive zip = new(new MemoryStream(bytes.ToArray()), ZipArchiveMode.Read);
            long total = 0;
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (parts.Count >= limits.MaxEntries || entry.Length > limits.MaxPartSize || entry.Length > (long)Math.Max(1, entry.CompressedLength) * limits.MaxCompressionRatio + 4096)
                {
                    return null;
                }

                total += entry.Length;
                if (total > limits.MaxPartSize)
                {
                    return null;
                }

                using Stream stream = entry.Open();
                byte[] data = new byte[entry.Length];
                stream.ReadExactly(data);
                parts["/" + entry.FullName.TrimStart('/')] = data;
            }

            string? main = Targets(parts, "/").FirstOrDefault(t => !t.External && !t.Type.EndsWith("/downRev", StringComparison.Ordinal) && !t.Type.EndsWith("/thumbnail", StringComparison.Ordinal)).Target;
            if (main is null || !parts.TryGetValue(main, out byte[]? mainBytes) || Parse(mainBytes) is not { } root)
            {
                return null;
            }

            return new PptRoundTrip(parts, main, root);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or XmlException or EndOfStreamException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The bytes of the part a relationship of the main part names, or null.</summary>
    public byte[]? Related(string id)
    {
        if (MainName.Length == 0)
        {
            return null;
        }

        (string _, string _, string? target, bool external) = Targets(parts, MainName).FirstOrDefault(t => t.Id == id);
        return target is not null && !external && parts.TryGetValue(target, out byte[]? data) ? data : null;
    }

    /// <summary>The main part's relationships: id, type and target part name (or address, when external).</summary>
    public IEnumerable<(string Id, string Type, string Target, bool External)> Relationships() => MainName.Length == 0 ? [] : Targets(parts, MainName);

    /// <summary>A part's relationships: id, type and target part name (or address, when external).</summary>
    public IEnumerable<(string Id, string Type, string Target, bool External)> RelationshipsOf(string source) => Targets(parts, source);

    /// <summary>A part's bytes, or null.</summary>
    public byte[]? Part(string name) => parts.TryGetValue(name, out byte[]? data) ? data : null;

    /// <summary>A part's content type by the package's [Content_Types].xml (its override, else its extension's default), or null.</summary>
    public string? ContentType(string name)
    {
        if (!parts.TryGetValue("/[Content_Types].xml", out byte[]? types) || Parse(types) is not { } root)
        {
            return null;
        }

        XNamespace ns = root.Name.Namespace;
        if (root.Elements(ns + "Override").FirstOrDefault(o => string.Equals((string?)o.Attribute("PartName"), name, StringComparison.OrdinalIgnoreCase)) is { } found)
        {
            return (string?)found.Attribute("ContentType");
        }

        string extension = name[(name.LastIndexOf('.') + 1)..];
        return (string?)root.Elements(ns + "Default").FirstOrDefault(d => string.Equals((string?)d.Attribute("Extension"), extension, StringComparison.OrdinalIgnoreCase))?.Attribute("ContentType");
    }

    private static IEnumerable<(string Id, string Type, string Target, bool External)> Targets(Dictionary<string, byte[]> parts, string source)
    {
        string folder = source == "/" ? "/" : source[..(source.LastIndexOf('/') + 1)];
        string relsName = folder + "_rels/" + (source == "/" ? "" : source[(source.LastIndexOf('/') + 1)..]) + ".rels";
        if (!parts.TryGetValue(relsName, out byte[]? rels) || Parse(rels) is not { } root)
        {
            yield break;
        }

        foreach (XElement relationship in root.Elements(XName.Get("Relationship", RelationshipsNs)))
        {
            if ((string?)relationship.Attribute("Target") is not { } target)
            {
                continue;
            }

            bool external = (string?)relationship.Attribute("TargetMode") == "External";
            string resolved = external || target.StartsWith('/') ? target : Resolve(folder, target);
            yield return ((string?)relationship.Attribute("Id") ?? "", (string?)relationship.Attribute("Type") ?? "", resolved, external);
        }
    }

    private static string Resolve(string folder, string target)
    {
        List<string> segments = [.. folder.Split('/', StringSplitOptions.RemoveEmptyEntries)];
        foreach (string segment in target.Split('/'))
        {
            if (segment == "..")
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }
            }
            else if (segment is not ("." or ""))
            {
                segments.Add(segment);
            }
        }

        return "/" + string.Join('/', segments);
    }

    private static XElement? Parse(byte[] bytes)
    {
        try
        {
            using XmlReader reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 256L * 1024 * 1024 });
            return XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
