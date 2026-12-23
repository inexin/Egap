using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Egap.Pdf.Xps;

/// <summary>Where a link or an outline entry goes (ECMA-388 16.2): outside the file, or a part of it and a place in that.</summary>
internal sealed record XpsTarget(string? Uri, string Part, string? Fragment);

/// <summary>One fixed document: its part and which of the sequence's pages are its own.</summary>
internal sealed record XpsDocumentPart(string Part, int First)
{
    public int Count { get; set; }

    /// <summary>The names its PageContent elements list as link targets (16.2.2), each with its page.</summary>
    public Dictionary<string, int> LinkTargets { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Hyperlinks, named places and the outline (ECMA-388 16.1 and 16.2): they are collected as the pages are drawn and written
/// once all are, since a link may go forward.
/// </summary>
internal sealed class XpsNavigation
{
    /// <summary>The most outline entries, and the most named destinations.</summary>
    private const int MaxEntries = 10_000;

    private readonly XpsConverter converter;
    private readonly string sequence;
    private readonly List<XpsDocumentPart> documents;
    private readonly Dictionary<string, int> pageParts = new(StringComparer.OrdinalIgnoreCase);
    private readonly PdfPage?[] pages;
    private readonly Dictionary<(int Page, string Name), (double Left, double Top)> places = [];
    private readonly Dictionary<(int Document, string Name), int> named = [];
    private readonly List<(PdfPage Page, PdfRectangle Area, XpsTarget Target, PdfStructureElement? Element)> links = [];
    private readonly List<(int Level, XpsTarget? Target, string Title)> outline = [];

    public XpsNavigation(XpsConverter converter, string sequence, List<string> parts, List<XpsDocumentPart> documents)
    {
        this.converter = converter;
        this.sequence = sequence;
        this.documents = documents;
        for (int i = 0; i < parts.Count; i++)
        {
            pageParts[parts[i]] = i;
        }

        pages = new PdfPage?[parts.Count];
    }

    /// <summary>
    /// Where a URI written in <paramref name="basePart"/> goes; null when it is of a kind a PDF should not carry, such as a
    /// script.
    /// </summary>
    public XpsTarget? Target(string basePart, string reference)
    {
        reference = reference.Trim();
        if (reference.Length == 0)
        {
            return null;
        }

        int colon = reference.IndexOf(':', StringComparison.Ordinal);
        if (colon > 1 && System.Uri.CheckSchemeName(reference[..colon]))
        {
            if (reference[..colon].ToLowerInvariant() is "http" or "https" or "ftp" or "ftps" or "mailto" or "tel" or "news"
                && System.Uri.TryCreate(reference, UriKind.Absolute, out Uri? uri))
            {
                return new XpsTarget(uri.AbsoluteUri, "", null);
            }

            converter.Warn(PdfWarningCode.XpsFeatureIgnored, "A link to a file, a script or another kind of address was left out.");
            return null;
        }

        int hash = reference.IndexOf('#', StringComparison.Ordinal);
        string part = hash == 0 ? basePart : XpsPackage.Resolve(basePart, reference);
        string? fragment = hash < 0 || hash == reference.Length - 1 ? null : System.Uri.UnescapeDataString(reference[(hash + 1)..]);
        return new XpsTarget(null, part, fragment);
    }

    /// <summary>The PDF page a page of the sequence was drawn on.</summary>
    public void Drawn(int index, PdfPage page) => pages[index] = page;

    /// <summary>A named element, at its top left corner; the first of a name counts (16.2.2).</summary>
    public void Place(int index, string name, double left, double top)
    {
        places.TryAdd((index, name), (left, top));
        named.TryAdd((DocumentOf(index), name), index);
    }

    /// <summary>How many link areas there are so far.</summary>
    public int Links => links.Count;

    /// <summary>
    /// Adds a link's area where <paramref name="at"/> says: before the links inside it, which then lie on top of it and are
    /// the ones followed (ECMA-388 16.2.1).
    /// </summary>
    public void Link(int at, PdfPage page, PdfRectangle area, XpsTarget target, PdfStructureElement? element) =>
        links.Insert(at, (page, area, target, element));

    /// <summary>Reads a fixed document's outline from its document structure part (16.1.1).</summary>
    public void Outline(XElement structure, string part)
    {
        XNamespace ns = structure.Name.Namespace;
        foreach (XElement entry in structure.Elements(ns + "DocumentStructure.Outline").Elements(ns + "DocumentOutline").Elements(ns + "OutlineEntry"))
        {
            if (outline.Count == MaxEntries || !converter.Spend(64))
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, "The outline has too many entries; the rest were left out.");
                return;
            }

            if ((string?)entry.Attribute("Description") is not { } title || (string?)entry.Attribute("OutlineTarget") is not { } reference)
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, "An outline entry lacks its description or target; it was left out.");
                continue;
            }

            int level = int.TryParse((string?)entry.Attribute("OutlineLevel"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 1 ? n : 1;
            outline.Add((level, Target(part, reference), title));
        }
    }

    /// <summary>Writes the links, the named destinations and the outline.</summary>
    public void Finish(bool withLinks, bool withOutline)
    {
        PdfDocument pdf = converter.Pdf;
        if (withLinks)
        {
            foreach ((PdfPage page, PdfRectangle area, XpsTarget target, PdfStructureElement? element) in links)
            {
                PdfLinkAnnotation annotation;
                if (target.Uri is { } uri)
                {
                    annotation = new PdfLinkAnnotation(area, new PdfUriAction(uri));
                }
                else if (Destination(target) is { } destination)
                {
                    annotation = new PdfLinkAnnotation(area, destination);
                }
                else
                {
                    converter.Warn(PdfWarningCode.XpsContentSkipped, "A link goes to nothing in the document; it was left out.");
                    continue;
                }

                page.Annotations.Add(annotation);
                element?.AddAnnotation(page, annotation);
            }

            Names();
        }

        if (withOutline && outline.Count > 0)
        {
            Bookmarks();
        }
    }

    /// <summary>
    /// Writes the outline's items (12.3.3). They are linked here and not added one at a time through
    /// <see cref="PdfOutline"/>, which goes through those there are at each one.
    /// </summary>
    private void Bookmarks()
    {
        PdfDocument pdf = converter.Pdf;
        Entry root = new(new PdfDictionary { ["Type"] = PdfName.Get("Outlines") });
        Stack<(int Level, Entry Entry)> open = new();
        List<Entry> all = [root];
        foreach ((int level, XpsTarget? target, string title) in outline)
        {
            while (open.Count > 0 && open.Peek().Level >= level)
            {
                open.Pop();
            }

            Entry parent = open.Count > 0 ? open.Peek().Entry : root;
            Entry item = new(new PdfDictionary { ["Title"] = PdfString.FromText(title) });
            if (target?.Uri is { } uri)
            {
                item.Dictionary["A"] = new PdfUriAction(uri).Dictionary;
            }
            else if (target is not null && Destination(target) is { } destination)
            {
                item.Dictionary["Dest"] = destination.ToArray();
            }

            parent.Children.Add(item);
            all.Add(item);

            // A level may skip one: what follows is under the nearest entry above.
            if (open.Count < 32)
            {
                open.Push((level, item));
            }
        }

        foreach (Entry entry in all)
        {
            entry.Reference = pdf.Objects.Add(entry.Dictionary);
        }

        // Children come after their parents, so counts add up from the end.
        for (int i = all.Count - 1; i >= 0; i--)
        {
            Entry entry = all[i];
            if (entry.Children.Count == 0)
            {
                continue;
            }

            entry.Dictionary["First"] = entry.Children[0].Reference;
            entry.Dictionary["Last"] = entry.Children[^1].Reference;
            entry.Dictionary["Count"] = new PdfInteger(entry.Visible = entry.Children.Sum(c => 1 + c.Visible));
            for (int c = 0; c < entry.Children.Count; c++)
            {
                PdfDictionary child = entry.Children[c].Dictionary;
                child["Parent"] = entry.Reference;
                if (c > 0)
                {
                    child["Prev"] = entry.Children[c - 1].Reference;
                }

                if (c + 1 < entry.Children.Count)
                {
                    child["Next"] = entry.Children[c + 1].Reference;
                }
            }
        }

        pdf.Catalog["Outlines"] = root.Reference;
    }

    /// <summary>A named destination for each name the documents list as a link target.</summary>
    private void Names()
    {
        HashSet<string> set = new(StringComparer.Ordinal);
        foreach (XpsDocumentPart document in documents)
        {
            foreach ((string name, int index) in document.LinkTargets)
            {
                if (set.Count < MaxEntries && set.Add(name) && At(index, name) is { } destination)
                {
                    converter.Pdf.NamedDestinations.Set(name, destination);
                }
            }
        }
    }

    private PdfDestination? Destination(XpsTarget target)
    {
        int number = int.TryParse(target.Fragment, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
        if (string.Equals(target.Part, sequence, StringComparison.OrdinalIgnoreCase))
        {
            if (target.Fragment is null)
            {
                return At(0, null);
            }

            // A number is a page of the whole sequence (16.2.3).
            if (number > 0 && number <= pages.Length)
            {
                return At(number - 1, null);
            }

            for (int i = 0; i < documents.Count; i++)
            {
                if (Knows(i, target.Fragment))
                {
                    return Find(i, target.Fragment);
                }
            }

            // A fragment that names nothing is as if it were not there (16.2.3).
            return At(0, null);
        }

        int at = documents.FindIndex(d => string.Equals(d.Part, target.Part, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
        {
            XpsDocumentPart document = documents[at];
            if (target.Fragment is null)
            {
                return At(document.First, null);
            }

            if (Knows(at, target.Fragment))
            {
                return Find(at, target.Fragment);
            }

            // A number counts the pages of the whole sequence.
            return number > 0 && number <= pages.Length ? At(number - 1, null) : At(document.First, null);
        }

        return pageParts.TryGetValue(target.Part, out int page) ? At(page, target.Fragment) : null;
    }

    private bool Knows(int document, string name) => documents[document].LinkTargets.ContainsKey(name) || named.ContainsKey((document, name));

    /// <summary>A name of a document: the page its link targets list it on, else the first page that has it.</summary>
    private PdfDestination? Find(int document, string name) =>
        documents[document].LinkTargets.TryGetValue(name, out int listed) ? At(listed, name)
        : named.TryGetValue((document, name), out int index) ? At(index, name)
        : null;

    /// <summary>A name's place on a page, or the top of the page when it is not there (16.2.3).</summary>
    private PdfDestination? At(int index, string? name)
    {
        if (index < 0 || index >= pages.Length || pages[index] is not { } page)
        {
            return null;
        }

        (double left, double top) = name is not null && places.TryGetValue((index, name), out var place)
            ? place
            : (page.CropBox.Left, page.CropBox.Top);
        return PdfDestination.ToPage(page, PdfDestinationFit.Xyz) with { Left = left, Top = top };
    }

    private int DocumentOf(int page)
    {
        for (int i = documents.Count - 1; i > 0; i--)
        {
            if (documents[i].First <= page)
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>The package's core properties (ECMA-388 17 and ECMA-376 Part 2) as the PDF's metadata.</summary>
    public static void Metadata(XpsConverter converter)
    {
        const string Type = "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties";
        const string Core = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        XNamespace dc = "http://purl.org/dc/elements/1.1/", terms = "http://purl.org/dc/terms/", cp = Core;
        if (converter.Package.Relationships("/").FirstOrDefault(r => r.Type == Type).Target is not { } target
            || converter.Xml(target, cp + "coreProperties", [Core, dc.NamespaceName, terms.NamespaceName, "http://www.w3.org/2001/XMLSchema-instance", "http://www.w3.org/XML/1998/namespace"]) is not { } root)
        {
            return;
        }

        string? Text(XName name)
        {
            string value = new([.. ((string?)root.Element(name) ?? "").Where(c => !char.IsControl(c) || c is '\n' or '\t').Take(4000)]);
            return value.Trim() is { Length: > 0 } text ? text : null;
        }

        DateTimeOffset? Date(XName name) =>
            DateTimeOffset.TryParse(Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date) ? date : null;

        PdfMetadata metadata = converter.Pdf.Metadata;
        if (Text(dc + "title") is { } title)
        {
            metadata.Title = title;
        }

        if (Text(dc + "creator") is { } author)
        {
            metadata.Author = author;
        }

        if ((Text(dc + "subject") ?? Text(dc + "description")) is { } subject)
        {
            metadata.Subject = subject;
        }

        // Keywords are text, or each a value element of their own (ECMA-376 Part 2, 8.3).
        string? each = root.Element(cp + "keywords") is { HasElements: true } list
            ? new string([.. string.Join(", ", list.Elements(cp + "value").Select(v => v.Value.Trim()).Where(v => v.Length > 0)).Where(c => !char.IsControl(c)).Take(4000)])
            : null;
        if ((each is { Length: > 0 } ? each : Text(cp + "keywords")) is { } keywords)
        {
            metadata.Keywords = keywords;
        }

        if (Date(terms + "created") is { } created)
        {
            metadata.CreationDate = created;
        }

        if (Date(terms + "modified") is { } modified)
        {
            metadata.ModificationDate = modified;
        }
    }

    private sealed class Entry(PdfDictionary dictionary)
    {
        public PdfDictionary Dictionary { get; } = dictionary;

        public PdfReference? Reference { get; set; }

        public List<Entry> Children { get; } = [];

        /// <summary>The items below it, all shown.</summary>
        public int Visible { get; set; }
    }
}
