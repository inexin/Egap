using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egami.Pixels;

using Egap.Documents.Word;

namespace Egap.Documents.Docx;

/// <summary>
/// Reads a DOCX package into the model (Phase 6 Build Plan tasks 10 and 11): the body with its paragraphs, runs, tables,
/// sections, fields, bookmarks, hyperlinks, content controls, notes, comments, drawings and tracked changes, and the parts
/// around it. What the model does not name goes into each node's extension data (<see cref="DocxExtension"/>).
/// </summary>
internal sealed partial class DocxReader
{
    private static readonly HashSet<string> MainContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml",
        "application/vnd.ms-word.document.macroEnabled.main+xml",
        "application/vnd.ms-word.template.macroEnabledTemplate.main+xml",
    };

    private readonly OpcPackage package;
    private readonly Document document;
    private readonly DocxPackageData data;
    private readonly OpcPart main;
    private readonly Dictionary<string, string> bookmarkNames = new(StringComparer.Ordinal);
    private readonly Dictionary<int, XElement> comments = [];
    private readonly HashSet<int> usedComments = [];
    private readonly HashSet<string> usedFootnotes = new(StringComparer.Ordinal);
    private readonly HashSet<string> usedEndnotes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string? ParentParaId, bool Done)> commentsExtended = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> footnotes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> endnotes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> headerParts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<XElement, long> noteSizes = [];
    private bool inRuby;
    private readonly List<Inline> pendingMarks = [];
    private readonly List<XElement> pendingRaw = [];

    // Marks between rows or cells, for the next row or cell to take.
    private readonly List<XElement> pendingTableRaw = [];

    // The move ranges open where the reader is (ECMA-376 17.13.5.22-25): their ids and the names moves inside them take.
    private Dictionary<string, string>? moveRangeIds;
    private string? moveFromName;
    private string? moveToName;
    private string? lastMoveFromName;
    private string? lastMoveToName;
    private int moveRangeStarts;
    private readonly List<Comment> readComments = [];
    private readonly List<(int NumId, string StyleId)> styleLinkedLists = [];
    private readonly Dictionary<int, List> listRedirects = [];
    private Paragraph? lastParagraph;
    private XElement? pendingSectPr;

    // Where reading is: notes, comments and headers may not hold notes; comments may not hold comments.
    private int noteDepth;
    private int commentDepth;
    private int headerDepth;
    private OpcPart currentPart;
    private XElement? runProperties;
    private NodeCollection<Inline>? paragraphInlines;
    private DocxExtension? paragraphExtension;

    private DocxReader(OpcPackage package, OpcPart main, DocumentLimits limits)
    {
        this.package = package;
        this.main = main;
        this.limits = limits;
        currentPart = main;
        document = new Document(blank: true);

        // Word gives a table whose file sets no cell margins (no tblCellMar, no table style with one) none at all.
        document.Settings.WordCompatibility.DefaultCellMargin = 0;
        data = new DocxPackageData { Package = package, MainPartName = main.Name, MainContentType = main.ContentType };
        document.Extensions.Set(DocxExtension.Format, data);
    }

    public static Document Read(OpcPackage package, DocumentLimits limits, out IReadOnlyList<ConversionWarning> warnings)
    {
        OpcPart? main = package.GetRelatedPart(package.Relationships, OpcRelationshipTypes.OfficeDocument);
        if (main is null || !MainContentTypes.Contains(main.ContentType))
        {
            throw new DocumentException(main is null
                ? "The package has no main document part."
                : $"The package's main part is {main.ContentType}, not a Word document.");
        }

        DocxReader reader = new(package, main, limits);
        reader.ReadAll();
        warnings = reader.Warnings();
        return reader.document;
    }

    private void ReadAll()
    {
        data.MappedParts.Add(main.Name);
        ReadTheme();
        ReadStylesAndNumbering();
        ReadSettings();
        ReadProperties();
        ReadFonts();
        data.EmbeddedFonts = [.. document.EmbeddedFonts];
        ReadNoteParts();
        ReadCommentParts();

        XDocument xml = main.LoadXml();
        NoteIds(xml.Root);
        XElement? body = xml.Root?.Element(Ns.W + "body");
        data.MainRoot = xml.Root is { } root ? new XElement(root.Name, root.Attributes()) : null;
        if (xml.Root?.Element(Ns.W + "background") is { } background)
        {
            data.Background = background;
            ReadBackground(background);
        }

        bool afterBody = false;
        foreach (XElement child in xml.Root?.Elements() ?? [])
        {
            if (child == body)
            {
                afterBody = true;
            }
            else if (afterBody)
            {
                data.RootExtras.Add(child);
            }
        }

        ReadBody(body);
        FinishComments();
        Stamp();
    }

    /// <summary>
    /// The page colour (<c>w:background</c>, ECMA-376 Part 1, 17.2.1) and its VML fill effect, if any. The element itself is
    /// kept as read and written back while the page colour is unchanged. Word draws a fill effect only under a page colour: a
    /// background with no colour of its own draws nothing, whatever its VML holds.
    /// </summary>
    private void ReadBackground(XElement background)
    {
        document.PageColor = DocxProperties.Color(background, "color", "themeColor", "themeTint", "themeShade");
        Rgba8 resolved = document.PageColor?.Resolve(document.Theme, new Rgba8(255, 255, 255, 255)) ?? new Rgba8(255, 255, 255, 255);
        document.PageFill = document.PageColor is null ? null : VmlFills.PageFill(background, resolved, ImageOf);
        data.BackgroundColor = document.PageColor;
        data.BackgroundFill = document.PageFill;
    }

    private void ReadBody(XElement? body)
    {
        Section section = document.Sections.AddTrusted(new Section(document));
        if (body is null)
        {
            return;
        }

        // The body's own section properties are its last child; a sectPr anywhere else is kept as markup.
        XElement? finalSectPr = body.Elements().LastOrDefault() is { } lastChild && lastChild.Name == Ns.W + "sectPr" ? lastChild : null;
        foreach (XElement element in body.Elements())
        {
            if (element.Name == Ns.W + "sectPr")
            {
                if (element != finalSectPr)
                {
                    pendingRaw.Add(element);
                }

                continue;
            }

            ReadBlock(element, section.Body.Blocks);
            if (pendingSectPr is { } sectPr)
            {
                pendingSectPr = null;
                ApplySection(section, sectPr);
                section = document.Sections.AddTrusted(new Section(document));
            }
        }

        FlushMarksToLast();
        KeepTrailing(section.Body.Blocks);
        ApplySection(section, finalSectPr);
        if (section.Body.Blocks.Count == 0 && document.Sections.Count > 1 && finalSectPr is null)
        {
            // A body whose last paragraph closed its section and that has no final sectPr: no empty section after it.
            section.Remove();
        }
    }

    /// <summary>Records the largest w:id of a story part.</summary>
    private void NoteIds(XElement? root)
    {
        foreach (XElement element in root?.Descendants() ?? [])
        {
            if ((string?)element.Attribute(Ns.W + "id") is { } value && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id > data.MaxMarkupId)
            {
                data.MaxMarkupId = id;
            }
        }
    }

    private void ApplySection(Section section, XElement? sectPr)
    {
        if (sectPr is null)
        {
            return;
        }

        DocxExtension extension = DocxExtension.Of(section);
        extension.Original = sectPr;
        DocxProperties.ReadSection(sectPr, section.PageSetup, e => extension.AddUnknownProperty("sectPr", e));
        if (sectPr.Element(Ns.W + "sectPrChange") is { } sectionChange)
        {
            NoteUnlisted(sectionChange);
        }

        if (sectPr.Element(Ns.W + "pgNumType")?.W("fmt") is { } pageFormat)
        {
            ReadNumberFormat(pageFormat);
        }

        section.FootnoteRules = ReadNoteRules(sectPr.Element(Ns.W + "footnotePr"));
        section.EndnoteRules = ReadNoteRules(sectPr.Element(Ns.W + "endnotePr"));
        PageSetup snapshot = new();
        snapshot.CopyRaw(section.PageSetup);
        extension.Snapshot = snapshot;
        // Headers and footers join the section in the order of their kinds, whatever order the file lists them in.
        foreach (XElement reference in sectPr.Elements().Where(e => e.Name == Ns.W + "headerReference" || e.Name == Ns.W + "footerReference")
            .OrderBy(e => (e.Name.LocalName == "headerReference" ? 0 : 3) + (e.W("type") switch { "first" => 1, "even" => 2, _ => 0 })))
        {
            bool header = reference.Name == Ns.W + "headerReference";
            HeaderFooterKind kind = (reference.W("type"), header) switch
            {
                ("first", true) => HeaderFooterKind.HeaderFirst,
                ("even", true) => HeaderFooterKind.HeaderEven,
                (_, true) => HeaderFooterKind.HeaderPrimary,
                ("first", false) => HeaderFooterKind.FooterFirst,
                ("even", false) => HeaderFooterKind.FooterEven,
                _ => HeaderFooterKind.FooterPrimary,
            };
            if (section.HeadersFooters[kind] is not null
                || (string?)reference.Attribute(Ns.R + "id") is not { } id
                || main.GetRelationship(id) is not { External: false } relationship
                || package.GetPart(relationship.TargetName) is not { } part)
            {
                continue;
            }

            HeaderFooter story = section.HeadersFooters.AddTrusted(new HeaderFooter(document, kind));
            DocxExtension.Of(story).PartName = part.Name;
            data.MappedParts.Add(part.Name);
            if (!headerParts.TryGetValue(part.Name, out XElement? root))
            {
                root = part.LoadXml().Root ?? new XElement(Ns.W + "hdr");
                NoteIds(root);
                headerParts[part.Name] = root;
            }
            else
            {
                ReadAgain(part.Data.Length);
            }

            DocxExtension.Of(story).Original = new XElement(root.Name, root.Attributes());
            OpcPart previous = currentPart;
            currentPart = part;
            headerDepth++;
            try
            {
                ReadBlocks(root, story.Blocks);
                FlushMarksToLast();
            }
            finally
            {
                headerDepth--;
                currentPart = previous;
            }
        }
    }

    private void ReadBlocks(XElement container, NodeCollection<Block> blocks)
    {
        foreach (XElement element in container.Elements())
        {
            ReadBlock(element, blocks);
        }

        KeepTrailing(blocks);
    }

    /// <summary>Markup left after a container's last block stays with that block.</summary>
    private void KeepTrailing(NodeCollection<Block> blocks)
    {
        if (pendingRaw.Count > 0 && blocks.Count > 0)
        {
            DocxExtension extension = DocxExtension.Of(blocks[^1]);
            (extension.After ??= []).AddRange(pendingRaw);
            pendingRaw.Clear();
        }
    }

    /// <summary>The block just read takes the markup that sat before it.</summary>
    private T TakeBefore<T>(T block)
        where T : Block
    {
        if (pendingRaw.Count > 0)
        {
            DocxExtension.Of(block).Before = [.. pendingRaw];
            pendingRaw.Clear();
        }

        return block;
    }

    private void ReadBlock(XElement element, NodeCollection<Block> blocks)
    {
        limits.Cancellation.ThrowIfCancellationRequested();
        if (MarkupCompatibility.IsAlternateContent(element))
        {
            int before = blocks.Count;
            foreach (XElement chosen in MarkupCompatibility.Choose(element, Ns.Understood))
            {
                ReadBlock(chosen, blocks);
            }

            if (blocks.Count == before + 1)
            {
                DocxExtension.Of(blocks[before]).Wrapper = element;
            }
            else if (blocks.Count == before)
            {
                // Nothing Egap reads: the whole element goes back where it was.
                pendingRaw.Add(element);
            }

            return;
        }

        if (element.Name.Namespace != Ns.W)
        {
            AddBlockIsland(element, blocks);
            return;
        }

        switch (element.Name.LocalName)
        {
            case "p":
                ReadParagraph(element, blocks);
                break;
            case "tbl":
                ReadTable(element, blocks);
                break;
            case "sdt":
                ReadBlockContentControl(element, blocks);
                break;
            case "customXml" or "ins" or "del" or "moveFrom" or "moveTo" or "smartTag":
                foreach (XElement child in element.Elements())
                {
                    if (child.Name != Ns.W + "customXmlPr")
                    {
                        ReadBlock(child, blocks);
                    }
                }

                break;
            case "bookmarkStart" or "bookmarkEnd" or "commentRangeStart" or "commentRangeEnd" or "permStart" or "permEnd":
                Hoist(element);
                pendingRaw.Add(element);
                break;
            case "proofErr" or "moveFromRangeStart" or "moveFromRangeEnd" or "moveToRangeStart" or "moveToRangeEnd"
                or "customXmlInsRangeStart" or "customXmlInsRangeEnd" or "customXmlDelRangeStart" or "customXmlDelRangeEnd"
                or "customXmlMoveFromRangeStart" or "customXmlMoveFromRangeEnd" or "customXmlMoveToRangeStart" or "customXmlMoveToRangeEnd":
                // A move range names the moves inside it; the writer writes it again from that name.
                if (!ReadMoveRange(element))
                {
                    pendingRaw.Add(element);
                }

                break;
            case "sectPr" or "tblGrid" or "tblPr" or "trPr" or "tcPr" or "sdtPr" or "sdtEndPr":
                break;
            case "altChunk" when ReadAltChunk(element, blocks):
                break;
            default:
                AddBlockIsland(element, blocks);
                break;
        }
    }

    private void AddBlockIsland(XElement element, NodeCollection<Block> blocks)
    {
        BlockIsland island = TakeBefore(blocks.AddTrusted(new BlockIsland(document, DocxExtension.Format, element.ToString(SaveOptions.DisableFormatting))));
        DocxExtension.Of(island).Original = element;
        DocxExtension.Of(island).PartName = currentPart.Name;
    }

    private void ReadParagraph(XElement element, NodeCollection<Block> blocks)
    {
        Paragraph paragraph = TakeBefore(blocks.AddTrusted(new Paragraph(document)));
        DocxExtension extension = DocxExtension.Of(paragraph);
        extension.Original = element;
        extension.PartName = currentPart.Name;
        if (element.HasAttributes)
        {
            extension.Attributes = [.. element.Attributes()];
        }

        if (element.Element(Ns.W + "pPr") is { } pPr)
        {
            ReadParagraphProperties(pPr, paragraph, extension);
        }

        if (pendingMarks.Count > 0)
        {
            foreach (Inline mark in pendingMarks)
            {
                paragraph.Inlines.AddTrusted(mark);
                if (DocxExtension.Of(mark).Original?.Annotation<HoistedMark>() is { } hoisted)
                {
                    hoisted.Home = element;
                }
            }

            pendingMarks.Clear();
        }

        NodeCollection<Inline>? outerInlines = paragraphInlines;
        DocxExtension? outerExtension = paragraphExtension;
        paragraphInlines = paragraph.Inlines;
        paragraphExtension = extension;
        int startsBefore = moveRangeStarts;
        string? fromBefore = moveFromName, toBefore = moveToName;
        try
        {
            ReadInlines(element, paragraph.Inlines, new InlineState());
        }
        finally
        {
            paragraphInlines = outerInlines;
            paragraphExtension = outerExtension;
        }

        if (paragraph.MarkRevision is { Kind: RevisionKind.MoveFrom or RevisionKind.MoveTo, MoveName: null })
        {
            NameMarkMove(paragraph, moveRangeStarts != startsBefore ? (lastMoveFromName, lastMoveToName) : (fromBefore, toBefore));
        }

        lastParagraph = paragraph;

        // A table inside a paragraph is not valid markup, but Word's predecessors and other tools write it: it follows the paragraph.
        foreach (XElement table in element.Elements(Ns.W + "tbl"))
        {
            ReadTable(table, blocks);
        }
    }

    private void ReadParagraphProperties(XElement pPr, Paragraph paragraph, DocxExtension extension)
    {
        if (pPr.Element(Ns.W + "pStyle").Val() is { } styleId && document.Styles[styleId] is ParagraphStyle style)
        {
            paragraph.Style = style;
        }

        ReadNumbering(pPr.Element(Ns.W + "numPr"), paragraph.Format);
        DocxProperties.ReadParagraph(pPr, paragraph.Format, e => extension.AddUnknownProperty("pPr", e));
        if (pPr.Element(Ns.W + "rPr") is { } markProperties)
        {
            DocxProperties.ReadRun(markProperties, paragraph.MarkFormat, e =>
            {
                if (e.Name.Namespace == Ns.W && e.Name.LocalName is "ins" or "del" or "moveFrom" or "moveTo")
                {
                    paragraph.MarkRevision = Within(paragraph.MarkRevision, RevisionOf(e));
                }
                else
                {
                    // The mark's own formatting change, among others, is kept only as markup.
                    Keep(extension, "pPr/rPr", e);
                }
            });
        }

        if (pPr.Element(Ns.W + "pPrChange") is { } change)
        {
            ParagraphFormat old = new();
            XElement? oldPPr = change.Element(Ns.W + "pPr");
            DocxProperties.ReadParagraph(oldPPr, old);
            ReadNumbering(oldPPr?.Element(Ns.W + "numPr"), old);

            // The old properties are the whole set before the change, its style with them.
            ParagraphStyle? oldStyle = oldPPr?.Element(Ns.W + "pStyle").Val() is { } oldStyleId ? document.Styles[oldStyleId] as ParagraphStyle : null;
            bool styleChanged = oldStyle != paragraph.Style;
            paragraph.FormatRevision = new FormatRevision(change.W("author") ?? "", DateOf(change), old)
            {
                StyleChanged = styleChanged,
                OldStyle = styleChanged ? oldStyle : null,
            };
        }

        if (pPr.Element(Ns.W + "sectPr") is { } sectPr)
        {
            pendingSectPr = sectPr;
        }
    }

    /// <summary>Keeps a property the model does not map, and tells of it when it is a tracked change.</summary>
    private void Keep(DocxExtension extension, string container, XElement element)
    {
        extension.AddUnknownProperty(container, element);
        NoteUnlisted(element);
    }

    private void NoteUnlisted(XElement element)
    {
        if (element.Name.Namespace == Ns.W && UnlistedChanges.What(element.Name.LocalName) is { } what)
        {
            Warn(ConversionWarningKind.TrackedChangesKept,
                $"A tracked change of {what} is not among the document's revisions: accepting all of those removes it when the document is saved as DOCX, rejecting them leaves it.");
        }
    }

    private void ReadNumbering(XElement? numPr, ParagraphFormat format)
    {
        if (numPr is null)
        {
            return;
        }

        if (DocxUnits.Int(numPr.Element(Ns.W + "ilvl").Val()) is int level)
        {
            format.ListLevel = Math.Clamp(level, 0, 8);
        }

        if (DocxUnits.Int(numPr.Element(Ns.W + "numId").Val()) is int numId)
        {
            format.List = numId == 0 ? List.None : listRedirects.GetValueOrDefault(numId) ?? document.Lists[numId] ?? List.None;
        }
    }

    private void ReadTable(XElement element, NodeCollection<Block> blocks)
    {
        Table table = TakeBefore(blocks.AddTrusted(new Table(document)));
        DocxExtension extension = DocxExtension.Of(table);
        extension.Original = element;
        extension.PartName = currentPart.Name;
        if (element.Element(Ns.W + "tblPr") is { } tblPr)
        {
            if (tblPr.Element(Ns.W + "tblStyle").Val() is { } styleId && document.Styles[styleId] is TableStyle style)
            {
                table.Style = style;
            }

            DocxProperties.ReadTable(tblPr, table.Format, e => Keep(extension, "tblPr", e));
        }

        if (element.Element(Ns.W + "tblGrid") is { } grid)
        {
            List<double> widths = [.. grid.Elements(Ns.W + "gridCol").Select(c => Math.Max(0, DocxUnits.Points(c.W("w")) ?? 0))];
            if (widths.Count > 0)
            {
                table.Grid = widths;
            }

            if (grid.Element(Ns.W + "tblGridChange") is { } gridChange)
            {
                Keep(extension, "tblGrid", gridChange);
            }
        }

        ReadRows(element, table, null);
        if (table.Rows.Count > 0 && pendingTableRaw.Count > 0)
        {
            DocxExtension.Of(table.Rows[^1]).After = [.. pendingTableRaw];
        }

        pendingTableRaw.Clear();
        if (table.Rows.Count == 0)
        {
            // A table without rows is not one Word opens; keep it as markup.
            table.Remove();
            AddBlockIsland(element, blocks);
        }
    }

    /// <param name="container">The element holding the rows.</param>
    /// <param name="table">The table.</param>
    /// <param name="controls">The content controls the rows are inside, outermost first; null for none.</param>
    private void ReadRows(XElement container, Table table, XElement[]? controls)
    {
        foreach (XElement element in container.Elements())
        {
            if (element.Name == Ns.W + "tr")
            {
                ReadRow(element, table, controls);
            }
            else if (element.Name == Ns.W + "sdt" || element.Name == Ns.W + "customXml")
            {
                ReadRows(element.Element(Ns.W + "sdtContent") ?? element, table, [.. controls ?? [], element]);
            }
            else if (MarkupCompatibility.IsAlternateContent(element))
            {
                ReadRows(new XElement("choice", MarkupCompatibility.Choose(element, Ns.Understood)), table, controls);
            }
            else if (element.Name.LocalName is "bookmarkStart" or "bookmarkEnd" or "commentRangeStart" or "commentRangeEnd" or "permStart" or "permEnd" && Hoist(element))
            {
                pendingTableRaw.Add(element);
            }
        }
    }

    /// <summary>
    /// Takes a mark that sits outside any paragraph into the next one; the element is annotated, so that the writer can tell
    /// whether the mark is still there.
    /// </summary>
    private bool Hoist(XElement element)
    {
        if (ReadMark(element) is not { } mark)
        {
            return false;
        }

        // An element read for several places (a header of two sections) is annotated once.
        if (element.Annotation<HoistedMark>() is null)
        {
            element.AddAnnotation(new HoistedMark());
        }

        data.HasHoistedMarks = true;
        DocxExtension extension = DocxExtension.Of(mark);
        extension.Original = element;
        extension.Hoisted = true;
        pendingMarks.Add(mark);
        return true;
    }

    private void ReadRow(XElement element, Table table, XElement[]? controls)
    {
        Row row = table.Rows.AddTrusted(new Row(document));
        DocxExtension extension = DocxExtension.Of(row, controls);
        extension.Original = element;
        extension.PartName = currentPart.Name;
        if (pendingTableRaw.Count > 0)
        {
            extension.Before = [.. pendingTableRaw];
            pendingTableRaw.Clear();
        }

        if (element.HasAttributes)
        {
            extension.Attributes = [.. element.Attributes()];
        }

        if (element.Element(Ns.W + "tblPrEx") is { } exceptions)
        {
            extension.AddUnknownProperty("tr", exceptions);
            if (exceptions.Element(Ns.W + "tblPrExChange") is { } exceptionChange)
            {
                NoteUnlisted(exceptionChange);
            }
        }

        if (element.Element(Ns.W + "trPr") is { } trPr)
        {
            DocxProperties.ReadRow(trPr, row.Format, e => Keep(extension, "trPr", e));
            foreach (XElement revision in trPr.Elements().Where(e => e.Name.Namespace == Ns.W && e.Name.LocalName is "ins" or "del"))
            {
                row.Revision = Within(row.Revision, RevisionOf(revision));
            }
        }

        ReadCells(element, row, null);

        // A span past a row's 63 cells is taken as far as the table's grid has columns for it, so that a few cells cannot
        // make a row of any width.
        int column = row.Format.GridBefore ?? 0;
        foreach (Cell cell in row.Cells)
        {
            int span = cell.Format.GridSpan ?? 1;
            if (span > WordProperties.MaxCells)
            {
                span = Math.Min(span, Math.Max(WordProperties.MaxCells, (table.Grid?.Count ?? 0) - column));
                cell.Format.GridSpan = span;
            }

            column = (int)Math.Min(int.MaxValue, (long)column + span);
        }

        if (row.Cells.Count > 0 && pendingTableRaw.Count > 0)
        {
            DocxExtension.Of(row.Cells[^1]).After = [.. pendingTableRaw];
        }

        pendingTableRaw.Clear();
    }

    private void ReadCells(XElement container, Row row, XElement[]? controls)
    {
        foreach (XElement element in container.Elements())
        {
            if (element.Name == Ns.W + "tc")
            {
                Cell cell = row.Cells.AddTrusted(new Cell(document));
                DocxExtension extension = DocxExtension.Of(cell, controls);
                extension.Original = element;
                extension.PartName = currentPart.Name;
                if (pendingTableRaw.Count > 0)
                {
                    extension.Before = [.. pendingTableRaw];
                    pendingTableRaw.Clear();
                }

                if (element.HasAttributes)
                {
                    extension.Attributes = [.. element.Attributes()];
                }

                if (element.Element(Ns.W + "tcPr") is { } tcPr)
                {
                    DocxProperties.ReadCell(tcPr, cell.Format, e => Keep(extension, "tcPr", e));
                }

                ReadBlocks(element, cell.Blocks);
                extension.Snapshot = cell.Blocks.ToArray<Node>();
            }
            else if (element.Name == Ns.W + "sdt" || element.Name == Ns.W + "customXml")
            {
                ReadCells(element.Element(Ns.W + "sdtContent") ?? element, row, [.. controls ?? [], element]);
            }
            else if (MarkupCompatibility.IsAlternateContent(element))
            {
                ReadCells(new XElement("choice", MarkupCompatibility.Choose(element, Ns.Understood)), row, controls);
            }
            else if (element.Name.LocalName is "bookmarkStart" or "bookmarkEnd" or "commentRangeStart" or "commentRangeEnd" or "permStart" or "permEnd" && Hoist(element))
            {
                pendingTableRaw.Add(element);
            }
        }
    }

    private void ReadBlockContentControl(XElement element, NodeCollection<Block> blocks)
    {
        ContentControl control = TakeBefore(blocks.AddTrusted(new ContentControl(document)));
        DocxExtension extension = DocxExtension.Of(control);
        extension.Original = element;
        extension.PartName = currentPart.Name;
        ReadContentControlProperties(element, control.Properties, extension);
        if (element.Element(Ns.W + "sdtContent") is { } content)
        {
            ReadBlocks(content, control.Blocks);
        }

        extension.Snapshot = ControlState.Of(control.Properties, control.Blocks);
    }

    private static void ReadContentControlProperties(XElement sdt, ContentControlProperties properties, DocxExtension extension)
    {
        if (sdt.Element(Ns.W + "sdtEndPr") is { } endProperties)
        {
            extension.AddUnknownProperty("sdtEndPr", endProperties);
        }

        XElement? sdtPr = sdt.Element(Ns.W + "sdtPr");
        if (sdtPr is null)
        {
            return;
        }

        foreach (XElement e in sdtPr.Elements())
        {
            switch (e.Name.LocalName)
            {
                case "alias" when e.Name.Namespace == Ns.W:
                    properties.Title = e.Val();
                    break;
                case "tag" when e.Name.Namespace == Ns.W:
                    properties.Tag = e.Val();
                    break;
                case "lock" when e.Name.Namespace == Ns.W:
                    properties.LockControl = e.Val() is "sdtLocked" or "sdtContentLocked";
                    properties.LockContents = e.Val() is "contentLocked" or "sdtContentLocked";
                    break;
                case "showingPlcHdr" when e.Name.Namespace == Ns.W:
                    properties.ShowingPlaceholder = DocxUnits.OnOff(e);
                    break;
                case "text" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.PlainText;
                    if (e.HasAttributes)
                    {
                        extension.AddUnknownProperty("sdtPr", e);
                    }

                    break;
                case "date" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.Date;
                    extension.AddUnknownProperty("sdtPr", e);
                    break;
                case "dropDownList" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.DropDownList;
                    properties.Items = ListItems(e);
                    extension.AddUnknownProperty("sdtPr", e);
                    break;
                case "comboBox" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.ComboBox;
                    properties.Items = ListItems(e);
                    extension.AddUnknownProperty("sdtPr", e);
                    break;
                case "picture" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.Picture;
                    break;
                case "group" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.Group;
                    break;
                case "docPartObj" or "docPartList" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.BuildingBlockGallery;
                    extension.AddUnknownProperty("sdtPr", e);
                    break;
                case "citation" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.Citation;
                    break;
                case "bibliography" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.Bibliography;
                    break;
                case "equation" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.Equation;
                    break;
                case "richText" when e.Name.Namespace == Ns.W:
                    properties.Kind = ContentControlKind.RichText;
                    break;
                case "checkbox" when e.Name.Namespace == Ns.W14:
                    properties.Kind = ContentControlKind.CheckBox;
                    properties.IsChecked = e.Element(Ns.W14 + "checked") is { } check && (string?)check.Attribute(Ns.W14 + "val") is "1" or "true";
                    extension.AddUnknownProperty("sdtPr", e);
                    break;
                case "repeatingSection" when e.Name.Namespace == Ns.W15:
                    properties.Kind = ContentControlKind.RepeatingSection;
                    if (e.HasElements || e.HasAttributes)
                    {
                        extension.AddUnknownProperty("sdtPr", e);
                    }

                    break;
                default:
                    extension.AddUnknownProperty("sdtPr", e);
                    break;
            }
        }
    }

    /// <summary>A drop-down list's or combo box's items: each <c>w:listItem</c>'s display text, else its value.</summary>
    internal static List<string> ListItems(XElement list)
    {
        return [.. list.Elements(Ns.W + "listItem").Select(i => (string?)i.Attribute(Ns.W + "displayText") ?? (string?)i.Attribute(Ns.W + "value") ?? string.Empty)];
    }

    /// <summary>What applies to the inlines read inside a wrapper: a tracked change, and whether a hyperlink holds them.</summary>
    private readonly record struct InlineState(Revision? Revision = null, bool InHyperlink = false);

    private void ReadInlines(XElement container, NodeCollection<Inline> inlines, InlineState state)
    {
        foreach (XElement element in container.Elements())
        {
            ReadInline(element, inlines, state);
        }
    }

    private void ReadInline(XElement element, NodeCollection<Inline> inlines, InlineState state)
    {
        if (MarkupCompatibility.IsAlternateContent(element))
        {
            foreach (XElement chosen in MarkupCompatibility.Choose(element, Ns.Understood))
            {
                ReadInline(chosen, inlines, state);
            }

            return;
        }

        if (element.Name.Namespace == Ns.M)
        {
            if (element.Name.LocalName is "oMath" or "oMathPara")
            {
                Add(inlines, new Island(document, IslandKind.Math, DocxExtension.Format, element.ToString(SaveOptions.DisableFormatting))
                {
                    // The equation's text is its UnicodeMath (UTN #28), as Word copies it as plain text.
                    Text = OfficeMath.UnicodeMath.Write(OfficeMath.Omml.Read(element)),
                }, state, element);
            }

            return;
        }

        if (element.Name.Namespace != Ns.W)
        {
            Add(inlines, new Island(document, IslandKind.Other, DocxExtension.Format, element.ToString(SaveOptions.DisableFormatting)), state, element);
            return;
        }

        switch (element.Name.LocalName)
        {
            case "r":
                ReadRun(element, inlines, state);
                break;
            case "hyperlink":
                ReadHyperlink(element, inlines, state);
                break;
            case "fldSimple":
                ReadSimpleField(element, inlines, state);
                break;
            case "sdt":
                {
                    InlineContentControl control = Add(inlines, new InlineContentControl(document), state, element);
                    ReadContentControlProperties(element, control.Properties, DocxExtension.Of(control));
                    if (element.Element(Ns.W + "sdtContent") is { } content)
                    {
                        ReadInlines(content, control.Inlines, state);
                        LiftRevision(control);
                    }

                    break;
                }

            case "ins" or "del" or "moveFrom" or "moveTo":
                ReadInlines(element, inlines, state with { Revision = Within(state.Revision, RevisionOf(element, moveFromName, moveToName)) });
                break;
            case "smartTag" or "customXml" or "dir" or "bdo":
                foreach (XElement child in element.Elements())
                {
                    if (child.Name.LocalName is not ("smartTagPr" or "customXmlPr"))
                    {
                        ReadInline(child, inlines, state);
                    }
                }

                break;
            case "bookmarkStart" or "bookmarkEnd" or "commentRangeStart" or "commentRangeEnd" or "permStart" or "permEnd":
                if (ReadMark(element) is { } mark)
                {
                    Add(inlines, mark, state, null);
                }

                break;
            case "pPr" or "tbl":
                break;
            case "proofErr" or "moveFromRangeStart" or "moveFromRangeEnd" or "moveToRangeStart" or "moveToRangeEnd"
                or "customXmlInsRangeStart" or "customXmlInsRangeEnd" or "customXmlDelRangeStart" or "customXmlDelRangeEnd"
                or "customXmlMoveFromRangeStart" or "customXmlMoveFromRangeEnd" or "customXmlMoveToRangeStart" or "customXmlMoveToRangeEnd":
                // A move range names the moves inside it, and the writer writes it again from that name. Other range markup
                // directly in the paragraph is kept with its place, for a paragraph written from the model.
                if (ReadMoveRange(element))
                {
                    break;
                }

                if (inlines == paragraphInlines && paragraphExtension is not null)
                {
                    (paragraphExtension.Children ??= []).Add((inlines.Count, element));
                }

                break;
            default:
                Add(inlines, new Island(document, IslandKind.Other, DocxExtension.Format, element.ToString(SaveOptions.DisableFormatting)), state, element);
                break;
        }
    }

    private T Add<T>(NodeCollection<Inline> inlines, T inline, InlineState state, XElement? original)
        where T : Inline
    {
        if (state.Revision is { } revision)
        {
            inline.Revision = revision;
        }

        if (original is not null)
        {
            DocxExtension extension = DocxExtension.Of(inline);
            extension.Original = original;
            extension.PartName = currentPart.Name;
            if (inline is Island)
            {
                extension.InRun = original.Parent?.Name == Ns.W + "r" || original.Parent?.Parent?.Parent?.Name == Ns.W + "r";
            }
        }

        if (inline is not Run && runProperties is not null)
        {
            DocxExtension.Of(inline).RunProperties = runProperties;
        }

        return inlines.AddTrusted(inline);
    }

    private void ReadHyperlink(XElement element, NodeCollection<Inline> inlines, InlineState state)
    {
        if (state.InHyperlink)
        {
            ReadInlines(element, inlines, state);
            return;
        }

        Hyperlink link = Add(inlines, new Hyperlink(document), state, element);
        if ((string?)element.Attribute(Ns.R + "id") is { } id && currentPart.GetRelationship(id) is { } relationship)
        {
            link.Address = relationship.Target;
        }

        link.Anchor = element.W("anchor");
        link.Tooltip = element.W("tooltip");
        link.Target = element.W("tgtFrame");
        ReadInlines(element, link.Inlines, state with { InHyperlink = true });
        LiftRevision(link);
    }

    /// <summary>
    /// A hyperlink or content control whose whole content is in one tracked change (<c>w:hyperlink</c> holding <c>w:del</c>,
    /// as Word and Egap write a deleted hyperlink, since a tracked change holds runs only) gets that change itself, so
    /// accepting or rejecting it removes the hyperlink, not only its text.
    /// </summary>
    private static void LiftRevision(CompositeInline composite)
    {
        if (composite.Revision is not null || composite.Inlines.Count == 0 || composite.Inlines[0].Revision is not { } revision)
        {
            return;
        }

        foreach (Inline inline in composite.Inlines)
        {
            if (!ReferenceEquals(inline.Revision, revision))
            {
                return;
            }
        }

        composite.Revision = revision;
        foreach (Inline inline in composite.Inlines)
        {
            inline.Revision = null;
        }
    }

    private void ReadSimpleField(XElement element, NodeCollection<Inline> inlines, InlineState state)
    {
        FieldStart start = Add(inlines, new FieldStart(document), state, element);
        WordProperties.Set(start, WordFieldProperty.Locked, element.W("fldLock") is "1" or "true" or "on" ? 1 : 0);
        WordProperties.Set(start, WordFieldProperty.Dirty, element.W("dirty") is "1" or "true" or "on" ? 1 : 0);
        Add(inlines, new Run(document, element.W("instr") ?? ""), state, null);
        Add(inlines, new FieldSeparator(document), state, null);
        ReadInlines(element, inlines, state);
        Add(inlines, new FieldEnd(document), state, null);
    }

    private Inline? ReadMark(XElement element)
    {
        string? id = element.W("id");
        switch (element.Name.LocalName)
        {
            case "bookmarkStart":
                if (element.W("name") is not { Length: > 0 } name || id is null)
                {
                    return null;
                }

                bookmarkNames[id] = name;
                BookmarkStart start = new(document, name);
                DocxExtension.Of(start).Original = element;
                return start;
            case "bookmarkEnd":
                if (id is null || !bookmarkNames.TryGetValue(id, out string? endName))
                {
                    return null;
                }

                BookmarkEnd end = new(document, endName);
                DocxExtension.Of(end).Original = element;
                return end;
            case "commentRangeStart":
                return DocxUnits.Int(id) is int startId ? new CommentRangeStart(document, startId) : null;
            case "commentRangeEnd":
                return DocxUnits.Int(id) is int endId ? new CommentRangeEnd(document, endId) : null;
            case "permStart":
                return DocxProtection.ReadStart(document, element);
            case "permEnd":
                return DocxUnits.Int(id) is int permId ? new EditableRangeEnd(document, permId) : null;
            default:
                return null;
        }
    }

    private void ReadRun(XElement element, NodeCollection<Inline> inlines, InlineState state)
    {
        XElement? rPr = element.Element(Ns.W + "rPr");
        XElement? outerRunProperties = runProperties;
        runProperties = rPr;
        try
        {
            ReadRunContent(element, rPr, inlines, state);
        }
        finally
        {
            runProperties = outerRunProperties;
        }
    }

    private void ReadRunContent(XElement element, XElement? rPr, NodeCollection<Inline> inlines, InlineState state)
    {
        StringBuilder text = new();
        bool customMarkNext = false;
        Footnote? customMarkNote = null;

        foreach (XElement child in element.Elements())
        {
            ReadRunChild(child);
        }

        Flush();

        void ReadRunChild(XElement child)
        {
            if (MarkupCompatibility.IsAlternateContent(child))
            {
                int before = inlines.Count;
                Flush();
                foreach (XElement chosen in MarkupCompatibility.Choose(child, Ns.Understood))
                {
                    ReadRunChild(chosen);
                }

                Flush();
                if (inlines.Count == before + 1)
                {
                    DocxExtension.Of(inlines[before]).Original = child;
                }

                return;
            }

            if (child.Name.Namespace != Ns.W)
            {
                Flush();
                Add(inlines, new Island(document, IslandKind.Other, DocxExtension.Format, child.ToString(SaveOptions.DisableFormatting)), state, child);
                return;
            }

            switch (child.Name.LocalName)
            {
                case "rPr" or "lastRenderedPageBreak" or "footnoteRef" or "endnoteRef" or "annotationRef" or "separator" or "continuationSeparator"
                    or "dayShort" or "dayLong" or "monthShort" or "monthLong" or "yearShort" or "yearLong":
                    break;
                case "t" or "delText" or "instrText" or "delInstrText":
                    if (customMarkNext && customMarkNote is not null)
                    {
                        customMarkNote.CustomMark = child.Value;
                        customMarkNext = false;
                    }
                    else
                    {
                        text.Append(child.Value);
                    }

                    break;
                case "noBreakHyphen":
                    text.Append('\u2011');
                    break;
                case "softHyphen":
                    text.Append('\u00AD');
                    break;
                case "tab" or "ptab":
                    Flush();
                    Add(inlines, new Tab(document), state, child.Name.LocalName == "ptab" ? child : null).Formatting = TabFormatting();
                    break;
                case "cr":
                    Flush();
                    Add(inlines, new Break(document), state, null);
                    break;
                case "br":
                    Flush();
                    Add(inlines, new Break(document, child.W("type") switch
                    {
                        "page" => BreakKind.Page,
                        "column" => BreakKind.Column,
                        _ => BreakKind.Line,
                    }), state, child.Attribute(Ns.W + "clear") is null ? null : child);
                    break;
                case "sym" when customMarkNext && customMarkNote is not null:
                    customMarkNote.CustomMark = SymbolText(child) ?? "";
                    customMarkNext = false;
                    break;
                case "sym":
                    Flush();
                    ReadSymbol(child);
                    break;
                case "fldChar":
                    Flush();
                    ReadFieldChar(child);
                    break;
                case "pgNum":
                    Flush();
                    Add(inlines, new FieldStart(document), state, child);
                    Add(inlines, new Run(document, " PAGE "), state, null);
                    Add(inlines, new FieldSeparator(document), state, null);
                    Add(inlines, new FieldEnd(document), state, null);
                    break;
                case "footnoteReference" or "endnoteReference":
                    Flush();
                    customMarkNote = ReadNoteReference(child, inlines, state);
                    customMarkNext = customMarkNote is not null && child.W("customMarkFollows") is "1" or "true" or "on";
                    break;
                case "commentReference":
                    Flush();
                    ReadCommentReference(child, inlines, state);
                    break;
                case "drawing":
                    Flush();
                    ReadDrawing(child, inlines, state);
                    break;
                case "pict":
                    Flush();
                    ReadVml(child, inlines, state, IslandKind.Vml);
                    break;
                case "object":
                    Flush();
                    ReadVml(child, inlines, state, IslandKind.OleObject);
                    break;
                case "contentPart":
                    Flush();
                    Add(inlines, new Island(document, IslandKind.Ink, DocxExtension.Format, child.ToString(SaveOptions.DisableFormatting)), state, child);
                    break;
                case "ruby" when child.Element(Ns.W + "rubyBase") is { } rubyBase:
                    Flush();
                    ReadRuby(child, rubyBase, inlines, state);
                    break;
                default:
                    Flush();
                    Add(inlines, new Island(document, IslandKind.Other, DocxExtension.Format, child.ToString(SaveOptions.DisableFormatting)), state, child);
                    break;
            }
        }

        void Flush()
        {
            if (text.Length == 0)
            {
                return;
            }

            NewRun(text.ToString());
            text.Clear();
        }

        Run TabFormatting()
        {
            Run formatting = new(document);
            if (rPr is not null)
            {
                if (rPr.Element(Ns.W + "rStyle").Val() is { } styleId && document.Styles[styleId] is CharacterStyle style)
                {
                    formatting.Style = style;
                }

                DocxProperties.ReadRun(rPr, formatting.Format);
            }

            return formatting;
        }

        Run NewRun(string value)
        {
            Run run = new(document, value);
            DocxExtension extension = DocxExtension.Of(run);
            if (element.HasAttributes)
            {
                extension.Attributes = [.. element.Attributes()];
            }

            if (rPr is not null)
            {
                if (rPr.Element(Ns.W + "rStyle").Val() is { } styleId && document.Styles[styleId] is CharacterStyle style)
                {
                    run.Style = style;
                }

                DocxProperties.ReadRun(rPr, run.Format, e =>
                {
                    if (e.Name == Ns.W + "rPrChange")
                    {
                        RunFormat old = new();
                        XElement? oldRPr = e.Element(Ns.W + "rPr");
                        DocxProperties.ReadRun(oldRPr, old);
                        CharacterStyle? oldStyle = oldRPr?.Element(Ns.W + "rStyle").Val() is { } oldStyleId ? document.Styles[oldStyleId] as CharacterStyle : null;
                        bool styleChanged = oldStyle != run.Style;
                        run.FormatRevision = new FormatRevision(e.W("author") ?? "", DateOf(e), old)
                        {
                            StyleChanged = styleChanged,
                            OldStyle = styleChanged ? oldStyle : null,
                        };
                    }
                    else
                    {
                        extension.AddUnknownProperty("rPr", e);
                    }
                });
            }

            return Add(inlines, run, state, null);
        }

        void ReadSymbol(XElement child)
        {
            if (SymbolText(child) is not { } symbol)
            {
                return;
            }

            Run run = NewRun(symbol);
            if (child.W("font") is { } font)
            {
                run.Format.FontAscii = font;
                run.Format.FontHighAnsi = font;
            }

            DocxExtension.Of(run).Original = child;
        }

        void ReadFieldChar(XElement child)
        {
            switch (child.W("fldCharType"))
            {
                case "begin":
                    FieldStart start = Add(inlines, new FieldStart(document), state, child);
                    WordProperties.Set(start, WordFieldProperty.Locked, child.W("fldLock") is "1" or "true" or "on" ? 1 : 0);
                    WordProperties.Set(start, WordFieldProperty.Dirty, child.W("dirty") is "1" or "true" or "on" ? 1 : 0);
                    break;
                case "separate":
                    Add(inlines, new FieldSeparator(document), state, null);
                    break;
                case "end":
                    Add(inlines, new FieldEnd(document), state, null);
                    break;
            }
        }
    }

    /// <summary>
    /// A phonetic guide (17.3.3.25): its base's runs in a <see cref="Ruby"/>, the guide text's runs as its text and the format
    /// of their first (less the size, which <c>w:hps</c> holds), and <c>w:rubyPr</c>'s settings.
    /// </summary>
    private void ReadRuby(XElement element, XElement rubyBase, NodeCollection<Inline> inlines, InlineState state)
    {
        if (inRuby)
        {
            // A ruby cannot hold a ruby: the inner one's base joins the outer one's.
            ReadInlines(rubyBase, inlines, state);
            return;
        }

        XElement? rt = element.Element(Ns.W + "rt");
        Ruby ruby = Add(inlines, new Ruby(document, string.Concat(rt?.Descendants(Ns.W + "t").Select(t => t.Value) ?? [])), state, element);
        if (element.Element(Ns.W + "rubyPr") is { } properties)
        {
            ruby.Alignment = properties.Element(Ns.W + "rubyAlign").Val() switch
            {
                "distributeLetter" => RubyAlignment.DistributeLetter,
                "distributeSpace" => RubyAlignment.DistributeSpace,
                "left" => RubyAlignment.Left,
                "right" => RubyAlignment.Right,
                "rightVertical" => RubyAlignment.RightVertical,
                _ => RubyAlignment.Center,
            };
            ruby.FontSize = DocxUnits.Points(properties.Element(Ns.W + "hps").Val(), DocxUnits.HalfPoint) is double size && size > 0 ? size : null;
            ruby.Raise = DocxUnits.Points(properties.Element(Ns.W + "hpsRaise").Val(), DocxUnits.HalfPoint);
            ruby.BaseFontSize = DocxUnits.Points(properties.Element(Ns.W + "hpsBaseText").Val(), DocxUnits.HalfPoint) is double baseSize && baseSize > 0 ? baseSize : null;
            ruby.Language = properties.Element(Ns.W + "lid").Val();
        }

        if (rt?.Element(Ns.W + "r")?.Element(Ns.W + "rPr") is { } rPr)
        {
            DocxProperties.ReadRun(rPr, ruby.TextFormat);
            ruby.TextFormat.Size = null;
            ruby.TextFormat.SizeComplexScript = null;
        }

        XElement? outer = runProperties;
        runProperties = null;
        inRuby = true;
        try
        {
            ReadInlines(rubyBase, ruby.Inlines, state);
        }
        finally
        {
            inRuby = false;
            runProperties = outer;
        }

        LiftRevision(ruby);
    }

    /// <summary>The character a w:sym stands for, or null when its code is not one.</summary>
    internal static string? SymbolText(XElement sym)
    {
        return sym.W("char") is { } hex && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code) && code is > 0 and <= 0xFFFF
            && !char.IsSurrogate((char)code) ? ((char)code).ToString() : null;
    }

    private Footnote? ReadNoteReference(XElement reference, NodeCollection<Inline> inlines, InlineState state)
    {
        bool endnote = reference.Name.LocalName == "endnoteReference";
        if (noteDepth > 0 || commentDepth > 0 || headerDepth > 0
            || reference.W("id") is not { } id
            || !(endnote ? endnotes : footnotes).TryGetValue(id, out XElement? content))
        {
            return null;
        }

        if (!(endnote ? usedEndnotes : usedFootnotes).Add(id))
        {
            if (!noteSizes.TryGetValue(content, out long size))
            {
                noteSizes[content] = size = content.DescendantNodesAndSelf().Count() * 64L;
            }

            ReadAgain(size);
        }
        Footnote note = Add(inlines, new Footnote(document, endnote ? NoteKind.Endnote : NoteKind.Footnote), state, reference);
        DocxExtension.Of(note.Story).Original = content;
        noteDepth++;
        try
        {
            ReadStory(content, note.Story.Blocks, endnote ? "endnotes" : "footnotes");
        }
        finally
        {
            noteDepth--;
        }

        return note;
    }

    private void ReadCommentReference(XElement reference, NodeCollection<Inline> inlines, InlineState state)
    {
        if (commentDepth > 0 || DocxUnits.Int(reference.W("id")) is not int id || !comments.TryGetValue(id, out XElement? content) || !usedComments.Add(id))
        {
            return;
        }

        Comment comment = Add(inlines, new Comment(document, content.W("author") ?? "", DateOf(content)), state, reference);
        comment.SetIdsSilently(id, null);
        document.ReserveCommentId(id);
        comment.Initials = content.W("initials");
        DocxExtension.Of(comment.Story).Original = content;
        commentDepth++;
        try
        {
            ReadStory(content, comment.Story.Blocks, "comments");
        }
        finally
        {
            commentDepth--;
        }

        readComments.Add(comment);
    }

    /// <summary>Reads a note's or comment's blocks from its part, with relationships resolved against that part.</summary>
    private void ReadStory(XElement content, NodeCollection<Block> blocks, string partKind)
    {
        OpcPart previous = currentPart;
        if (content.Document?.Annotation<OpcPart>() is { } part)
        {
            currentPart = part;
        }

        List<Inline> outerMarks = [.. pendingMarks];
        pendingMarks.Clear();
        Paragraph? outerLast = lastParagraph;
        lastParagraph = null;
        XElement? outerRunProperties = runProperties;
        runProperties = null;
        try
        {
            ReadBlocks(content, blocks);
            FlushMarksToLast();
        }
        finally
        {
            pendingMarks.Clear();
            pendingMarks.AddRange(outerMarks);
            lastParagraph = outerLast;
            currentPart = previous;
            runProperties = outerRunProperties;
        }

        _ = partKind;
    }

    /// <summary>Marks left over at the end of a story go at the end of its last paragraph.</summary>
    private void FlushMarksToLast()
    {
        if (pendingMarks.Count == 0)
        {
            return;
        }

        if (lastParagraph is not null)
        {
            foreach (Inline mark in pendingMarks)
            {
                lastParagraph.Inlines.AddTrusted(mark);
                if (DocxExtension.Of(mark).Original?.Annotation<HoistedMark>() is { } hoisted)
                {
                    // A paragraph read from an imported part has no element of this document: it is told by one made for it.
                    DocxExtension taker = DocxExtension.Of(lastParagraph);
                    hoisted.Home = taker.Original ?? (XElement)(taker.Snapshot ??= new XElement("home"));
                }
            }
        }

        pendingMarks.Clear();
    }

    private void FinishComments()
    {
        foreach ((int id, XElement comment) in comments)
        {
            document.ReserveCommentId(id);
            if (!usedComments.Contains(id))
            {
                data.Unreferenced.Add(comment);
            }
        }

        data.Unreferenced.AddRange(footnotes.Where(n => !usedFootnotes.Contains(n.Key)).Select(n => n.Value));
        data.Unreferenced.AddRange(endnotes.Where(n => !usedEndnotes.Contains(n.Key)).Select(n => n.Value));

        if (commentsExtended.Count == 0)
        {
            return;
        }

        // commentsExtended names comments by the paraId of their last paragraph; replies name their parent the same way.
        Dictionary<string, Comment> byParaId = new(StringComparer.Ordinal);
        foreach (Comment comment in readComments)
        {
            if (DocxExtension.Of(comment.Story).Original is { } content
                && content.Elements(Ns.W + "p").LastOrDefault()?.Attribute(Ns.W14 + "paraId")?.Value is { } paraId)
            {
                byParaId.TryAdd(paraId, comment);
            }
        }

        // Replies may not go round in a circle: each comment's link leads towards the comment that starts its thread.
        Dictionary<Comment, Comment> threads = [];
        Comment Start(Comment comment)
        {
            while (threads.TryGetValue(comment, out Comment? up))
            {
                if (threads.TryGetValue(up, out Comment? higher))
                {
                    threads[comment] = higher;
                }

                comment = up;
            }

            return comment;
        }

        foreach ((string paraId, Comment comment) in byParaId)
        {
            if (!commentsExtended.TryGetValue(paraId, out (string? ParentParaId, bool Done) extended))
            {
                continue;
            }

            comment.Done = extended.Done;
            if (extended.ParentParaId is { } parentParaId && byParaId.TryGetValue(parentParaId, out Comment? parent) && Start(parent) != comment)
            {
                comment.SetIdsSilently(comment.Id, parent.Id);
                threads[comment] = parent;
            }
        }
    }

    /// <summary>Records each node's version as loading ends, so the writer can tell what was edited.</summary>
    private void Stamp()
    {
        data.FormattingVersion = document.FormattingVersion;
        foreach (Node node in document.Descendants())
        {
            if (node.Extensions.Get<DocxExtension>(DocxExtension.Format) is not { } extension)
            {
                continue;
            }

            extension.Source = data;
            extension.Version = node switch
            {
                Paragraph paragraph => paragraph.Version,
                Story story => story.Version,
                Table table => table.Stamp,
                _ => document.Version,
            };
        }
    }

    /// <summary>
    /// The change on content with <paramref name="inner"/> inside <paramref name="outer"/>: a deletion of inserted content is
    /// the deletion, holding the insertion.
    /// </summary>
    private static Revision Within(Revision? outer, Revision inner)
    {
        return outer switch
        {
            null => inner,
            _ when inner.Removes && !outer.Removes => inner with { Insertion = outer },
            _ when !inner.Removes && outer.Removes => outer with { Insertion = inner },
            { Insertion: { } insertion } when inner.Removes => inner with { Insertion = insertion },
            _ => inner,
        };
    }

    /// <summary>
    /// The revision <paramref name="element"/> (w:ins, w:del, w:moveFrom or w:moveTo) holds; a move takes the name of the move
    /// range it is in. Static, so the property readers' callbacks that call it capture nothing more.
    /// </summary>
    private static Revision RevisionOf(XElement element, string? moveFromName = null, string? moveToName = null)
    {
        RevisionKind kind = element.Name.LocalName switch
        {
            "del" => RevisionKind.Deletion,
            "moveFrom" => RevisionKind.MoveFrom,
            "moveTo" => RevisionKind.MoveTo,
            _ => RevisionKind.Insertion,
        };
        return new Revision(kind, element.W("author") ?? "", DateOf(element))
        {
            MoveName = kind switch
            {
                RevisionKind.MoveFrom => moveFromName,
                RevisionKind.MoveTo => moveToName,
                _ => null,
            },
        };
    }

    /// <summary>
    /// Names the move of a paragraph's mark, which is read before the paragraph's runs: the name of the range that started
    /// in the paragraph, else of the one open where it starts (<paramref name="names"/>). Out of line, so reading a
    /// paragraph stays as small as it was.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void NameMarkMove(Paragraph paragraph, (string? From, string? To) names)
    {
        if (paragraph.MarkRevision is { } mark && (mark.Kind == RevisionKind.MoveFrom ? names.From : names.To) is { } name)
        {
            paragraph.MarkRevision = mark with { MoveName = name };
        }
    }

    /// <summary>
    /// Opens or closes a move range, when <paramref name="element"/> is one: the moves read inside it take its name. Returns
    /// whether it was one.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private bool ReadMoveRange(XElement element)
    {
        if (element.Name.LocalName is not ("moveFromRangeStart" or "moveFromRangeEnd" or "moveToRangeStart" or "moveToRangeEnd"))
        {
            return false;
        }

        string id = element.W("id") ?? "";
        bool from = element.Name.LocalName.StartsWith("moveFrom", StringComparison.Ordinal);
        if (element.Name.LocalName.EndsWith("Start", StringComparison.Ordinal))
        {
            string? name = element.W("name");
            (moveRangeIds ??= new(StringComparer.Ordinal))[id] = name ?? "";
            moveRangeStarts++;
            if (from)
            {
                moveFromName = lastMoveFromName = name;
            }
            else
            {
                moveToName = lastMoveToName = name;
            }
        }
        else if (moveRangeIds?.Remove(id, out string? name) == true)
        {
            if (from && moveFromName == name)
            {
                moveFromName = null;
            }
            else if (!from && moveToName == name)
            {
                moveToName = null;
            }
        }

        return true;
    }

    internal static DateTimeOffset? DateOf(XElement element)
    {
        return element.W("date") is { } date && DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset value) ? value : null;
    }
}
