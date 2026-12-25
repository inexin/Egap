using System.Globalization;
using System.Xml.Linq;

namespace Egap.Pdf.Xps;

/// <summary>What a named element of a page is: part of a structure element, or an artifact such as a running header.</summary>
internal readonly record struct XpsTag(PdfStructureElement? Element);

/// <summary>
/// The sections, paragraphs, lists, tables and figures of the story fragments (ECMA-388 16.1) as the PDF's structure tree.
/// Each story is a section, in the order the document structure gives them; a block that runs on to the next fragment of its
/// story, with no story break between, stays one element.
/// </summary>
internal sealed class XpsStructure
{
    private readonly XpsConverter converter;
    private readonly PdfStructureElement root;
    private readonly Dictionary<(int Document, string Name), Story> stories = [];

    /// <summary>The place of each fragment in its story, as the document structure lists them.</summary>
    private readonly Dictionary<(int Document, string Story, int Page, string Fragment), int> listed = [];

    private readonly List<(XElement Fragment, int Page, int Document, int Number)> fragments = [];
    private readonly Dictionary<int, Dictionary<string, XpsTag>> pageNames = [];

    /// <summary>The elements made for fragments, in the order made, so that empty ones can be taken away.</summary>
    private readonly List<PdfStructureElement> made = [];

    public XpsStructure(XpsConverter converter)
    {
        this.converter = converter;
        converter.Pdf.Structure.IsMarked = true;
        root = converter.Pdf.Structure.Add(PdfStructureType.Document);
    }

    /// <summary>The document element.</summary>
    public PdfStructureElement Root => root;

    /// <summary>Makes a section for each story of a document structure part, in its order (16.1.1).</summary>
    public void Stories(XElement structure, int document)
    {
        XNamespace ns = structure.Name.Namespace;
        foreach (XElement story in structure.Elements(ns + "Story"))
        {
            if ((string?)story.Attribute("StoryName") is { } name && converter.Spend(64))
            {
                Find(document, name);
                int place = 0;
                foreach (XElement reference in story.Elements(ns + "StoryFragmentReference"))
                {
                    if (int.TryParse((string?)reference.Attribute("Page"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int page) && converter.Spend(16))
                    {
                        listed.TryAdd((document, name, page, (string?)reference.Attribute("FragmentName") ?? ""), place++);
                    }
                }
            }
        }
    }

    /// <summary>Takes in the story fragments of a page, the <paramref name="number"/>th of its document.</summary>
    public void Fragments(XElement part, int page, int document, int number)
    {
        foreach (XElement fragment in part.Elements(part.Name.Namespace + "StoryFragment"))
        {
            if (converter.Spend(16))
            {
                fragments.Add((fragment, page, document, number));
            }
        }
    }

    /// <summary>Which element each named element of a page goes in.</summary>
    public Dictionary<string, XpsTag>? Names(int page) => pageNames.GetValueOrDefault(page);

    /// <summary>
    /// Makes the elements of the fragments, those of a story in the order the document structure lists them and any it does
    /// not list in page order after them (16.1.1).
    /// </summary>
    public void Build()
    {
        Dictionary<(int, string), int> first = [];
        List<(XElement Fragment, int Page, int Document, int Story, int Place)> ordered = [];
        foreach ((XElement fragment, int page, int document, int number) in fragments)
        {
            int order = -1, place = 0;
            if ((string?)fragment.Attribute("StoryName") is { } story)
            {
                if (!first.TryGetValue((document, story), out order))
                {
                    first[(document, story)] = order = first.Count;
                }

                place = listed.GetValueOrDefault((document, story, number, (string?)fragment.Attribute("FragmentName") ?? ""), int.MaxValue);
            }

            ordered.Add((fragment, page, document, order, place));
        }

        foreach ((XElement fragment, int page, int document, _, _) in ordered.OrderBy(f => f.Story).ThenBy(f => f.Place))
        {
            if (!pageNames.TryGetValue(page, out Dictionary<string, XpsTag>? names))
            {
                pageNames[page] = names = new(StringComparer.Ordinal);
            }

            XNamespace ns = fragment.Name.Namespace;
            List<XElement> blocks = [.. fragment.Elements().Where(e => e.Name.Namespace == ns)];
            if ((string?)fragment.Attribute("FragmentType") is "Header" or "Footer")
            {
                foreach (XElement named in fragment.Descendants(ns + "NamedElement"))
                {
                    if ((string?)named.Attribute("NameReference") is { } name && converter.Spend(16))
                    {
                        names.TryAdd(name, new XpsTag(null));
                    }
                }

                continue;
            }

            Story? story = (string?)fragment.Attribute("StoryName") is { } storyName ? Find(document, storyName) : null;
            bool leading = blocks.Count > 0 && blocks[0].Name.LocalName == "StoryBreak";
            bool trailing = blocks.Count > 0 && blocks[^1].Name.LocalName == "StoryBreak";
            blocks.RemoveAll(b => b.Name.LocalName == "StoryBreak");
            Node? previous = leading ? null : story?.Last;
            for (int i = 0; i < blocks.Count; i++)
            {
                Node? node = Build(blocks[i], story?.Section ?? root, i == 0 ? previous : null, names);
                if (story is not null && node is not null)
                {
                    story.Last = node;
                }
            }

            if (story is not null && trailing)
            {
                story.Last = null;
            }
        }
    }

    /// <summary>Takes away the elements no content came to; a table's cells stay, empty ones too (16.1.5).</summary>
    public void Finish(CancellationToken cancellationToken)
    {
        // What is empty is found first, children before their parents, then each parent's kids are written without it at
        // once: taking them out one at a time searches the kids before each.
        HashSet<PdfDictionary> empty = new(ReferenceEqualityComparer.Instance);
        Dictionary<PdfDictionary, int> lost = new(ReferenceEqualityComparer.Instance);
        for (int i = made.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PdfStructureElement element = made[i];
            if (element.Type != PdfStructureType.TD && element.Children.Count == lost.GetValueOrDefault(element.Dictionary) && element.Parent is { } parent)
            {
                empty.Add(element.Dictionary);
                lost[parent.Dictionary] = lost.GetValueOrDefault(parent.Dictionary) + 1;
            }
        }

        foreach (PdfDictionary parent in lost.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (parent["K"]?.Resolve() is not PdfArray kids)
            {
                continue;
            }

            int to = 0;
            for (int from = 0; from < kids.Count; from++)
            {
                if (kids[from].Resolve() is not PdfDictionary kid || !empty.Contains(kid))
                {
                    if (to != from)
                    {
                        kids[to] = kids[from];
                    }

                    to++;
                }
            }

            while (kids.Count > to)
            {
                kids.RemoveAt(kids.Count - 1);
            }
        }
    }

    private Story Find(int document, string name)
    {
        if (!stories.TryGetValue((document, name), out Story? story))
        {
            story = new Story(Make(root, PdfStructureType.Sect));
            stories[(document, name)] = story;
        }

        return story;
    }

    private PdfStructureElement Make(PdfStructureElement parent, PdfStructureType type)
    {
        PdfStructureElement element = parent.Add(type);
        made.Add(element);
        return element;
    }

    /// <summary>
    /// The element of a block, or the one it runs on from (<paramref name="previous"/>), its first child running on from the
    /// last there is, and so on down; a row's cells each run on from the cell in their place.
    /// </summary>
    private Node? Build(XElement block, PdfStructureElement parent, Node? previous, Dictionary<string, XpsTag> names)
    {
        if (!converter.Spend(64))
        {
            return null;
        }

        string kind = block.Name.LocalName;
        if (kind == "NamedElement")
        {
            if ((string?)block.Attribute("NameReference") is { } name)
            {
                names.TryAdd(name, new XpsTag(parent));
            }

            return null;
        }

        PdfStructureType? type = kind switch
        {
            "SectionStructure" => PdfStructureType.Sect,
            "ParagraphStructure" => PdfStructureType.P,
            "TableStructure" => PdfStructureType.Table,
            "TableRowGroupStructure" => PdfStructureType.TBody,
            "TableRowStructure" => PdfStructureType.TR,
            "TableCellStructure" => PdfStructureType.TD,
            "ListStructure" => PdfStructureType.L,
            "ListItemStructure" => PdfStructureType.LI,
            "FigureStructure" => PdfStructureType.Figure,
            _ => (PdfStructureType?)null,
        };
        if (type is not { } of)
        {
            return null;
        }

        Node? node = previous?.Kind == kind ? previous : null;
        bool runsOn = node is not null;
        if (node is null)
        {
            PdfStructureElement element = Make(parent, of);
            PdfStructureElement content = element, label = element;
            if (kind == "TableCellStructure")
            {
                Spans(block, element);
            }
            else if (kind == "ListItemStructure")
            {
                if (block.Attribute("Marker") is not null)
                {
                    label = Make(element, PdfStructureType.Lbl);
                }

                content = Make(element, PdfStructureType.LBody);
            }

            node = new Node(kind, content, label);
        }

        if ((string?)block.Attribute("Marker") is { } marker)
        {
            names.TryAdd(marker, new XpsTag(node.Label));
        }

        bool row = kind == "TableRowStructure";
        Node? last = runsOn && !row && node.Children.Count > 0 ? node.Children[^1] : null;
        int place = 0;
        foreach (XElement child in block.Elements().Where(e => e.Name.Namespace == block.Name.Namespace))
        {
            Node? from = runsOn && row ? place < node.Children.Count ? node.Children[place] : null
                : place == 0 ? last
                : null;
            Node? built = Build(child, node.Content, from, names);
            if (built is not null)
            {
                if (built != from)
                {
                    node.Children.Add(built);
                }

                place++;
            }
        }

        return node;
    }

    private static void Spans(XElement cell, PdfStructureElement element)
    {
        int Span(string name) =>
            int.TryParse((string?)cell.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n is > 1 and <= 10_000 ? n : 1;

        PdfDictionary spans = [];
        if (Span("RowSpan") is > 1 and var rows)
        {
            spans["RowSpan"] = new PdfInteger(rows);
        }

        if (Span("ColumnSpan") is > 1 and var columns)
        {
            spans["ColSpan"] = new PdfInteger(columns);
        }

        if (spans.Count > 0)
        {
            element.AddAttributes("Table", spans);
        }
    }

    private sealed class Story(PdfStructureElement section)
    {
        public PdfStructureElement Section { get; } = section;

        /// <summary>The last block of the story so far, which the next fragment may run on from.</summary>
        public Node? Last { get; set; }
    }

    private sealed class Node(string kind, PdfStructureElement content, PdfStructureElement label)
    {
        public string Kind { get; } = kind;

        public PdfStructureElement Content { get; } = content;

        /// <summary>Where a list item's marker goes.</summary>
        public PdfStructureElement Label { get; } = label;

        public List<Node> Children { get; } = [];
    }
}
