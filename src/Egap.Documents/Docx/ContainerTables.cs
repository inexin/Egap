using Egap.Documents.Layout;
using Egap.Documents.Word;

namespace Egap.Documents.Docx;

/// <summary>
/// Flex and grid containers and boxed groups as Word tables, for formats without such containers: a
/// borderless table whose cells hold copies of the items' blocks, each cell with its item's background, borders and padding.
/// A row container is one row, its items wrapped onto more rows where their widths say so; a column container is a row per
/// item; a grid keeps its columns, spans and empty cells. Rounded corners and shadows have no place in a table and are left out.
/// </summary>
internal static class ContainerTables
{
    /// <summary>The most empty cells a grid's table is written with as it is; past them, unused rows and columns are left out.</summary>
    private const int MaxEmptyCells = 1000;

    /// <summary>The table for a flex or grid container, or a one-cell table for a boxed group's blocks; null for other blocks.</summary>
    public static Table? For(Block block, double textWidth)
    {
        textWidth = Available(block, textWidth);
        return block switch
        {
            FlexContainer flex => Flex(flex, textWidth),
            GridContainer grid => Grid(grid, textWidth),
            ContentControl { Box: { } box } group => Boxed(group, box, textWidth),
            _ => null,
        };
    }

    /// <summary>The text width of the section a block is in: what percentages and fractions share.</summary>
    public static double TextWidth(Block block)
    {
        PageSetup? setup = (block.GetAncestor<Body>()?.Section ?? (block.Document.Sections.Count > 0 ? block.Document.Sections[0] : null))?.PageSetup;
        return Math.Max(36, (setup?.PageWidth ?? 612) - (setup?.MarginLeft ?? 72) - (setup?.MarginRight ?? 72));
    }

    /// <summary>
    /// The width there is for a block: inside a table cell the cell's, in a section of columns a column's, else the text width.
    /// </summary>
    private static double Available(Block block, double textWidth)
    {
        if (block.GetAncestor<Cell>() is { Parent: Row { Parent: Table table } row } cell)
        {
            double width = Width(cell.Format.Width ?? default, textWidth) ?? 0;
            if (width == 0 && table.Grid is { } grid)
            {
                int column = row.Format.GridBefore ?? 0;
                for (int i = 0; row.Cells[i] != cell; i++)
                {
                    column += row.Cells[i].Format.GridSpan ?? 1;
                }

                width = grid.Skip(column).Take(cell.Format.GridSpan ?? 1).Sum();
            }

            if (width == 0)
            {
                width = Available(table, textWidth) / row.Cells.Count;
            }

            return Math.Max(9, width - (cell.Format.MarginLeft ?? table.Format.CellMarginLeft ?? 5.4) - (cell.Format.MarginRight ?? table.Format.CellMarginRight ?? 5.4));
        }

        if (block.GetAncestor<Body>()?.Section?.PageSetup is { ColumnCount: int count and > 1 } setup)
        {
            double column = setup.Columns is { Count: > 0 } columns ? columns.Min(c => c.Width) : (textWidth - (setup.ColumnSpacing ?? 36) * (count - 1)) / count;
            return Math.Max(36, column);
        }

        return textWidth;
    }

    private static Table Flex(FlexContainer flex, double textWidth)
    {
        double width = Inner(flex.Box, textWidth);
        Table table = Start(flex.Document, flex.Box, textWidth, Math.Max(flex.Layout.RowGap, flex.Layout.ColumnGap));
        List<FlexItem> items = [.. flex.Items.OrderBy(i => i.Order)];
        if (flex.Layout.Direction is FlexDirection.RowReverse or FlexDirection.ColumnReverse)
        {
            items.Reverse();
        }

        if (items.Count == 0)
        {
            return Empty(table, [width]);
        }

        if (!flex.Layout.IsRow)
        {
            table.Grid = [width];
            foreach (FlexItem item in items)
            {
                AddCell(table.AddRow(), item, item.Box, width, Align(item.AlignSelf));
            }

            return table;
        }

        // Each item's width: its basis or width where given, the rest sharing what is left by grow factor (or equally).
        double[] given = [.. items.Select(i => Width(i.Basis, width) ?? Width(i.Box?.Width ?? default, width) ?? 0)];
        List<List<int>> rows = [[]];
        double used = 0;
        for (int i = 0; i < items.Count; i++)
        {
            if (flex.Layout.Wrap != FlexWrap.NoWrap && rows[^1].Count > 0 && given[i] > 0 && used + given[i] > width + 0.5)
            {
                rows.Add([]);
                used = 0;
            }

            rows[^1].Add(i);
            used += given[i];
        }

        // A row of a Word table holds 63 cells: a longer line goes on in the next, its items as wide as in one.
        int columns = Math.Min(rows.Max(r => r.Count), WordProperties.MaxCells);
        double[] grid = new double[columns];
        foreach (List<int> row in rows)
        {
            double fixedWidth = row.Sum(i => given[i]);
            double weight = row.Where(i => given[i] == 0).Sum(i => Math.Max(items[i].Grow, 1));
            for (int c = 0; c < row.Count; c++)
            {
                int i = row[c];
                double share = given[i] > 0 ? given[i] : Math.Max(0, width - fixedWidth) * Math.Max(items[i].Grow, 1) / Math.Max(weight, 1);
                grid[c % columns] = Math.Max(grid[c % columns], share);
            }
        }

        if (rows.Any(r => r.Count > columns))
        {
            rows = [.. rows.SelectMany(r => r.Chunk(columns).Select(chunk => chunk.ToList()))];
        }

        table.Grid = grid;
        foreach (List<int> row in rows)
        {
            Row tableRow = table.AddRow();
            for (int c = 0; c < row.Count; c++)
            {
                FlexItem item = items[row[c]];
                AddCell(tableRow, item, item.Box, grid[c], Align(item.AlignSelf ?? flex.Layout.AlignItems));
            }

            if (row.Count < columns)
            {
                tableRow.Cells[^1].Format.GridSpan = columns - row.Count + 1;
            }
        }

        return table;
    }

    private static Table Grid(GridContainer container, double textWidth)
    {
        double width = Inner(container.Box, textWidth);
        GridLayout layout = container.Layout;
        Table table = Start(container.Document, container.Box, textWidth, Math.Max(layout.RowGap, layout.ColumnGap));
        GridPlacement placement = Paginator.PlaceGridItems(container);
        int columns = placement.Columns;

        // Fixed tracks keep their size; fractions share what is left by their factor, other tracks as one fraction each.
        double[] grid = new double[columns];
        double fixedWidth = 0, fractions = 0;
        for (int c = 0; c < columns; c++)
        {
            GridTrack track = placement.ColumnTrack(c);
            double? size = track.Max.Unit switch
            {
                GridTrackUnit.Points => track.Max.Value,
                GridTrackUnit.Percent => width * track.Max.Value / 100,
                _ => track.Min.Unit == GridTrackUnit.Points ? track.Min.Value : null,
            };
            if (size is double points)
            {
                grid[c] = points;
                fixedWidth += points;
            }
            else
            {
                fractions += track.Max.Unit == GridTrackUnit.Fraction ? Math.Max(track.Max.Value, 0.01) : 1;
            }
        }

        for (int c = 0; c < columns; c++)
        {
            GridTrack track = placement.ColumnTrack(c);
            if (grid[c] == 0)
            {
                double share = track.Max.Unit == GridTrackUnit.Fraction ? Math.Max(track.Max.Value, 0.01) : 1;
                grid[c] = Math.Max(9, Math.Max(0, width - fixedWidth) * share / Math.Max(fractions, 1));
            }
        }

        // An item placed far out makes a grid mostly of empty cells, and Word opens no table of more than 63 columns: such a
        // grid leaves out the rows and columns no item covers and writes a run of empty cells as one.
        List<GridSlot> slots = placement.Slots;
        int rows = placement.Rows;
        long covering = slots.Sum(s => (long)Math.Max(1, Math.Min(s.RowSpan, rows - s.Row)) * Math.Max(1, Math.Min(s.ColumnSpan, columns - s.Column)));
        bool sparse = columns > WordProperties.MaxCells || ((long)rows * columns) - covering > MaxEmptyCells;
        if (sparse)
        {
            (slots, grid, rows) = Compact(slots, grid, rows);
            columns = grid.Length;
        }

        if (rows == 0 || columns == 0)
        {
            return Empty(table, columns == 0 ? [width] : grid);
        }

        table.Grid = grid;
        // Items placed on the same cell share it: the first sets the cell, the others add their blocks to it.
        Dictionary<(int Row, int Column), GridSlot> starts = [];
        Dictionary<(int Row, int Column), List<GridSlot>> sharing = [];
        foreach (GridSlot slot in slots)
        {
            if (!starts.TryAdd((slot.Row, slot.Column), slot))
            {
                (sharing.TryGetValue((slot.Row, slot.Column), out List<GridSlot>? list) ? list : sharing[(slot.Row, slot.Column)] = []).Add(slot);
            }
        }

        // The positions a cell above reaches down to, filled as the cells are written.
        Dictionary<(int Row, int Column), (int Span, Cell Cell)> covered = [];

        // An item that starts inside another's span joins that cell: a table has no place of its own for it.
        void Join(Cell cell, int r, int c)
        {
            if (!starts.TryGetValue((r, c), out GridSlot slot))
            {
                return;
            }

            foreach (GridSlot other in (ReadOnlySpan<GridSlot>)[slot, .. sharing.GetValueOrDefault((r, c)) ?? []])
            {
                foreach (Block block in other.Item.Blocks)
                {
                    cell.Blocks.Add((Block)block.Clone());
                }
            }
        }

        for (int r = 0; r < rows; r++)
        {
            Row row = table.AddRow();
            int c = 0;
            while (c < columns)
            {
                if (covered.TryGetValue((r, c), out (int Span, Cell Cell) above))
                {
                    Cell continuation = row.AddCell();
                    continuation.Format.VerticalMerge = VerticalMerge.Continue;
                    if (above.Span > 1)
                    {
                        continuation.Format.GridSpan = above.Span;
                    }

                    for (int i = 0; i < above.Span; i++)
                    {
                        Join(above.Cell, r, c + i);
                    }

                    c += above.Span;
                }
                else if (starts.TryGetValue((r, c), out GridSlot slot))
                {
                    int span = 1;
                    while (span < slot.ColumnSpan && c + span < columns && !covered.ContainsKey((r, c + span)))
                    {
                        span++;
                    }

                    Cell cell = AddCell(row, slot.Item, slot.Item.Box, grid.Skip(c).Take(span).Sum(), Align(slot.Item.AlignSelf ?? layout.AlignItems));
                    foreach (GridSlot other in sharing.GetValueOrDefault((r, c)) ?? [])
                    {
                        foreach (Block block in other.Item.Blocks)
                        {
                            cell.Blocks.Add((Block)block.Clone());
                        }
                    }

                    for (int i = 1; i < span; i++)
                    {
                        Join(cell, r, c + i);
                    }

                    if (span > 1)
                    {
                        cell.Format.GridSpan = span;
                    }

                    if (slot.RowSpan > 1)
                    {
                        cell.Format.VerticalMerge = VerticalMerge.Restart;
                        for (int below = r + 1; below < r + slot.RowSpan && below < rows; below++)
                        {
                            covered[(below, c)] = (span, cell);
                        }
                    }

                    c += span;
                }
                else
                {
                    // A cell no item fills.
                    int span = 1;
                    while (sparse && c + span < columns && !starts.ContainsKey((r, c + span)) && !covered.ContainsKey((r, c + span)))
                    {
                        span++;
                    }

                    CellFormat empty = row.AddCell().Format;
                    empty.Width = TableWidth.Points(span == 1 ? grid[c] : grid.Skip(c).Take(span).Sum());
                    if (span > 1)
                    {
                        empty.GridSpan = span;
                    }

                    c += span;
                }
            }
        }

        return table;
    }

    /// <summary>A container with nothing in it: a table of one empty cell, as one without rows or cells is not a table.</summary>
    private static Table Empty(Table table, double[] grid)
    {
        table.Grid = grid;
        Cell cell = table.AddRow().AddCell();
        if (grid.Length > 1)
        {
            cell.Format.GridSpan = grid.Length;
        }

        return table;
    }

    /// <summary>
    /// The slots and column widths of a grid with only the rows and columns some item covers; items past Word's last column
    /// share it.
    /// </summary>
    private static (List<GridSlot> Slots, double[] Grid, int Rows) Compact(List<GridSlot> slots, double[] grid, int rows)
    {
        int[] down = Numbers(slots, rows, s => (s.Row, s.RowSpan));
        bool[] held = new bool[grid.Length];
        int[] across = Numbers(slots, grid.Length, s => (s.Column, s.ColumnSpan), held);
        int covered = across[^1];
        int columns = Math.Min(covered, WordProperties.MaxCells);
        double[] widths = new double[columns];
        for (int c = 0; c < grid.Length; c++)
        {
            if (held[c])
            {
                widths[Math.Min(across[c], columns - 1)] += grid[c];
            }
        }

        // With more columns than Word takes, the last is for the items past it, and no other item reaches into it.
        int last = covered > columns ? columns - 1 : columns;
        List<GridSlot> moved = new(slots.Count);
        foreach (GridSlot slot in slots)
        {
            int row = down[Math.Min(slot.Row, rows)], rowEnd = down[Math.Min(slot.Row + slot.RowSpan, rows)];
            int column = across[Math.Min(slot.Column, grid.Length)], columnEnd = across[Math.Min(slot.Column + slot.ColumnSpan, grid.Length)];
            column = Math.Min(column, columns - 1);
            columnEnd = column < last ? Math.Min(columnEnd, last) : columns;
            moved.Add(slot with { Row = row, Column = column, RowSpan = Math.Max(1, rowEnd - row), ColumnSpan = Math.Max(1, columnEnd - column) });
        }

        return (moved, widths, down[^1]);
    }

    /// <summary>
    /// The new number of each track: one for each stretch of tracks between items' edges that some item covers. The last entry,
    /// past the last track, is how many there are. <paramref name="held"/>, where given, says for each track whether an item
    /// covers it.
    /// </summary>
    private static int[] Numbers(List<GridSlot> slots, int tracks, Func<GridSlot, (int Start, int Span)> extent, bool[]? held = null)
    {
        bool[] edge = new bool[tracks + 1];
        int[] cover = new int[tracks + 1];
        foreach (GridSlot slot in slots)
        {
            (int start, int span) = extent(slot);
            int end = Math.Min(start + span, tracks);
            if (start < end)
            {
                edge[start] = edge[end] = true;
                cover[start]++;
                cover[end]--;
            }
        }

        int[] numbers = new int[tracks + 1];
        int number = 0, over = 0;
        for (int track = 0; track < tracks; track++)
        {
            over += cover[track];
            numbers[track] = number;
            if (held is not null)
            {
                held[track] = over > 0;
            }

            // A stretch ends at the next edge: it counts once, at its last track.
            if (over > 0 && edge[track + 1])
            {
                number++;
            }
        }

        numbers[tracks] = number;
        return numbers;
    }

    private static Table Boxed(ContentControl group, BoxStyle box, double textWidth)
    {
        Table table = Start(group.Document, null, textWidth, 0);
        table.Format.Indent = box.MarginLeft;
        double outer = box.Width.Unit switch
        {
            WidthUnit.Points => box.Width.Value,
            WidthUnit.Percent => (textWidth - box.MarginsX) * box.Width.Value / 100,
            _ => textWidth - box.MarginsX,
        };
        table.Format.Width = TableWidth.Points(Math.Max(9, outer));
        table.Grid = [Math.Max(9, outer)];
        Cell cell = new(group.Document);
        table.AddRow().Cells.Add(cell);
        Style(cell, box, Math.Max(9, outer), null);
        foreach (Block block in group.Blocks)
        {
            cell.Blocks.Add((Block)block.Clone());
        }

        return table;
    }

    /// <summary>An empty borderless table for a container's box: its margins as the indent, its background and borders.</summary>
    private static Table Start(Document document, BoxStyle? box, double textWidth, double gap)
    {
        Table table = new(document);
        TableFormat format = table.Format;
        format.Layout = TableLayoutKind.Fixed;
        format.Indent = box?.MarginLeft ?? 0;
        format.Width = TableWidth.Points(Math.Max(9, box?.Width.Unit switch
        {
            WidthUnit.Points => box.Width.Value,
            WidthUnit.Percent => (textWidth - box.MarginsX) * box.Width.Value / 100,
            _ => textWidth - (box?.MarginsX ?? 0),
        }));
        format.CellMarginLeft = format.CellMarginRight = format.CellMarginTop = format.CellMarginBottom = 0;
        foreach (Action<Border> set in (ReadOnlySpan<Action<Border>>)[b => format.BorderTop = b, b => format.BorderBottom = b, b => format.BorderLeft = b, b => format.BorderRight = b, b => format.BorderInsideHorizontal = b, b => format.BorderInsideVertical = b])
        {
            set(Border.None);
        }

        if (box is not null)
        {
            format.BorderTop = box.BorderTop ?? Border.None;
            format.BorderBottom = box.BorderBottom ?? Border.None;
            format.BorderLeft = box.BorderLeft ?? Border.None;
            format.BorderRight = box.BorderRight ?? Border.None;
            if (box.Background is { } background)
            {
                format.Shading = Shading.Solid(background);
            }
        }

        if (gap > 0)
        {
            format.CellSpacing = gap / 2;
        }

        return table;
    }

    private static Cell AddCell(Row row, BlockContainer item, BoxStyle? box, double width, VerticalAlignment? alignment)
    {
        Cell cell = new(row.Document);
        row.Cells.Add(cell);
        Style(cell, box, width, alignment);
        foreach (Block block in item.Blocks)
        {
            cell.Blocks.Add((Block)block.Clone());
        }

        return cell;
    }

    private static void Style(Cell cell, BoxStyle? box, double width, VerticalAlignment? alignment)
    {
        CellFormat format = cell.Format;
        format.Width = TableWidth.Points(width);
        format.VerticalAlignment = alignment ?? VerticalAlignment.Top;
        if (box is null)
        {
            return;
        }

        format.MarginTop = box.PaddingTop;
        format.MarginBottom = box.PaddingBottom;
        format.MarginLeft = box.PaddingLeft;
        format.MarginRight = box.PaddingRight;
        format.BorderTop = box.BorderTop;
        format.BorderBottom = box.BorderBottom;
        format.BorderLeft = box.BorderLeft;
        format.BorderRight = box.BorderRight;
        if (box.Background is { } background)
        {
            format.Shading = Shading.Solid(background);
        }
    }

    private static double Inner(BoxStyle? box, double textWidth)
    {
        double outer = box?.Width.Unit switch
        {
            WidthUnit.Points => box.Width.Value,
            WidthUnit.Percent => (textWidth - box.MarginsX) * box.Width.Value / 100,
            _ => textWidth - (box?.MarginsX ?? 0),
        };
        return Math.Max(9, outer - (box?.Horizontal ?? 0));
    }

    private static double? Width(TableWidth width, double available)
    {
        return width switch
        {
            { Unit: WidthUnit.Points, Value: > 0 } points => points.Value,
            { Unit: WidthUnit.Percent, Value: > 0 } percent => available * percent.Value / 100,
            _ => null,
        };
    }

    private static VerticalAlignment? Align(LayoutAlignment? alignment)
    {
        return alignment switch
        {
            LayoutAlignment.Center => VerticalAlignment.Center,
            LayoutAlignment.End => VerticalAlignment.Bottom,
            _ => null,
        };
    }
}
