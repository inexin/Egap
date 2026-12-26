using System.Globalization;

using Egami.Fonts.Layout;

using EgamiParagraph = Egami.Fonts.Layout.Paragraph;

namespace Egap.Documents.Layout;

/// <summary>
/// The page flow (Phase 6 Build Plan task 17): sections with their page setup and columns, page and column breaks, keep
/// with next, keep lines together, widow and orphan control, headers and footers per section and page, and page fields.
/// Blocks flow down columns; a paragraph's lines come from Egami's line layout through <see cref="ParagraphBridge"/>.
/// </summary>
internal sealed partial class Paginator
{
    private readonly Document document;
    private readonly FontProvider fonts;
    private readonly ParagraphBridge bridge;
    private readonly LayoutCache cache;

    /// <summary><see cref="PageFieldText"/> as a delegate, made once.</summary>
    private readonly Func<Field, string?> pageFieldText;

    /// <summary>What a layout keeps for the next layout of the same document with the same font settings (design Q13).</summary>
    private sealed class LayoutCache(FontSettings? settings, FontProvider fonts, ParagraphBridge bridge)
    {
        public FontSettings? Settings { get; } = settings;

        public FontProvider Fonts { get; } = fonts;

        public ParagraphBridge Bridge { get; } = bridge;
    }

    /// <summary>
    /// A paragraph's laid-out content with what it depended on: the cache it belongs to, the paragraph's version, the
    /// formatting's and its list label.
    /// </summary>
    private sealed record CachedContent(LayoutCache Owner, long Version, long FormattingVersion, string? Label, ParagraphContent Content)
    {
        /// <summary>The marks of the content's notes, which change without the paragraph changing.</summary>
        public (Footnote Note, string Mark)[] Marks { get; } = MarksOf(Content);

        public bool MarksHold => Array.TrueForAll(Marks, m => NoteNumbering.Mark(m.Note) == m.Mark);

        private static (Footnote, string)[] MarksOf(ParagraphContent content)
        {
            List<(Footnote, string)>? marks = null;
            IReadOnlyList<InlineSpan> spans = content.Spans;
            for (int i = 0; i < spans.Count; i++)
            {
                if (spans[i].Node is Footnote note)
                {
                    (marks ??= []).Add((note, NoteNumbering.Mark(note)));
                }
            }

            return marks is null ? [] : [.. marks];
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Document, LayoutCache> Caches = [];
    private readonly List<PageBuilder> pages = [];
    private int totalPages;

    /// <summary>The printed page number of each bookmark PAGEREF fields name, from the last pass.</summary>
    private Dictionary<string, string> pageRefs = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<Section, int> sectionPages = [];

    // The page and column being filled.
    private PageBuilder? page;
    private int column;
    private double y;
    private Section? section;
    private int pageNumber;
    private int measuring;
    private readonly bool strict;
    private readonly RevisionView view;
    private readonly RevisionBalloons balloons;
    private readonly Action<LayoutWarning>? onWarning;
    private readonly bool pageColor;

    /// <summary>Checked before each paragraph is laid out.</summary>
    private readonly CancellationToken cancellation;

    /// <summary>The floating tables and framed paragraphs met where they cannot float, in the order met, each once.</summary>
    private readonly List<Block> inlineFloats = [];
    private readonly HashSet<Block> inlineFloatsSeen = [];

    /// <summary>The heights the columns of a section's page are held to, by section and page within it, to balance them.</summary>
    private readonly Dictionary<(Section Section, int Page), double> balance = [];

    public Paginator(Document document, LayoutOptions? options, CancellationToken cancellationToken = default)
    {
        this.document = document;
        cancellation = cancellationToken;
        // A second layout with the same font settings reuses the fonts and every paragraph that did not change.
        // Another revision view keeps the fonts but needs paragraphs built again.
        view = options?.RevisionView is RevisionView.Markup or RevisionView.Simple ? options.RevisionView : RevisionView.Final;
        balloons = view == RevisionView.Markup ? options?.RevisionBalloons ?? RevisionBalloons.Inline : RevisionBalloons.Inline;
        // Other hyphenation dictionaries or line filling need them built again too.
        HyphenationDictionaries? dictionaries = options is null ? HyphenationDictionaries.BuiltIn : options.Hyphenation;
        LineFill fill = options?.LineFill ?? LineFill.Greedy;
        if (!Caches.TryGetValue(document, out LayoutCache? cache) || !ReferenceEquals(cache.Settings, options?.Fonts))
        {
            FontProvider provider = new(document, options?.Fonts);
            PageDrawing.RememberFonts(document, provider);
            cache = new LayoutCache(options?.Fonts, provider, new ParagraphBridge(provider, document, view, dictionaries, fill, balloons));
            Caches.AddOrUpdate(document, cache);
        }
        else if (cache.Bridge.View != view || cache.Bridge.Balloons != balloons || !ReferenceEquals(cache.Bridge.Dictionaries, dictionaries) || cache.Bridge.LineFill != fill)
        {
            cache = new LayoutCache(cache.Settings, cache.Fonts, new ParagraphBridge(cache.Fonts, document, view, dictionaries, fill, balloons));
            Caches.AddOrUpdate(document, cache);
        }

        fonts = cache.Fonts;
        bridge = cache.Bridge;
        strict = options?.Strict ?? false;
        onWarning = options?.OnWarning;
        pageColor = options?.DrawPageColor ?? true;
        this.cache = cache;
        pageFieldText = PageFieldText;
    }

    public DocumentLayout Run()
    {
        // NUMPAGES and SECTIONPAGES need the page count, and PAGEREF the pages bookmarks are on: more passes set them once
        // they are known, until they settle (the numbers can move text, a table of contents most of all).
        Flow();
        bool usesCounts = false, usesRefs = false;
        List<string>? markerCodes = null;
        foreach (Field field in document.GetFields())
        {
            cancellation.ThrowIfCancellationRequested();
            FieldKind kind = field.Kind;
            usesCounts |= kind is FieldKind.NumPages or FieldKind.SectionPages || (kind == FieldKind.Formula && LooksAhead(field));
            usesRefs |= kind == FieldKind.PageRef;
            if (IsMarker(field))
            {
                markerCodes ??= [];
                string code = field.Code.Trim();
                if (!markerCodes.Contains(code) && markerCodes.Count < 256)
                {
                    markerCodes.Add(code);
                }
            }
        }

        for (int pass = 0; pass < 3 && (usesCounts || usesRefs || markerCodes is not null); pass++)
        {
            bool changed = false;
            if (markerCodes is not null)
            {
                Dictionary<(int Page, string Code), string> found = FindMarkerTexts(markerCodes);
                if (markerTexts is null || found.Count != markerTexts.Count || found.Any(f => !markerTexts.TryGetValue(f.Key, out string? before) || before != f.Value))
                {
                    markerTexts = found;
                    changed = true;
                }
            }

            if (usesCounts)
            {
                Dictionary<Section, int> counts = pages.GroupBy(p => p.Section).ToDictionary(g => g.Key, g => g.Count());
                int total = pages.Count;
                if (total != totalPages || !counts.SequenceEqual(sectionPages))
                {
                    totalPages = total;
                    sectionPages = counts;
                    changed = true;
                }
            }

            if (usesRefs)
            {
                Dictionary<string, string> found = BookmarkPages();
                if (found.Count != pageRefs.Count || found.Any(f => !pageRefs.TryGetValue(f.Key, out string? before) || before != f.Value))
                {
                    pageRefs = found;
                    changed = true;
                }
            }

            if (!changed)
            {
                break;
            }

            Flow();
        }

        Balance();
        List<PageLayout> built = [.. pages.Select((p, i) => p.Build(i, this))];
        if (!pageColor)
        {
            foreach (PageLayout shown in built)
            {
                shown.DrawPageColor = false;
            }
        }

        if (view != RevisionView.Final)
        {
            foreach (PageLayout shown in built)
            {
                shown.ChangeBars = true;
                shown.Balloons = balloons;
            }
        }

        DocumentLayout layout = new(document, built, fonts.Substitutions);
        layout.Warnings = Warnings(layout);
        foreach (LayoutWarning warning in layout.Warnings)
        {
            onWarning?.Invoke(warning);
        }

        if (strict)
        {
            StrictLayout.Check(layout, fonts);
        }

        return layout;
    }

    /// <summary>
    /// Balances the columns of each section that asks for it (<see cref="PageSetup.BalanceColumns"/>): its last page's
    /// columns are held to the least height that still takes all its text, found by laying the document out again. Only a
    /// section that ends its page is balanced.
    /// </summary>
    private void Balance()
    {
        for (int s = 0; s < document.Sections.Count; s++)
        {
            Section balanced = document.Sections[s];
            if (balanced.PageSetup.BalanceColumns != true || !pages.Any(p => p.Section == balanced))
            {
                continue;
            }

            bool continuousNext = s + 1 < document.Sections.Count && document.Sections[s + 1].PageSetup.SectionStart == SectionStart.Continuous;
            PageBuilder last = pages.Last(p => p.Section == balanced);
            if (continuousNext || last.Columns.Count < 2)
            {
                continue;
            }

            int index = pages.Count(p => p.Section == balanced) - 1;
            int count = pages.Count;
            double full = last.ColumnBottom(0) - last.ColumnTop(0);
            double low = last.BandHeights().Sum() / last.Columns.Count, high = full;
            if (low >= high - 1)
            {
                continue;
            }

            for (int i = 0; i < 8 && high - low > 1; i++)
            {
                double middle = (low + high) / 2;
                balance[(balanced, index)] = middle;
                Flow();
                if (pages.Count == count)
                {
                    high = middle;
                }
                else
                {
                    low = middle;
                }
            }

            balance[(balanced, index)] = high;
            Flow();
        }
    }

    /// <summary>The page number, as printed, of each bookmark a PAGEREF field names, from the pages laid out so far.</summary>
    private Dictionary<string, string> BookmarkPages()
    {
        DocumentLayout probe = new(document, [.. pages.Select((p, i) => p.Build(i, this))], fonts.Substitutions);
        Dictionary<string, string> found = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, Bookmark>? bookmarks = null;
        foreach (Field field in document.GetFields().Where(f => f.Kind == FieldKind.PageRef))
        {
            // The bookmarks by name, the first of each name as GetBookmark finds it, gathered once for every citation.
            bookmarks ??= document.GetBookmarks().GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            if (FieldCode.Parse(field.Code).Arguments is [string name, ..] && !found.ContainsKey(name)
                && bookmarks.GetValueOrDefault(name)?.Start.Paragraph is { } paragraph)
            {
                // XSL-FO's citations of an element's last page cite the hidden bookmark where it ends: the last page its
                // paragraph is on.
                PageLayout? page = name.StartsWith(XslFo.FoReader.LastPagePrefix, StringComparison.Ordinal) && probe.FindBoxes(paragraph) is { Count: > 0 } parts
                    ? parts[^1].Page : probe.PageOf(paragraph);
                if (page is not null)
                {
                    found[name] = page.Number;
                }
            }
        }

        return found;
    }

    private void Flow()
    {
        // Table, flex and grid plans stay from one pass to the next (for the page count, PAGEREF, balanced columns): the
        // blocks and widths they are made from do not change between passes.
        openBoxes.Clear();
        inherited = null;
        counted = null;
        lastOrBlankStories = HasLastOrBlankStories(document);
        insetLeft = 0;
        insetRight = 0;
        pages.Clear();
        carriedTables.Clear();
        carriedNotes.Clear();
        carriedInto = default;
        page = null;
        section = null;
        pageNumber = 0;
        for (int s = 0; s < document.Sections.Count; s++)
        {
            Section next = document.Sections[s];
            StartSection(next, first: s == 0);
            SectionBreak breakAfter = s + 1 == document.Sections.Count ? SectionBreak.None
                : document.Sections[s + 1].PageSetup.SectionStart == SectionStart.Continuous ? SectionBreak.Continuous : SectionBreak.NewPage;
            FlowBlocks(next.Body.Blocks, breakAfter);
            FinishSection(s, breakAfter);
        }

        // A floating table or a footnote that broke at the end of the text goes on on pages of its own.
        while (carriedTables.Count > 0 || carriedNotes.Count > 0)
        {
            NewPage();
        }

        FlowEndnotes();

        if (page is null)
        {
            // A document with no sections still has a page.
            Section blank = document.Sections.Count > 0 ? document.Sections[0] : new Section(document);
            section = blank;
            NewPage();
        }
    }

    /// <summary>
    /// Ends a section: a blank page when its page count must come out even or odd and does not, and its last page's own
    /// header and footer, when the next section starts a page of its own.
    /// </summary>
    private void FinishSection(int index, SectionBreak breakAfter)
    {
        if (page is null || breakAfter == SectionBreak.Continuous)
        {
            return;
        }

        // The last page may have started in a section this one continues from.
        Section ended = document.Sections[index];
        int first = index;
        while (first > 0 && page.Section != document.Sections[first] && document.Sections[first].PageSetup.SectionStart == SectionStart.Continuous)
        {
            first--;
        }

        if (page.Section != document.Sections[first])
        {
            return;
        }

        if (ended.PageSetup.ForcePageCount is { } force)
        {
            int count = pages.Count;
            if (first == index)
            {
                count = counted == ended ? countedPages : 0;
            }
            else
            {
                HashSet<Section> chain = [.. Enumerable.Range(first, index - first + 1).Select(i => document.Sections[i])];
                count = pages.Count(p => chain.Contains(p.Section));
            }
            bool add = force switch
            {
                ForcedPageCount.Even => count % 2 == 1,
                ForcedPageCount.Odd => count % 2 == 0,
                ForcedPageCount.EndOnEven => pageNumber % 2 == 1,
                _ => pageNumber % 2 == 0,
            };
            if (add)
            {
                NewPage();
                page!.Inserted = true;
            }
        }

        page!.Last = true;
        if (lastOrBlankStories)
        {
            // A continued section's page takes the ending section's last and blank pages' stories where it has its own.
            bool own = ended.HeadersFooters[HeaderFooterKind.HeaderLast] is not null || ended.HeadersFooters[HeaderFooterKind.FooterLast] is not null;
            RelayHeaderFooter(page, own ? ended : null);
        }
    }

    /// <summary>Whether a section has a last page's or blank pages' header or footer, which pages may need laid again.</summary>
    private bool lastOrBlankStories;

    private static bool HasLastOrBlankStories(Document document)
    {
        foreach (Section section in document.Sections)
        {
            HeaderFooterCollection stories = section.HeadersFooters;
            for (int i = 0; i < stories.Count; i++)
            {
                if (!stories[i].InWord)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void StartSection(Section next, bool first)
    {
        Section? previous = section;
        section = next;
        storyMoves = 0;
        overStories = false;
        SectionStart start = next.PageSetup.SectionStart ?? SectionStart.NewPage;
        if (page is { Inserted: true } && start is SectionStart.Continuous or SectionStart.NewColumn)
        {
            // A blank page that ended the section before is left blank.
            start = SectionStart.NewPage;
        }

        if (first || page is null)
        {
            NewPage();
            return;
        }

        switch (start)
        {
            case SectionStart.Continuous when previous is not null && SameSize(previous, next):
                // The new section's columns start below the text so far on the same page.
                // Below the longest of the columns before, not only the one the text ends in.
                if (page.Columns.Count > 1)
                {
                    y = Math.Max(y, page.ColumnTop(column) + page.BandHeights().Max());
                }

                page.StartColumns(Geometry.Of(next, page.Number, page.Geometry.BodyTop, page.Geometry.BodyBottom), y);
                column = 0;
                break;
            case SectionStart.NewColumn when page.Columns.Count > column + 1:
                column++;
                y = page.ColumnTop(column);
                break;
            case SectionStart.OddPage or SectionStart.EvenPage:
                NewPage();
                bool odd = pageNumber % 2 == 1;
                if (odd != (start == SectionStart.OddPage))
                {
                    // A blank page keeps the section on the side it asks for.
                    page!.Inserted = true;
                    if (lastOrBlankStories)
                    {
                        RelayHeaderFooter(page);
                    }

                    NewPage();
                }

                break;
            default:
                NewPage();
                break;
        }
    }

    private static bool SameSize(Section a, Section b)
    {
        return Math.Abs(Geometry.WidthOf(a) - Geometry.WidthOf(b)) < 0.5 && Math.Abs(Geometry.HeightOf(a) - Geometry.HeightOf(b)) < 0.5;
    }

    /// <summary>The section whose pages are being counted, how many it has, and whether one of them is not a blank one.</summary>
    private Section? counted;
    private int countedPages;
    private bool sectionHasPage;

    private void NewPage()
    {
        BreakBoxes();
        Section current = section!;
        bool restart = pages.Count == 0 || page?.Section != current;
        pageNumber = restart && current.PageSetup.PageNumberStart is int start ? start : pageNumber + 1;
        if (counted != current)
        {
            (counted, countedPages, sectionHasPage) = (current, 0, false);
        }
        else
        {
            sectionHasPage |= page is { Inserted: false };
        }

        int indexInSection = countedPages++;

        // A blank page put in before the section's first is not its first page.
        page = new PageBuilder(current, pageNumber, !sectionHasPage);
        pages.Add(page);
        column = 0;
        LayHeadersAndFooters(page);
        if (balance.TryGetValue((current, indexInSection), out double height))
        {
            page.LimitBand(height);
        }

        y = page.ColumnTop(0);
        PlaceCarriedNotes();
        ResumeBoxes();
        PlaceCarriedTables();
    }

    /// <summary>The next column, or the next page when this was the last.</summary>
    private void NextColumn()
    {
        if (page is not null && column + 1 < page.Columns.Count)
        {
            BreakBoxes();
            column++;
            y = page.ColumnTop(column);
            PlaceCarriedNotes();
            ResumeBoxes();
        }
        else
        {
            NewPage();
        }
    }

    private bool AtColumnTop => page is not null && Math.Abs(y - page.ColumnTop(column)) < 0.01 && page.ColumnContents(column).Count == 0;

    /// <summary>
    /// At the top of a column as tall as any to come, so what does not fit here is placed anyway. The columns a continuous
    /// section starts lower on a page are not: the next page's hold more.
    /// </summary>
    private bool NothingBetter => AtColumnTop && page!.ColumnTop(column) <= page.Geometry.BodyTop + 0.01 && carriedInto != (page, column);

    private double ColumnBottom => page!.ColumnBottom(column);

    /// <summary>The break that ends a section's blocks.</summary>
    private enum SectionBreak
    {
        None,
        Continuous,
        NewPage,
    }

    private void FlowBlocks(NodeCollection<Block> blocks, SectionBreak breakAfter = SectionBreak.None)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            Block next = i + 1 < blocks.Count ? blocks[i + 1] : null!;
            switch (blocks[i])
            {
                // An empty paragraph that only carries a section break takes no line in Word before a continuous break, and
                // never starts a page of its own before a new-page one.
                case Paragraph paragraph when breakAfter != SectionBreak.None && i == blocks.Count - 1 && i > 0 && paragraph.Inlines.Count == 0
                    && (breakAfter == SectionBreak.Continuous || !NextFits(paragraph, y + ContentOf(paragraph).Format.SpaceBefore)):
                    break;
                case Paragraph paragraph when Framed(paragraph, out FramePosition frame):
                    {
                        int count = FrameRun(blocks, i, frame);
                        FlowFrame(blocks, i, count, frame);
                        i += count - 1;
                        break;
                    }

                case Paragraph paragraph:
                    FlowParagraph(paragraph, i + 1 < blocks.Count ? blocks[i + 1] as Paragraph : null, i > 0 ? blocks[i - 1] as Paragraph : null);
                    break;
                case Table table:
                    FlowTable(table);
                    break;
                case ContentControl { Box: { } box } control:
                    FlowBoxedGroup(control, box);
                    break;
                case ContentControl { Paging: { } paging } control:
                    FlowGroup(control, paging);
                    break;
                case ContentControl control:
                    FlowBlocks(control.Blocks);
                    break;
                case FlexContainer flex:
                    FlowFlex(flex);
                    break;
                case GridContainer grid:
                    FlowGrid(grid);
                    break;
                case BlockIsland:
                    break;
            }

            _ = next;
        }
    }

    /// <summary>
    /// A group with paging options: it moves to the next column or page when it lacks the room it asks for (<see cref="GroupPaging.EnsureSpace"/>)
    /// or when it is kept together and does not fit where it is but would at the top of a column; with
    /// <see cref="GroupPaging.StopPaging"/>, only the blocks that fit where it starts are laid out.
    /// </summary>
    private void FlowGroup(ContentControl group, GroupPaging paging)
    {
        double room = ColumnBottom - y;
        if (paging.EnsureSpace is double need && room < need && !NothingBetter)
        {
            NextColumn();
            room = ColumnBottom - y;
        }

        if (paging.KeepTogether || paging.ShowEntire)
        {
            double height = MeasureBlocks(group.Blocks, Column.Width);
            double full = ColumnBottom - page!.Geometry.BodyTop;
            // Kept together, a group taller than an empty column flows on from here; shown entire, it starts a column anyway.
            if (height > room + 0.01 && !NothingBetter && (height <= full + 0.01 || paging.ShowEntire))
            {
                NextColumn();
            }

            if (paging.ShowEntire && strict && height > ColumnBottom - y + 0.5)
            {
                throw new LayoutException(LayoutProblem.ContentOverflow,
                    $"A group to be shown entire is {(height - (ColumnBottom - y)).ToString("0.#", CultureInfo.InvariantCulture)} pt taller than an empty page's body; make it smaller or let it break.",
                    group, pages.Count - 1);
            }
        }

        if (paging.ScaleToFit && ScaleGroup(group))
        {
            return;
        }

        if (paging.StopPaging)
        {
            double left = ColumnBottom - y;
            List<Block> fitting = [];
            foreach (Block block in group.Blocks)
            {
                double height = MeasureBlocks([block], Column.Width);
                if (height > left + 0.01)
                {
                    break;
                }

                left -= height;
                fitting.Add(block);
            }

            FlowList(fitting);
            return;
        }

        FlowBlocks(group.Blocks);
    }

    /// <summary>
    /// Lays a group out scaled down to the room left in the column, the scale found by halving: false when it fits as it is,
    /// or would need less than a fifth of its size.
    /// </summary>
    private bool ScaleGroup(ContentControl group)
    {
        double width = Column.Width, room = ColumnBottom - y - NotesRoomOf(group.Blocks);
        if (MeasureBlocks(group.Blocks, width) <= room + 0.01)
        {
            return false;
        }

        double low = 0.2, high = 1;
        if (MeasureBlocks(group.Blocks, width / low) * low > room + 0.01)
        {
            return false;
        }

        for (int i = 0; i < 10; i++)
        {
            double middle = (low + high) / 2;
            if (MeasureBlocks(group.Blocks, width / middle) * middle <= room + 0.01)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        (List<LayoutBox> boxes, double height) = LayBlocks(group.Blocks, Column.X, y, width / low);
        page!.Add(column, new ScaledBox(group, new LayoutRect(Column.X, y, width, height * low), low, boxes));
        y += height * low;
        return true;
    }

    /// <summary>Flows some blocks of a container, as <see cref="FlowBlocks"/> flows all of them.</summary>
    private void FlowList(List<Block> blocks)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            switch (blocks[i])
            {
                case Paragraph paragraph:
                    FlowParagraph(paragraph, i + 1 < blocks.Count ? blocks[i + 1] as Paragraph : null, i > 0 ? blocks[i - 1] as Paragraph : null);
                    break;
                case Table table:
                    FlowTable(table);
                    break;
                case ContentControl { Box: { } box } control:
                    FlowBoxedGroup(control, box);
                    break;
                case ContentControl { Paging: { } paging } control:
                    FlowGroup(control, paging);
                    break;
                case ContentControl control:
                    FlowBlocks(control.Blocks);
                    break;
                case FlexContainer flex:
                    FlowFlex(flex);
                    break;
                case GridContainer grid:
                    FlowGrid(grid);
                    break;
            }
        }
    }

    /// <summary>The content for a paragraph, cached by its version unless it shows page fields.</summary>
    private ParagraphContent ContentOf(Paragraph paragraph, Func<Field, string?>? pageField = null)
    {
        ParagraphContent content = BuildContent(paragraph, pageField);
        content.GridStep = GridStepOf(paragraph, content.Format);
        hasFootnotes |= content.HasFootnote;
        if (content.Format.Frame is not null && paragraph.Parent is not Body)
        {
            NoteInlineFloat(paragraph);
        }

        return content;
    }

    private ParagraphContent BuildContent(Paragraph paragraph, Func<Field, string?>? pageField)
    {
        cancellation.ThrowIfCancellationRequested();
        if (notePrefix is { } note && note.Story.Blocks.Count > 0 && note.Story.Blocks[0] == paragraph)
        {
            return bridge.Build(paragraph, pageField ?? pageFieldText, note);
        }

        string? label = paragraph.ListLabel?.Text;
        if (paragraph.LayoutContent is CachedContent cached && cached.Owner == cache && cached.Version == paragraph.Version
            && cached.FormattingVersion == document.FormattingVersion && cached.Label == label && cached.Content.PageFields.Count == 0 && cached.MarksHold)
        {
            return cached.Content;
        }

        ParagraphContent content = bridge.Build(paragraph, pageField ?? pageFieldText);
        paragraph.LayoutContent = new CachedContent(cache, paragraph.Version, document.FormattingVersion, label, content);
        return content;
    }

    /// <summary>A page field's text on the page being filled.</summary>
    private string? PageFieldText(Field field)
    {
        if (IsMarker(field))
        {
            return MarkerText(field);
        }

        if (field.Kind == FieldKind.Formula)
        {
            return PageFormulaText(field);
        }

        if (field.Kind == FieldKind.PageRef)
        {
            // Before the pages are known, the stored result shows; a missing bookmark shows Word's error.
            return pageRefs.Count == 0 ? null
                : FieldCode.Parse(field.Code).Arguments is [string name, ..] && pageRefs.TryGetValue(name, out string? printed) ? printed : "Error! Bookmark not defined.";
        }

        NumberStyle style = section?.PageSetup.PageNumberStyle ?? NumberStyle.Decimal;
        int? number = field.Kind switch
        {
            FieldKind.Page => pageNumber,
            FieldKind.NumPages => totalPages == 0 ? 1 : totalPages,
            FieldKind.SectionPages => section is not null && sectionPages.TryGetValue(section, out int count) ? count : 1,
            _ => null,
        };
        if (number is not { } value)
        {
            return null;
        }

        string code = field.Code;
        if (!code.Contains('\\', StringComparison.Ordinal))
        {
            return field.Kind == FieldKind.Page ? Numbering.Format(value, style) : value.ToString(CultureInfo.InvariantCulture);
        }

        // The field's own switches: a \# number picture, and \* formats such as roman numerals.
        FieldCode parsed = FieldCode.Parse(code);
        string text = parsed.Switch("\\#") is { Length: > 0 } picture ? FieldCode.FormatNumber(value, picture)
            : field.Kind == FieldKind.Page ? Numbering.Format(value, style) : value.ToString(CultureInfo.InvariantCulture);
        return parsed.ApplyGeneralFormat(text);
    }

    /// <summary>
    /// A paragraph's lines at a column width, with their heights and baselines under its line spacing rule. Lines depend on
    /// the content and the width alone, so a content measured and then placed at one width (a table cell, an item) is
    /// broken into lines once.
    /// </summary>
    private static List<PlacedLine> Lines(ParagraphContent content, double width)
    {
        if (content.Broken is { } broken && broken.Width == width && broken.Step == content.GridStep)
        {
            return (List<PlacedLine>)broken.Lines;
        }

        List<PlacedLine> lines = BreakLines(content, width);
        content.Broken = (width, content.GridStep, lines);
        return lines;
    }

    private static List<PlacedLine> BreakLines(ParagraphContent content, double width)
    {
        ResolvedParagraphFormat format = content.Format;
        List<PlacedLine> lines = [];
        if (format.MaxLines > 0)
        {
            // A clamped paragraph is laid out whole at one width, which cuts it after its last line with an ellipsis. Egami keeps
            // the first line's indent in it.
            double start = content.BoxStart(false);
            double box = content.LineWidth(width, false);
            foreach (TextLine clamped in content.Text.Layout((float)box).Lines)
            {
                (double h, double a) = LineHeight(clamped, format, content);
                lines.Add(new PlacedLine(clamped, start, h, a, box));
            }

            return lines;
        }

        // Every line gets the box's width: Egami takes a line's indent off it (the first line's, or with a hanging indent the
        // others') and puts it into the line's left. A right-to-left paragraph indents its lines here instead.
        EgamiParagraph text = content.TextFor(width);
        double? tail = content.TailStop(width);
        LineFlow flow = text.CreateFlow();
        if (!content.TextIndented && format.FirstLineIndent != 0 && content.Text.Style.LineFill == LineFill.Optimal)
        {
            // Optimal filling plans the whole paragraph from its first line: the lines after it lose the first-line indent.
            flow.FollowingWidth = (float)content.LineWidth(width, false);
        }

        while (true)
        {
            bool firstLine = flow.Position == 0;
            double start = content.BoxStart(firstLine);
            double box = content.LineWidth(width, firstLine);
            int from = flow.Position;
            TextLine? line = flow.NextLine((float)box);
            if (line is null)
            {
                break;
            }

            if (tail is double wide && wide > box && !EndsAtBreak(line, text) && TabFollows(text.Text, from))
            {
                // The tail after a right tab past the box stays on the line, when the text before the tab is inside the box.
                flow.Rewind(from);
                if (flow.NextLine((float)wide) is { } longer && EndsAtBreak(longer, text) && LastTab(longer) is { } tab && tab.X <= box + 0.01)
                {
                    (line, box) = (longer, wide);
                }
                else
                {
                    flow.Rewind(from);
                    line = flow.NextLine((float)box)!;
                }
            }

            (double height, double ascent) = LineHeight(line, format, content);
            lines.Add(new PlacedLine(line, start, height, ascent, box));
        }

        return lines;
    }

    /// <summary>Whether the line ends its paragraph or a forced break.</summary>
    private static bool EndsAtBreak(TextLine line, EgamiParagraph text) => line.HardBreak || line.End >= text.Text.Length;

    /// <summary>Whether a tab follows <paramref name="from"/> before the next forced break.</summary>
    private static bool TabFollows(string text, int from)
    {
        int next = text.AsSpan(from).IndexOfAny("\t\n\u2028\u2029");
        return next >= 0 && text[from + next] == '\t';
    }

    private static LayoutRun? LastTab(TextLine line) => line.Runs.LastOrDefault(r => r.Kind == LayoutRunKind.Tab);

    /// <summary>
    /// A line's ascent and descent as Word measures them: each font's hhea ascender with its line gap above, and its
    /// descender, at its size and unrounded (Word's single line of Aptos, Calibri, Arial and Times New Roman, checked
    /// against its PDF export). Egami's line metrics round to whole units as browsers do, which over a page adds up to lines
    /// Word does not have. Lines with an inline object, ruby or emphasis marks keep Egami's ascent where it is taller.
    /// </summary>
    internal static (double Ascent, double Descent) WordMetrics(TextLine line, bool typographic = false)
    {
        double ascent = 0;
        double descent = 0;
        bool placeholder = false;
        foreach (LayoutRun run in line.Runs)
        {
            if (run.Kind == LayoutRunKind.Placeholder)
            {
                placeholder = true;
            }
            else if (run.Glyphs is { Count: > 0 } glyphs)
            {
                Egami.Fonts.Typeface face = glyphs.Font.EffectiveTypeface;
                double scale = glyphs.Font.Size / face.UnitsPerEm;
                Egami.Fonts.VerticalMetrics hhea = face.HheaMetrics;
                Egami.Fonts.VerticalMetrics typo = face.TypoMetrics;
                Egami.Fonts.VerticalMetrics metrics = typographic && typo.Ascent - typo.Descent > 0 ? new(typo.Ascent, typo.Descent, 0)
                    : hhea.Ascent - hhea.Descent > 0 ? hhea : face.WinMetrics;
                ascent = Math.Max(ascent, (metrics.Ascent + Math.Max(0, metrics.LineGap)) * scale);
                descent = Math.Max(descent, -metrics.Descent * scale);
            }
        }

        if (ascent <= 0)
        {
            return (line.Ascent, line.Height - line.Ascent);
        }

        // Ruby and emphasis marks stand beside the text, and Egami's line makes room for them as Word's does.
        bool beside = placeholder || line.AnnotationRuns.Count > 0;
        return (beside ? Math.Max(ascent, line.Ascent) : ascent, beside ? Math.Max(descent, line.Height - line.Ascent) : descent);
    }

    /// <summary>
    /// A line's height and baseline under the paragraph's spacing rule and, for a line on a document grid (a
    /// the content's grid step above 0), rounded up to a whole number of steps with the extra split half above and half below
    /// the line, as Word centres text in its rows (Egami's <c>ParagraphStyle.LineHeightStep</c> does the same).
    /// </summary>
    private static (double Height, double Ascent) LineHeight(TextLine line, ResolvedParagraphFormat format, ParagraphContent content)
    {
        double step = content.GridStep;
        (double height, double ascent) = SpacedLineHeight(line, format, content.Source.Document.TypographicLineMetrics);
        if (step > 0)
        {
            double stepped = Math.Max(1, Math.Ceiling((height / step) - 1e-6)) * step;
            ascent += (stepped - height) / 2;
            height = stepped;
        }

        return (height, ascent);
    }

    /// <summary>
    /// The document grid step for <paramref name="paragraph"/>'s lines, 0 for none. Word snaps the lines of a paragraph that
    /// snaps to the grid (its default) in a section whose grid has lines: a line with auto spacing takes its multiple of the
    /// line pitch, at least spacing whole pitches and exact spacing is not snapped. Lines in table cells snap only under
    /// Word's adjustLineHeightInTable. Footnotes, endnotes and text boxes snap to the grid of the section their reference or
    /// anchor is in, as Word lays them out; headers and footers do not.
    /// </summary>
    private static double GridStepOf(Paragraph paragraph, ResolvedParagraphFormat format)
    {
        if (!format.SnapToGrid || format.LineSpacingRule == LineSpacingRule.Exactly || GridSectionOf(paragraph)?.PageSetup is not { GridLinePitch: double pitch })
        {
            return 0;
        }

        return format.LineSpacingRule is LineSpacingRule.AtLeast or LineSpacingRule.AtLeastCentered ? pitch
            : pitch * (format.LineSpacing <= 0 ? 1 : format.LineSpacing);
    }

    /// <summary>
    /// The section whose document grid <paramref name="paragraph"/> follows, or null where it follows none:
    /// the section's grid has lines with a pitch, and the paragraph is in its body (in table cells only under Word's
    /// adjustLineHeightInTable), or in a footnote, endnote or text box anchored there; headers and footers follow none.
    /// </summary>
    internal static Section? GridSectionOf(Paragraph paragraph)
    {
        bool inCell = false;
        bool inStory = false;
        Node? node = paragraph.Parent;
        while (node is not null and not Body)
        {
            if (node is Cell)
            {
                inCell = true;
            }
            else if (node is NoteStory or TextBoxStory)
            {
                // A note's or text box's own cells follow the same rule as the body's.
                inStory = true;
            }
            else if (!(inStory && node is Inline or Paragraph) && node is not (Row or Table or ContentControl))
            {
                return null;
            }

            node = node.Parent;
        }

        if ((node as Body)?.Section is not { PageSetup: { DocumentGrid: DocumentGridType.Lines or DocumentGridType.LinesAndCharacters or DocumentGridType.SnapToCharacters, GridLinePitch: > 0 } } section
            || (inCell && !paragraph.Document.Settings.WordCompatibility.AdjustLineHeightInTable))
        {
            return null;
        }

        return section;
    }

    private static (double Height, double Ascent) SpacedLineHeight(TextLine line, ResolvedParagraphFormat format, bool typographic)
    {
        (double ascent, double descent) = WordMetrics(line, typographic);
        double natural = ascent + descent;
        switch (format.LineSpacingRule)
        {
            case LineSpacingRule.Exactly:
                {
                    double height = Math.Max(1, format.LineSpacing);

                    // Word keeps the baseline where the text's own proportions put it in the exact height.
                    return (height, natural <= 0 ? height * 0.8 : height * ascent / natural);
                }

            case LineSpacingRule.AtLeastCentered:
                {
                    // CSS's half leading: the space a taller line adds goes half above the text, half below.
                    double height = Math.Max(format.LineSpacing, natural);
                    return (height, ascent + ((height - natural) / 2));
                }

            case LineSpacingRule.AtLeast:
                {
                    double height = Math.Max(format.LineSpacing, natural);
                    return (height, ascent + (height - natural));
                }

            default:
                {
                    double factor = format.LineSpacing <= 0 ? 1 : format.LineSpacing;
                    double height = natural * factor;
                    // Word puts the extra space of a multiple above the text: double spacing moves the first line down.
                    return (height, ascent + (height - natural));
                }
        }
    }

    /// <summary>
    /// Where a paragraph that clears floats starts: below the bottom of each float that wraps text, overlaps the column
    /// below the current position and sits on a side it clears (1 the left, 2 the right, 3 both).
    /// </summary>
    private double ClearedTop(int sides)
    {
        double top = y;
        double middle = Column.X + (Column.Width / 2);
        foreach (PlacedFloat placed in page!.Floats)
        {
            LayoutRect area = placed.Exclusion;
            bool left = area.X + (area.Width / 2) < middle;
            if (placed.Wraps && area.Bottom > top && area.X < Column.X + Column.Width && area.X + area.Width > Column.X && (sides & (left ? 1 : 2)) != 0)
            {
                top = area.Bottom;
            }
        }

        return top;
    }

    private void FlowParagraph(Paragraph paragraph, Paragraph? next, Paragraph? previous)
    {
        ParagraphContent content = ContentOf(paragraph);
        ResolvedParagraphFormat format = content.Format;
        if (content.Vanishes)
        {
            // A deleted paragraph takes no room: a line of no height where the next one's first line will start keeps its
            // balloon's anchor.
            List<PlacedLine> gone = Lines(content, Column.Width);
            if (gone.Count > 0)
            {
                double at = y + (AtColumnTop ? 0 : SpaceBefore(paragraph, format, previous));
                PlacedLine line = gone[0];
                LineBox box = new(content.Source, new LayoutRect(Column.X + line.Indent, at, line.Available, 0), at + line.Ascent, line.Line, content);
                page!.Add(column, new ParagraphBox(content.Source, new LayoutRect(Column.X, at, Column.Width, 0), [box], false, false, []));
            }

            return;
        }

        if (format.PageBreakBefore && !AtPageTop())
        {
            NewPage();
        }

        if (document.Clears is not null && document.Clears.GetValueOrDefault(paragraph) is > 0 and var clear && page is not null && measuring == 0)
        {
            y = Math.Max(y, ClearedTop(clear));
        }

        (double before, double after, double shared) = Spacing(paragraph, format, previous, next);
        if (!AtColumnTop)
        {
            before -= shared;
        }
        else if (document.DiscardsSpaceAtBreaks && !paragraph.RetainedBorders.Space)
        {
            before = 0;
        }

        // A top or bottom border sits its space away from the text and takes its width: the paragraph is that much taller,
        // unless the neighbour has the same borders and Word draws the two as one box.
        if (format.BorderTop is { IsVisible: true } borderTop && !SameBorders(format, previous))
        {
            before += borderTop.Space + borderTop.Width;
        }

        if (format.BorderBottom is { IsVisible: true } borderBottom && !SameBorders(format, next))
        {
            after += borderBottom.Space + borderBottom.Width;
        }

        // Floats anchored here are placed first; text then flows around every float on the page that wraps.
        OwnFloats own = default;
        if (content.Floats.Count > 0)
        {
            int mark = page!.Floats.Count;
            PlaceFloats(content, y + before);
            own = new OwnFloats(page, mark, page.Floats.Count - mark);
        }

        if (WrappingFloats().Count > 0)
        {
            FlowAroundFloats(content, before, after, own);
            return;
        }

        List<PlacedLine> lines = Lines(content, Column.Width);
        int placed = 0;
        bool continued = false;

        // Borders kept at breaks inside the paragraph take their room there too.
        (bool retainTop, bool retainBottom, _) = document.RetainedBorders is null ? default : paragraph.RetainedBorders;
        double keptAbove = retainTop && format.BorderTop is { IsVisible: true } keptTop ? keptTop.Space + keptTop.Width : 0;
        double keptBelow = retainBottom && format.BorderBottom is { IsVisible: true } keptBottom ? keptBottom.Space + keptBottom.Width : 0;
        while (placed < lines.Count)
        {
            if ((continued || AtColumnTop) && page!.Floats.Count > 0 && WrappingFloats().Count > 0)
            {
                // Gone on to a page with floats (a header's floating table): the rest of the paragraph flows around them.
                FlowAroundFloats(content, placed == 0 ? before : 0, after, placed == 0 ? own : default, lines, placed);
                return;
            }

            double top = AtColumnTop && continued ? y + keptAbove : y + (continued ? keptAbove : before);
            int fit = FitLines(lines, placed, top, content);
            if (keptBelow > 0 && placed + fit < lines.Count)
            {
                fit = FitLines(lines, placed, top + keptBelow, content);
            }

            // Keep with next and keep together move the paragraph to the next column when it would otherwise split there.
            bool whole = placed == 0 && fit == lines.Count;
            if (placed == 0 && !NothingBetter && fit < lines.Count && (format.KeepTogether || format.KeepWithNext))
            {
                NextColumnWith(content, before, ref own);
                continue;
            }

            if (placed == 0 && whole && format.KeepWithNext && !NothingBetter && NeighbourBlock(paragraph, forward: true) is { } following
                && !ChainFits(following, top + Height(lines, 0, fit) + after, before + Height(lines, 0, fit) + after,
                    head: content.Breaks.Count == 0 && (NeighbourBlock(paragraph, forward: false) is not Paragraph kept || !kept.GetEffectiveFormat().KeepWithNext)))
            {
                NextColumnWith(content, before, ref own);
                continue;
            }

            if (format.WidowControl && fit < lines.Count - placed)
            {
                // Orphan: one first line alone at the foot of a column goes with the rest.
                if (placed == 0 && fit == 1 && lines.Count > 1 && !NothingBetter)
                {
                    fit = 0;
                }

                // Widow: one last line alone at the top of the next column takes a line along.
                else if (fit > 1 && lines.Count - placed - fit == 1)
                {
                    fit--;

                    // Which can leave one first line alone: then all of it goes on.
                    if (placed == 0 && fit == 1 && !NothingBetter)
                    {
                        fit = 0;
                    }
                }
            }

            // Word 2013 and later never end a page or column with an automatically hyphenated line.
            if (fit > 0 && placed + fit < lines.Count && TrackBottomRule(content) is { } moveLine
                && EndsInAutoHyphen(content, lines[placed + fit - 1].Line))
            {
                if (moveLine || Rebroken(content, lines, placed + fit - 1) is not { } rebroken)
                {
                    fit--;
                }
                else
                {
                    lines = rebroken;
                }
            }

            if (fit == 0)
            {
                // A line that holds only a page or column break stays here, at the foot, as in Word: else the break
                // would come after a page left empty.
                TextLine first = lines[placed].Line;
                bool onlyBreak = placed + 1 < lines.Count && first.Length == 1 && content.TryGetBreak(first.End, out _);
                if (NothingBetter || onlyBreak)
                {
                    // Nothing fits even in an empty column: the line goes here anyway, so layout always moves on.
                    fit = 1;
                }
                else
                {
                    if (placed == 0)
                    {
                        NextColumnWith(content, before, ref own);
                    }
                    else
                    {
                        NextColumn();
                    }

                    continue;
                }
            }

            int breakAt = BreakWithin(content, lines, placed, fit);
            if (breakAt > 0)
            {
                fit = breakAt;
            }

            double height = PlaceParagraphPart(content, lines, placed, fit, top, continued, placed + fit < lines.Count);
            placed += fit;
            y = top + height;
            continued = true;
            if (placed < lines.Count)
            {
                BreakKind kind = breakAt > 0 && content.TryGetBreak(lines[placed - 1].Line.End, out BreakKind at) ? at : BreakKind.Column;
                if (kind == BreakKind.Column)
                {
                    NextColumn();
                }
                else
                {
                    NewPage();
                }
            }
        }

        // A break that ends the paragraph's text breaks after it; the paragraph mark after it takes no line, unless Word's
        // splitPgBreakAndParaMark moves the mark after a page break to the next page, where it takes a line of its own.
        int end = lines.Count > 0 ? lines[^1].Line.End : -1;
        if (end >= content.Text.Text.Length && content.TryGetBreak(end, out BreakKind ending))
        {
            if (ending == BreakKind.Column)
            {
                y += after;
                NextColumn();
            }
            else
            {
                NewPage();
                if (document.Settings.WordCompatibility.SplitPageBreakAndParagraphMark)
                {
                    y += lines[^1].Height + after;
                }
            }

            return;
        }

        y += after;
    }

    /// <summary>
    /// A paragraph's space before and after, and how much of the space before the previous paragraph's space after already
    /// gives. Contextual spacing leaves none between paragraphs of one style, except in table cells under Word's
    /// allowSpaceOfSameStyleInTable. Word puts the larger of the two spaces between paragraphs, unless
    /// doNotUseHTMLParagraphAutoSpacing adds them up, as other formats' documents do.
    /// </summary>
    private (double Before, double After, double Shared) Spacing(Paragraph paragraph, ResolvedParagraphFormat format, Paragraph? previous, Paragraph? next)
    {
        double before = SpaceBefore(paragraph, format, previous);
        double after = SpaceAfter(paragraph, format, next);
        WordCompatibility compatibility = document.Settings.WordCompatibility;
        double shared = 0;
        if (previous is not null && before > 0 && compatibility.SpacesLikeWord && !compatibility.DoNotUseHtmlParagraphAutoSpacing)
        {
            // The paragraph laid out just before is almost always the previous one: its space after is known.
            double above = ReferenceEquals(previous, spaced) ? spacedAfter : SpaceAfter(previous, BuildContent(previous, null).Format, paragraph);
            shared = Math.Min(before, above);
        }

        spaced = paragraph;
        spacedAfter = after;
        return (before, after, shared);
    }

    /// <summary>The paragraph <see cref="Spacing"/> last gave space to, and its space after.</summary>
    private Paragraph? spaced;
    private double spacedAfter;

    private double SpaceBefore(Paragraph paragraph, ResolvedParagraphFormat format, Paragraph? previous)
    {
        if (previous is not null && previous.Style == paragraph.Style && Contextual(paragraph, format))
        {
            return 0;
        }

        return AutoSpaceBefore(paragraph, format) ?? format.SpaceBefore;
    }

    private double SpaceAfter(Paragraph paragraph, ResolvedParagraphFormat format, Paragraph? next)
    {
        if (next is not null && next.Style == paragraph.Style && Contextual(paragraph, format))
        {
            return 0;
        }

        return AutoSpaceAfter(paragraph, format) ?? format.SpaceAfter;
    }

    private bool Contextual(Paragraph paragraph, ResolvedParagraphFormat format)
    {
        return format.ContextualSpacing && !(paragraph.Parent is Cell && document.Settings.WordCompatibility.AllowSpaceOfSameStyleInTable);
    }

    /// <summary>The space Word gives a paragraph with automatic space before (beforeAutospacing), or null where it has none.</summary>
    private double? AutoSpaceBefore(Paragraph paragraph, ResolvedParagraphFormat format)
    {
        WordCompatibility compatibility = document.Settings.WordCompatibility;
        if (!format.SpaceBeforeAuto || !compatibility.SpacesLikeWord)
        {
            return null;
        }

        if (compatibility.DoNotUseHtmlParagraphAutoSpacing)
        {
            return FixedAutoSpaceBefore;
        }

        // As HTML's margins: none at the top of a story or a cell, and none between the items of one list.
        Block? previous = NeighbourBlock(paragraph, forward: false);
        return previous is null || (previous is Paragraph item && SameList(format, item)) ? 0 : HtmlAutoSpace;
    }

    /// <summary>The space Word gives a paragraph with automatic space after (afterAutospacing), or null where it has none.</summary>
    private double? AutoSpaceAfter(Paragraph paragraph, ResolvedParagraphFormat format)
    {
        WordCompatibility compatibility = document.Settings.WordCompatibility;
        if (!format.SpaceAfterAuto || !compatibility.SpacesLikeWord)
        {
            return null;
        }

        if (compatibility.DoNotUseHtmlParagraphAutoSpacing)
        {
            return FixedAutoSpaceAfter;
        }

        Block? next = NeighbourBlock(paragraph, forward: true);
        return (next is null && InCell(paragraph)) || (next is Paragraph item && SameList(format, item)) ? 0 : HtmlAutoSpace;
    }

    /// <summary>Whether a paragraph and its neighbour are items of lists with one definition (Word's abstract numbering).</summary>
    private bool SameList(ResolvedParagraphFormat format, Paragraph other)
    {
        return format.List is { } list && BuildContent(other, null).Format.List is { } theirs && list.Definition == theirs.Definition;
    }

    /// <summary>The block before or after a paragraph in its story, through the content controls around it; null at the story's ends.</summary>
    private static Block? NeighbourBlock(Paragraph paragraph, bool forward)
    {
        Node node = paragraph;
        while (true)
        {
            Node? sibling = forward ? node.NextSibling : node.PreviousSibling;
            while (sibling is not null and not Block)
            {
                sibling = forward ? sibling.NextSibling : sibling.PreviousSibling;
            }

            if (sibling is not null)
            {
                return (Block)sibling;
            }

            if (node.Parent is not ContentControl control)
            {
                return null;
            }

            node = control;
        }
    }

    private static bool InCell(Paragraph paragraph)
    {
        Node? parent = paragraph.Parent;
        while (parent is ContentControl)
        {
            parent = parent.Parent;
        }

        return parent is Cell;
    }

    /// <summary>Word's automatic paragraph spacing, as HTML's, in points.</summary>
    private const double HtmlAutoSpace = 14;

    /// <summary>Automatic space before under Word's doNotUseHTMLParagraphAutoSpacing, in points (ECMA-376 17.15.3).</summary>
    private const double FixedAutoSpaceBefore = 5;

    /// <summary>Automatic space after under Word's doNotUseHTMLParagraphAutoSpacing, in points.</summary>
    private const double FixedAutoSpaceAfter = 10;

    /// <summary>
    /// The room a paragraph's top and bottom borders take in a cell or story: their space and width, none towards a neighbour
    /// with the same borders, which Word draws as one box with it.
    /// </summary>
    private static (double Above, double Below) BorderRoom(ResolvedParagraphFormat format, Paragraph? previous, Paragraph? next)
    {
        double above = format.BorderTop is { IsVisible: true } top && !SameBorders(format, previous) ? top.Space + top.Width : 0;
        double below = format.BorderBottom is { IsVisible: true } bottom && !SameBorders(format, next) ? bottom.Space + bottom.Width : 0;
        return (above, below);
    }

    private static bool SameBorders(ResolvedParagraphFormat format, Paragraph? other)
    {
        if (other is null)
        {
            return false;
        }

        ResolvedParagraphFormat them = other.GetEffectiveFormat();
        return Equals(format.BorderTop, them.BorderTop) && Equals(format.BorderBottom, them.BorderBottom)
            && Equals(format.BorderLeft, them.BorderLeft) && Equals(format.BorderRight, them.BorderRight)
            && format.LeftIndent == them.LeftIndent && format.RightIndent == them.RightIndent;
    }

    /// <summary>The number of lines from <paramref name="start"/> that fit below <paramref name="top"/>.</summary>
    private int FitLines(List<PlacedLine> lines, int start, double top, ParagraphContent content)
    {
        double bottom = ColumnBottom;
        double at = top;
        int count = 0;
        double notes = 0;
        for (int i = start; i < lines.Count; i++)
        {
            // A line with footnote references fits only with its notes at the foot of the page.
            double own = NotesRoom(content, lines[i].Line.Start, lines[i].Line.End);
            notes += own;
            double separator = notes > 0 && page!.NoNotes(column) ? SeparatorHeightOf(page.Section, NoteWidth) : 0;
            if (at + lines[i].Height > bottom - notes - separator + 0.01)
            {
                // A note too long for any page starts below its line and goes on on the next ones.
                if (own > 0 && TooTall(own + SeparatorHeightOf(page!.Section, NoteWidth), lines[i].Height)
                    && at + lines[i].Height <= bottom - (notes - own) - Math.Min(own, LeastNotePart) - separator + 0.01)
                {
                    count++;
                }

                break;
            }

            at += lines[i].Height;
            count++;
        }

        return count;
    }

    /// <summary>
    /// What Word does with an automatically hyphenated line at the foot of a page or column, or null where it hyphenates it
    /// like any line: in compatibility mode 15 without <see cref="WordCompatibility.AllowHyphenationAtTrackBottom"/>, true when
    /// the line moves on whole (<see cref="WordCompatibility.UseWord2013TrackBottomHyphenation"/>), false when the hyphenated
    /// word moves on and the rest of the line stays.
    /// </summary>
    private bool? TrackBottomRule(ParagraphContent content)
    {
        DocumentSettings settings = document.Settings;
        WordCompatibility compatibility = settings.WordCompatibility;
        if (content.Text.Style.Hyphens != Hyphens.Auto || settings.CompatibilityMode < 15 || compatibility.AllowHyphenationAtTrackBottom)
        {
            return null;
        }

        return compatibility.UseWord2013TrackBottomHyphenation;
    }

    /// <summary>Whether a line ends inside a word, where automatic hyphenation broke it: a letter on both sides of its end.</summary>
    private static bool EndsInAutoHyphen(ParagraphContent content, TextLine line)
    {
        string text = content.Text.Text;
        int end = line.End;
        return end > line.Start && end < text.Length && char.IsLetter(text[end - 1]) && char.IsLetter(text[end]);
    }

    /// <summary>
    /// The paragraph's lines with line <paramref name="index"/>, which ends in an automatic hyphen, broken before the
    /// hyphenated word instead, and the lines after it broken again from there; null when the word starts the line, so
    /// there is nothing to keep. Word lays the shortened line out at the full width; here it is laid out at the width of
    /// the text it keeps, which leaves its line positions as Word's.
    /// </summary>
    private static List<PlacedLine>? Rebroken(ParagraphContent content, List<PlacedLine> lines, int index)
    {
        TextLine hyphenated = lines[index].Line;
        string text = content.Text.Text;
        int word = hyphenated.End;
        while (word > hyphenated.Start && char.IsLetter(text[word - 1]))
        {
            word--;
        }

        if (word <= hyphenated.Start || content.Text.Style.LineFill == LineFill.Optimal)
        {
            return null;
        }

        LineFlow flow = (content.Broken is { } broken ? content.TextFor(broken.Width) : content.Text).CreateFlow();
        List<PlacedLine> result = new(lines.Count);
        for (int i = 0; i < index; i++)
        {
            flow.NextLine((float)lines[i].Width);
            result.Add(lines[i]);
        }

        // The width to the hyphenated word's start in the line as laid out; a little less while the line still takes a piece
        // of the word.
        float width = (float)Math.Min(lines[index].Available, XOf(hyphenated, word));
        TextLine? shortened = null;
        for (int attempt = 0; attempt < 6 && width > 0; attempt++)
        {
            shortened = flow.NextLine(width);
            if (shortened is null || shortened.End <= word)
            {
                break;
            }

            flow.Rewind(hyphenated.Start);
            width -= Math.Max(0.5f, (float)(XOf(shortened, shortened.End) - XOf(shortened, word)));
            shortened = null;
        }

        if (shortened is null || shortened.Length == 0)
        {
            return null;
        }

        ResolvedParagraphFormat format = content.Format;
        (double height, double ascent) = LineHeight(shortened, format, content);
        result.Add(new PlacedLine(shortened, lines[index].Indent, height, ascent, lines[index].Available, Broke: width));
        double available = Math.Max(1, lines[^1].Available);
        while (flow.NextLine((float)available) is { } line)
        {
            (height, ascent) = LineHeight(line, format, content);
            result.Add(new PlacedLine(line, content.BoxStart(false), height, ascent, available));
        }

        return result;
    }

    /// <summary>The x, from the line's start, where the glyph of a text index begins; the line's end for an index past it.</summary>
    private static double XOf(TextLine line, int index)
    {
        foreach (LayoutRun run in line.Runs)
        {
            if (run.Glyphs is not { Count: > 0 } glyphs)
            {
                continue;
            }

            for (int i = 0; i < glyphs.Count; i++)
            {
                if (glyphs.Clusters[i] >= index)
                {
                    return glyphs.Positions[i].X;
                }
            }
        }

        return line.Left + line.Width;
    }

    /// <summary>The count of lines up to a page or column break among the lines that fit, or 0 when there is none.</summary>
    private static int BreakWithin(ParagraphContent content, List<PlacedLine> lines, int start, int fit)
    {
        if (content.Breaks.Count == 0)
        {
            return 0;
        }

        for (int i = start; i < start + fit; i++)
        {
            int end = lines[i].Line.End;
            if (i + 1 < lines.Count && content.TryGetBreak(end, out _))
            {
                return i - start + 1;
            }
        }

        return 0;
    }

    private static double Height(List<PlacedLine> lines, int start, int count)
    {
        double height = 0;
        for (int i = start; i < start + count; i++)
        {
            height += lines[i].Height;
        }

        return height;
    }

    /// <summary>A paragraph's floats as placed: the page, where they start among its floats, and how many.</summary>
    private readonly record struct OwnFloats(PageBuilder Page, int Start, int Count);

    /// <summary>
    /// The next column for a paragraph none of whose lines is placed: its floats go on with it, placed again at
    /// <paramref name="before"/> from the new column's top. From a column that has nothing else they stay: they are what
    /// leaves no room there, and would leave none on the next.
    /// </summary>
    private void NextColumnWith(ParagraphContent content, double before, ref OwnFloats own)
    {
        bool stay = NothingBetter;
        NextColumn();
        if (own.Count > 0 && !stay)
        {
            own.Page.Floats.RemoveRange(own.Start, own.Count);
            int mark = page!.Floats.Count;
            PlaceFloats(content, y + before);
            // Placed again, they are still the paragraph's own, and go on once more if it does.
            own = new OwnFloats(page, mark, page.Floats.Count - mark);
        }
    }

    /// <summary>
    /// Whether what keep with next holds after a paragraph fits below <paramref name="top"/>: the first line that follows,
    /// and, for the <paramref name="head"/> of a chain of kept paragraphs, the whole chain where it and the paragraph,
    /// <paramref name="own"/> tall, fit a column together. Word breaks a chain longer than that where the page is full.
    /// </summary>
    private bool ChainFits(Block following, double top, double own, bool head)
    {
        double first = -1, chain = 0;
        Block? block = following;
        for (int depth = 0; block is not null && depth < MaxKeptBlocks; depth++)
        {
            if (block is ContentControl { Box: null } control)
            {
                block = control.Blocks.Count > 0 ? control.Blocks[0] : null;
            }
            else if (block is Paragraph paragraph)
            {
                ParagraphContent content = ContentOf(paragraph);
                if (content.Format.PageBreakBefore)
                {
                    break;
                }

                List<PlacedLine> lines = Lines(content, Column.Width);
                // With widow control two lines go together, and a paragraph of up to three is not split at all.
                int least = !content.Format.WidowControl ? Math.Min(1, lines.Count) : lines.Count <= 3 ? lines.Count : 2;
                double one = content.Format.SpaceBefore + Height(lines, 0, least);
                first = first < 0 ? one : first;
                // A break ends what is kept: what follows it is on another page or column anyway.
                if (!head || !content.Format.KeepWithNext || content.Breaks.Count > 0)
                {
                    chain += one;
                    break;
                }

                chain += content.Format.SpaceBefore + Height(lines, 0, lines.Count) + content.Format.SpaceAfter;
                block = NeighbourBlock(paragraph, forward: true);
            }
            else
            {
                if (block is Table { Rows.Count: > 0 } table && table.GetEffectiveFormat().Position is null)
                {
                    // The header rows and the first row's first line or so.
                    TablePlan plan = Plan(table, Column.X, Column.Width);
                    int header = Math.Min(plan.HeaderRows, plan.Rows.Count - 1);
                    RowPlan row = plan.Rows[header];
                    double least = plan.Rows.Take(header).Sum(r => r.Height) + (row.Format.CantSplit == true ? row.Height : Math.Min(row.Height, 24));
                    first = first < 0 ? least : first;
                    chain += least;
                }

                break;
            }
        }

        if (top + Math.Max(0, first) > ColumnBottom + 0.01)
        {
            return false;
        }

        return top + chain <= ColumnBottom + 0.01 || own + chain > ColumnBottom - page!.Geometry.BodyTop + 0.01;
    }

    /// <summary>How far keep with next looks for what it holds.</summary>
    private const int MaxKeptBlocks = 32;

    /// <summary>Whether the next paragraph's first line fits below <paramref name="top"/> in this column.</summary>
    private bool NextFits(Paragraph next, double top)
    {
        ParagraphContent content = ContentOf(next);
        List<PlacedLine> lines = Lines(content, Column.Width);
        double needed = content.Format.SpaceBefore + (lines.Count > 0 ? lines[0].Height : 0);
        return top + needed <= ColumnBottom + 0.01;
    }

    private bool AtPageTop()
    {
        return page is null || (column == 0 && AtColumnTop && page.ColumnContents(0).Count == 0);
    }

    /// <summary>
    /// How far a paragraph with mirrored indents (<see cref="ResolvedParagraphFormat.MirrorIndents"/>) moves on this page: by
    /// the right indent less the left one where they swap. Word 2013 and later swap them on even pages, so the left indent is
    /// the inside one; older files without <see cref="WordCompatibility.DoNotFlipMirrorIndents"/> swap them on odd pages. The
    /// lines keep their width, so a paragraph split across pages breaks the same on both.
    /// </summary>
    private double MirrorShift(ResolvedParagraphFormat format)
    {
        if (!format.MirrorIndents || page is null || format.LeftIndent == format.RightIndent)
        {
            return 0;
        }

        DocumentSettings settings = document.Settings;
        bool even = page.Number % 2 == 0;
        bool swaps = settings.CompatibilityMode >= 15 || settings.WordCompatibility.DoNotFlipMirrorIndents ? even : !even;
        return swaps ? format.RightIndent - format.LeftIndent : 0;
    }

    private double PlaceParagraphPart(ParagraphContent content, List<PlacedLine> lines, int start, int count, double top, bool continued, bool continues)
    {
        ColumnGeometry geometry = Column;
        List<LineBox> boxes = [];
        double at = top;
        double row = 0;
        double mirror = MirrorShift(content.Format);
        for (int i = start; i < start + count; i++)
        {
            PlacedLine line = lines[i];
            if (!line.Beside)
            {
                at += row;
                row = 0;
            }

            double x = geometry.X + line.Indent + mirror;
            boxes.Add(new LineBox(content.Source, new LayoutRect(x, at, line.Available, line.Height), at + line.Ascent, line.Line, content));
            TakeNotes(content, line.Line.Start, line.Line.End, lineBottom: at + line.Height, lineHeight: line.Height);
            row = Math.Max(row, line.Height);
        }

        double height = at + row - top;
        page!.Add(column, new ParagraphBox(content.Source, new LayoutRect(geometry.X, top, geometry.Width, height), boxes, continued, continues, InlineObjectBoxes(content, boxes)) { MirrorShift = mirror });
        return height;
    }

    /// <summary>
    /// One line of a paragraph with its place in the paragraph; <c>Beside</c> when it sits at the same top as the line before
    /// it, in the next gap beside a float with text on both sides.
    /// </summary>
    private readonly record struct PlacedLine(TextLine Line, double Indent, double Height, double Ascent, double Available, bool Beside = false, double Broke = 0)
    {
        /// <summary>The width the line was broken at, which breaks it again the same.</summary>
        public double Width => Broke > 0 ? Broke : Available;
    }
}
