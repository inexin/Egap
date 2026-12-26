namespace Egap.Documents.Layout;

/// <summary>A column of a page's body: its left edge and width.</summary>
internal readonly record struct ColumnGeometry(double X, double Width);

/// <summary>A section's page geometry: page size, body area and columns.</summary>
internal sealed record Geometry(double PageWidth, double PageHeight, double BodyLeft, double BodyTop, double BodyRight, double BodyBottom, IReadOnlyList<ColumnGeometry> Columns)
{
    // Word's defaults: US Letter, 1 inch margins, header and footer half an inch from the edge.
    // A page is at most 14 400 points on a side, as PDF allows; a larger size read from a file is held to that.
    public static double WidthOf(Section section) => Math.Clamp(section.PageSetup.PageWidth ?? 612, 1, MaxPageSide);

    public static double HeightOf(Section section) => Math.Clamp(section.PageSetup.PageHeight ?? 792, 1, MaxPageSide);

    private const double MaxPageSide = 14400;

    /// <summary>A page's geometry; <paramref name="number"/> decides which side the margins go on when they are mirrored.</summary>
    public static Geometry Of(Section section, int number, double? top = null, double? bottom = null)
    {
        PageSetup setup = section.PageSetup;
        DocumentSettings settings = section.Document.Settings;
        double width = WidthOf(section);
        double height = HeightOf(section);
        double gutter = setup.Gutter ?? 0;
        double marginLeft = setup.MarginLeft ?? 72;
        double marginRight = setup.MarginRight ?? 72;
        double gutterTop = 0;
        if (settings.GutterAtTop)
        {
            gutterTop = gutter;
        }
        else
        {
            marginLeft += gutter;
        }

        if (settings.MirrorMargins && number % 2 == 0)
        {
            (marginLeft, marginRight) = (marginRight, marginLeft);
        }

        double left = marginLeft;
        double right = width - marginRight;
        if (right - left < 18)
        {
            right = left + 18;
        }

        double bodyTop = top ?? Math.Abs(setup.MarginTop ?? 72) + gutterTop;
        double bodyBottom = bottom ?? height - Math.Abs(setup.MarginBottom ?? 72);
        if (bodyBottom - bodyTop < 18)
        {
            bodyBottom = bodyTop + 18;
        }

        return new Geometry(width, height, left, bodyTop, right, bodyBottom, ColumnsOf(setup, left, right - left));
    }

    private static List<ColumnGeometry> ColumnsOf(PageSetup setup, double left, double width)
    {
        List<ColumnGeometry> columns = [];
        if (setup.EqualColumnWidths == false && setup.Columns is { Count: > 0 } given)
        {
            double x = left;
            // At most as many as a page of equal columns has.
            foreach (TextColumn column in given.Take(45))
            {
                columns.Add(new ColumnGeometry(x, Math.Max(9, column.Width)));
                x += column.Width + column.SpaceAfter;
            }

            return columns;
        }

        int count = Math.Clamp(setup.ColumnCount ?? 1, 1, 45);
        double spacing = count == 1 ? 0 : setup.ColumnSpacing ?? 36;
        double each = Math.Max(9, (width - (spacing * (count - 1))) / count);
        for (int i = 0; i < count; i++)
        {
            columns.Add(new ColumnGeometry(left + (i * (each + spacing)), each));
        }

        return columns;
    }
}

/// <summary>A footnote on a page, or the part of one that goes from <see cref="Start"/> as far as <see cref="Limit"/>.</summary>
internal readonly record struct NotePart(Footnote Note, Paginator.Cursor Start = default, double? Limit = null);

/// <summary>A page being filled: its geometry, the blocks placed in each column, its header and footer.</summary>
internal sealed class PageBuilder
{
    private readonly List<(IReadOnlyList<ColumnGeometry> Columns, double Top, List<List<LayoutBox>> Contents)> bands = [];
    private double bandLimit = double.PositiveInfinity;

    public PageBuilder(Section section, int number, bool firstOfSection)
    {
        Section = section;
        Number = number;
        FirstOfSection = firstOfSection;
        Geometry = Geometry.Of(section, number);
        StartColumns(Geometry, Geometry.BodyTop);
    }

    public Section Section { get; }

    public int Number { get; }

    public bool FirstOfSection { get; }

    /// <summary>Whether this is a blank page put in so the next section starts on an odd or even page, or so a section's page count comes out even or odd.</summary>
    public bool Inserted { get; set; }

    /// <summary>Whether this is its section's last page, once the section's text has all been laid out.</summary>
    public bool Last { get; set; }

    public Geometry Geometry { get; private set; }

    public AreaBox? Header { get; set; }

    /// <summary>The floating objects placed on this page.</summary>
    public List<PlacedFloat> Floats { get; } = [];

    /// <summary>How many of <see cref="Floats"/>, the first ones, the header, footer and margin boxes placed.</summary>
    public int StoryFloats { get; set; }

    /// <summary>Those the header placed, and the footer.</summary>
    public List<PlacedFloat> HeaderFloats { get; } = [];

    public List<PlacedFloat> FooterFloats { get; } = [];

    /// <summary>Takes a header's or footer's floats off the page, before another takes its place.</summary>
    public void RemoveStoryFloats(List<PlacedFloat> floats)
    {
        foreach (PlacedFloat placed in floats)
        {
            int at = Floats.FindIndex(f => ReferenceEquals(f, placed));
            if (at >= 0)
            {
                Floats.RemoveAt(at);
                StoryFloats -= at < StoryFloats ? 1 : 0;
            }
        }

        floats.Clear();
    }

    /// <summary>Counts the floats from <paramref name="from"/> on as a header's or footer's, among the story floats.</summary>
    public void TakeStoryFloats(List<PlacedFloat> floats, int from)
    {
        floats.AddRange(Floats.Skip(from));
        Floats.RemoveRange(from, Floats.Count - from);
        Floats.InsertRange(StoryFloats, floats);
        StoryFloats += floats.Count;
    }

    /// <summary>Whether the body's text goes over those floats, which leave it no room on this page or any like it.</summary>
    public bool OverStories { get; set; }

    public AreaBox? Footer { get; set; }

    /// <summary>The margin boxes, laid out in the page margins.</summary>
    public List<AreaBox> MarginBoxes { get; } = [];

    /// <summary>The columns of the band being filled (a continuous section break starts a new band on the same page).</summary>
    public IReadOnlyList<ColumnGeometry> Columns => bands[^1].Columns;

    /// <summary>Starts a band of columns at <paramref name="top"/>, for the page's first section or a continuous break.</summary>
    public void StartColumns(Geometry geometry, double top)
    {
        Geometry = Geometry with { Columns = geometry.Columns };

        // Single columns one after the other share a stack of notes; else the notes so far stay below the new ones.
        if (columnNotes.Length != 1 || geometry.Columns.Count != 1)
        {
            notesBelow = NotesReach;
            columnNotes = new NoteStack?[geometry.Columns.Count];
        }

        bands.Add((geometry.Columns, top, [.. geometry.Columns.Select(_ => new List<LayoutBox>())]));
        bandLimit = double.PositiveInfinity;
    }

    /// <summary>Makes the columns of the band being filled no taller than <paramref name="height"/>, to balance them.</summary>
    public void LimitBand(double height) => bandLimit = bands[^1].Top + height;

    /// <summary>How far down the band being filled its columns' contents reach, column by column.</summary>
    public IEnumerable<double> BandHeights() => bands[^1].Contents.Select(c => c.Count == 0 ? 0 : c.Max(b => b.Bounds.Bottom) - bands[^1].Top);

    /// <summary>Moves the body down and up around the header and footer laid out on this page.</summary>
    public void SetBodyLimits(double top, double bottom)
    {
        Geometry = Geometry with { BodyTop = top, BodyBottom = bottom };
        if (bands.Count == 1)
        {
            bands[0] = (bands[0].Columns, top, bands[0].Contents);
        }
    }

    public double ColumnTop(int column) => bands[^1].Top;

    public double ColumnBottom(int column) => Math.Min(Geometry.BodyBottom - notesBelow - (columnNotes[column]?.Height ?? 0), bandLimit);

    /// <summary>
    /// A stack of footnotes at the foot of the body, under its separator: across the body for a single column, across its
    /// column for one of several. <see cref="Below"/> is the height the stacks of earlier columns take under it.
    /// </summary>
    private sealed class NoteStack(int column, double x, double width, double below)
    {
        public int Column { get; } = column;

        public double X { get; } = x;

        public double Width { get; } = width;

        public double Below { get; } = below;

        public List<NotePart> Notes { get; } = [];

        public double Height { get; set; }
    }

    private readonly List<NoteStack> noteStacks = [];
    private readonly HashSet<Footnote> noted = [];

    // The stacks of the columns of the band being filled.
    private NoteStack?[] columnNotes = [];
    private double notesBelow;

    /// <summary>The height at the foot of the body that footnotes of any column reach.</summary>
    public double NotesReach => columnNotes.Length == 0 ? notesBelow : notesBelow + columnNotes.Max(s => s?.Height ?? 0);

    /// <summary>Whether a footnote is at the foot of this page.</summary>
    public bool HasNote(Footnote note) => noted.Contains(note);

    /// <summary>Whether a column has no footnote at its foot yet, so the next one brings the separator.</summary>
    public bool NoNotes(int column) => columnNotes[column] is not { Notes.Count: > 0 };

    /// <summary>The width of the footnotes at a column's foot.</summary>
    public double NotesWidth(int column) => Columns.Count > 1 ? Columns[column].Width : Geometry.BodyRight - Geometry.BodyLeft;

    /// <summary>Puts a footnote at a column's foot, <paramref name="height"/> tall with the separator it brings.</summary>
    public void AddNote(int column, Footnote note, double height, NotePart? part = null)
    {
        if (columnNotes[column] is not { } stack)
        {
            stack = columnNotes[column] = new NoteStack(column, Columns.Count > 1 ? Columns[column].X : Geometry.BodyLeft, NotesWidth(column), notesBelow);
            noteStacks.Add(stack);
        }

        stack.Notes.Add(part ?? new NotePart(note));
        stack.Height += height;
        noted.Add(note);
    }

    /// <summary>A column's footnotes as they are, to go back to when what follows is not kept.</summary>
    public (int Count, double Height) MarkNotes(int column) => columnNotes[column] is { } stack ? (stack.Notes.Count, stack.Height) : (0, 0);

    public void RestoreNotes(int column, (int Count, double Height) mark)
    {
        if (columnNotes[column] is not { } stack)
        {
            return;
        }

        for (int i = stack.Notes.Count - 1; i >= mark.Count; i--)
        {
            noted.Remove(stack.Notes[i].Note);
            stack.Notes.RemoveAt(i);
        }

        stack.Height = mark.Height;
    }

    public List<LayoutBox> ColumnContents(int column) => bands[^1].Contents[column];

    public void Add(int column, LayoutBox box) => bands[^1].Contents[column].Add(box);

    public PageLayout Build(int index, Paginator paginator)
    {
        List<LayoutBox> boxes = [];
        if (Header is not null)
        {
            boxes.Add(Header);
        }

        foreach ((IReadOnlyList<ColumnGeometry> columns, double top, List<List<LayoutBox>> contents) in bands)
        {
            for (int c = 0; c < columns.Count; c++)
            {
                List<LayoutBox> blocks = contents[c];
                double bottom = blocks.Count == 0 ? top : blocks.Max(b => b.Bounds.Bottom);
                boxes.Add(new AreaBox(PageArea.Body, Section.Body, new LayoutRect(columns[c].X, top, columns[c].Width, Math.Max(0, bottom - top)), blocks));
            }
        }

        List<PlacedFloat> floating = [];
        foreach (NoteStack stack in noteStacks)
        {
            if (stack.Notes.Count == 0)
            {
                continue;
            }

            // Footnotes stack up from the separator at the foot of the body.
            double top = Geometry.BodyBottom - stack.Below - stack.Height;
            List<LayoutBox> notes = [];
            double at = top + paginator.SeparatorHeightOf(Section, stack.Width);
            if (Section.NoteSeparator is { Blocks.Count: > 0 } separator)
            {
                notes.AddRange(paginator.LaySeparator(separator, stack.X, top, stack.Width));
            }

            foreach (NotePart note in stack.Notes)
            {
                // A note's page fields and floating objects are those of the page it is on.
                (List<LayoutBox> blocks, double height) = paginator.LayNoteOn(this, stack.Column, note, stack.X, at, stack.Width, floating);
                notes.AddRange(blocks);
                at += height;
            }

            boxes.Add(new AreaBox(PageArea.Notes, Section.NoteSeparator, new LayoutRect(stack.X, top, stack.Width, stack.Height), notes));
        }

        if (Footer is not null)
        {
            boxes.Add(Footer);
        }

        boxes.AddRange(MarginBoxes);

        // In their stacking order, the header's and footer's below the body's.
        boxes.AddRange(Floats.Take(StoryFloats).OrderBy(f => f.Placement.ZOrder).Select(f => f.Box));
        boxes.AddRange(Floats.Skip(StoryFloats).Concat(floating).OrderBy(f => f.Placement.ZOrder).Select(f => f.Box));

        NumberStyle style = Section.PageSetup.PageNumberStyle ?? NumberStyle.Decimal;
        return new PageLayout(index, Numbering.Format(Number, style), Section, Geometry.PageWidth, Geometry.PageHeight, boxes)
        {
            IsInserted = Inserted,
            NumberValue = Number,
            NumberStyle = style,
        };
    }
}

/// <summary>Headers, footers and tables.</summary>
internal sealed partial class Paginator
{
    /// <summary>
    /// The header or footer a page shows: the section's own or, when it has none of that kind, the one before it. A blank
    /// page the layout added shows the blank pages' where a section has one (its own or one before it), and a section's last
    /// page the last page's where the section has one of its own, over the others.
    /// </summary>
    private HeaderFooter? StoryFor(Section current, bool header, bool first, bool even, bool blank = false, bool last = false)
    {
        if (blank && Inherited(current, header ? HeaderFooterKind.HeaderBlank : HeaderFooterKind.FooterBlank) is { } blankStory)
        {
            return blankStory;
        }

        if (last && current.HeadersFooters[header ? HeaderFooterKind.HeaderLast : HeaderFooterKind.FooterLast] is { } lastStory)
        {
            return lastStory;
        }

        HeaderFooterKind kind = (header, first, even) switch
        {
            (true, true, _) => HeaderFooterKind.HeaderFirst,
            (true, _, true) => HeaderFooterKind.HeaderEven,
            (true, _, _) => HeaderFooterKind.HeaderPrimary,
            (false, true, _) => HeaderFooterKind.FooterFirst,
            (false, _, true) => HeaderFooterKind.FooterEven,
            _ => HeaderFooterKind.FooterPrimary,
        };
        return Inherited(current, kind);
    }

    /// <summary>The section's header or footer of <paramref name="kind"/> or, when it has none, the nearest section's before it.</summary>
    private HeaderFooter? Inherited(Section current, HeaderFooterKind kind)
    {
        if (inherited is null)
        {
            inherited = new(document.Sections.Count);
            HeaderFooter?[] before = [];
            foreach (Section each in document.Sections)
            {
                HeaderFooterCollection own = each.HeadersFooters;
                if (own.Count > 0)
                {
                    before = [.. Kinds.Select(k => own[k] ?? (before.Length == 0 ? null : before[(int)k]))];
                }

                inherited[each] = before;
            }
        }

        return inherited.TryGetValue(current, out HeaderFooter?[]? stories) && stories.Length > 0 ? stories[(int)kind] : null;
    }

    private static readonly HeaderFooterKind[] Kinds = Enum.GetValues<HeaderFooterKind>();

    /// <summary>Each section's headers and footers by kind, its own or the nearest before it; empty while no section has any.</summary>
    private Dictionary<Section, HeaderFooter?[]>? inherited;

    /// <summary>
    /// Lays out again the header and footer of a page found to be blank or its section's last after its text was laid out,
    /// when that gives it another header or footer. The body keeps the room it was given: the new header or footer stands
    /// where the old one did, its top (a header's) or its bottom (a footer's) at the same distance from the page's edge.
    /// </summary>
    private void RelayHeaderFooter(PageBuilder target, Section? shown = null)
    {
        Section stories = shown ?? target.Section;
        Section current = target.Section;
        PageSetup setup = current.PageSetup;
        bool first = target.FirstOfSection && setup.DifferentFirstPage == true;
        bool even = document.Settings.EvenAndOddHeaders && target.Number % 2 == 0;
        Geometry geometry = target.Geometry;
        double width = geometry.BodyRight - geometry.BodyLeft;
        HeaderFooter? header = StoryFor(stories, header: true, first, even, target.Inserted, target.Last);
        if (!ReferenceEquals(header, target.Header?.Node))
        {
            target.Header = null;
            target.RemoveStoryFloats(target.HeaderFloats);
            if (header is not null)
            {
                double from = setup.HeaderDistance ?? 36;
                int floats = target.Floats.Count;
                (List<LayoutBox> blocks, double height, _) = LayHeaderFooter(header, geometry.BodyLeft, from, width);
                target.TakeStoryFloats(target.HeaderFloats, floats);
                target.Header = new AreaBox(PageArea.Header, header, new LayoutRect(geometry.BodyLeft, from, width, height), blocks);
            }
        }

        HeaderFooter? footer = StoryFor(stories, header: false, first, even, target.Inserted, target.Last);
        if (!ReferenceEquals(footer, target.Footer?.Node))
        {
            target.Footer = null;
            target.RemoveStoryFloats(target.FooterFloats);
            if (footer is not null)
            {
                double distance = setup.FooterDistance ?? 36;
                measuring++;
                (_, double height, _) = LayHeaderFooter(footer, geometry.BodyLeft, 0, width);
                measuring--;
                double from = geometry.PageHeight - distance - height;
                int floats = target.Floats.Count;
                (List<LayoutBox> blocks, _, _) = LayHeaderFooter(footer, geometry.BodyLeft, from, width);
                target.TakeStoryFloats(target.FooterFloats, floats);
                target.Footer = new AreaBox(PageArea.Footer, footer, new LayoutRect(geometry.BodyLeft, from, width, height), blocks);
            }
        }
    }

    private void LayHeadersAndFooters(PageBuilder target)
    {
        Section current = target.Section;
        PageSetup setup = current.PageSetup;
        bool first = target.FirstOfSection && setup.DifferentFirstPage == true;
        bool even = document.Settings.EvenAndOddHeaders && target.Number % 2 == 0;
        Geometry geometry = target.Geometry;
        double top = geometry.BodyTop;
        double bottom = geometry.BodyBottom;
        double width = geometry.BodyRight - geometry.BodyLeft;

        if (StoryFor(current, header: true, first, even) is { } header)
        {
            double from = setup.HeaderDistance ?? 36;
            (List<LayoutBox> blocks, double height, _) = LayHeaderFooter(header, geometry.BodyLeft, from, width);
            target.HeaderFloats.AddRange(target.Floats);
            target.Header = new AreaBox(PageArea.Header, header, new LayoutRect(geometry.BodyLeft, from, width, height), blocks);

            // The body starts below the header when the header reaches past the top margin, unless the margin is exact (negative).
            if ((setup.MarginTop ?? 72) >= 0)
            {
                top = Math.Max(top, from + height);
            }
        }

        if (StoryFor(current, header: false, first, even) is { } footer)
        {
            double distance = setup.FooterDistance ?? 36;
            measuring++;
            (List<LayoutBox> measure, double height, _) = LayHeaderFooter(footer, geometry.BodyLeft, 0, width);
            measuring--;
            double from = geometry.PageHeight - distance - height;
            int floats = target.Floats.Count;
            (List<LayoutBox> blocks, double laid, bool wrapped) = LayHeaderFooter(footer, geometry.BodyLeft, from, width);
            for (int pass = 0; pass < 3 && wrapped && Math.Abs(laid - height) > 0.01; pass++)
            {
                // Its text wraps around a floating table placed on the page differently where it stands than where it was
                // measured: laid out again to end at the same place.
                height = laid;
                from = geometry.PageHeight - distance - height;
                target.Floats.RemoveRange(floats, target.Floats.Count - floats);
                (blocks, laid, wrapped) = LayHeaderFooter(footer, geometry.BodyLeft, from, width);
            }

            target.Footer = new AreaBox(PageArea.Footer, footer, new LayoutRect(geometry.BodyLeft, from, width, height), blocks);
            target.FooterFloats.AddRange(target.Floats.Skip(floats));
            _ = measure;
            if ((setup.MarginBottom ?? 72) >= 0)
            {
                bottom = Math.Min(bottom, from);
            }
        }

        target.SetBodyLimits(top, Math.Max(top + 18, bottom));
        LayMarginBoxes(target, first: target.FirstOfSection);
        target.StoryFloats = target.Floats.Count;
    }

    /// <summary>
    /// Lays out the section's margin boxes in the page margins, as CSS Paged Media places them: corners in the margin
    /// squares, the boxes of an edge side by side between them, sized by their content, each centred across the margin's
    /// depth, or at the top, middle or bottom of a side.
    /// </summary>
    private void LayMarginBoxes(PageBuilder target, bool first)
    {
        MarginBoxCollection all = target.Section.MarginBoxes;
        if (all.Count == 0)
        {
            return;
        }

        Geometry g = target.Geometry;
        double left = g.BodyLeft;
        double right = g.PageWidth - g.BodyRight;
        double top = g.BodyTop;
        double bottom = g.PageHeight - g.BodyBottom;
        double across = g.BodyRight - g.BodyLeft;
        double down = g.BodyBottom - g.BodyTop;
        Dictionary<MarginBoxPosition, (double, double, double)> sizes = [];
        foreach (MarginBoxPosition position in Enum.GetValues<MarginBoxPosition>())
        {
            if (all.For(position, first) is not { Blocks.Count: > 0 } box)
            {
                continue;
            }

            (double x, double y, double w, double h) = position switch
            {
                MarginBoxPosition.TopLeftCorner => (0, 0, left, top),
                MarginBoxPosition.TopRightCorner => (g.BodyRight, 0, right, top),
                MarginBoxPosition.BottomRightCorner => (g.BodyRight, g.BodyBottom, right, bottom),
                MarginBoxPosition.BottomLeftCorner => (0, g.BodyBottom, left, bottom),
                MarginBoxPosition.TopLeft or MarginBoxPosition.TopCenter or MarginBoxPosition.TopRight
                    => At(Along(position - MarginBoxPosition.TopLeft, Sizes(MarginBoxPosition.TopLeft, MarginBoxPosition.TopCenter, MarginBoxPosition.TopRight, true), left, across), 0, top),
                MarginBoxPosition.BottomLeft or MarginBoxPosition.BottomCenter or MarginBoxPosition.BottomRight
                    => At(Along(MarginBoxPosition.BottomLeft - position, Sizes(MarginBoxPosition.BottomLeft, MarginBoxPosition.BottomCenter, MarginBoxPosition.BottomRight, true), left, across), g.BodyBottom, bottom),
                MarginBoxPosition.LeftTop or MarginBoxPosition.LeftMiddle or MarginBoxPosition.LeftBottom
                    => Down(Along(MarginBoxPosition.LeftTop - position, Sizes(MarginBoxPosition.LeftTop, MarginBoxPosition.LeftMiddle, MarginBoxPosition.LeftBottom, false), top, down), 0, left),
                _ => Down(Along(position - MarginBoxPosition.RightTop, Sizes(MarginBoxPosition.RightTop, MarginBoxPosition.RightMiddle, MarginBoxPosition.RightBottom, false), top, down), g.BodyRight, right),
            };
            if (box.Region is { } region)
            {
                (x, y, w, h) = (region.X, region.Y, region.Width, region.Height);
            }

            if (w <= 0 || h <= 0)
            {
                continue;
            }

            measuring++;
            double height = LayStory(box, x, 0, w).Height;
            measuring--;
            double offset = box.Region is { } placed ? placed.Align switch
            {
                "after" => h - height,
                "center" => (h - height) / 2,
                _ => 0,
            } : position switch
            {
                MarginBoxPosition.LeftTop or MarginBoxPosition.RightTop => 0,
                MarginBoxPosition.LeftBottom or MarginBoxPosition.RightBottom => h - height,
                _ => (h - height) / 2,
            };
            (List<LayoutBox> blocks, _) = LayStory(box, x, y + offset, w);
            target.MarginBoxes.Add(new AreaBox(PageArea.MarginBox, box, new LayoutRect(x, y, w, h), blocks));
        }

        // How much room each of an edge's three boxes asks for, in order from its start: the widest line along the top
        // and bottom (max-content), the height down the sides; 0 for a box with no content. Measured once per edge.
        (double, double, double) Sizes(MarginBoxPosition start, MarginBoxPosition middle, MarginBoxPosition end, bool across)
        {
            if (!sizes.TryGetValue(start, out (double, double, double) found))
            {
                double depth = start == MarginBoxPosition.RightTop ? right : left;
                found = (Measure(all.For(start, first), across, depth), Measure(all.For(middle, first), across, depth), Measure(all.For(end, first), across, depth));
                sizes[start] = found;
            }

            return found;
        }

        double Measure(MarginBox? box, bool across, double depth)
        {
            if (box is not { Blocks.Count: > 0 })
            {
                return 0;
            }

            measuring++;
            try
            {
                return Math.Max(1, across ? MaxContentWidth(box) : LayStory(box, 0, 0, Math.Max(1, depth)).Height);
            }
            finally
            {
                measuring--;
            }
        }

        // A box's start and length along its edge, as CSS Paged Media 3 section 5.3.2 resolves boxes of auto size: the
        // middle box centred and sized against twice the larger side box, the side boxes sharing the rest; without a middle
        // box, the two side boxes share the edge in proportion to what they ask for.
        static (double, double) Along(int index, (double Start, double Middle, double End) asked, double start, double length)
        {
            if (asked.Middle > 0)
            {
                double sides = 2 * Math.Max(asked.Start, asked.End);
                double middle = sides > 0 ? length * asked.Middle / (asked.Middle + sides) : length;
                double side = (length - middle) / 2;
                return index switch
                {
                    0 => (start, side),
                    1 => (start + side, middle),
                    _ => (start + length - side, side),
                };
            }

            double total = asked.Start + asked.End;
            double first = total > 0 ? length * asked.Start / total : length / 2;
            return index == 0 ? (start, first) : (start + first, length - first);
        }

        static (double, double, double, double) At((double Start, double Length) along, double y, double depth) => (along.Start, y, along.Length, depth);

        static (double, double, double, double) Down((double Start, double Length) along, double x, double width) => (x, along.Start, width, along.Length);
    }

    /// <summary>The width of a margin box's widest line laid out with no wrapping (CSS's max-content width).</summary>
    private double MaxContentWidth(MarginBox box)
    {
        double widest = 0;
        foreach (Block block in Flatten(box.Blocks))
        {
            if (block is not Paragraph paragraph)
            {
                return double.MaxValue / 4;
            }

            ParagraphContent content = ContentOf(paragraph);
            double indents = content.Format.LeftIndent + content.Format.RightIndent;
            foreach (Egami.Fonts.Layout.TextLine line in content.Text.Layout(1e6f).Lines)
            {
                widest = Math.Max(widest, line.Width + indents);
            }
        }

        return widest;
    }

    /// <summary>Lays a header, footer or other story's blocks out in one column without page breaks.</summary>
    private (List<LayoutBox> Blocks, double Height) LayStory(BlockContainer story, double x, double top, double width)
    {
        return LayBlocks(story.Blocks, x, top, width);
    }

    /// <summary>
    /// Lays a header or footer out on the page being filled, its floating tables placed on the page (see
    /// <see cref="PlaceStoryTable"/>); also whether its text wrapped around one.
    /// </summary>
    private (List<LayoutBox> Blocks, double Height, bool Wrapped) LayHeaderFooter(HeaderFooter story, double x, double top, double width)
    {
        if (cellFloats?.Story is { } before)
        {
            before.Active = false;
        }

        (List<LayoutBox> blocks, double height) = LayBlocks(story.Blocks, x, top, width, CellScope.Story);
        bool wrapped = false;
        if (cellFloats?.Story is { } after)
        {
            wrapped = after is { Active: true, Wrapping.Count: > 0 };
            after.Active = false;
        }

        return (blocks, height, wrapped);
    }

    /// <summary>The blocks with every content control's blocks in its place, as layout reads them.</summary>
    private static IEnumerable<Block> Flatten(IEnumerable<Block> blocks)
    {
        foreach (Block block in blocks)
        {
            if (block is ContentControl { Box: null } control)
            {
                foreach (Block inner in Flatten(control.Blocks))
                {
                    yield return inner;
                }
            }
            else
            {
                yield return block;
            }
        }
    }

    /// <summary>The height blocks take in one column of <paramref name="width"/>, laid out without page breaks.</summary>
    private double MeasureBlocks(IEnumerable<Block> blocks, double width)
    {
        measuring++;
        try
        {
            return LayBlocks(blocks, 0, 0, width).Height;
        }
        finally
        {
            measuring--;
        }
    }

    /// <summary>
    /// Lays blocks out in one column without page breaks, content controls' blocks in their place. In a cell
    /// (<paramref name="cell"/>), floats are placed in the cell and the lines wrap around them.
    /// </summary>
    private (List<LayoutBox> Blocks, double Height) LayBlocks(IEnumerable<Block> story, double x, double top, double width, in CellScope cell = default)
    {
        List<LayoutBox> boxes = [];
        double at = top;

        // The space after the paragraph just laid out, which Word lets the next paragraph's space before take in.
        double shared = 0;
        WordCompatibility compatibility = document.Settings.WordCompatibility;
        bool larger = compatibility.SpacesLikeWord && !compatibility.DoNotUseHtmlParagraphAutoSpacing;
        using IEnumerator<Block> rest = Flatten(story).GetEnumerator();
        Block? previous = null;
        for (Block? block = rest.MoveNext() ? rest.Current : null, next; block is not null; previous = block, block = next)
        {
            next = rest.MoveNext() ? rest.Current : null;
            switch (block)
            {
                case Paragraph paragraph:
                    {
                        ParagraphContent content = ContentOf(paragraph);
                        ResolvedParagraphFormat format = content.Format;
                        double before = SpaceBefore(paragraph, format, previous as Paragraph);
                        double after = SpaceAfter(paragraph, format, next as Paragraph);
                        (double above, double below) = BorderRoom(format, previous as Paragraph, next as Paragraph);
                        at += before - Math.Min(before, shared) + above;
                        shared = larger ? after : 0;
                        after += below;
                        if (content.Floats.Count > 0 && (page is not null || cell.InCell))
                        {
                            // A header's logo is placed on the page like the body's; a cell's float in the cell.
                            PlaceFloats(content, at, cell);
                        }

                        // Around a cell's floats each line has its own top, from the paragraph's.
                        WrappedLines? wrapped = AreaOf(cell) is { Wrapping.Count: > 0 } area ? WrapInCell(content, x, at, width, area) : null;
                        List<PlacedLine> lines = wrapped?.Lines ?? Lines(content, width);
                        double[]? tops = wrapped?.Tops;
                        if (measuring > 0)
                        {
                            // Measuring needs only the height: the lines' heights, without boxes for them.
                            if (wrapped is not null)
                            {
                                at += wrapped.Bottom;
                            }
                            else
                            {
                                foreach (PlacedLine line in lines)
                                {
                                    at += line.Height;
                                }
                            }

                            at += after;
                            break;
                        }

                        List<LineBox> lineBoxes = [];
                        double lineTop = at;
                        for (int l = 0; l < lines.Count; l++)
                        {
                            PlacedLine line = lines[l];
                            double from = tops is null ? lineTop : at + tops[l];
                            lineBoxes.Add(new LineBox(paragraph, new LayoutRect(x + line.Indent, from, line.Available, line.Height), from + line.Ascent, line.Line, content));
                            lineTop = tops is null ? lineTop + line.Height : Math.Max(lineTop, from + line.Height);
                            if (hasFootnotes)
                            {
                                TakeNotes(content, line.Line.Start, line.Line.End, bodyOnly: true);
                            }
                        }

                        boxes.Add(new ParagraphBox(paragraph, new LayoutRect(x, at, width, lineTop - at), lineBoxes, false, false, InlineObjectBoxes(content, lineBoxes)));
                        at = lineTop + after;
                        break;
                    }

                case Table floating when cell.InCell && FloatsInCell(floating, out TablePosition position):
                    {
                        PlaceCellTable(floating, position, at, cell);
                        break;
                    }

                case Table floating when cell.InStory && page is not null && floating.GetEffectiveFormat().Position is { } position:
                    {
                        PlaceStoryTable(floating, position, x, at, width);
                        break;
                    }

                case Table table when measuring > 0:
                    {
                        // Measuring needs only the height: the plan, without placing every nested cell again.
                        at += Plan(table, x, width).Rows.Sum(r => r.Height);
                        shared = 0;
                        break;
                    }

                case Table table:
                    {
                        TableBox box = LayTable(table, x, at, width);
                        boxes.Add(box);
                        at = box.Bounds.Bottom;
                        shared = 0;
                        break;
                    }

                default:
                    {
                        if (LayWhole(block, x, at, width, out double height) is { } box)
                        {
                            boxes.Add(box);
                        }

                        at += height;
                        shared = 0;
                        break;
                    }
            }
        }

        return (boxes, at - top);
    }
}
