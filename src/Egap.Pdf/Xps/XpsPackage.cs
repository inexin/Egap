using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Egap.Pdf.Xps;

/// <summary>
/// An Open Packaging Conventions package (ECMA-376 Part 2) as XPS uses it: parts by name, whole or stored in interleaved
/// pieces, with their content types and relationships. Parts are read when asked for, within fixed limits (those of
/// Egap.Documents' package reader, with room for the many parts of a long document). Nothing outside the package is opened.
/// </summary>
internal sealed class XpsPackage : IDisposable
{
    private const int MaxEntries = 100_000;
    private const long MaxPartSize = 512L * 1024 * 1024;
    private const long MaxTotalSize = 2L * 1024 * 1024 * 1024;
    private const double MaxCompressionRatio = 1000;

    private const string RelationshipsNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";

    private readonly ZipArchive zip;
    private readonly Dictionary<string, List<ZipArchiveEntry>> parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> defaults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> overrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<XpsRelationship>> relationships = new(StringComparer.OrdinalIgnoreCase);

    private readonly CancellationToken cancellationToken;

    private XpsPackage(ZipArchive zip, CancellationToken cancellationToken)
    {
        this.zip = zip;
        this.cancellationToken = cancellationToken;
    }

    /// <summary>Opens a package held in memory.</summary>
    /// <exception cref="PdfException">The data is not a package.</exception>
    /// <exception cref="PdfLimitException">The package passes a safety limit.</exception>
    public static XpsPackage Open(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        if (!MemoryMarshal.TryGetArray(data, out ArraySegment<byte> segment))
        {
            segment = new ArraySegment<byte>(data.ToArray());
        }

        ZipArchive zip;
        try
        {
            zip = new ZipArchive(new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false), ZipArchiveMode.Read);
        }
        catch (InvalidDataException e)
        {
            throw NotXps("it is not a ZIP package: " + e.Message, e);
        }

        XpsPackage package = new(zip, cancellationToken);
        try
        {
            package.Index();
            package.ReadContentTypes();
            return package;
        }
        catch (InvalidDataException e)
        {
            package.Dispose();
            throw NotXps("its ZIP directory is damaged: " + e.Message, e);
        }
        catch
        {
            package.Dispose();
            throw;
        }
    }

    public static PdfException NotXps(string why, Exception? inner = null) => new("The data is not an XPS document: " + why, inner);

    public void Dispose() => zip.Dispose();

    /// <summary>Whether the package holds a part of this name.</summary>
    public bool Has(string name) => parts.ContainsKey(name);

    /// <summary>A part's bytes, its pieces joined.</summary>
    /// <returns>The bytes, or <see langword="null"/> when there is no such part or it cannot be decompressed.</returns>
    /// <exception cref="PdfLimitException">The part grows past the limit.</exception>
    public byte[]? Read(string name)
    {
        if (!parts.TryGetValue(name, out List<ZipArchiveEntry>? entries))
        {
            return null;
        }

        try
        {
            long size = entries.Sum(e => e.Length);
            using MemoryStream output = new((int)Math.Min(size, 64L * 1024 * 1024));
            byte[] buffer = new byte[81920];
            foreach (ZipArchiveEntry entry in entries)
            {
                using Stream input = entry.Open();
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    if (output.Length + read > MaxPartSize)
                    {
                        throw new PdfLimitException(nameof(MaxPartSize), $"Part {name} grows past the limit of {MaxPartSize} bytes when decompressed.");
                    }

                    output.Write(buffer, 0, read);
                }
            }

            return output.TryGetBuffer(out ArraySegment<byte> whole) && whole.Count == whole.Array!.Length ? whole.Array : output.ToArray();
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The XML parts of the package's own that are there and could not be read.</summary>
    public List<string> Damaged { get; } = [];

    /// <summary>A part's content type, as <c>[Content_Types].xml</c> gives it.</summary>
    public string ContentType(string name)
    {
        if (overrides.TryGetValue(name, out string? type))
        {
            return type;
        }

        int dot = name.LastIndexOf('.');
        return dot > name.LastIndexOf('/') && defaults.TryGetValue(name[(dot + 1)..], out type) ? type : "application/octet-stream";
    }

    /// <summary>The relationships of a part, or of the package for "/".</summary>
    public IReadOnlyList<XpsRelationship> Relationships(string source)
    {
        if (relationships.TryGetValue(source, out IReadOnlyList<XpsRelationship>? known))
        {
            return known;
        }

        int slash = source.LastIndexOf('/');
        string name = source[..(slash + 1)] + "_rels/" + source[(slash + 1)..] + ".rels";
        List<XpsRelationship> list = [];
        if (LoadPackageXml(name) is { } root)
        {
            foreach (XElement element in root.Elements(XName.Get("Relationship", RelationshipsNamespace)))
            {
                if ((string?)element.Attribute("Type") is { } type && (string?)element.Attribute("Target") is { } target
                    && !string.Equals((string?)element.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new XpsRelationship(type, Resolve(source, target)));
                }
            }
        }

        relationships[source] = list;
        return list;
    }

    /// <summary>
    /// A part name from a reference in the part <paramref name="source"/>: relative references resolve against it, a
    /// fragment is left off and percent escapes are decoded. A reference out of the package resolves to a name no part has.
    /// </summary>
    public static string Resolve(string source, string reference)
    {
        int hash = reference.IndexOf('#', StringComparison.Ordinal);
        string path = Unescape((hash < 0 ? reference : reference[..hash]).Trim()).Replace('\\', '/');
        int colon = path.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0 && (path.IndexOf('/', StringComparison.Ordinal) is var first && (first < 0 || colon < first)))
        {
            // An absolute URI (http:, file:): outside the package, never opened.
            return "";
        }

        List<string> segments = path.StartsWith('/') ? [] : [.. source[..(source.LastIndexOf('/') + 1)].Split('/', StringSplitOptions.RemoveEmptyEntries)];
        foreach (string segment in path.Split('/'))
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

    private static string Unescape(string name)
    {
        try
        {
            return Uri.UnescapeDataString(name);
        }
        catch (UriFormatException)
        {
            return name;
        }
    }

    /// <summary>Indexes the ZIP's items as parts, joining the pieces of interleaved parts (ECMA-376 Part 2, 7.2.5).</summary>
    private void Index()
    {
        if (zip.Entries.Count > MaxEntries)
        {
            throw new PdfLimitException(nameof(MaxEntries), $"The package has {zip.Entries.Count} entries, more than the limit of {MaxEntries}.");
        }

        Dictionary<string, SortedDictionary<int, (ZipArchiveEntry Entry, bool Last)>>? pieces = null;
        long total = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/'))
            {
                continue;
            }

            if (entry.Length > MaxPartSize)
            {
                throw new PdfLimitException(nameof(MaxPartSize), $"Part {entry.FullName} is {entry.Length} bytes, more than the limit of {MaxPartSize}.");
            }

            if (entry.Length > 1024 * 1024 && entry.CompressedLength > 0 && (double)entry.Length / entry.CompressedLength > MaxCompressionRatio)
            {
                throw new PdfLimitException(nameof(MaxCompressionRatio), $"Part {entry.FullName} expands {entry.Length / entry.CompressedLength} times, past the limit of {MaxCompressionRatio}.");
            }

            total += entry.Length;
            if (total > MaxTotalSize)
            {
                throw new PdfLimitException(nameof(MaxTotalSize), $"The package's parts add up to more than the limit of {MaxTotalSize} bytes.");
            }

            string name = "/" + Unescape(entry.FullName.Replace('\\', '/')).TrimStart('/');
            if (Piece(name, out string prefix, out int number, out bool last))
            {
                pieces ??= new(StringComparer.OrdinalIgnoreCase);
                if (!pieces.TryGetValue(prefix, out var set))
                {
                    pieces[prefix] = set = [];
                }

                set.TryAdd(number, (entry, last));
            }
            else
            {
                parts.TryAdd(name, [entry]);
            }
        }

        foreach ((string prefix, var set) in pieces ?? [])
        {
            // Only a complete sequence, 0 to n with the last marked, is a part.
            int n = 0;
            bool complete = true;
            foreach ((int number, (_, bool last)) in set)
            {
                complete &= number == n && last == (n == set.Count - 1);
                n++;
            }

            if (complete)
            {
                parts.TryAdd(prefix, [.. set.Values.Select(v => v.Entry)]);
            }
        }
    }

    /// <summary>Whether an item is a piece: <c>prefix/[n].piece</c> or <c>prefix/[n].last.piece</c>.</summary>
    private static bool Piece(string name, out string prefix, out int number, out bool last)
    {
        prefix = "";
        number = 0;
        last = false;
        if (!name.EndsWith(".piece", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int slash = name.LastIndexOf('/');
        ReadOnlySpan<char> suffix = name.AsSpan(slash + 1)[..^".piece".Length];
        if (suffix.EndsWith(".last", StringComparison.OrdinalIgnoreCase))
        {
            last = true;
            suffix = suffix[..^".last".Length];
        }

        if (slash <= 0 || suffix.Length < 3 || suffix[0] != '[' || suffix[^1] != ']'
            || !int.TryParse(suffix[1..^1], NumberStyles.None, CultureInfo.InvariantCulture, out number))
        {
            return false;
        }

        prefix = name[..slash];
        return true;
    }

    private void ReadContentTypes()
    {
        const string Types = "http://schemas.openxmlformats.org/package/2006/content-types";
        if (LoadPackageXml("/[Content_Types].xml") is not { } root)
        {
            throw NotXps("it has no [Content_Types].xml part.");
        }

        foreach (XElement element in root.Elements())
        {
            if (element.Name.NamespaceName != Types || (string?)element.Attribute("ContentType") is not { } contentType)
            {
                continue;
            }

            if (element.Name.LocalName == "Default" && (string?)element.Attribute("Extension") is { } extension)
            {
                defaults[extension] = contentType;
            }
            else if (element.Name.LocalName == "Override" && (string?)element.Attribute("PartName") is { } part)
            {
                overrides[Unescape(part)] = contentType;
            }
        }
    }

    /// <summary>The root of one of the package's own XML parts; null when it is missing or not well formed.</summary>
    private XElement? LoadPackageXml(string name)
    {
        if (Read(name) is not { } data)
        {
            return null;
        }

        try
        {
            return XpsMarkup.Load(data, [], cancellationToken);
        }
        catch (XmlException)
        {
            Damaged.Add(name);
            return null;
        }
    }
}

/// <summary>A relationship within the package: its type and the part it points at.</summary>
internal readonly record struct XpsRelationship(string Type, string Target);
