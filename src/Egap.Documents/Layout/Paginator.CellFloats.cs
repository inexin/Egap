using Egami.Fonts.Layout;

namespace Egap.Documents.Layout;

/// <summary>
/// Floats in table cells, as Word lays them out in compatibility modes 14 and 15 (measured on its PDF export): a picture,
/// shape or floating table anchored in a cell is placed against the cell, the cell's lines wrap around it with text on both
/// sides as in the body, and the row grows to hold the bottom of each float text wraps around (not those behind or in front
/// of the text). Column, margin and text anchors are the cell's text area, page anchors its outer edges, a paragraph or
/// line anchor the paragraph in the cell; the float is kept within the cell's width, and one text wraps around below the
/// cell's top. A floating table in a cell is kept whole. Only Word 2010 and earlier (mode 14 and below) honour
/// <see cref="FloatingPlacement.LayoutInCell"/> off, which places the float on the page as in the body.
/// </summary>
internal sealed partial class Paginator
{
    /// <summary>
    /// A cell being laid out: its edges, top and text area, and its level of nesting from 1, which finds the floats placed in
    /// it (<see cref="AreaOf"/>); level 0 (the default) is outside every cell, and level -1 (<see cref="Story"/>) a header or
    /// footer, whose floating tables its text wraps around. A value passed by reference, so laying out a cell without floats
    /// allocates and copies nothing.
    /// </summary>
    private readonly record struct CellScope(double OuterLeft, double OuterRight, double Top, double TextLeft, double TextWidth, int Level)
    {
        /// <summary>A header or footer being laid out on a page: not a cell, but its text wraps around its floating tables.</summary>
        public static CellScope Story => new(0, 0, 0, 0, 0, -1);

        public bool InCell => Level > 0;

        public bool InStory => Level < 0;
    }

    /// <summary>The floats placed in a cell being laid out.</summary>
    private sealed class CellArea
    {
        /// <summary>Whether the area holds the floats of the cell being laid out at its level, not one laid out before.</summary>
        public bool Active { get; set; }

        /// <summary>Every float placed in the cell.</summary>
        public List<PlacedFloat> Floats { get; } = [];

        /// <summary>The floats the cell's lines wrap around.</summary>
        public List<PlacedFloat> Wrapping { get; } = [];

        /// <summary>The lowest bottom of the floats text wraps around, which the row grows to hold.</summary>
        public double Bottom { get; private set; }

        public void Reset()
        {
            Active = true;
            Bottom = double.NegativeInfinity;
            Floats.Clear();
            Wrapping.Clear();
        }

        /// <summary>Takes away the floats added since the area held <paramref name="floats"/> and <paramref name="wrapping"/> of them.</summary>
        public void Restore(int floats, int wrapping, double bottom)
        {
            Floats.RemoveRange(floats, Floats.Count - floats);
            Wrapping.RemoveRange(wrapping, Wrapping.Count - wrapping);
            Bottom = bottom;
        }

        public void Add(PlacedFloat placed)
        {
            Floats.Add(placed);
            if (placed.Wraps)
            {
                Wrapping.Add(placed);
                Bottom = Math.Max(Bottom, placed.Bounds.Bottom);
            }
        }
    }

    /// <summary>A paragraph's lines wrapped in a cell, their tops and bottom from the paragraph's top.</summary>
    private sealed record WrappedLines(List<PlacedLine> Lines, double[] Tops, double Bottom);

    /// <summary>What laying out floats in cells keeps, made when the first float in a cell is placed.</summary>
    private sealed class CellFloatState
    {
        /// <summary>The areas of the cells being laid out with floats in them, by level of nesting, reused from cell to cell.</summary>
        public List<CellArea> Areas { get; } = [];

        /// <summary>
        /// The lines a paragraph in a cell was wrapped into around the cell's floats when a part of its row ended inside it,
        /// by paragraph: the row's next part goes on with them, as the line it goes on from counts in them.
        /// </summary>
        public Dictionary<ParagraphContent, WrappedLines> WrappedParts { get; } = [];

        /// <summary>
        /// Each paragraph's lines last wrapped in a cell, with the width and floats (from the paragraph's top and left) they
        /// were wrapped around: measuring a cell and placing it wrap the same lines, so the second takes them from here.
        /// </summary>
        public Dictionary<ParagraphContent, (double Width, double[] Floats, WrappedLines Wrapped)> WrapCache { get; } = [];

        /// <summary>The gaps beside a cell's floats, for the line being laid out.</summary>
        public List<(double X, double Width)> Gaps { get; } = [];

        /// <summary>The floating tables of the header or footer being laid out, which its text wraps around.</summary>
        public CellArea? Story { get; set; }
    }

    /// <summary>The floats of a cell and of its page as they are, to go back to when a paragraph's lines do not stay.</summary>
    private readonly record struct CellFloatMark(int Floats, int Wrapping, double Bottom, int OnPage);

    private CellFloatMark MarkFloats(in CellScope cell)
    {
        CellArea? area = AreaOf(cell);
        return new CellFloatMark(area?.Floats.Count ?? 0, area?.Wrapping.Count ?? 0, area?.Bottom ?? double.NegativeInfinity, page?.Floats.Count ?? 0);
    }

    private void RestoreFloats(in CellScope cell, CellFloatMark mark)
    {
        AreaOf(cell)?.Restore(mark.Floats, mark.Wrapping, mark.Bottom);

        // Word 2010's floats placed on the page rather than in the cell.
        if (page is not null && page.Floats.Count > mark.OnPage)
        {
            page.Floats.RemoveRange(mark.OnPage, page.Floats.Count - mark.OnPage);
        }
    }

    /// <summary>Null until a float is placed in a cell, so layout without floats in cells keeps nothing more.</summary>
    private CellFloatState? cellFloats;

    private int cellDepth;

    /// <summary>Starts laying out a cell whose text area is <paramref name="width"/> from <paramref name="x"/> at <paramref name="top"/>.</summary>
    private CellScope EnterCell(CellPlan cell, double x, double top, double width)
    {
        if (cellFloats?.Areas is { } areas && cellDepth < areas.Count)
        {
            // A cell laid out before at this level left its floats; this one has none yet.
            areas[cellDepth].Active = false;
        }

        double left = x - cell.Margins.Left;
        return new CellScope(left, left + cell.Width, top - cell.Margins.Top, x, width, ++cellDepth);
    }

    private void LeaveCell()
    {
        cellDepth--;
        if (cellFloats?.Areas is { } areas && cellDepth < areas.Count)
        {
            areas[cellDepth].Active = false;
        }
    }

    /// <summary>The floats placed so far in the cell being laid out, or null when it has none.</summary>
    private CellArea? AreaOf(in CellScope cell)
    {
        if (cellFloats is not { } state)
        {
            return null;
        }

        return cell.InCell
            ? cell.Level <= state.Areas.Count && state.Areas[cell.Level - 1] is { Active: true } area ? area : null
            : cell.InStory && state.Story is { Active: true } story ? story : null;
    }

    /// <summary>The area for the floats of the cell being laid out, made when its first float is placed.</summary>
    private CellArea Materialize(in CellScope cell)
    {
        List<CellArea> areas = (cellFloats ??= new()).Areas;
        while (areas.Count < cell.Level)
        {
            areas.Add(new CellArea());
        }

        CellArea area = areas[cell.Level - 1];
        if (!area.Active)
        {
            area.Reset();
        }

        return area;
    }

    /// <summary>
    /// A cell's content height with the floats in it: down to the lowest float its text wraps around, when that is below
    /// the text.
    /// </summary>
    private static double WithFloats(double height, double top, CellArea? area)
    {
        return area is { Wrapping.Count: > 0 } ? Math.Max(height, area.Bottom - top) : height;
    }

    /// <summary>The boxes of the floats placed in a cell, among its blocks: those behind the text first, the others last.</summary>
    private static void AddFloatBoxes(List<LayoutBox> blocks, CellArea area)
    {
        int behind = 0;
        // Most cells hold one float, or floats in their stacking order already.
        IEnumerable<PlacedFloat> stacked = area.Floats;
        for (int i = 1; i < area.Floats.Count; i++)
        {
            if (area.Floats[i].Placement.ZOrder < area.Floats[i - 1].Placement.ZOrder)
            {
                stacked = area.Floats.OrderBy(f => f.Placement.ZOrder);
                break;
            }
        }

        foreach (PlacedFloat placed in stacked)
        {
            if (placed.Wrap == WrapMode.BehindText)
            {
                blocks.Insert(behind++, placed.Box);
            }
            else
            {
                blocks.Add(placed.Box);
            }
        }
    }

    /// <summary>
    /// Places a paragraph's floats in the cell it sits in, at the paragraph's top. Measuring places them too (without
    /// laying out a text box's text), for the lines beside them and the row's height.
    /// </summary>
    private void PlaceCellFloats(ParagraphContent content, double paragraphTop, in CellScope cell)
    {
        foreach (FloatingObject anchored in content.Floats)
        {
            if (!anchored.Placement.LayoutInCell && document.Settings.CompatibilityMode < 15)
            {
                // Word 2010 and earlier place a float that is not laid out in the cell on the page, as in the body.
                if (measuring == 0 && page is not null)
                {
                    FloatingObject floating = FitToText(anchored);
                    LayoutRect onPage = FloatBounds(floating.Placement, floating.Width, floating.Height, paragraphTop);
                    page.Floats.Add(new PlacedFloat(floating.Placement, onPage, new ObjectBox(floating.Node, onPage, floating: true, ObjectContent(floating.Node, onPage))));
                }

                continue;
            }

            FloatingObject fitted = FitToText(anchored, cell.TextWidth);
            LayoutRect bounds = CellFloatBounds(fitted.Placement, fitted.Width, fitted.Height, paragraphTop, cell);
            ObjectBox box = new(fitted.Node, bounds, floating: true, measuring > 0 ? null : ObjectContent(fitted.Node, bounds));
            Materialize(cell).Add(new PlacedFloat(fitted.Placement, bounds, box));
        }
    }

    /// <summary>
    /// Places a floating table in the cell it sits in, its top by the paragraph that follows it, whole: it takes no room in
    /// the cell's text, which wraps around it.
    /// </summary>
    private void PlaceCellTable(Table table, TablePosition position, double paragraphTop, in CellScope cell)
    {
        TablePlan probe = Plan(table, 0, cell.TextWidth);
        FloatingPlacement placement = PlacementOf(position);
        LayoutRect bounds = CellFloatBounds(placement, probe.Width, probe.Rows.Sum(r => r.Height), paragraphTop, cell);
        LayoutBox box;
        if (measuring > 0)
        {
            box = new TableBox(table, bounds, []);
        }
        else
        {
            // The position puts the table's edge where it says, in every compatibility mode as Word 2013's layout places a body
            // table (half its left border further right when aligned left or by an offset).
            box = PlaceWholeTable(Plan(table, bounds.X - probe.Left + FloatShift(table, OnPageSide(placement.HorizontalAlignment, page!.Number % 2 == 0)), cell.TextWidth), bounds.Y);
            bounds = box.Bounds;
        }

        Materialize(cell).Add(new PlacedFloat(placement, bounds, box) { Table = position });
    }

    /// <summary>Whether a table in a cell floats there: it has a position and is not in a note or text box (a floating table's cell floats it too).</summary>
    private static bool FloatsInCell(Table table, out TablePosition position)
    {
        position = null!;
        if (table.GetEffectiveFormat().Position is not { } p || !MayFloat(table))
        {
            return false;
        }

        position = p;
        return true;
    }

    /// <summary>Where a float anchored in a cell goes: against the cell, as <see cref="FloatBounds"/> places one against the page.</summary>
    private LayoutRect CellFloatBounds(FloatingPlacement p, double width, double height, double paragraphTop, in CellScope cell)
    {
        double outer = cell.OuterRight - cell.OuterLeft;
        double textRight = cell.TextLeft + cell.TextWidth;
        (double Left, double Span) leftSide = (cell.OuterLeft, cell.TextLeft - cell.OuterLeft);
        (double Left, double Span) rightSide = (textRight, cell.OuterRight - textRight);
        bool even = page is { Number: var number } && number % 2 == 0;
        (double left, double span) = p.HorizontalAnchor switch
        {
            HorizontalAnchor.Page => (cell.OuterLeft, outer),
            HorizontalAnchor.LeftMargin => leftSide,
            HorizontalAnchor.RightMargin => rightSide,
            HorizontalAnchor.InsideMargin => even ? rightSide : leftSide,
            HorizontalAnchor.OutsideMargin => even ? leftSide : rightSide,
            _ => (cell.TextLeft, cell.TextWidth),
        };
        double x = OnPageSide(p.HorizontalAlignment, even) switch
        {
            FloatingAlignment.Start => left,
            FloatingAlignment.Center => left + ((span - width) / 2),
            FloatingAlignment.End => left + span - width,
            _ => left + p.HorizontalOffset,
        };

        // Word keeps the float within the cell: an offset past its right edge brings the float back to end there.
        if (width <= outer)
        {
            x = Math.Max(cell.OuterLeft, Math.Min(x, cell.OuterRight - width));
        }

        double top = p.VerticalAnchor is VerticalAnchor.Paragraph or VerticalAnchor.Line ? paragraphTop : cell.Top;
        double y = p.VerticalAlignment == FloatingAlignment.None ? top + p.VerticalOffset : top;

        // One that text wraps around does not go above the cell's top; one behind or in front of the text may.
        if (p.Wrap is not (WrapMode.BehindText or WrapMode.InFrontOfText))
        {
            y = Math.Max(y, cell.Top);
        }

        return new LayoutRect(x, y, width, height);
    }

    /// <summary>
    /// Places a paragraph's lines wrapped around a cell's floats from <paramref name="firstLine"/>, the first at
    /// <paramref name="from"/> and the others as far below it as they were wrapped, within <paramref name="limit"/> of
    /// <paramref name="top"/> as <see cref="LayBlocksFrom"/> places lines. Returns where the paragraph's lines end and, when
    /// they did not all fit, the line it goes on from.
    /// </summary>
    private (double End, int? Stop) PlaceWrappedLines(Paragraph paragraph, ParagraphContent content, WrappedLines wrapped, List<LayoutBox> boxes, double x, double at, double from, double width, double top, double limit, int firstLine, bool mayPlaceNothing)
    {
        List<PlacedLine> lines = wrapped.Lines;
        double shift = from - (firstLine > 0 && firstLine < wrapped.Tops.Length ? wrapped.Tops[firstLine] : 0);
        List<LineBox> lineBoxes = [];
        double end = from;
        for (int l = firstLine; l < lines.Count; l++)
        {
            PlacedLine line = lines[l];
            double lineTop = wrapped.Tops[l] + shift;
            if (lineTop + line.Height - top > limit + 0.01 && (lineBoxes.Count > 0 || boxes.Count > 0 || l > firstLine || mayPlaceNothing))
            {
                if (lineBoxes.Count > 0)
                {
                    boxes.Add(new ParagraphBox(paragraph, new LayoutRect(x, at, width, end - at), lineBoxes, firstLine > 0, true, InlineObjectBoxes(content, lineBoxes)));
                }

                return (lineTop, l);
            }

            lineBoxes.Add(new LineBox(paragraph, new LayoutRect(x + line.Indent, lineTop, line.Available, line.Height), lineTop + line.Ascent, line.Line, content));
            TakeNotes(content, line.Line.Start, line.Line.End);
            end = Math.Max(end, lineTop + line.Height);
        }

        boxes.Add(new ParagraphBox(paragraph, new LayoutRect(x, at, width, end - at), lineBoxes, firstLine > 0, false, InlineObjectBoxes(content, lineBoxes)));
        return (end, null);
    }

    /// <summary>
    /// A paragraph's lines in a cell around the cell's floats, from <paramref name="top"/>: each row of lines at the gaps
    /// beside them (text on both sides as in the body), or moved below a float in the way; the tops are from
    /// <paramref name="top"/>.
    /// </summary>
    private WrappedLines WrapInCell(ParagraphContent content, double x, double top, double width, CellArea area)
    {
        // The floats from the paragraph's top and left, which with the width decide the lines.
        double[] floats = new double[area.Wrapping.Count * 6];
        for (int i = 0; i < area.Wrapping.Count; i++)
        {
            PlacedFloat f = area.Wrapping[i];
            LayoutRect r = f.Exclusion;
            (floats[i * 6], floats[(i * 6) + 1], floats[(i * 6) + 2], floats[(i * 6) + 3]) = (r.X - x, r.Y - top, r.Width, r.Height);
            (floats[(i * 6) + 4], floats[(i * 6) + 5]) = ((double)f.Wrap, (double)f.Placement.WrapSide);
        }

        CellFloatState state = cellFloats ??= new();
        if (state.WrapCache.TryGetValue(content, out (double Width, double[] Floats, WrappedLines Wrapped) cached) && cached.Width == width && Same(cached.Floats, floats))
        {
            return cached.Wrapped;
        }

        ResolvedParagraphFormat format = content.Format;
        LineFlow flow = content.Text.CreateFlow();
        List<PlacedLine> lines = [];
        List<double> tops = [];
        List<(double X, double Width)> gaps = state.Gaps;
        double rowTop = top;
        double guess = content.MaxFontSize * 1.2;
        while (!flow.IsComplete)
        {
            bool firstLine = flow.Position == 0;
            double indent = firstLine ? format.LeftIndent + format.FirstLineIndent : format.LeftIndent;
            double left = x + indent;
            double available = Math.Max(1, width - indent - format.RightIndent);
            double? moveTo = Available(area.Wrapping, rowTop, guess, left, available, Math.Min(available, 36), gaps);
            if (moveTo is double below && below > rowTop)
            {
                rowTop = below;
                continue;
            }

            if (gaps.Count == 0)
            {
                gaps.Add((left, available));
            }

            int rowLines = 0;
            double rowHeight = 0;
            for (int g = 0; g < gaps.Count && !flow.IsComplete; g++)
            {
                (double gapX, double room) = gaps[format.Bidi ? gaps.Count - 1 - g : g];
                if (content.Text.Style.LineFill == LineFill.Optimal)
                {
                    int next = (g + 1) % gaps.Count;
                    flow.FollowingWidth = gaps.Count > 1 ? (float)(Math.Max(1, gaps[format.Bidi ? gaps.Count - 1 - next : next].Width) + content.IndentOf(false))
                        : content.TextIndented ? null : (float)Math.Max(1, firstLine ? room + format.FirstLineIndent : room);
                }

                // The room is the gap's; Egami takes the line's indent off the width it is given and puts it into the line.
                int start = flow.Position;
                double lineIndent = content.IndentOf(start == 0);
                TextLine? line = flow.NextLine((float)(Math.Max(1, room) + lineIndent));
                if (line is null)
                {
                    break;
                }

                if ((g < gaps.Count - 1 || rowLines > 0) && line.Width > room + 0.01)
                {
                    // Word leaves a gap empty when the next word does not fit in it, and goes on in the next gap (the next row after the
                    // last; only a row with nothing in it yet takes a line too wide for its last gap).
                    flow.Rewind(start);
                    continue;
                }

                (double height, double ascent) = LineHeight(line, format, content);
                lines.Add(new PlacedLine(line, gapX - lineIndent - x, height, ascent, Math.Max(1, room) + lineIndent, rowLines > 0));
                tops.Add(rowTop - top);
                rowLines++;
                rowHeight = Math.Max(rowHeight, height);
            }

            if (rowLines == 0)
            {
                break;
            }

            guess = rowHeight;
            rowTop += rowHeight;
        }

        WrappedLines wrapped = new(lines, [.. tops], rowTop - top);
        state.WrapCache[content] = (width, floats, wrapped);
        return wrapped;

        static bool Same(double[] a, double[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (Math.Abs(a[i] - b[i]) > 1e-9)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
