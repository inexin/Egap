namespace Egap.Documents.Layout;

/// <summary>
/// Boxes around blocks: a group with a <see cref="ContentControl.Box"/> flows its blocks inside its padding and borders and
/// breaks across columns and pages, drawn open at each break (CSS box-decoration-break: slice); flex and grid containers and
/// boxed groups laid out whole where nothing breaks (cells, headers, text boxes, items); and content widths for sizing.
/// </summary>
internal sealed partial class Paginator
{
    /// <summary>A boxed group being flowed: where its part in the current column started.</summary>
    /// <summary>A boxed group being flowed; its sides are <c>offset</c> and <c>gap</c> in from its column's.</summary>
    private sealed class OpenBox(ContentControl group, BoxStyle style, double offset, double width, double gap)
    {
        public ContentControl Group { get; } = group;

        public BoxStyle Style { get; } = style;

        public double Offset { get; } = offset;

        public double Gap { get; } = gap;

        /// <summary>The box's left edge in the column its part is in.</summary>
        public double X { get; set; }

        public double Width { get; set; } = width;

        public List<LayoutBox> Contents { get; set; } = [];

        public int Start { get; set; }

        public double Top { get; set; }

        public bool Continued { get; set; }
    }

    private readonly List<OpenBox> openBoxes = [];

    // The room boxed groups being flowed take from the column on each side.
    private double insetLeft;
    private double insetRight;

    // Where the footnote being drawn at the page's foot stands, which its floating objects are placed by: the page's last
    // band of columns need not be the one the note was met in.
    private ColumnGeometry? noteColumn;

    /// <summary>The column being filled, less the room open boxed groups take at the sides.</summary>
    private ColumnGeometry Column
    {
        get
        {
            ColumnGeometry full = noteColumn ?? page!.Columns[column];
            return insetLeft == 0 && insetRight == 0 ? full : new ColumnGeometry(full.X + insetLeft, Math.Max(1, full.Width - insetLeft - insetRight));
        }
    }

    /// <summary>The outer width a box asks for in <paramref name="available"/>: its width, or all of it, never more.</summary>
    private static double OuterWidth(BoxStyle? box, double available)
    {
        double width = box?.Width switch
        {
            { Unit: WidthUnit.Points, Value: > 0 } points => points.Value,
            { Unit: WidthUnit.Percent, Value: > 0 } percent => available * percent.Value / 100,
            _ => available,
        };
        return Math.Clamp(width, Math.Min(available, box?.Horizontal ?? 0), Math.Max(1, available));
    }

    /// <summary>
    /// Flows a group with a box: its padding and borders narrow the column for its blocks, and each column or page it reaches
    /// gets a <see cref="ContainerBox"/> holding its part.
    /// </summary>
    private void FlowBoxedGroup(ContentControl group, BoxStyle box)
    {
        GroupPaging? paging = group.Paging;
        if (paging is not null && (paging.KeepTogether || paging.ShowEntire || paging.EnsureSpace is not null) && !NothingBetter)
        {
            // Kept together or asking for room: the whole box moves on when it lacks it, before any of it is placed.
            measuring++;
            LayWhole(group, 0, 0, Column.Width, out double height);
            measuring--;
            double room = ColumnBottom - y;
            double full = ColumnBottom - page!.Geometry.BodyTop;
            if ((paging.EnsureSpace is double need && room < need) || ((paging.KeepTogether || paging.ShowEntire) && height > room + 0.01 && (height <= full + 0.01 || paging.ShowEntire)))
            {
                NextColumn();
            }
        }

        double top = y + TopMargin(box);
        y = top;
        ColumnGeometry outer = Column;
        double width = OuterWidth(box, Math.Max(1, outer.Width - box.MarginsX));
        ColumnGeometry whole = page!.Columns[column];
        double offset = outer.X + box.MarginLeft - whole.X;
        OpenBox open = new(group, box, offset, width, whole.Width - offset - width);
        StartPart(open, top, continued: false);
        y += box.InsetTop;
        double left = box.MarginLeft + box.InsetLeft;
        double right = box.InsetRight + (outer.Width - box.MarginLeft - width);
        insetLeft += left;
        insetRight += right;
        openBoxes.Add(open);
        try
        {
            if (paging is not null && (paging.StopPaging || paging.ScaleToFit))
            {
                FlowGroup(group, paging with { KeepTogether = false, ShowEntire = false, EnsureSpace = null });
            }
            else
            {
                FlowBlocks(group.Blocks);
            }
        }
        finally
        {
            openBoxes.Remove(open);
            insetLeft -= left;
            insetRight -= right;
        }

        y += box.InsetBottom;
        if (!open.Continued && y - open.Top < box.MinHeight)
        {
            // display-align moves the content down in a box taller than it.
            double room = open.Top + box.MinHeight - y;
            if (box.ContentAlignment is VerticalAlignment.Center or VerticalAlignment.Bottom && open.Contents.Count > open.Start)
            {
                double down = box.ContentAlignment == VerticalAlignment.Center ? room / 2 : room;
                for (int i = open.Start; i < open.Contents.Count; i++)
                {
                    open.Contents[i] = Shift(open.Contents[i], down);
                }
            }

            y = open.Top + box.MinHeight;
        }

        EndPart(open, y, continues: false);
        y += box.MarginBottom;
    }

    /// <summary>A box's top margin where it starts: left out at the top of a column, except where the document starts.</summary>
    private double TopMargin(BoxStyle? box)
    {
        return box is null || box.MarginTop == 0 || (AtColumnTop && (pages.Count > 1 || column > 0)) ? 0 : box.MarginTop;
    }

    private void StartPart(OpenBox open, double top, bool continued)
    {
        ColumnGeometry whole = page!.Columns[column];
        open.X = whole.X + open.Offset;
        if (open.Style.Width is not { Unit: WidthUnit.Points, Value: > 0 })
        {
            open.Width = Math.Max(1, whole.Width - open.Offset - open.Gap);
        }

        open.Contents = page.ColumnContents(column);
        open.Start = open.Contents.Count;
        open.Top = top;
        open.Continued = continued;
    }

    /// <summary>Wraps what the box's part holds in the column so far in its <see cref="ContainerBox"/>.</summary>
    private static void EndPart(OpenBox open, double bottom, bool continues)
    {
        List<LayoutBox> inside = open.Contents.GetRange(open.Start, open.Contents.Count - open.Start);
        open.Contents.RemoveRange(open.Start, inside.Count);
        open.Contents.Add(new ContainerBox(open.Group, new LayoutRect(open.X, open.Top, open.Width, Math.Max(0, bottom - open.Top)), open.Style, inside, open.Continued, continues));
    }

    /// <summary>Before the flow moves to another column or page: each open box's part ends at the column's foot.</summary>
    private void BreakBoxes()
    {
        if (openBoxes.Count == 0 || page is null)
        {
            return;
        }

        // The innermost first, so an outer box's part holds the inner one's.
        double bottom = page.ColumnBottom(column);
        for (int i = openBoxes.Count - 1; i >= 0; i--)
        {
            EndPart(openBoxes[i], bottom, continues: true);
        }
    }

    /// <summary>After the flow moved to another column or page: each open box starts a new part at its top.</summary>
    private void ResumeBoxes()
    {
        foreach (OpenBox open in openBoxes)
        {
            StartPart(open, y, continued: true);
        }
    }

    /// <summary>
    /// Lays a flex or grid container or a boxed group out whole at <paramref name="top"/>, without page breaks; null for other
    /// blocks. Measuring takes the height from the plan without placing the items.
    /// </summary>
    private ContainerBox? LayWhole(Block block, double x, double top, double width, out double height)
    {
        BoxStyle? margins = block switch
        {
            FlexContainer flex => flex.Box,
            GridContainer grid => grid.Box,
            ContentControl group => group.Box,
            _ => null,
        };
        x += margins?.MarginLeft ?? 0;
        top += margins?.MarginTop ?? 0;
        width = Math.Max(1, width - (margins?.MarginsX ?? 0));
        ContainerBox? result;
        switch (block)
        {
            case FlexContainer flex:
                {
                    FlexPlan plan = PlanFlex(flex, width);
                    height = plan.Height;
                    result = measuring > 0 ? null : PlaceFlexWhole(plan, x, top);
                    break;
                }

            case GridContainer grid:
                {
                    GridPlan plan = PlanGrid(grid, width);
                    height = plan.Height;
                    result = measuring > 0 ? null : PlaceGridWhole(plan, x, top);
                    break;
                }

            case ContentControl { Box: { } box } group:
                {
                    double outer = OuterWidth(box, width);
                    (List<LayoutBox> blocks, double inner) = LayBlocks(group.Blocks, x + box.InsetLeft, top + box.InsetTop, Math.Max(1, outer - box.Horizontal));
                    height = Math.Max(box.MinHeight, inner + box.Vertical);
                    result = measuring > 0 ? null : new ContainerBox(group, new LayoutRect(x, top, outer, height), box, blocks, false, false);
                    break;
                }

            default:
                height = 0;
                return null;
        }

        height += margins?.MarginsY ?? 0;
        return result;
    }

    /// <summary>A container's narrowest and widest content widths, its blocks' widest of each (CSS min-content and max-content).</summary>
    private (double Min, double Max) ContentWidths(BlockContainer container)
    {
        return IntrinsicOf(container.Blocks);
    }

    private (double Min, double Max) IntrinsicOf(IEnumerable<Block> blocks)
    {
        double min = 0;
        double max = 0;
        foreach (Block block in blocks)
        {
            (double blockMin, double blockMax) = IntrinsicOf(block);
            min = Math.Max(min, blockMin);
            max = Math.Max(max, blockMax);
        }

        return (min, max);
    }

    private (double Min, double Max) IntrinsicOf(Block block)
    {
        switch (block)
        {
            case Paragraph paragraph:
                {
                    ParagraphContent content = ContentOf(paragraph);
                    (double min, double max) = content.Intrinsic();
                    double indents = content.Format.LeftIndent + content.Format.RightIndent + Math.Max(0, content.Format.FirstLineIndent);
                    return (min + indents, max + indents);
                }

            case Table nested:
                return (36, nested.Grid?.Sum() ?? Math.Max(36, NestedWidth(nested) ?? 144));

            case ContentControl { Box: { } box } group:
                {
                    (double min, double max) = IntrinsicOf(group.Blocks);
                    return WithMargins(box, Fixed(box, (min + box.Horizontal, max + box.Horizontal)));
                }

            case ContentControl group:
                return IntrinsicOf(group.Blocks);

            case FlexContainer flex:
                {
                    FlexLayout layout = flex.Layout;
                    double min = 0, max = 0;
                    int count = 0;
                    foreach (FlexItem item in flex.Items)
                    {
                        (double itemMin, double itemMax) = ItemIntrinsic(item, item.Box);
                        if (layout.IsRow)
                        {
                            min = layout.Wrap == FlexWrap.NoWrap ? min + itemMin : Math.Max(min, itemMin);
                            max += itemMax;
                        }
                        else
                        {
                            min = Math.Max(min, itemMin);
                            max = Math.Max(max, itemMax);
                        }

                        count++;
                    }

                    if (layout.IsRow && count > 1)
                    {
                        max += layout.ColumnGap * (count - 1);
                        if (layout.Wrap == FlexWrap.NoWrap)
                        {
                            min += layout.ColumnGap * (count - 1);
                        }
                    }

                    double extra = flex.Box?.Horizontal ?? 0;
                    return WithMargins(flex.Box, Fixed(flex.Box, (min + extra, max + extra)));
                }

            case GridContainer grid:
                {
                    // Each column's widest single-column item, summed: what the grid needs with nothing wrapped and with all wrapped.
                    GridPlacement placement = PlacementFor(grid);
                    double[] mins = new double[placement.Columns];
                    double[] maxes = new double[placement.Columns];
                    for (int c = 0; c < placement.Columns; c++)
                    {
                        GridTrack track = placement.ColumnTrack(c);
                        if (track.Min.Unit == GridTrackUnit.Points)
                        {
                            mins[c] = maxes[c] = track.Min.Value;
                        }
                    }

                    foreach (GridSlot slot in placement.Slots.Where(s => s.ColumnSpan == 1))
                    {
                        (double itemMin, double itemMax) = ItemIntrinsic(slot.Item, slot.Item.Box);
                        mins[slot.Column] = Math.Max(mins[slot.Column], itemMin);
                        maxes[slot.Column] = Math.Max(maxes[slot.Column], itemMax);
                    }

                    double gaps = grid.Layout.ColumnGap * Math.Max(0, placement.Columns - 1);
                    double extra = (grid.Box?.Horizontal ?? 0) + gaps;
                    return WithMargins(grid.Box, Fixed(grid.Box, (mins.Sum() + extra, maxes.Sum() + extra)));
                }

            default:
                return (0, 0);
        }
    }

    /// <summary>An item's narrowest and widest outer widths: its content's with its borders and padding, or its own width.</summary>
    private (double Min, double Max) ItemIntrinsic(BlockContainer item, BoxStyle? box)
    {
        (double min, double max) = ContentWidths(item);
        double extra = box?.Horizontal ?? 0;
        return WithMargins(box, Fixed(box, (min + extra, max + extra)));
    }

    /// <summary>Widths with the box's margins across added.</summary>
    private static (double Min, double Max) WithMargins(BoxStyle? box, (double Min, double Max) widths)
    {
        double margins = box?.MarginsX ?? 0;
        return (widths.Min + margins, widths.Max + margins);
    }

    /// <summary>A box's own width in points, where it gives one, for both its narrowest and widest.</summary>
    private static (double Min, double Max) Fixed(BoxStyle? box, (double Min, double Max) content)
    {
        return box?.Width is { Unit: WidthUnit.Points, Value: > 0 } width ? (width.Value, width.Value) : content;
    }

    /// <summary>The height an item's blocks take at an outer width, with its borders and padding and its least height.</summary>
    private double ItemHeight(BlockContainer item, BoxStyle? box, double outerWidth)
    {
        double inner = Math.Max(1, outerWidth - (box?.Horizontal ?? 0));
        return Math.Max(box?.MinHeight ?? 0, MeasureBlocks(item.Blocks, inner) + (box?.Vertical ?? 0));
    }

    /// <summary>An item laid out in its box at <paramref name="bounds"/>.</summary>
    private ItemBox LayItem(BlockContainer item, BoxStyle? box, LayoutRect bounds)
    {
        double left = box?.InsetLeft ?? 0, top = box?.InsetTop ?? 0;
        (List<LayoutBox> blocks, _) = LayBlocks(item.Blocks, bounds.X + left, bounds.Y + top, Math.Max(1, bounds.Width - (box?.Horizontal ?? 0)));
        return new ItemBox(item, bounds, box, blocks);
    }

    /// <summary>An item of a line or row being split across columns or pages: where it is across, and how far its blocks got.</summary>
    private sealed class SplitItem(BlockContainer item, BoxStyle? box, double x, double width)
    {
        public BlockContainer Item { get; } = item;

        public BoxStyle? Box { get; } = box;

        /// <summary>Where the item starts across, in the column being filled; it moves with the column.</summary>
        public double X { get; set; } = x;

        public double Width { get; } = width;

        public Cursor Cursor { get; set; }

        public bool Done { get; set; }

        public bool Started { get; set; }

        /// <summary>The grid rows the item covers; an item starts below those whose last row is above its first.</summary>
        public int FirstRow { get; init; }

        public int LastRow { get; init; }
    }

    /// <summary>The least room a line or row is split into; with less, it moves on whole.</summary>
    private const double MinSplitRoom = 36;

    /// <summary>
    /// Places a flex line's or grid rows' items across columns and pages, each item's blocks breaking where the room ends
    /// (as Chromium fragments them): each part is as tall as the room, open at the break, and the last parts as tall as the
    /// tallest of them. Of rows tied by a spanning item, an item starts once those of the rows above it are done, below
    /// them. The items are in row order. The parts go into the list <paramref name="placed"/> gives;
    /// <paramref name="endPart"/> ends the container's part at the foot of the column and moves on to the next.
    /// </summary>
    /// <returns>The y the line or row ends at.</returns>
    private double SplitBand(List<SplitItem> items, double top, Func<List<LayoutBox>> placed, Action endPart, double rowGap = 0)
    {
        double at = top;
        double columnX = Column.X;
        int lastStart = items.Count == 0 ? 0 : items[^1].FirstRow;
        int firstOpen = 0;
        while (true)
        {
            // At the top of a column every item places something; elsewhere an item may wait for the next part.
            bool atTop = NothingBetter && placed().Count == 0;
            while (firstOpen < items.Count && items[firstOpen].Done)
            {
                firstOpen++;
            }

            // The footnotes of the lines a part takes are put at the column's foot as they are laid. A part that reaches
            // into them is laid again in less, halving towards the most room whose lines and notes both fit.
            double bottomBefore = ColumnBottom;
            NoteMark notes = MarkNotes();
            (Cursor Cursor, bool Done)[]? before = hasFootnotes ? [.. items.Skip(firstOpen).Select(i => (i.Cursor, i.Done))] : null;
            double room = bottomBefore - at, fitting = Math.Min(MinSplitRoom, room), overflowing = room;
            bool settled = false;
            List<(SplitItem Item, List<LayoutBox> Blocks, double Top, double Height)> parts;
            for (bool first = true; ; first = false)
            {
                double foot0 = at + room;
                parts = [];

                // The highest last row of the items not done, which rows below wait for; and the items done in this part, taken
                // as rows below them start, with how far down they reach.
                int waitingFor = int.MaxValue;
                PriorityQueue<double, int>? ended = null;
                double above = double.NegativeInfinity;
                for (int i = firstOpen; i < items.Count; i++)
                {
                    SplitItem split = items[i];
                    if (split.FirstRow > waitingFor)
                    {
                        break;
                    }

                    if (split.Done)
                    {
                        continue;
                    }

                    while (ended is not null && ended.TryPeek(out double bottom, out int row) && row < split.FirstRow)
                    {
                        above = Math.Max(above, bottom);
                        ended.Dequeue();
                    }

                    double itemTop = double.IsNegativeInfinity(above) ? at : above + rowGap;
                    bool below = itemTop > at + 0.01;
                    BoxStyle? box = split.Box;
                    double insetTop = split.Started ? 0 : box?.InsetTop ?? 0;
                    double inner = Math.Max(1, split.Width - (box?.Horizontal ?? 0));
                    (List<LayoutBox> blocks, double used, Cursor? stop) = below && foot0 - itemTop <= 0.01
                        ? ([], 0, split.Cursor)
                        : LayBlocksFrom(split.Item.Blocks, split.X + (box?.InsetLeft ?? 0), itemTop + insetTop, inner,
                            Math.Max(1, foot0 - itemTop - insetTop - (box?.InsetBottom ?? 0)), split.Cursor, mayPlaceNothing: !atTop || below, splitTables: true);
                    if (below && blocks.Count == 0 && stop is not null)
                    {
                        // No room for any of it under the rows above: it starts in the next part.
                        waitingFor = Math.Min(waitingFor, split.LastRow);
                        continue;
                    }

                    double height = insetTop + used + (stop is null ? box?.InsetBottom ?? 0 : 0);
                    parts.Add((split, blocks, itemTop, height));
                    split.Cursor = stop ?? default;
                    split.Done = stop is null;
                    if (!split.Done)
                    {
                        waitingFor = Math.Min(waitingFor, split.LastRow);
                    }
                    else if (split.LastRow < lastStart)
                    {
                        (ended ??= new()).Enqueue(itemTop + height, split.LastRow);
                    }
                }

                if (before is null || settled)
                {
                    break;
                }

                bool fits = ColumnBottom >= bottomBefore - 0.01 || parts.All(p => p.Top + p.Height <= ColumnBottom + 0.01);
                if (fits && first)
                {
                    break;
                }

                (fitting, overflowing) = fits ? (room, overflowing) : (fitting, room);
                if (overflowing - fitting > MinSplitRoom / 3)
                {
                    room = (fitting + overflowing) / 2;
                }
                else if (fits)
                {
                    break;
                }
                else
                {
                    (room, settled) = (fitting, true);
                }

                RestoreNotes(notes);
                for (int i = 0; i < before.Length; i++)
                {
                    (items[firstOpen + i].Cursor, items[firstOpen + i].Done) = before[i];
                }
            }

            if (!atTop && parts.All(p => p.Blocks.Count == 0 && !p.Item.Done))
            {
                // Nothing of what is left of the line fits here: it starts the next part.
                RestoreNotes(notes);
                endPart();
                at = y;
                columnX = FollowColumn(items, columnX);
                continue;
            }

            bool finished = items.All(i => i.Done);
            double foot = finished ? parts.Count == 0 ? at : parts.Max(p => p.Top + p.Height) : at + room;

            // Items with rows below them end together with the others of their last row; the rest reach the part's foot.
            Dictionary<int, double>? rowFeet = null;
            foreach ((SplitItem split, _, double itemTop, double height) in parts)
            {
                if (split.Done && split.LastRow < lastStart)
                {
                    rowFeet ??= [];
                    rowFeet[split.LastRow] = Math.Max(rowFeet.GetValueOrDefault(split.LastRow), itemTop + height);
                }
            }

            foreach ((SplitItem split, List<LayoutBox> blocks, double itemTop, _) in parts)
            {
                double end = split.Done && split.LastRow < lastStart ? rowFeet![split.LastRow] : foot;
                placed().Add(new ItemBox(split.Item, new LayoutRect(split.X, itemTop, split.Width, Math.Max(0, end - itemTop)), split.Box, blocks, split.Started, !split.Done));
                split.Started = true;
            }

            if (finished)
            {
                return foot;
            }

            endPart();
            at = y;
            columnX = FollowColumn(items, columnX);
        }
    }

    /// <summary>Moves split items across with the column a part went on to: the next column of the page, or the first of the next.</summary>
    private double FollowColumn(List<SplitItem> items, double columnX)
    {
        double shift = Column.X - columnX;
        foreach (SplitItem split in items)
        {
            split.X += shift;
        }

        return Column.X;
    }

    /// <summary>The offset of the first box and the space between boxes when <paramref name="free"/> is shared out by <paramref name="alignment"/>.</summary>
    private static (double Before, double Between) Distribute(LayoutAlignment alignment, double free, int count)
    {
        if (free <= 0 || count == 0)
        {
            return (0, 0);
        }

        return alignment switch
        {
            LayoutAlignment.End => (free, 0),
            LayoutAlignment.Center => (free / 2, 0),
            LayoutAlignment.SpaceBetween => count > 1 ? (0, free / (count - 1)) : (0, 0),
            LayoutAlignment.SpaceAround => (free / count / 2, free / count),
            LayoutAlignment.SpaceEvenly => (free / (count + 1), free / (count + 1)),
            _ => (0, 0),
        };
    }

    /// <summary>Where a box of <paramref name="size"/> goes in <paramref name="room"/> by <paramref name="alignment"/>.</summary>
    private static double Align(LayoutAlignment alignment, double room, double size)
    {
        return alignment switch
        {
            LayoutAlignment.End => room - size,
            LayoutAlignment.Center => (room - size) / 2,
            _ => 0,
        };
    }
}
