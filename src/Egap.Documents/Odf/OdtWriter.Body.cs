using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Documents.Odf;

/// <summary>
/// The body (ODF 1.3 Part 3, 3.4 and 5 to 8): sections as master pages, paragraphs and headings, lists, tables, text
/// sections for columns, and tables of contents; page layouts and master pages for the sections' page setup, headers and
/// footers.
/// </summary>
internal sealed partial class OdtWriter
{
    private readonly List<XElement> masterPages = [];
    private readonly List<string> sectionMasters = [];
    private readonly HashSet<List> listsSeen = [];
    private readonly Dictionary<ListDefinition, string> lastListElement = [];
    private readonly HashSet<(List, int)> levelsStarted = [];
    private int listElementCount;
    private int sectionCount;
    private int tocCount;

    // Sections whose columns are written around their text, not on their master page: a continuous section after them on the
    // same page has columns of its own.
    private readonly HashSet<int> columnsInBody = [];

    /// <summary>The master page the next paragraph or table of the body starts, and the page number it restarts at.</summary>
    private (string Master, int? PageNumber)? pendingMaster;

    /// <summary>Where blocks go: the element, and the lists open in it (outermost first).</summary>
    private sealed class BlockTarget(XElement container, bool main)
    {
        public XElement Container { get; } = container;

        public bool Main { get; } = main;

        public List<XElement> Lists { get; } = [];

        public List? List { get; set; }
    }

    // ---- Master pages ----

    private void WriteMasterPages()
    {
        scope = masterStyles;
        Dictionary<HeaderFooterKind, HeaderFooter> current = [];
        Dictionary<HeaderFooter, int> ids = [];
        string? previousKey = null;
        int count = 0;
        allowChanges = false;
        for (int i = 0; i < document.Sections.Count; i++)
        {
            Section section = document.Sections[i];
            bool continuous = i > 0 && section.PageSetup.SectionStart == SectionStart.Continuous;

            // Word's sections take the headers and footers of the section before them unless they have their own.
            foreach (HeaderFooter story in section.HeadersFooters)
            {
                current[story.Kind] = story;
            }

            WarnPageSetup(section, continuous);
            if (continuous)
            {
                // A section that does not start a page has the page of the section before it; its columns are a text section's.
                sectionMasters.Add(sectionMasters[^1]);
                continue;
            }

            bool first = section.PageSetup.DifferentFirstPage == true;
            bool split = Columns(section.PageSetup) is not null && i + 1 < document.Sections.Count
                && document.Sections[i + 1].PageSetup.SectionStart == SectionStart.Continuous;
            if (split)
            {
                columnsInBody.Add(i);
            }

            string key = string.Join(',', current.OrderBy(c => c.Key).Select(c => c.Key + ":" + Id(c.Value))) + "|" + first + "|" + split + "|" + PageKey(section.PageSetup);
            if (key == previousKey)
            {
                sectionMasters.Add(sectionMasters[^1]);
                continue;
            }

            previousKey = key;
            string name = count++ == 0 ? "Standard" : "Section" + Int(count);
            sectionMasters.Add(WriteMaster(name, section.PageSetup, current, first, columns: !split));
        }

        if (document.Sections.Count > 0 && document.Sections.Any(s => s.MarginBoxes.Count > 0))
        {
            warnings.Add(ConversionWarningKind.PageLayoutDropped, "OpenDocument has no margin boxes; they were left out.");
        }

        if (document.Variables.Count > 0)
        {
            warnings.Add(ConversionWarningKind.FieldsFlattened, "OpenDocument has no document variables; they were left out, and DOCVARIABLE fields keep their results.");
        }

        allowChanges = true;
        scope = contentStyles;

        int Id(HeaderFooter story)
        {
            if (!ids.TryGetValue(story, out int id))
            {
                id = ids.Count;
                ids[story] = id;
            }

            return id;
        }
    }

    /// <summary>What a section's page setup says that a page style cannot.</summary>
    private void WarnPageSetup(Section section, bool continuous)
    {
        if (continuous && section.HeadersFooters.Count > 0)
        {
            warnings.Add(ConversionWarningKind.PageLayoutDropped,
                "The headers and footers of a continuous section apply from the next section that starts a page: OpenDocument changes page styles between pages only.");
        }

        if (section.PageSetup.SectionStart is SectionStart.OddPage or SectionStart.EvenPage)
        {
            warnings.Add(ConversionWarningKind.PageLayoutDropped, "OpenDocument has no odd or even page starts; they were written as new pages.");
        }

        if (section.PageSetup.VerticalAlignment is not (null or VerticalAlignment.Top))
        {
            warnings.Add(ConversionWarningKind.PageLayoutDropped, "OpenDocument has no vertical alignment of a page; the text starts at the top.");
        }
    }

    private static string PageKey(PageSetup p)
    {
        return string.Join(',', p.PageWidth, p.PageHeight, p.Orientation, p.MarginTop, p.MarginBottom, p.MarginLeft, p.MarginRight, p.HeaderDistance,
            p.FooterDistance, p.Gutter, p.PageNumberStyle, p.ColumnCount, p.ColumnSpacing, p.ColumnSeparator, p.Bidi,
            p.Columns is null ? "" : string.Join(';', p.Columns));
    }

    /// <summary>Writes a master page (and for ODF 1.2 a first-page master before it), and returns the master the section starts with.</summary>
    private string WriteMaster(string name, PageSetup setup, Dictionary<HeaderFooterKind, HeaderFooter> stories, bool firstPage, bool columns)
    {
        HeaderFooter? header = stories.GetValueOrDefault(HeaderFooterKind.HeaderPrimary);
        HeaderFooter? footer = stories.GetValueOrDefault(HeaderFooterKind.FooterPrimary);
        bool even = document.Settings.EvenAndOddHeaders;
        bool firstHere = firstPage && Odf13;
        HeaderFooter? headerEven = even ? stories.GetValueOrDefault(HeaderFooterKind.HeaderEven) : null;
        HeaderFooter? footerEven = even ? stories.GetValueOrDefault(HeaderFooterKind.FooterEven) : null;
        HeaderFooter? headerFirst = firstHere ? stories.GetValueOrDefault(HeaderFooterKind.HeaderFirst) : null;
        HeaderFooter? footerFirst = firstHere ? stories.GetValueOrDefault(HeaderFooterKind.FooterFirst) : null;

        // An area is on for any of its stories: a first-page header needs it as much as the others do.
        string layout = PageLayout(setup, header is not null || headerEven is not null || headerFirst is not null,
            footer is not null || footerEven is not null || footerFirst is not null, columns);
        XElement master = new(StyleNs + "master-page", new XAttribute(StyleNs + "name", name), new XAttribute(StyleNs + "page-layout-name", layout));
        AddHeaderFooter(master, "header", header, headerEven, headerFirst, firstHere);
        AddHeaderFooter(master, "footer", footer, footerEven, footerFirst, firstHere);
        if (!firstPage || firstHere)
        {
            masterPages.Add(master);
            return name;
        }

        // ODF 1.2 has no first-page headers: a master page of its own for the first page, followed by the section's.
        HeaderFooter? firstHeader = stories.GetValueOrDefault(HeaderFooterKind.HeaderFirst);
        HeaderFooter? firstFooter = stories.GetValueOrDefault(HeaderFooterKind.FooterFirst);
        string firstName = "First_20_" + name;
        XElement first = new(StyleNs + "master-page", new XAttribute(StyleNs + "name", firstName),
            new XAttribute(StyleNs + "display-name", "First " + name), new XAttribute(StyleNs + "page-layout-name", PageLayout(setup, firstHeader is not null, firstFooter is not null, columns)),
            new XAttribute(StyleNs + "next-style-name", name));
        AddHeaderFooter(first, "header", firstHeader, null, null, false);
        AddHeaderFooter(first, "footer", firstFooter, null, null, false);
        masterPages.Add(first);
        masterPages.Add(master);
        return firstName;
    }

    private void AddHeaderFooter(XElement master, string what, HeaderFooter? main, HeaderFooter? even, HeaderFooter? first, bool firstPage)
    {
        if (main is null && even is null && first is null)
        {
            return;
        }

        XElement element = new(StyleNs + what);
        WriteStory(main?.Blocks, element);
        master.Add(element);
        if (document.Settings.EvenAndOddHeaders)
        {
            XElement left = new(StyleNs + what + "-left");
            WriteStory(even?.Blocks, left);
            master.Add(left);
        }

        if (firstPage)
        {
            XElement firstElement = new(StyleNs + what + "-first");
            WriteStory(first?.Blocks, firstElement);
            master.Add(firstElement);
        }
    }

    /// <summary>
    /// A page layout (ODF 1.3 Part 3, 16.5): size, margins, columns and the header and footer areas. ODF's page margins hold
    /// the header and footer, Word's are where the body starts: the page margin is the header's distance, and the header's
    /// height reaches to Word's margin.
    /// </summary>
    private string PageLayout(PageSetup setup, bool header, bool footer, bool withColumns)
    {
        // Word's negative top and bottom margins are kept clear of a header or footer that grows; the size is the same.
        double top = Math.Abs(setup.MarginTop ?? 72);
        double bottom = Math.Abs(setup.MarginBottom ?? 72);
        double headerDistance = Math.Clamp(setup.HeaderDistance ?? 36, 0, top);
        double footerDistance = Math.Clamp(setup.FooterDistance ?? 36, 0, bottom);
        double gutterAtTop = document.Settings.GutterAtTop ? setup.Gutter ?? 0 : 0;
        XElement props = new(StyleNs + "page-layout-properties",
            new XAttribute(FoNs + "page-width", Pt(setup.PageWidth ?? 612)),
            new XAttribute(FoNs + "page-height", Pt(setup.PageHeight ?? 792)),
            new XAttribute(StyleNs + "print-orientation", setup.Orientation == PageOrientation.Landscape ? "landscape" : "portrait"),
            new XAttribute(FoNs + "margin-top", Pt((header ? headerDistance : top) + gutterAtTop)),
            new XAttribute(FoNs + "margin-bottom", Pt(footer ? footerDistance : bottom)),
            new XAttribute(FoNs + "margin-left", Pt((setup.MarginLeft ?? 72) + (document.Settings.GutterAtTop ? 0 : setup.Gutter ?? 0))),
            new XAttribute(FoNs + "margin-right", Pt(setup.MarginRight ?? 72)));
        if (setup.PageNumberStyle is { } numbers)
        {
            props.Add(new XAttribute(StyleNs + "num-format", NumFormat(numbers) is { Length: > 0 } format ? format : "1"));
        }

        props.Add(new XAttribute(StyleNs + "writing-mode", setup.Bidi == true ? "rl-tb" : "lr-tb"));
        if (document.PageColor is { } pageColor && Color(pageColor) is { } background)
        {
            props.Add(new XAttribute(FoNs + "background-color", background));
        }

        if (withColumns && Columns(setup) is { } columns)
        {
            props.Add(columns);
        }

        XElement layout = new(StyleNs + "page-layout", new XAttribute(StyleNs + "name", ""), props);
        if (document.Settings.MirrorMargins)
        {
            layout.Add(new XAttribute(StyleNs + "page-usage", "mirrored"));
        }

        if (header)
        {
            layout.Add(new XElement(StyleNs + "header-style", HeaderFooterProperties(top - headerDistance, "margin-bottom")));
        }

        if (footer)
        {
            layout.Add(new XElement(StyleNs + "footer-style", HeaderFooterProperties(bottom - footerDistance, "margin-top")));
        }

        return scope.Add(layout, "page-layout");
    }

    private static XElement HeaderFooterProperties(double height, string spacing)
    {
        height = Math.Max(0, height);
        return new XElement(StyleNs + "header-footer-properties",
            new XAttribute(FoNs + "min-height", Pt(height)),
            new XAttribute(FoNs + spacing, Pt(Math.Min(height / 2, 14.4))),
            new XAttribute(FoNs + "margin-left", "0pt"),
            new XAttribute(FoNs + "margin-right", "0pt"),
            new XAttribute(StyleNs + "dynamic-spacing", "false"));
    }

    /// <summary><c>style:columns</c> (ODF 1.3 Part 3, 17.12) for more than one column, or null.</summary>
    private static XElement? Columns(PageSetup setup)
    {
        int count = setup.Columns is { Count: > 1 } list && setup.EqualColumnWidths == false ? list.Count : setup.ColumnCount ?? 1;
        if (count <= 1)
        {
            return null;
        }

        XElement columns = new(StyleNs + "columns", new XAttribute(FoNs + "column-count", Int(count)), new XAttribute(FoNs + "column-gap", Pt(setup.ColumnSpacing ?? 36)));
        if (setup.ColumnSeparator == true)
        {
            columns.Add(new XElement(StyleNs + "column-sep", new XAttribute(StyleNs + "width", "0.5pt"), new XAttribute(StyleNs + "color", "#000000"),
                new XAttribute(StyleNs + "height", "100%")));
        }

        if (setup.Columns is { Count: > 1 } widths && setup.EqualColumnWidths == false)
        {
            for (int i = 0; i < widths.Count; i++)
            {
                double start = i > 0 ? widths[i - 1].SpaceAfter / 2 : 0;
                double end = i < widths.Count - 1 ? widths[i].SpaceAfter / 2 : 0;
                columns.Add(new XElement(StyleNs + "column", new XAttribute(StyleNs + "rel-width", Int((long)Math.Round((widths[i].Width + start + end) * 20)) + "*"),
                    new XAttribute(FoNs + "start-indent", Pt(start)), new XAttribute(FoNs + "end-indent", Pt(end))));
            }
        }

        return columns;
    }

    // ---- Body ----

    private XElement WriteBody()
    {
        XElement text = new(OfficeNs + "text");
        XElement container = text;
        if (document.Protection.IsEnforced && document.Protection.Kind == ProtectionKind.Forms)
        {
            // As LibreOffice writes Word's form protection: the text in a protected section, only the form fields open.
            container = new XElement(TextNs + "section", new XAttribute(TextNs + "name", "TextSection"), new XAttribute(TextNs + "protected", "true"));
            text.Add(container);
        }

        story = new StoryState();
        for (int i = 0; i < document.Sections.Count; i++)
        {
            Section section = document.Sections[i];
            BlockTarget target = new(container, main: true);
            if (i == 0)
            {
                pendingMaster = sectionMasters[0] != "Standard" || section.PageSetup.PageNumberStart is not null
                    ? (sectionMasters[0], section.PageSetup.PageNumberStart)
                    : null;
            }
            else if (section.PageSetup.SectionStart != SectionStart.Continuous)
            {
                pendingMaster = (sectionMasters[i], section.PageSetup.PageNumberStart);
            }

            if ((columnsInBody.Contains(i) || (i > 0 && section.PageSetup.SectionStart == SectionStart.Continuous)) && Columns(section.PageSetup) is { } own)
            {
                XElement columns = new(TextNs + "section", new XAttribute(TextNs + "name", "Section" + Int(++sectionCount)));
                XElement props = new(StyleNs + "section-properties", own);
                if (section.PageSetup.BalanceColumns == false)
                {
                    props.Add(new XAttribute(TextNs + "dont-balance-text-columns", "true"));
                }

                columns.Add(new XAttribute(TextNs + "style-name", Auto("section", null, null, props)));
                container.Add(columns);
                target = new BlockTarget(columns, main: true);
            }

            WriteBlocks(section.Body.Blocks, target);
            if (pendingMaster is { } empty)
            {
                // A section with nothing in it still starts its page.
                target.Container.Add(new XElement(TextNs + "p", new XAttribute(TextNs + "style-name", ParagraphAuto(null, empty.Master, empty.PageNumber, null, null, false))));
                pendingMaster = null;
            }
        }

        CloseInsertion();

        // Forms come first in office:text, then tracked changes, then the declarations (ODF 1.3 Part 3, 3.4).
        List<XElement> kept = document.Extensions.Get<OdtExtension>(OdtExtension.Format)?.Declarations is { } declarations && options.KeepUnknownMarkup
            ? [.. declarations.Select(Keep)]
            : [];
        DeclareSequences(kept);
        text.AddFirst(kept.Where(d => d.Name.Namespace != OfficeNs || d.Name.LocalName != "forms"));
        InsertChanges(text);
        text.AddFirst(kept.Where(d => d.Name.Namespace == OfficeNs && d.Name.LocalName == "forms"));
        return text;
    }

    /// <summary>Declares the sequences the body and the headers count in (ODF 1.3 Part 3, 7.4.11), beside any kept declarations.</summary>
    private void DeclareSequences(List<XElement> kept)
    {
        if (sequences.Count == 0)
        {
            return;
        }

        XElement? decls = kept.FirstOrDefault(d => d.Name == TextNs + "sequence-decls");
        if (decls is null)
        {
            decls = new XElement(TextNs + "sequence-decls");
            int at = kept.FindIndex(d => d.Name.Namespace == TextNs && d.Name.LocalName is "user-field-decls" or "dde-connection-decls" or "alphabetical-index-auto-mark-file");
            kept.Insert(at < 0 ? kept.Count : at, decls);
        }

        HashSet<string> declared = new(decls.Elements().Select(d => d.Attr(TextNs, "name") ?? ""), StringComparer.Ordinal);
        foreach (string name in sequences.Where(n => !declared.Contains(n)))
        {
            decls.Add(new XElement(TextNs + "sequence-decl", new XAttribute(TextNs + "display-outline-level", "0"), new XAttribute(TextNs + "name", name)));
        }
    }

    private void InsertChanges(XElement text)
    {
        if (changedRegions.Count > 0 || document.Settings.TrackRevisions)
        {
            XElement tracked = new(TextNs + "tracked-changes", new XAttribute(TextNs + "track-changes", document.Settings.TrackRevisions ? "true" : "false"), changedRegions);
            text.AddFirst(tracked);
        }
    }

    /// <summary>Writes a story of its own (a header, note, comment, cell or text box) into <paramref name="container"/>.</summary>
    private void WriteStory(IEnumerable<Block>? blocks, XElement container, bool inNote = false)
    {
        StoryState saved = story;
        (string, int?)? savedMaster = pendingMaster;
        story = new StoryState { InNote = inNote || saved.InNote };
        pendingMaster = null;
        try
        {
            BlockTarget target = new(container, main: false);
            if (blocks is not null)
            {
                WriteBlocks(blocks, target);
            }

            CloseInsertion();
            if (!container.Elements().Any(e => e.Name == TextNs + "p" || e.Name == TextNs + "h" || e.Name == TextNs + "list" || e.Name == TableNs + "table"
                || e.Name == TextNs + "section" || e.Name == TextNs + "table-of-content"))
            {
                container.Add(new XElement(TextNs + "p", new XAttribute(TextNs + "style-name", "Standard")));
            }
        }
        finally
        {
            story = saved;
            pendingMaster = savedMaster;
        }
    }

    private void WriteBlocks(IEnumerable<Block> blocks, BlockTarget target)
    {
        List<Block> flat = Flatten(blocks);
        if (allowChanges)
        {
            for (int i = 0; i < flat.Count; i++)
            {
                if (flat[i] is Paragraph { MarkRevision: { } mark } paragraph && (i + 1 == flat.Count || flat[i + 1] is not Paragraph))
                {
                    if (i + 1 == flat.Count && paragraph.Parent is Body { Parent: Section section } && section != document.Sections[^1])
                    {
                        // LibreOffice writes such a break the same way: it has no tracked section breaks either.
                        warnings.Add(ConversionWarningKind.ChangesAccepted, "Tracked section breaks were written as section breaks: OpenDocument tracks no section breaks.");
                    }

                    ShiftEndMark(flat, i, paragraph, mark);
                }
            }
        }

        for (int i = 0; i < flat.Count; i++)
        {
            Block block = flat[i];
            if (options.KeepUnknownMarkup && block.Extensions.Get<OdtExtension>(OdtExtension.Format)?.Before is { } before)
            {
                CloseLists(target);
                foreach (XElement element in before)
                {
                    target.Container.Add(Keep(element));
                }
            }

            switch (block)
            {
                case Paragraph paragraph:
                    if (blockDeletions is not null && blockDeletions.Contains(paragraph))
                    {
                        WriteBlockDeletion(paragraph, target);
                        break;
                    }

                    if (TocEnd(paragraph, flat, i) is int end && !TocFlattened(flat, i, end))
                    {
                        CloseLists(target);
                        WriteToc(paragraph, flat, i, end, target);
                        i = end;
                        break;
                    }

                    // A deleted paragraph mark joins the paragraph to the next one, with the break inside a deletion.
                    int last = i;
                    while (last + 1 < flat.Count && flat[last] is Paragraph mark && (MarkOf(mark) is { Removes: true } || joinedMarks?.Contains(mark) == true) && flat[last + 1] is Paragraph && allowChanges)
                    {
                        last++;
                    }

                    WriteParagraph([.. flat.Skip(i).Take(last - i + 1).Cast<Paragraph>()], target);
                    i = last;
                    break;
                case Table table:
                    CloseLists(target);
                    WriteTable(table, target);
                    break;
            }
        }

        CloseLists(target);
    }

    /// <summary>The blocks as ODF holds them: paragraphs and tables, content controls giving their blocks and containers a table.</summary>
    private List<Block> Flatten(IEnumerable<Block> blocks)
    {
        List<Block> result = [];
        foreach (Block block in blocks)
        {
            Add(block);
        }

        return result;

        void Add(Block block)
        {
            switch (block)
            {
                case Paragraph or Table:
                    result.Add(block);
                    break;
                case FlexContainer or GridContainer:
                    warnings.Add(ConversionWarningKind.TableSimplified, "OpenDocument has no flex or grid containers; each became a borderless table.");
                    if (Docx.ContainerTables.For(block, Docx.ContainerTables.TextWidth(block)) is { } table)
                    {
                        result.Add(table);
                    }

                    break;
                case ContentControl control:
                    warnings.Add(ConversionWarningKind.ContentControlsDropped, "OpenDocument has no content controls; their content was kept.");
                    if (control.Box is { } box && (box.Draws || box.Horizontal > 0 || box.Vertical > 0 || box.Width.Unit != WidthUnit.Auto)
                        && Docx.ContainerTables.For(control, Docx.ContainerTables.TextWidth(control)) is { } boxed)
                    {
                        result.Add(boxed);
                    }
                    else
                    {
                        foreach (Block child in control.Blocks)
                        {
                            Add(child);
                        }
                    }

                    break;
                default:
                    warnings.Add(ConversionWarningKind.DrawingDropped, "A block kept from another format has no place in OpenDocument and was left out.");
                    break;
            }
        }
    }

    // ---- Paragraphs ----

    /// <summary>
    /// Writes a paragraph, or paragraphs joined by deleted paragraph marks, as one <c>text:p</c> or <c>text:h</c>, in its
    /// list when it has one. Page and column breaks inside it split it, as ODF breaks only between paragraphs.
    /// </summary>
    private void WriteParagraph(List<Paragraph> group, BlockTarget target)
    {
        Paragraph paragraph = group[0];
        (List? list, int level) = ListOf(paragraph);
        int? outline = OutlineOf(paragraph);
        bool heading = outline is not null;

        // A heading in another list of the outline's definition is a heading still, which may restart its number.
        bool restarted = heading && list is not null && outlineList is not null && list != outlineList && list.Definition == outlineList.Definition && level == outline;
        int? restart = restarted && levelsStarted.Add((list!, level)) ? list!.Overrides[level].StartAt : null;
        XElement container;
        if (list is not null && !(heading && list == outlineList) && !restarted)
        {
            container = ListItem(target, list, level);
        }
        else
        {
            CloseLists(target);
            container = target.Container;
        }

        (string Master, int? PageNumber)? master = target.Main ? pendingMaster : null;
        if (master is not null)
        {
            pendingMaster = null;
        }

        bool empty = !group.Any(p => p.Inlines.Any(i => i is not (BookmarkStart or BookmarkEnd)));

        // A page or column break that ends the paragraph is a break after it.
        Break? trailing = group[^1].Inlines.LastOrDefault(i => i is not (BookmarkStart or BookmarkEnd or CommentRangeStart or CommentRangeEnd
            or EditableRangeStart or EditableRangeEnd)) as Break;
        if (trailing is not { Kind: not BreakKind.Line, Revision: null })
        {
            trailing = null;
        }

        (string? Before, bool WithMaster) made = (null, true);
        XElement Make(string? breakBefore, bool withMaster)
        {
            made = (breakBefore, withMaster);
            XElement element = new(TextNs + (heading ? "h" : "p"));
            string style = ParagraphAuto(paragraph, withMaster ? master?.Master : null, withMaster ? master?.PageNumber : null, breakBefore, null, empty);
            element.Add(new XAttribute(TextNs + "style-name", style));
            if (heading)
            {
                element.Add(new XAttribute(TextNs + "outline-level", Int(outline!.Value + 1)));
                // The outline style numbers every heading that does not say it is unnumbered.
                // Asked here again, so the closure holds no more for every paragraph.
                if (outlineList is not null && ListOf(paragraph).List is null)
                {
                    element.Add(new XAttribute(TextNs + "is-list-header", "true"));
                }
            }

            container.Add(element);
            return element;
        }

        XElement first = Make(null, withMaster: true);
        if (restart is { } start)
        {
            // Outside Make, whose closure every paragraph pays for.
            first.Add(new XAttribute(TextNs + "restart-numbering", "true"), new XAttribute(TextNs + "start-value", Int(Math.Max(0, start))));
        }

        ParagraphWriter writer = new(this, first, Make) { Skip = trailing };
        if (paragraph.FormatRevision is not null)
        {
            FormatChangeDropped();
        }

        for (int g = 0; g < group.Count; g++)
        {
            writer.Paragraph = group[g];
            WriteInlines(group[g], writer);
            if (g + 1 < group.Count && MarkOf(group[g]) is { } deleted)
            {
                // The deleted paragraph mark: two paragraphs in the deletion are the break between them (ODF 1.3 Part 3, 5.5.4).
                writer.DeleteMark(deleted);
            }
        }

        if (trailing is not null)
        {
            writer.Element.SetAttributeValue(TextNs + "style-name", ParagraphAuto(paragraph, made.WithMaster ? master?.Master : null,
                made.WithMaster ? master?.PageNumber : null, made.Before, trailing.Kind == BreakKind.Page ? "page" : "column", empty));
        }

        Paragraph lastParagraph = group[^1];
        writer.EndParagraph(MarkOf(lastParagraph));
    }

    /// <summary>
    /// The paragraph mark's revision as written: the one moved there by <see cref="ShiftEndMark"/>, else the model's, else
    /// the tracked row's the paragraph is in.
    /// </summary>
    private Revision? MarkOf(Paragraph paragraph)
    {
        return shiftedMarks is not null && shiftedMarks.TryGetValue(paragraph, out Revision? shifted) ? shifted : paragraph.MarkRevision ?? rowRevision;
    }

    /// <summary>
    /// A paragraph mark with no paragraph after it (the story's last, or one before a table) cannot hold a change in ODF,
    /// which tracks the break between two paragraphs. Removing such a mark removes the paragraph when it is left empty, and
    /// does nothing otherwise. So when the change empties the paragraph, it is the same as a change of the break before the
    /// paragraph, and moves back to the nearest paragraph mark that is not changed the same way; otherwise it is dropped.
    /// When that mark is changed the other way (paragraphs deleted and the last ones inserted, or the reverse), accepting or
    /// rejecting keeps one side either way, so neither mark is written and the two paragraphs are written as one.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ShiftEndMark(List<Block> flat, int index, Paragraph paragraph, Revision mark)
    {
        shiftedMarks ??= new(ReferenceEqualityComparer.Instance);
        shiftedMarks[paragraph] = null;
        foreach (Inline inline in paragraph.Inlines)
        {
            if (inline is not (BookmarkStart or BookmarkEnd or CommentRangeStart or CommentRangeEnd or EditableRangeStart or EditableRangeEnd)
                && (inline.Revision is null || inline.Revision.Removes != mark.Removes))
            {
                return;
            }
        }

        for (int k = index - 1; k >= 0 && flat[k] is Paragraph previous; k--)
        {
            if (previous.MarkRevision is null)
            {
                shiftedMarks[previous] = mark;
                return;
            }

            if (previous.MarkRevision.Removes != mark.Removes)
            {
                shiftedMarks[previous] = null;
                joinedMarks ??= new(ReferenceEqualityComparer.Instance);
                joinedMarks.Add(previous);
                return;
            }
        }

        if (mark.Removes && (index == 0 || flat[index - 1] is not Paragraph))
        {
            // A deleted paragraph with no paragraph before it to join: the whole paragraph is the deletion, between blocks.
            blockDeletions ??= new(ReferenceEqualityComparer.Instance);
            blockDeletions.Add(paragraph);
        }
    }

    /// <summary>A deleted paragraph written whole in a deletion, marked by a <c>text:change</c> between blocks (ODF 1.3 Part 3, 5.5.7).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteBlockDeletion(Paragraph paragraph, BlockTarget target)
    {
        CloseLists(target);
        XElement change = NewRegion(paragraph.MarkRevision!);
        target.Container.Add(new XElement(TextNs + "change", new XAttribute(TextNs + "change-id", change.Parent!.Attribute(TextNs + "id")!.Value)));
        BlockTarget inner = new(change, main: false);
        inBlockDeletion = true;
        try
        {
            WriteParagraph([paragraph], inner);
            CloseLists(inner);
        }
        finally
        {
            inBlockDeletion = false;
        }
    }

    /// <summary>The list a paragraph is in, by its own formatting or its style's, and its level; null for none.</summary>
    private (List? List, int Level) ListOf(Paragraph paragraph)
    {
        List? list = paragraph.Format.List;
        int? level = paragraph.Format.ListLevel;
        for (Style? s = paragraph.Style; s is not null && (list is null || level is null); s = s.BasedOn)
        {
            if (s is ParagraphStyle p)
            {
                list ??= p.ParagraphFormat.List;
                level ??= p.ParagraphFormat.ListLevel;
            }
        }

        return list is null || list == List.None || !document.Lists.Contains(list) ? (null, 0) : (list, Math.Clamp(level ?? 0, 0, 8));
    }

    private static int? OutlineOf(Paragraph paragraph)
    {
        int? level = paragraph.Format.OutlineLevel;
        for (Style? s = paragraph.Style; s is not null && level is null; s = s.BasedOn)
        {
            level = (s as ParagraphStyle)?.ParagraphFormat.OutlineLevel;
        }

        return level is >= 0 and <= 8 ? level : null;
    }

    /// <summary>
    /// The paragraph's automatic style: its own formatting over its common style, with a master page to start, a page number
    /// to restart at, a break before it, and the paragraph mark's formatting for an empty paragraph.
    /// </summary>
    private string ParagraphAuto(Paragraph? paragraph, string? master, int? pageNumber, string? breakBefore, string? breakAfter, bool markFormat)
    {
        string parent = ParagraphStyleName(paragraph?.Style);
        ParagraphFormat format = paragraph?.Format ?? new ParagraphFormat();
        double indent = 0;
        ParagraphStyle? style = paragraph?.Style ?? document.Styles.DefaultParagraphStyle;
        bool own = paragraph is not null && format.TabStops is not null;
        if (own || (paragraph is not null && (format.LeftIndent is not null || format.List is not null) && HasTabStops(style)))
        {
            // A paragraph's tab stops add to its style's in the model, and replace them in ODF. ODF also counts the stops a
            // paragraph inherits from its own indent, so another indent than the style's writes them again.
            ResolvedParagraphFormat effective = paragraph!.GetEffectiveFormat();
            if (own || Math.Abs(effective.LeftIndent - IndentOf(style, null)) > 0.01)
            {
                ParagraphFormat merged = new();
                merged.CopyRaw(format);
                merged.TabStops = effective.TabStops;
                format = merged;
                indent = effective.LeftIndent;
            }
        }

        XElement? props = ParagraphProperties(format, indent);
        if (pageNumber is not null || breakBefore is not null || breakAfter is not null)
        {
            props ??= new XElement(StyleNs + "paragraph-properties");
            if (pageNumber is { } number)
            {
                props.SetAttributeValue(StyleNs + "page-number", Int(Math.Max(0, number)));
            }

            if (breakBefore is not null)
            {
                props.SetAttributeValue(FoNs + "break-before", breakBefore);
            }

            if (breakAfter is not null)
            {
                props.SetAttributeValue(FoNs + "break-after", breakAfter);
            }
        }

        XElement? text = markFormat && paragraph is not null && !paragraph.MarkFormat.IsEmpty ? TextProperties(paragraph.MarkFormat, StyleSize(paragraph.Style)) : null;
        text = Hyphenate(text, paragraph?.Format.SuppressAutoHyphens);
        if (props is null && text is null && master is null)
        {
            return parent;
        }

        return Auto("paragraph", parent, master, props, text);
    }

    // ---- Lists ----

    /// <summary>A new list item for a paragraph at <paramref name="level"/> of <paramref name="list"/>, opening the lists it needs.</summary>
    private XElement ListItem(BlockTarget target, List list, int level)
    {
        if (target.List != list)
        {
            CloseLists(target);
            string id = "list" + Int(++listElementCount);
            XElement element = new(TextNs + "list", new XAttribute(XmlNs + "id", id), new XAttribute(TextNs + "style-name", ListStyleName(list.Definition)));
            // Lists that share a definition share its counters, as Word's do; a list's start override restarts them where the
            // list first appears. So a list continues the last list element of its definition, unless it starts over here.
            if (lastListElement.TryGetValue(list.Definition, out string? previous) && (listsSeen.Contains(list) || !Restarts(list)))
            {
                element.Add(new XAttribute(TextNs + "continue-list", previous));
            }

            listsSeen.Add(list);
            lastListElement[list.Definition] = id;
            target.Container.Add(element);
            target.Lists.Add(element);
            target.List = list;
        }

        while (target.Lists.Count > level + 1)
        {
            target.Lists.RemoveAt(target.Lists.Count - 1);
        }

        while (target.Lists.Count < level + 1)
        {
            XElement holder = new(TextNs + "list-item");
            target.Lists[^1].Add(holder);
            XElement nested = new(TextNs + "list");
            holder.Add(nested);
            target.Lists.Add(nested);
        }

        XElement item = new(TextNs + "list-item");
        bool first = levelsStarted.Add((list, level));
        int? overridden = list.Overrides[level].StartAt;
        if (first && overridden is { } start && start != list.Definition.Levels[level].StartAt)
        {
            item.Add(new XAttribute(TextNs + "start-value", Int(Math.Max(0, start))));
        }
        else if (version != "1.4" && (overridden ?? list.Definition.Levels[level].StartAt) == 0
            && !target.Lists[^1].Elements(TextNs + "list-item").Any() && (level > 0 || target.Lists[0].Attribute(TextNs + "continue-list") is null))
        {
            // A level that counts from 0, which its style cannot say before ODF 1.4: each run of it starts at 0 itself.
            item.Add(new XAttribute(TextNs + "start-value", "0"));
        }

        target.Lists[^1].Add(item);
        return item;
    }

    private static bool Restarts(List list)
    {
        return list.Overrides.Any(o => o.StartAt is not null);
    }

    private static void CloseLists(BlockTarget target)
    {
        target.Lists.Clear();
        target.List = null;
    }

    // ---- Tables of contents ----

    /// <summary>The index of the paragraph a table of contents that starts this paragraph ends in, or null.</summary>
    private static int? TocEnd(Paragraph paragraph, List<Block> flat, int index)
    {
        if (paragraph.Inlines.FirstOrDefault(i => i is not (BookmarkStart or BookmarkEnd)) is not FieldStart start
            || start.GetField() is not { } field || !IsToc(field.Code))
        {
            return null;
        }

        for (int i = index; i < flat.Count; i++)
        {
            if (flat[i] is not Paragraph p)
            {
                return null;
            }

            if (field.End.Paragraph == p)
            {
                return MovedEnd(field.End, flat, i) ?? i;
            }
        }

        return null;
    }

    /// <summary>
    /// Where a table of contents whose end a comparison moved ends: the end deleted at one entry and inserted at a later
    /// one, when entries were added or taken away at its end. Null when its end is where it was.
    /// </summary>
    private static int? MovedEnd(FieldEnd end, List<Block> flat, int index)
    {
        if (end.Revision is not { } change)
        {
            return null;
        }

        int depth = 0;
        for (int i = index; i < flat.Count && flat[i] is Paragraph paragraph; i++)
        {
            for (Node? node = i == index ? end.NextSibling : (paragraph.Inlines.Count > 0 ? paragraph.Inlines[0] : null); node is Inline inline; node = node.NextSibling)
            {
                if (inline is FieldStart)
                {
                    depth++;
                }
                else if (inline is FieldEnd other && depth-- == 0)
                {
                    return other.Revision is { } otherChange && otherChange.Removes != change.Removes ? i : null;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// True when the table of contents' own field or its edges carry tracked changes: its code, which the index's settings
    /// stand for, or a paragraph mark that joins it to what is around it. Its paragraphs are then written as text with their
    /// changes, and the field is left out. Changes to its entries are kept in the index, as they are in LibreOffice's.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TocFlattened(List<Block> flat, int start, int end)
    {
        if (!allowChanges)
        {
            return false;
        }

        Paragraph first = (Paragraph)flat[start];
        FieldStart field = (FieldStart)first.Inlines.First(i => i is FieldStart);
        FieldEnd tocEnd = field.GetField()!.End;
        bool endMoved = MovedEnd(tocEnd, flat, flat.IndexOf(tocEnd.Paragraph!, start)) is not null;
        bool codeChanged = field.Revision is not null || !EndMarkInside(flat, start, end)
            || (start > 0 && flat[start - 1] is Paragraph { MarkRevision: not null });
        bool separated = false;
        for (Node? node = field.NextSibling; node is Inline inline && !codeChanged; node = node.NextSibling)
        {
            if (inline is FieldSeparator)
            {
                separated = true;
                codeChanged = inline.Revision is not null;
                break;
            }

            codeChanged = inline.Revision is not null;
        }

        if (!codeChanged && separated && (tocEnd.Revision is null || endMoved))
        {
            return false;
        }

        warnings.Add(ConversionWarningKind.FieldsFlattened, "A table of contents whose code changed was written as its text: an OpenDocument index holds its settings, not its code.");
        return true;
    }

    /// <summary>
    /// Whether the last entry's paragraph mark keeps its change inside the index: unchanged, or the mark of an entry inserted
    /// or deleted whole at the end, whose change then moves to the mark before it, the same text either way.
    /// </summary>
    private bool EndMarkInside(List<Block> flat, int start, int end)
    {
        Paragraph last = (Paragraph)flat[end];
        if (last.MarkRevision is not { } mark)
        {
            return true;
        }

        if (end == start || flat[end - 1] is not Paragraph { MarkRevision: null } previous
            || last.Inlines.Any(i => i is not (BookmarkStart or BookmarkEnd) && i.Revision?.Removes != mark.Removes))
        {
            return false;
        }

        shiftedMarks ??= new(ReferenceEqualityComparer.Instance);
        shiftedMarks[last] = null;
        shiftedMarks[previous] = mark;
        return true;
    }

    private static bool IsToc(string code)
    {
        ReadOnlySpan<char> trimmed = code.AsSpan().TrimStart();
        return trimmed.StartsWith("TOC", StringComparison.OrdinalIgnoreCase) && (trimmed.Length == 3 || char.IsWhiteSpace(trimmed[3]));
    }

    /// <summary>
    /// A table of contents (ODF 1.3 Part 3, 8.3): Word's TOC field and its result paragraphs as <c>text:table-of-content</c>
    /// with its entries as they stand, or <c>text:illustration-index</c> for a list of captions.
    /// </summary>
    private void WriteToc(Paragraph first, List<Block> flat, int start, int end, BlockTarget target)
    {
        FieldStart field = (FieldStart)first.Inlines.First(i => i is FieldStart);
        string code = field.GetField()?.Code ?? "TOC";
        FieldCode parsed = FieldCode.Parse(code);
        string? captions = parsed.Switch("\\C") is { Length: > 0 } c ? c : null;
        int levels = 3;
        if (parsed.Switch("\\O") is { } range && range.Split('-') is [_, var high] && int.TryParse(high, CultureInfo.InvariantCulture, out int top))
        {
            levels = Math.Clamp(top, 1, 10);
        }

        string kind = captions is null ? "table-of-content" : "illustration-index";
        XElement index = new(TextNs + kind, new XAttribute(TextNs + "name", (captions is null ? "Table of Contents" : "Illustration Index") + Int(++tocCount)),
            new XAttribute(TextNs + "protected", "false"));
        XElement source = new(TextNs + kind + "-source");
        if (captions is null)
        {
            source.Add(new XAttribute(TextNs + "outline-level", Int(levels)));
            for (int level = 1; level <= levels; level++)
            {
                string? entryStyle = document.Styles.FirstOrDefault(s => s.Id.Equals("TOC" + Int(level), StringComparison.OrdinalIgnoreCase)) is { } toc ? StyleName(toc) : null;
                source.Add(new XElement(TextNs + "table-of-content-entry-template", new XAttribute(TextNs + "outline-level", Int(level)),
                    new XAttribute(TextNs + "style-name", entryStyle ?? "Standard"),
                    new XElement(TextNs + "index-entry-link-start"), new XElement(TextNs + "index-entry-chapter"), new XElement(TextNs + "index-entry-text"),
                    new XElement(TextNs + "index-entry-tab-stop", new XAttribute(StyleNs + "type", "right"), new XAttribute(StyleNs + "leader-char", ".")),
                    new XElement(TextNs + "index-entry-page-number"), new XElement(TextNs + "index-entry-link-end")));
            }
        }
        else
        {
            source.Add(new XAttribute(TextNs + "caption-sequence-name", Clean(captions)), new XAttribute(TextNs + "caption-sequence-format", "text"),
                new XElement(TextNs + "illustration-index-entry-template", new XAttribute(TextNs + "style-name", "Standard"),
                    new XElement(TextNs + "index-entry-text"), new XElement(TextNs + "index-entry-tab-stop", new XAttribute(StyleNs + "type", "right"),
                    new XAttribute(StyleNs + "leader-char", ".")), new XElement(TextNs + "index-entry-page-number")));
        }

        XElement body = new(TextNs + "index-body");
        index.Add(source, body);
        target.Container.Add(index);
        BlockTarget entries = new(body, target.Main);
        story.TocField = field;
        for (int i = start; i <= end; i++)
        {
            // An entry's deleted paragraph mark joins it to the next entry, as in the body.
            int last = i;
            while (last < end && allowChanges && flat[last] is Paragraph mark && (MarkOf(mark) is { Removes: true } || joinedMarks?.Contains(mark) == true))
            {
                last++;
            }

            WriteParagraph([.. flat.Skip(i).Take(last - i + 1).Cast<Paragraph>()], entries);
            i = last;
        }

        story.TocField = null;
    }
}
