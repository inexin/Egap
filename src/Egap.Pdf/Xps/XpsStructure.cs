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
            }
        }
    }

    /// <summary>Makes the elements of a page's story fragments, and says which named element of the page goes in which.</summary>
    public Dictionary<string, XpsTag> Page(XElement fragments, int document)
    {
        Dictionary<string, XpsTag> names = new(StringComparer.Ordinal);
        XNamespace ns = fragments.Name.Namespace;
        foreach (XElement fragment in fragments.Elements(ns + "StoryFragment"))
        {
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

        return names;
    }

    /// <summary>Takes away the elements no content came to; a table's cells stay, empty ones too (16.1.5).</summary>
    public void Finish()
    {
        for (int i = made.Count - 1; i >= 0; i--)
        {
            PdfStructureElement element = made[i];
            if (element.Type != PdfStructureType.TD && element.Children.Count == 0)
            {
                element.Parent?.Remove(element);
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
