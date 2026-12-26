using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// The structure tree of an exported document, built from the model in reading order before any page is drawn, and the
/// observer that marks each drawn line and picture with its element (Build Plan task 22, Phase 5's tagging on the canvas).
/// Headers, footers, borders, shading and frames are artifacts.
/// </summary>
internal sealed class PdfTagger
{
    private static readonly PdfStructureType Div = new("Div");
    private static readonly PdfStructureType[] Headings = [PdfStructureType.H1, PdfStructureType.H2, PdfStructureType.H3, PdfStructureType.H4, PdfStructureType.H5, PdfStructureType.H6];

    private readonly PdfDocument pdf;
    private readonly PdfStructureElement root;
    private int formulas;
    private readonly Dictionary<Node, PdfStructureElement> elements = [];
    private readonly Dictionary<Node, PdfStructureElement> links = [];

    public PdfTagger(PdfDocument pdf, Document document, string? language)
    {
        this.pdf = pdf;
        root = pdf.Structure.Add(PdfStructureType.Document);
        if (!string.IsNullOrWhiteSpace(language))
        {
            root.Language = language;
        }

        foreach (Section section in document.Sections)
        {
            AddBlocks(root, section.Body.Blocks);
        }
    }

    public LayoutDrawObserver ObserverFor(PdfCanvas canvas)
    {
        return new Observer(this, canvas);
    }

    /// <summary>A link annotation as a Link element in its paragraph's element (PDF/UA 7.18.5).</summary>
    public void TagLink(Node node, PdfPage page, PdfLinkAnnotation annotation)
    {
        if (!links.TryGetValue(node, out PdfStructureElement? link))
        {
            PdfStructureElement parent = node.Ancestors().OfType<Paragraph>().FirstOrDefault() is { } paragraph ? ElementFor(paragraph) : root;
            link = parent.Add(PdfStructureType.Link);
            links[node] = link;
        }

        link.AddAnnotation(page, annotation);
        page.Dictionary["Tabs"] = PdfName.Get("S");
    }

    /// <summary>
    /// A form field or link of a placed PDF page as a Form or Link element beside the picture's (PDF/UA 7.18.4, 7.18.5); the
    /// field's alternate name, or else its name, as the Form element's alternative text.
    /// </summary>
    public void TagPlaced(Node picture, PdfPage page, PdfAnnotation annotation)
    {
        PdfStructureElement parent = picture.Ancestors().OfType<Paragraph>().FirstOrDefault() is { } paragraph ? ElementFor(paragraph) : root;
        PdfStructureElement element;
        switch (annotation)
        {
            case PdfWidgetAnnotation widget:
                element = parent.Add(PdfStructureType.Form);
                element.AlternateText = widget.Field?.AlternateName ?? widget.Field?.FullName;
                break;
            case PdfLinkAnnotation:
                element = parent.Add(PdfStructureType.Link);
                element.AlternateText = annotation.Contents;
                break;
            default:
                return;
        }

        element.AddAnnotation(page, annotation);
        page.Dictionary["Tabs"] = PdfName.Get("S");
    }

    /// <summary>A comment's margin balloon as a Note element in the element of the paragraph its mark is in.</summary>
    public PdfStructureElement BalloonElement(Comment comment)
    {
        PdfStructureElement parent = comment.Ancestors().OfType<Paragraph>().FirstOrDefault() is { } paragraph ? ElementFor(paragraph) : root;
        return Note(parent);
    }

    /// <summary>The Note element the list of comments that did not fit in the margin goes in, after the document's content.</summary>
    public PdfStructureElement CommentsElement()
    {
        return commentsElement ??= Note(root);
    }

    private PdfStructureElement? commentsElement;
    private int notes;

    /// <summary>A Note element with the unique ID PDF/UA asks of every note (ISO 14289-1, 7.9).</summary>
    private PdfStructureElement Note(PdfStructureElement parent)
    {
        PdfStructureElement note = parent.Add(PdfStructureType.Note);
        note.Dictionary["ID"] = PdfString.FromText("note-" + (++notes).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return note;
    }

    /// <summary>A comment's annotation as an Annot element in the element of the paragraph its mark is in (PDF/UA 7.18.1).</summary>
    public void TagAnnotation(Node node, PdfPage page, PdfAnnotation annotation)
    {
        PdfStructureElement parent = node.Ancestors().OfType<Paragraph>().FirstOrDefault() is { } paragraph ? ElementFor(paragraph) : root;
        PdfStructureElement element = parent.Add(PdfStructureType.Annot);
        element.AlternateText = annotation.Contents;
        element.AddAnnotation(page, annotation);
        page.Dictionary["Tabs"] = PdfName.Get("S");
    }

    private void AddBlocks(PdfStructureElement parent, IEnumerable<Block> blocks)
    {
        PdfStructureElement? list = null;
        foreach (Block block in blocks)
        {
            switch (block)
            {
                // A numbered heading, and a paragraph the document gives a role, is that and not a list item.
                case Paragraph paragraph when paragraph.ListLabel is not null && Role(paragraph) is null && paragraph.GetEffectiveFormat().OutlineLevel >= 6:
                    {
                        list ??= parent.Add(PdfStructureType.L);
                        PdfStructureElement item = list.Add(PdfStructureType.LI);
                        AddParagraph(item.Add(PdfStructureType.LBody), paragraph, item);
                        continue;
                    }

                case Paragraph paragraph when Role(paragraph) is { } role:
                    AddParagraph(parent.Add(role), paragraph, parent);
                    break;
                case Paragraph paragraph:
                    int level = paragraph.GetEffectiveFormat().OutlineLevel;
                    AddParagraph(parent.Add(level < 6 ? Headings[level] : PdfStructureType.P), paragraph, parent);
                    break;
                case Table table:
                    PdfStructureElement tableElement = parent.Add(Role(table) ?? PdfStructureType.Table);
                    elements[table] = tableElement;
                    AddRows(tableElement, table);
                    break;
                case ContentControl control:
                    AddBlocks(parent, control.Blocks);
                    break;
                case FlexContainer or GridContainer:
                    {
                        // A layout container groups its items: a Div, and a Div for each item in reading order.
                        PdfStructureElement division = parent.Add(PdfStructureType.Div);
                        elements[block] = division;
                        IEnumerable<BlockContainer> items = block is FlexContainer flex ? flex.Items.OrderBy(i => i.Order) : ((GridContainer)block).Items;
                        foreach (BlockContainer item in items)
                        {
                            PdfStructureElement itemElement = division.Add(PdfStructureType.Div);
                            elements[item] = itemElement;
                            AddBlocks(itemElement, item.Blocks);
                        }

                        break;
                    }

                default:
                    elements[block] = parent;
                    break;
            }

            list = null;
        }
    }

    /// <summary>
    /// A table's rows and cells. A cell that continues a vertical merge is part of the cell that starts it, which says how
    /// many rows it covers (ISO 32000, 14.8.5.7); cells over several columns say so too, and a header cell is its column's.
    /// </summary>
    private void AddRows(PdfStructureElement tableElement, Table table)
    {
        // By grid column, the merged cells that further rows may continue.
        Dictionary<int, (PdfStructureElement Element, int Rows)> open = [];
        List<(PdfStructureElement Element, int Rows, int Columns, bool Header)> cells = [];
        foreach (Row row in table.Rows)
        {
            PdfStructureElement tr = tableElement.Add(PdfStructureType.TR);
            bool header = row.Format.IsHeader == true;
            int column = row.Format.GridBefore ?? 0;
            foreach (Cell cell in row.Cells)
            {
                int at = column, columns = Math.Max(cell.Format.GridSpan ?? 1, 1);
                column += columns;
                VerticalMerge merge = cell.Format.VerticalMerge ?? VerticalMerge.None;
                if (merge == VerticalMerge.Continue && open.TryGetValue(at, out (PdfStructureElement Element, int Rows) above))
                {
                    open[at] = (above.Element, above.Rows + 1);
                    elements[cell] = above.Element;
                    continue;
                }

                Close(at);
                PdfStructureElement td = tr.Add(header ? PdfStructureType.TH : PdfStructureType.TD);
                elements[cell] = td;
                if (merge == VerticalMerge.Restart)
                {
                    open[at] = (td, 1);
                }

                if (header || columns > 1 || merge == VerticalMerge.Restart)
                {
                    cells.Add((td, 1, columns, header));
                }

                AddBlocks(td, cell.Blocks);
            }
        }

        foreach (int at in open.Keys.ToList())
        {
            Close(at);
        }

        foreach ((PdfStructureElement element, int rows, int columns, bool header) in cells)
        {
            PdfDictionary attributes = [];
            if (rows > 1)
            {
                attributes["RowSpan"] = new PdfInteger(rows);
            }

            if (columns > 1)
            {
                attributes["ColSpan"] = new PdfInteger(columns);
            }

            if (header)
            {
                attributes["Scope"] = PdfName.Get("Column");
            }

            if (attributes.Count > 0)
            {
                element.AddAttributes("Table", attributes);
            }
        }

        void Close(int at)
        {
            if (open.Remove(at, out (PdfStructureElement Element, int Rows) merged) && merged.Rows > 1)
            {
                int index = cells.FindLastIndex(c => ReferenceEquals(c.Element, merged.Element));
                cells[index] = cells[index] with { Rows = merged.Rows };
            }
        }
    }

    /// <summary>The structure type the document asks for <paramref name="node"/> (XSL-FO's role property), or null.</summary>
    private static PdfStructureType? Role(Node node) =>
        node.Document.StructureRoles is { } roles && roles.TryGetValue(node, out string? name) ? new PdfStructureType(name) : (PdfStructureType?)null;

    /// <summary>A paragraph's element, then its notes and text boxes after it (under <paramref name="parent"/>).</summary>
    private void AddParagraph(PdfStructureElement element, Paragraph paragraph, PdfStructureElement parent)
    {
        elements[paragraph] = element;
        foreach (Footnote note in paragraph.Descendants<Footnote>())
        {
            if (!IsOwn(note, paragraph))
            {
                continue;
            }

            PdfStructureElement noteElement = Note(element);
            elements[note] = noteElement;
            AddBlocks(noteElement, note.Story.Blocks);
        }

        foreach (Shape shape in paragraph.Descendants<Shape>())
        {
            if (shape.TextBox is { } story && IsOwn(shape, paragraph))
            {
                PdfStructureElement box = parent.Add(Div);
                elements[shape] = box;
                AddBlocks(box, story.Blocks);
            }
        }
    }

    /// <summary>
    /// Whether a note or shape is the paragraph's own: one in a paragraph of its text boxes or notes is that paragraph's, and
    /// is taken when it is.
    /// </summary>
    private static bool IsOwn(Node node, Paragraph paragraph)
    {
        Node? at = node.Parent;
        while (at is not null and not Paragraph)
        {
            at = at.Parent;
        }

        return at == paragraph;
    }

    /// <summary>The element a node's drawing belongs to: built in advance for blocks, made here for figures and anything late.</summary>
    private PdfStructureElement ElementFor(Node node)
    {
        if (elements.TryGetValue(node, out PdfStructureElement? element))
        {
            return element;
        }

        PdfStructureElement parent = node.Ancestors().FirstOrDefault(elements.ContainsKey) is { } ancestor ? elements[ancestor] : root;
        element = node switch
        {
            Paragraph => parent.Add(PdfStructureType.P),
            Island { Kind: IslandKind.Math } island when OfficeMath.MathIslands.Tree(island) is { } tree => Formula(parent, tree),
            Picture or Island or Shape or BlockIsland => parent.Add(PdfStructureType.Figure),
            _ => parent,
        };
        if (element.Type == PdfStructureType.Figure)
        {
            string? alternate = node switch
            {
                Picture picture => picture.Description ?? picture.Title,
                Shape shape => shape.Description ?? shape.Title,
                Island { Kind: IslandKind.SmartArt } island => Docx.DocxDrawings.AlternateText(island),
                _ => null,
            };
            element.AlternateText = string.IsNullOrWhiteSpace(alternate) ? null : alternate;
        }

        elements[node] = element;
        return element;
    }

    /// <summary>
    /// A Formula element for an equation (PDF/UA-2, 8.7): its UnicodeMath as alternative text, and its MathML as an associated
    /// file (ISO 32000-2, 14.13) that assistive technology can read.
    /// </summary>
    private PdfStructureElement Formula(PdfStructureElement parent, OfficeMath.MathNode tree)
    {
        PdfStructureElement formula = parent.Add(PdfStructureType.Formula);
        string text = OfficeMath.UnicodeMath.Write(tree);
        formula.AlternateText = text.Length == 0 ? null : text;

        byte[] mathml = System.Text.Encoding.UTF8.GetBytes(OfficeMath.MathMLWriter.ToText(tree));
        PdfStream stream = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("EmbeddedFile"),
            ["Subtype"] = PdfName.Get("application/mathml+xml"),
            ["Params"] = new PdfDictionary { ["Size"] = new PdfInteger(mathml.Length) },
        });
        stream.SetDecodedBytes(mathml);
        PdfReference file = pdf.Objects.Add(stream);
        string name = $"formula{++formulas}.mml";
        PdfReference spec = pdf.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Filespec"),
            ["F"] = PdfString.FromText(name),
            ["UF"] = PdfString.FromText(name),
            ["EF"] = new PdfDictionary { ["F"] = file, ["UF"] = file },
            ["AFRelationship"] = PdfName.Get("Supplement"),
        });
        formula.Dictionary["AF"] = new PdfArray([spec]);
        return formula;
    }

    /// <summary>Marks a page's drawing as the layout draws it.</summary>
    private sealed class Observer(PdfTagger tagger, PdfCanvas canvas) : LayoutDrawObserver
    {
        private int artifactAreas;
        private readonly Stack<bool> marked = new();
        private readonly Dictionary<Ruby, (PdfStructureElement Base, PdfStructureElement Text)> rubies = [];
        private PdfStructureElement? line;
        private bool inPart;

        public override void BeginBox(LayoutBox box)
        {
            if (box is AreaBox { Area: PageArea.Header or PageArea.Footer or PageArea.MarginBox })
            {
                artifactAreas++;
            }

            bool leaf = box is LineBox || (box is ObjectBox && box.Children.Count == 0);
            marked.Push(leaf);
            if (!leaf)
            {
                return;
            }

            if (artifactAreas > 0 || box.Node is null || (box.Node is Shape { Description: null, Title: null } && box is ObjectBox))
            {
                canvas.BeginArtifact();
            }
            else
            {
                PdfStructureElement element = tagger.ElementFor(box.Node);
                line = box is LineBox ? element : null;
                canvas.BeginTag(element);
            }
        }

        public override void EndBox(LayoutBox box)
        {
            if (marked.Pop())
            {
                canvas.EndTag();
                line = null;
            }

            if (box is AreaBox { Area: PageArea.Header or PageArea.Footer or PageArea.MarginBox })
            {
                artifactAreas--;
            }
        }

        public override void BeginDecoration()
        {
            canvas.BeginArtifact();
        }

        public override void EndDecoration()
        {
            canvas.EndTag();
        }

        // A ruby's base and annotation leave the line's marked content for their RB and RT elements under one Ruby element
        // (ISO 32000-1, 14.8.4.3.4), and the line's content resumes after them; emphasis marks are artifacts. Lines that are
        // artifacts themselves stay whole.
        internal override void BeginRuby(Ruby ruby, bool annotation)
        {
            if (line is null)
            {
                return;
            }

            if (!rubies.TryGetValue(ruby, out (PdfStructureElement Base, PdfStructureElement Text) parts))
            {
                PdfStructureElement element = line.Add(new PdfStructureType("Ruby"));
                parts = (element.Add(new PdfStructureType("RB")), element.Add(new PdfStructureType("RT")));
                rubies[ruby] = parts;
            }

            canvas.EndTag();
            canvas.BeginTag(annotation ? parts.Text : parts.Base);
            inPart = true;
        }

        internal override void BeginMarks()
        {
            if (line is null)
            {
                return;
            }

            canvas.EndTag();
            canvas.BeginArtifact();
            inPart = true;
        }

        internal override void EndLinePart()
        {
            if (line is null || !inPart)
            {
                return;
            }

            canvas.EndTag();
            canvas.BeginTag(line);
            inPart = false;
        }
    }
}
