using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Docx;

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
    private readonly int maxDepth;

    // The main part's relationships, and the content types, each parsed once.
    private IReadOnlyList<(string Id, string Type, string Target, bool External)>? mainRelationships;
    private (Dictionary<string, string?> Overrides, Dictionary<string, string?> Defaults)? contentTypes;

    private PptRoundTrip(Dictionary<string, byte[]> parts, int maxDepth)
    {
        this.parts = parts;
        this.maxDepth = maxDepth;
    }

    /// <summary>The name of the package's main part: the target of its root relationship, or for a theme's package the theme.</summary>
    public string MainName { get; private set; } = "";

    /// <summary>The main part's root element.</summary>
    public XElement Root { get; private set; } = null!;

    /// <summary>
    /// Opens a round-trip package; null when the bytes are not one, are damaged, or a part goes past the limits (its size,
    /// its compression ratio or how deep its XML nests) or the package holds more than <paramref name="budget"/> bytes,
    /// which its size is taken from. A record that holds plain XML rather than a package (RoundTripColorMapping12Atom)
    /// opens as a package of that one part.
    /// </summary>
    public static PptRoundTrip? Open(ReadOnlySpan<byte> bytes, DocumentLimits limits, ref long budget)
    {
        if (bytes.Length < 4)
        {
            return null;
        }

        try
        {
            if (bytes[0] != 'P' || bytes[1] != 'K')
            {
                if (bytes.Length > budget)
                {
                    return null;
                }

                budget -= bytes.Length;
                return Parse(bytes.ToArray(), limits.MaxDepth) is { } plain ? new PptRoundTrip([], limits.MaxDepth) { Root = plain } : null;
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
                if (total > limits.MaxPartSize || entry.Length > budget)
                {
                    return null;
                }

                budget -= entry.Length;
                using Stream stream = entry.Open();
                byte[] data = new byte[entry.Length];
                stream.ReadExactly(data);
                parts["/" + entry.FullName.TrimStart('/')] = data;
            }

            PptRoundTrip trip = new(parts, limits.MaxDepth);
            string? main = trip.Targets("/").FirstOrDefault(t => !t.External && !t.Type.EndsWith("/downRev", StringComparison.Ordinal) && !t.Type.EndsWith("/thumbnail", StringComparison.Ordinal)).Target;
            if (main is null || !parts.TryGetValue(main, out byte[]? mainBytes) || Parse(mainBytes, limits.MaxDepth) is not { } root)
            {
                return null;
            }

            // A theme's package (RoundTripTheme12Atom) has a theme manager as its main part, which relates to the theme.
            if (root.Name.LocalName == "themeManager"
                && trip.Targets(main).FirstOrDefault(t => !t.External && t.Type.EndsWith("/theme", StringComparison.Ordinal)).Target is { } theme)
            {
                if (!parts.TryGetValue(theme, out byte[]? themeBytes) || Parse(themeBytes, limits.MaxDepth) is not { } themeRoot)
                {
                    return null;
                }

                (main, root) = (theme, themeRoot);
            }

            trip.MainName = main;
            trip.Root = root;
            return trip;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or XmlException or EndOfStreamException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The main part's relationships: id, type and target part name (or address, when external).</summary>
    public IReadOnlyList<(string Id, string Type, string Target, bool External)> Relationships() =>
        mainRelationships ??= MainName.Length == 0 ? [] : [.. Targets(MainName)];

    /// <summary>A part's relationships: id, type and target part name (or address, when external).</summary>
    public IEnumerable<(string Id, string Type, string Target, bool External)> RelationshipsOf(string source) => Targets(source);

    /// <summary>A part's bytes, or null.</summary>
    public byte[]? Part(string name) => parts.TryGetValue(name, out byte[]? data) ? data : null;

    /// <summary>A part's content type by the package's [Content_Types].xml (its override, else its extension's default), or null.</summary>
    public string? ContentType(string name)
    {
        (Dictionary<string, string?> overrides, Dictionary<string, string?> defaults) = contentTypes ??= ContentTypes();
        return overrides.TryGetValue(name, out string? type) ? type : defaults.GetValueOrDefault(name[(name.LastIndexOf('.') + 1)..]);
    }

    private (Dictionary<string, string?> Overrides, Dictionary<string, string?> Defaults) ContentTypes()
    {
        Dictionary<string, string?> overrides = new(StringComparer.OrdinalIgnoreCase), defaults = new(StringComparer.OrdinalIgnoreCase);
        if (parts.TryGetValue("/[Content_Types].xml", out byte[]? types) && Parse(types, maxDepth) is { } root)
        {
            XNamespace ns = root.Name.Namespace;
            foreach (XElement element in root.Elements())
            {
                if (element.Name == ns + "Override" && (string?)element.Attribute("PartName") is { } part)
                {
                    overrides.TryAdd(part, (string?)element.Attribute("ContentType"));
                }
                else if (element.Name == ns + "Default" && (string?)element.Attribute("Extension") is { } extension)
                {
                    defaults.TryAdd(extension, (string?)element.Attribute("ContentType"));
                }
            }
        }

        return (overrides, defaults);
    }

    private IEnumerable<(string Id, string Type, string Target, bool External)> Targets(string source)
    {
        string folder = source == "/" ? "/" : source[..(source.LastIndexOf('/') + 1)];
        string relsName = folder + "_rels/" + (source == "/" ? "" : source[(source.LastIndexOf('/') + 1)..]) + ".rels";
        if (!parts.TryGetValue(relsName, out byte[]? rels) || Parse(rels, maxDepth) is not { } root)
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

    /// <summary>The root of a part's XML; null when it is not well formed or nests deeper than four times <paramref name="maxDepth"/>.</summary>
    private static XElement? Parse(byte[] bytes, int maxDepth)
    {
        try
        {
            using XmlReader reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 256L * 1024 * 1024 });
            XElement? root = XDocument.Load(reader).Root;
            // Each level has its '<': a part with no more of them than the limit is not walked.
            if (root is not null && bytes.AsSpan().Count((byte)'<') > maxDepth * 4L)
            {
                StrictNamespaces.CheckDepth(root, maxDepth);
            }

            return root;
        }
        catch (Exception e) when (e is XmlException or DocumentLimitException)
        {
            return null;
        }
    }
}
