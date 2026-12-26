using System.Security.Cryptography;
using System.Xml.Linq;

using Egap.Documents.Docx;

namespace Egap.Presentations.Pptx;

/// <summary>
/// Copies a part and the parts it relates to, deeply, from one package into another or within one: each copy gets a free
/// name in the folder of the part it copies, and its relationships keep their ids, so the <c>r:id</c>s in its XML stay
/// right. Parts copied once are copied once only; a relationship to a part already copied points at the copy.
/// </summary>
internal sealed class PartCopier
{
    private const string StrictRelationships = "http://purl.oclc.org/ooxml/officeDocument/relationships/";
    private const string TransitionalRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    /// <summary>The relationship types whose targets a copy within one package shares rather than copies: the slide's layout, other slides, masters and themes, and media.</summary>
    private static readonly string[] Shared =
    [
        PptxNames.SlideLayoutRelationship, PptxNames.SlideMasterRelationship, PptxNames.NotesMasterRelationship, PptxNames.HandoutMasterRelationship,
        PptxNames.SlideRelationship, PptxNames.ThemeRelationship, PptxNames.ImageRelationship, PptxNames.Office + "audio", PptxNames.Office + "video",
        PptxNames.Office + "font", "http://schemas.microsoft.com/office/2007/relationships/media", "http://schemas.microsoft.com/office/2007/relationships/hdphoto",
    ];

    /// <summary>The kinds of part a copy into another package looks for in it already, by their bytes, to use instead of a second copy.</summary>
    private static readonly string[] Reusable = ["image/", "audio/", "video/", "application/vnd.ms-office.hdphoto", "application/vnd.openxmlformats-officedocument.obfuscatedFont"];

    /// <summary>The kinds of part, by the end of their content types, that slides copied one after another share.</summary>
    private static readonly string[] KeptKinds =
    [
        ".slideMaster+xml", ".slideLayout+xml", ".notesMaster+xml", ".handoutMaster+xml", ".theme+xml", ".slide+xml",
        ".commentAuthors+xml", ".authors+xml",
    ];

    private readonly PptxPackage source;
    private readonly PptxPackage target;
    private readonly Dictionary<string, string> copies = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string>? targetMedia;

    public PartCopier(PptxPackage source, PptxPackage target)
    {
        this.source = source;
        this.target = target;
    }

    /// <summary>Whether the copy stays within one package, where layouts, masters, themes and media are shared rather than copied.</summary>
    public bool SamePackage => source == target;

    /// <summary>
    /// Where a relationship of a part being copied points in the copy, asked before the copier's own rule: a part name, an
    /// empty string to leave the relationship out, or null for the rule (share within one package, else copy).
    /// </summary>
    public Func<string, OpcRelationship, string?>? Redirect { get; init; }

    /// <summary>The ids of the relationships left out of each copied part, by the copy's name.</summary>
    public Dictionary<string, List<string>> Dropped { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The copies made, by the names of the parts they copy.</summary>
    public IReadOnlyDictionary<string, string> Copies => copies;

    /// <summary>Notes that the part <paramref name="sourceName"/> is copied as <paramref name="copyName"/>, so relationships to it point there.</summary>
    public void Map(string sourceName, string copyName) => copies[sourceName] = copyName;

    /// <summary>Copies the part <paramref name="sourceName"/> and what it relates to; returns the copy's name.</summary>
    public string Copy(string sourceName) => Copy(sourceName, null);

    /// <summary>Copies the part <paramref name="sourceName"/> as <paramref name="name"/> (or a free name like it) and what it relates to.</summary>
    public string Copy(string sourceName, string? name)
    {
        // The parts still to be finished are kept on a stack of their own, so that a chain of parts of any length is copied.
        Stack<Pending> pending = new();
        string result = Start(sourceName, name, pending);
        while (pending.TryPeek(out Pending? current))
        {
            Continue(current, pending);
        }

        return result;
    }

    /// <summary>A part copied whose relationships are being copied: the next one, and one waiting for its target's copy.</summary>
    private sealed class Pending(PackagePart part, string copyName, IReadOnlyList<OpcRelationship> relationships)
    {
        public PackagePart Part { get; } = part;

        public string CopyName { get; } = copyName;

        public IReadOnlyList<OpcRelationship> Relationships { get; } = relationships;

        public int Next { get; set; }

        public (string Type, string Id, string To)? Waiting { get; set; }
    }

    /// <summary>Copies a part itself, leaving its relationships on <paramref name="pending"/>; returns the copy's name.</summary>
    private string Start(string sourceName, string? name, Stack<Pending> pending)
    {
        if (name is null && copies.TryGetValue(sourceName, out string? done))
        {
            return done;
        }


        PackagePart part = source.GetPart(sourceName) ?? throw new InvalidOperationException("No part " + sourceName);
        if (name is null && !SamePackage && Reuse(part) is { } existing)
        {
            copies[sourceName] = existing;
            return existing;
        }

        string copyName = name ?? FreeName(part.Name);
        copies[sourceName] = copyName;
        if (IsXml(part))
        {
            XDocument document = new(source.Xml(part).Document);
            target.AddXmlPart(copyName, part.ContentType, document);
        }
        else
        {
            target.AddPart(copyName, part.ContentType, part.Data);
            targetMedia?.TryAdd(Fingerprint(part.Data, part.ContentType), copyName);
        }

        pending.Push(new Pending(part, copyName, source.Relationships(part.Name)));
        return copyName;
    }

    /// <summary>
    /// Copies the relationships of the part on top of <paramref name="pending"/> until one needs a part copied first, or takes
    /// it off when it has no more.
    /// </summary>
    private void Continue(Pending current, Stack<Pending> pending)
    {
        PackagePart part = current.Part;
        string copyName = current.CopyName;
        if (current.Waiting is var (waitingType, waitingId, waitingTo))
        {
            target.AddRelationship(copyName, waitingType, waitingTo, waitingId, external: false);
            current.Waiting = null;
        }

        while (current.Next < current.Relationships.Count)
        {
            OpcRelationship relationship = current.Relationships[current.Next++];
            string type = Transitional(relationship.Type);
            if (relationship.External)
            {
                target.AddRelationship(copyName, type, relationship.Target, relationship.Id, external: true);
                continue;
            }

            string? to = copies.GetValueOrDefault(relationship.TargetName) ?? Redirect?.Invoke(part.Name, relationship);
            if (to is null)
            {
                if (source.GetPart(relationship.TargetName) is null)
                {
                    to = "";
                }
                else if (SamePackage && Shared.Any(s => OpcRelationshipTypes.Same(type, s)))
                {
                    to = relationship.TargetName;
                }
                else
                {
                    // Its target first, then this relationship.
                    int before = pending.Count;
                    to = Start(relationship.TargetName, null, pending);
                    if (pending.Count > before)
                    {
                        current.Waiting = (type, relationship.Id, to);
                        return;
                    }
                }
            }

            if (to.Length == 0)
            {
                if (!Dropped.TryGetValue(copyName, out List<string>? ids))
                {
                    Dropped[copyName] = ids = [];
                }

                ids.Add(relationship.Id);
                continue;
            }

            target.AddRelationship(copyName, type, to, relationship.Id, external: false);
        }

        pending.Pop();
    }

    /// <summary>
    /// Forgets the copies of the parts a slide owns (its notes page, comments, charts, diagrams, embedded objects and the
    /// like), so that the next slide copied makes its own even when it is the same slide again; the copies of masters,
    /// layouts, themes, slides, comment authors and media stay, for the slides after to share.
    /// </summary>
    public void ForgetOwnedParts()
    {
        foreach (string name in copies.Keys.ToList())
        {
            if (source.GetPart(name) is not { } part || !Kept(part.ContentType))
            {
                copies.Remove(name);
            }
        }

        static bool Kept(string contentType) =>
            Reusable.Any(r => contentType.StartsWith(r, StringComparison.OrdinalIgnoreCase))
            || KeptKinds.Any(k => contentType.EndsWith(k, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A relationship type in its transitional spelling, as the model compares and the target writes them.</summary>
    public static string Transitional(string type)
    {
        if (!type.StartsWith(StrictRelationships, StringComparison.Ordinal))
        {
            return type;
        }

        string name = type[StrictRelationships.Length..] switch
        {
            "extendedProperties" => "extended-properties",
            "customProperties" => "custom-properties",
            var n => n,
        };
        return TransitionalRelationships + name;
    }

    /// <summary>A free name in the folder of <paramref name="name"/>, with its stem (its trailing number left off) and extension.</summary>
    public string FreeName(string name)
    {
        int slash = name.LastIndexOf('/');
        int dot = name.LastIndexOf('.');
        string extension = dot > slash ? name[dot..] : "";
        string stem = name[(slash + 1)..(dot > slash ? dot : name.Length)].TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        if (stem.Length == 0)
        {
            stem = "part";
        }

        return target.UniqueName(name[..(slash + 1)] + stem, extension);
    }

    /// <summary>
    /// Whether a part is one of the package's XML parts, read as XML and written again: one the model has read, or one whose
    /// content type says XML and is not a picture, sound or video (an SVG picture is kept as its bytes).
    /// </summary>
    internal static bool IsXml(PackagePart part) => part.Xml is not null
        || (part.ContentType.EndsWith("xml", StringComparison.OrdinalIgnoreCase) && !Reusable.Any(r => part.ContentType.StartsWith(r, StringComparison.OrdinalIgnoreCase)));

    private static string Fingerprint(byte[] data, string contentType) => contentType + ":" + Convert.ToHexString(SHA256.HashData(data));

    /// <summary>A part of the target with the same bytes and content type as a picture, sound, video or font of the source.</summary>
    private string? Reuse(PackagePart part)
    {
        if (!Reusable.Any(r => part.ContentType.StartsWith(r, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        if (targetMedia is null)
        {
            targetMedia = new(StringComparer.Ordinal);
            foreach (PackagePart candidate in target.Parts)
            {
                if (Reusable.Any(r => candidate.ContentType.StartsWith(r, StringComparison.OrdinalIgnoreCase)))
                {
                    targetMedia.TryAdd(Fingerprint(candidate.Data, candidate.ContentType), candidate.Name);
                }
            }
        }

        return targetMedia.GetValueOrDefault(Fingerprint(part.Data, part.ContentType));
    }
}
