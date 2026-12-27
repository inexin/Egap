namespace Egap.Documents.XslFo;

/// <summary>Tables and lists.</summary>
internal sealed partial class FoReader
{
    // ---- Tables -----------------------------------------------------------------------------------------------------

    /// <summary>fo:table-and-caption (XSL 1.1, 6.7.2): the caption's blocks before or after the table, as caption-side says.</summary>
    private void TableAndCaption(FoElement element, FoStyle parentStyle, Flow flow, Frame? frame, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        Close(flow);
        bool span = SpanAll(style, flow);
        BreakBefore(style, flow);
        AddId(element, flow, false);
        flow.PendingSpace = Collapse(flow.PendingSpace, style.Space(FoEdge.Before));
        if (style.Keeps("keep-with-previous") && flow.Container.Blocks.Count > 0 && flow.Container.Blocks[^1] is Paragraph previous)
        {
            previous.Format.KeepWithNext = true;
        }

        BlockContainer started = flow.Container;
        int first = started.Blocks.Count;
        bool after = style.Keyword("caption-side") is "after" or "bottom" or "end" or "right";
        FoElement? caption = element.FirstFo("table-caption");
        FoElement? table = element.FirstFo("table");
        if (caption is not null && !after)
        {
            Caption(caption, style, flow, state, depth, keep: true);
        }

        if (table is not null)
        {
            Table(table, style, flow, frame, state, depth + 1);
        }

        if (caption is not null && after)
        {
            Caption(caption, style, flow, state, depth, keep: false);
        }

        flow.PendingSpace = Collapse(flow.PendingSpace, style.Space(FoEdge.After));
        if (style.Keeps("keep-together") && flow.Container == started && started.Blocks.Count - first > 1)
        {
            Group(started.Blocks, first);
        }

        BreakAfter(style, flow);
        if (span)
        {
            EndSpan(flow);
        }
    }

    private static void AddMarkers(Paragraph paragraph, List<(string Class, string Text, int Table)>? markers)
    {
        if (markers is not null)
        {
            paragraph.PageMarkers = [.. paragraph.PageMarkers ?? [], .. markers];
        }
    }

    private void Caption(FoElement caption, FoStyle style, Flow flow, InlineState state, int depth, bool keep)
    {
        FoStyle captionStyle = StyleOf(caption, style, flow.Width);
        AddId(caption, flow, false);
        int first = flow.Container.Blocks.Count;
        Content(caption, captionStyle, flow, null, state, depth + 1);
        Close(flow);
        if (keep)
        {
            // A caption before its table stays with it.
            foreach (Paragraph paragraph in flow.Container.Blocks.Skip(first).OfType<Paragraph>())
            {
                paragraph.Format.KeepWithNext = true;
            }
        }
    }

    /// <summary>A cell as read, with the grid column it starts in and the rows and columns it spans.</summary>
    private sealed record CellSlot(Cell Cell, int Column, int Columns, int Rows);

    /// <summary>
    /// fo:table (XSL 1.1, 6.7.3): a table whose grid comes from its table-columns (lengths, percentages and proportional
    /// widths), with header rows repeated on each page, footer rows at its end, and cells that span rows and columns. In the
    /// collapsing border model each cell keeps the borders it is given and the table its own; in the separate model
    /// border-separation becomes cell spacing.
    /// </summary>
    private void Table(FoElement element, FoStyle parentStyle, Flow flow, Frame? frame, InlineState state, int depth)
    {
        int outer = currentTable;
        currentTable = ++tablesRead;
        try
        {
            TableContent(element, parentStyle, flow, frame, state, depth);
        }
        finally
        {
            currentTable = outer;
        }
    }

    /// <summary>The tables read so far, and the one being read: its retrieve-table-markers look for markers in it alone.</summary>
    private int tablesRead, currentTable;

    private void TableContent(FoElement element, FoStyle parentStyle, Flow flow, Frame? frame, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        Close(flow);
        bool span = SpanAll(style, flow);
        BreakBefore(style, flow);
        bool broke = BreakHere(flow, style);
        bool rtl = style.RightToLeft;
        double startEdge = style.StartIndent - style.Padding(FoEdge.Start) - style.BorderWidth(FoEdge.Start);
        double endEdge = style.EndIndent - style.Padding(FoEdge.End) - style.BorderWidth(FoEdge.End);
        // Word lines a table's cell text up with its indent, its borders in the cells' margins: the indent is where the
        // table's content starts, the borders round it.
        double indent = style.StartIndent - style.Padding(FoEdge.Start) - flow.Origin + (rtl ? flow.ShiftRight : flow.ShiftLeft);
        double available = Math.Max(1, flow.Width - startEdge - endEdge);

        // The table's width: given, or the space between its indents.
        double? given = null;
        bool percent = false;
        if ((style.Get("inline-progression-dimension") is [{ IsNumeric: true } ipd, ..] ? ipd : style.Get("width") is [{ IsNumeric: true } w, ..] ? w : (FoValue?)null) is { } widthValue)
        {
            given = widthValue.Resolve(flow.Width);
            percent = widthValue.Percent != 0 && widthValue.Number == 0;
        }

        double tableWidth = given is > 0 ? given.Value : available;
        List<FoStyle?> columnStyles = [];
        List<double> widths = Columns(element, style, tableWidth, columnStyles, out bool allGiven);

        // Cells: header, footer and bodies; a table with cells but no columns takes its columns from its first row.
        FoElement? header = element.FirstFo("table-header");
        FoElement? footer = element.FirstFo("table-footer");
        List<FoElement> bodies = [.. element.Fo("table-body")];
        if (header is null && footer is null && bodies.Count == 0)
        {
            Warn(ConversionWarningKind.TableSimplified, "Tables without a body");
            if (span)
            {
                EndSpan(flow);
            }

            return;
        }

        int columnCount = widths.Count;
        if (columnCount == 0)
        {
            columnCount = Math.Max(1, FirstRowColumns(header ?? bodies.FirstOrDefault() ?? footer!));
            widths = [.. Enumerable.Repeat(tableWidth / columnCount, columnCount)];
            columnStyles = [.. Enumerable.Repeat<FoStyle?>(null, columnCount)];
            allGiven = false;
        }

        // Columns past what an ordinary table has count against what the file may make of a few elements.
        TakeTableContent(Math.Max(0, widths.Count - 64));
        Table table = new(document);
        if (StructureRole(style) is { } role)
        {
            (document.StructureRoles ??= new(ReferenceEqualityComparer.Instance))[table] = role;
        }

        TableFormat format = table.Format;
        format.Indent = indent;
        format.Width = given is > 0 ? (percent && widthValueIsPercent(style) is { } p ? TableWidth.Percent(p) : TableWidth.Points(tableWidth)) : TableWidth.Auto;
        format.Layout = style.Keyword("table-layout") == "fixed" || allGiven ? TableLayoutKind.Fixed : TableLayoutKind.Autofit;
        format.CellMarginLeft = 0;
        format.CellMarginRight = 0;
        format.CellMarginTop = 0;
        format.CellMarginBottom = 0;
        if (rtl)
        {
            format.Bidi = true;
        }

        bool separate = style.Keyword("border-collapse") == "separate";
        if (separate && style.Component("border-separation", "inline-progression-direction") is [{ IsNumeric: true } separation, ..] && separation.Resolve(0) > 0)
        {
            format.CellSpacing = separation.Resolve(0) / 2;
        }

        format.BorderTop = style.Border(FoEdge.Before);
        format.BorderBottom = style.Border(FoEdge.After);
        format.BorderLeft = style.Border(rtl ? FoEdge.End : FoEdge.Start);
        format.BorderRight = style.Border(rtl ? FoEdge.Start : FoEdge.End);
        if (Background(style) is { } shading)
        {
            format.Shading = shading;
        }

        if (allGiven || style.Keyword("table-layout") == "fixed" || widths.Count > 0)
        {
            table.Grid = [.. widths.Select(x => Math.Max(0, x))];
        }

        // Space before the table goes after the paragraph before it, as tables have no space of their own.
        double before = broke && !KeepsSpaceBefore(style) ? 0 : Collapse(flow.PendingSpace, style.Space(FoEdge.Before));
        flow.PendingSpace = 0;
        if (before > 0 && flow.Container.Blocks.Count > 0)
        {
            if (flow.Container.Blocks[^1] is Paragraph previous)
            {
                previous.Format.SpaceAfter = Math.Max(previous.Format.SpaceAfter ?? 0, before);
            }
            else
            {
                AddSpacer(flow.Container, before, style.Keeps("keep-with-previous"));
            }
        }

        List<string> ids = [.. flow.PendingIds];
        flow.PendingIds.Clear();
        if (element.Attribute("id")?.Trim() is { Length: > 0 } id && bookmarkNames.Add(id))
        {
            ids.Add(id);
        }

        TableContext context = new(table, style, widths, columnStyles, separate, flow.Static, ids);

        // Markers straight in the table go with its first cell.
        if (flow.PendingMarkers is { } waiting)
        {
            context.Markers.PendingMarkers = waiting;
            flow.PendingMarkers = null;
        }

        TableMarkers(element, context);
        if (header is not null)
        {
            RowGroup(header, context, RowKind.Header, depth);
        }

        foreach (FoElement body in bodies)
        {
            RowGroup(body, context, RowKind.Body, depth);
        }

        if (footer is not null)
        {
            RowGroup(footer, context, RowKind.Footer, depth);
        }

        ColumnBorders(context);
        if (table.Rows.Count == 0)
        {
            flow.PendingMarkers = context.TakeMarkers();
            if (span)
            {
                EndSpan(flow);
            }

            return;
        }

        if (style.Keeps("keep-together"))
        {
            foreach (Row row in table.Rows)
            {
                row.Format.CantSplit = true;
                if (row != table.Rows[^1])
                {
                    foreach (Paragraph paragraph in row.Cells.SelectMany(c => c.Blocks.OfType<Paragraph>()))
                    {
                        paragraph.Format.KeepWithNext = true;
                    }
                }
            }
        }

        if (style.Keeps("keep-with-previous") && flow.Container.Blocks.Count > 0 && flow.Container.Blocks[^1] is Paragraph last)
        {
            last.Format.KeepWithNext = true;
        }

        flow.Container.Blocks.Add(table);
        flow.PendingSpace = style.Space(FoEdge.After);
        BreakAfter(style, flow);
        if (span)
        {
            EndSpan(flow);
        }

        static double? widthValueIsPercent(FoStyle style) =>
            (style.Get("inline-progression-dimension") is [{ IsNumeric: true } a, ..] ? a : style.Get("width") is [{ IsNumeric: true } b, ..] ? b : (FoValue?)null) is { Percent: > 0, Number: 0 } v ? v.Percent : null;
    }

    /// <summary>
    /// The space between a table and a table or box before it, which have no space of their own: an empty paragraph of
    /// that height.
    /// </summary>
    private void AddSpacer(BlockContainer container, double height, bool keep)
    {
        Paragraph spacer = container.AddParagraph();
        spacer.Format.LineSpacingRule = LineSpacingRule.Exactly;
        spacer.Format.LineSpacing = height;
        spacer.Format.KeepWithNext = keep ? true : null;
        spacer.MarkFormat.Size = 1;

        // It holds nothing of its own, as a break's paragraph does not: a list label goes after it.
        breakAnchors.Add(spacer);
    }

    /// <summary>
    /// The grid's column widths from the table-columns: lengths and percentages first, then proportional widths (and columns
    /// that give none, as one unit each) share what is left.
    /// </summary>
    private List<double> Columns(FoElement table, FoStyle style, double tableWidth, List<FoStyle?> styles, out bool allGiven)
    {
        List<(double Fixed, double Proportional, FoStyle Style)> columns = [];
        allGiven = true;
        foreach (FoElement column in table.Fo("table-column"))
        {
            FoStyle columnStyle = StyleOf(column, style, tableWidth);
            int repeated = (int)Math.Clamp(columnStyle.Number("number-columns-repeated") ?? 1, 1, 1000);
            int number = (int)Math.Clamp(columnStyle.Number("column-number") ?? columns.Count + 1, 1, 1000);
            double fixedWidth = 0;
            double proportional = 0;
            if (columnStyle.Get("column-width") is [{ IsNumeric: true } value, ..])
            {
                fixedWidth = Math.Max(0, value.Resolve(tableWidth));
                proportional = Math.Max(0, value.Proportional);
                if (proportional > 0)
                {
                    allGiven = false;
                }
            }
            else
            {
                proportional = 1;
                allGiven = false;
            }

            for (int i = 0; i < repeated; i++)
            {
                int index = number - 1 + i;
                while (columns.Count <= index)
                {
                    columns.Add((0, 1, columnStyle));
                }

                columns[index] = (fixedWidth, proportional, columnStyle);
            }
        }

        if (columns.Count == 0)
        {
            allGiven = false;
            return [];
        }

        double fixedTotal = columns.Sum(c => c.Fixed);
        double units = columns.Sum(c => c.Proportional);
        double unit = units > 0 ? Math.Max(0, tableWidth - fixedTotal) / units : 0;
        List<double> widths = [];
        foreach ((double fixedWidth, double proportional, FoStyle columnStyle) in columns)
        {
            widths.Add(fixedWidth + (proportional * unit));
            styles.Add(columnStyle);
        }

        return widths;
    }

    /// <summary>How many columns the first row of a header, footer or body has, from its cells' spans.</summary>
    private static int FirstRowColumns(FoElement group)
    {
        IEnumerable<FoElement> cells = group.FirstFo("table-row") is { } row ? row.Fo("table-cell") : group.Fo("table-cell").TakeWhile((c, i) => i == 0 || c.Attribute("starts-row") != "true");
        int count = 0;
        foreach (FoElement cell in cells)
        {
            count += int.TryParse(cell.Attribute("number-columns-spanned"), out int span) ? Math.Clamp(span, 1, 1000) : 1;
            CheckColumns(count);
            if (cell.Attribute("ends-row") == "true")
            {
                break;
            }
        }

        return count;
    }

    /// <summary>The most columns a table has.</summary>
    private const int MaxTableColumns = 2000;

    /// <summary>
    /// The most that the file's tables may hold beyond what its elements write out: the cells that cells spanning rows
    /// continue into, and columns past the first 64 of each table.
    /// </summary>
    private const int MaxImpliedTableContent = 250_000;

    private int impliedTableContent;

    private static void CheckColumns(int count)
    {
        if (count > MaxTableColumns)
        {
            throw new DocumentLimitException($"A table has more than {MaxTableColumns} columns.");
        }
    }

    private void TakeTableContent(int count)
    {
        if (count > MaxImpliedTableContent - impliedTableContent)
        {
            throw new DocumentLimitException($"The tables' spanned cells and repeated columns come to more than the limit of {MaxImpliedTableContent}.");
        }

        impliedTableContent += count;
    }

    private enum RowKind
    {
        Header,
        Body,
        Footer,
    }

    /// <summary>What reading one table needs: the table, its grid and the cells that span down into rows to come.</summary>
    private sealed class TableContext(Table table, FoStyle style, List<double> widths, List<FoStyle?> columnStyles, bool separate, bool inStatic, List<string> ids)
    {
        public Table Table { get; } = table;

        public FoStyle Style { get; } = style;

        public List<double> Widths { get; } = widths;

        public List<FoStyle?> ColumnStyles { get; } = columnStyles;

        public bool Separate { get; } = separate;

        public bool Static { get; } = inStatic;

        private Flow? markers;

        /// <summary>Holds the markers that go with the next cell.</summary>
        public Flow Markers => markers ??= new(new Body(Table.Document), 1) { Static = Static };

        /// <summary>The markers waiting for a cell, which then waits for none.</summary>
        public List<(string Class, string Text, int Table)>? TakeMarkers()
        {
            List<(string Class, string Text, int Table)>? waiting = markers?.PendingMarkers;
            if (markers is not null)
            {
                markers.PendingMarkers = null;
            }

            return waiting;
        }

        /// <summary>Ids that go at the start of the first cell.</summary>
        public List<string> Ids { get; } = ids;

        /// <summary>Per grid column, the cell spanning down into the next rows and how many rows it still covers.</summary>
        public Dictionary<int, (CellSlot Slot, int Left)> Spanning { get; } = [];

        public double Width(int column, int count)
        {
            double sum = 0;
            for (int i = column; i < column + count && i < Widths.Count; i++)
            {
                sum += Widths[i];
            }

            return sum;
        }
    }

    private void TableMarkers(FoElement parent, TableContext context)
    {
        foreach (FoElement child in parent.Elements)
        {
            if (child.Is("marker"))
            {
                Marker(child, context.Markers);
            }
        }
    }

    /// <summary>A table-header, table-footer or table-body: its rows, or its cells that start and end rows themselves.</summary>
    private void RowGroup(FoElement group, TableContext context, RowKind kind, int depth)
    {
        FoStyle groupStyle = StyleOf(group, context.Style, context.Style.ReferenceWidth);
        if (group.Attribute("id")?.Trim() is { Length: > 0 } id && bookmarkNames.Add(id))
        {
            context.Ids.Add(id);
        }

        TableMarkers(group, context);
        int firstRow = context.Table.Rows.Count;
        List<FoElement> rows = [.. group.Fo("table-row")];
        if (rows.Count > 0)
        {
            foreach (FoElement row in rows)
            {
                FoStyle rowStyle = StyleOf(row, groupStyle, groupStyle.ReferenceWidth);
                if (row.Attribute("id")?.Trim() is { Length: > 0 } rowId && bookmarkNames.Add(rowId))
                {
                    context.Ids.Add(rowId);
                }

                AddRow(row.Fo("table-cell"), rowStyle, groupStyle, context, kind, depth);
            }
        }
        else
        {
            // Cells straight in the group: starts-row and ends-row mark the rows.
            List<FoElement> current = [];
            foreach (FoElement cell in group.Fo("table-cell"))
            {
                if (cell.Attribute("starts-row") == "true" && current.Count > 0)
                {
                    AddRow(current, groupStyle, groupStyle, context, kind, depth);
                    current = [];
                }

                current.Add(cell);
                if (cell.Attribute("ends-row") == "true")
                {
                    AddRow(current, groupStyle, groupStyle, context, kind, depth);
                    current = [];
                }
            }

            if (current.Count > 0)
            {
                AddRow(current, groupStyle, groupStyle, context, kind, depth);
            }
        }

        // Rows a span still reaches past the group's end are cut off there (XSL 1.1, 6.7.10).
        context.Spanning.Clear();
        GroupBorders(groupStyle, context, firstRow);
    }

    /// <summary>The runs of columns that spanning cells cover, in order, those that meet or overlap made one.</summary>
    private static List<(int Start, int End)> Covered(TableContext context)
    {
        List<(int Start, int End)> runs = [];
        foreach ((int start, (CellSlot slot, int _)) in context.Spanning.OrderBy(s => s.Key))
        {
            int end = start + slot.Columns;
            if (runs.Count > 0 && start <= runs[^1].End)
            {
                runs[^1] = (runs[^1].Start, Math.Max(runs[^1].End, end));
            }
            else
            {
                runs.Add((start, end));
            }
        }

        return runs;
    }

    /// <summary><paramref name="column"/>, or the first after it that no run covers.</summary>
    private static int PastCovered(List<(int Start, int End)> runs, int column)
    {
        // The last run that starts at or before the column.
        int low = 0, high = runs.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (runs[middle].Start <= column)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low > 0 && column < runs[low - 1].End ? runs[low - 1].End : column;
    }

    private void AddRow(IEnumerable<FoElement> cells, FoStyle rowStyle, FoStyle groupStyle, TableContext context, RowKind kind, int depth)
    {
        Row row = new(document);
        RowFormat format = row.Format;
        // Header and footer rows repeat at each break, unless the table omits them there: then they stand once, at the table's
        // start and end, as plain rows.
        if (kind == RowKind.Header && context.Style.Keyword("table-omit-header-at-break") != "true")
        {
            format.IsHeader = true;
        }
        else if (kind == RowKind.Footer && context.Style.Keyword("table-omit-footer-at-break") != "true")
        {
            format.IsFooter = true;
        }

        if (rowStyle != groupStyle)
        {
            if ((rowStyle.Component("block-progression-dimension", "minimum") is [{ IsNumeric: true } min, ..] ? min.Resolve(0) : rowStyle.Length("height")) is > 0 and double height)
            {
                format.Height = height;
                format.HeightRule = RowHeightRule.AtLeast;
            }

            if (rowStyle.Keeps("keep-together"))
            {
                format.CantSplit = true;
            }

            if (rowStyle.Keyword("break-before") is "page" or "odd-page" or "even-page")
            {
                Warn(ConversionWarningKind.LayoutApproximated, "Page breaks before table rows, left out");
            }
        }

        // The columns cells from rows above still cover, worked out once for the row: it may have any number of cells.
        List<(int Start, int End)> covered = Covered(context);
        List<CellSlot> slots = [];
        int column = 0;
        foreach (FoElement cellElement in cells)
        {
            FoStyle cellStyle = StyleOf(cellElement, rowStyle, context.Style.ReferenceWidth);
            if (cellStyle.Number("column-number") is { } number and >= 1)
            {
                column = (int)Math.Min(number, 1000) - 1;
            }

            // A cell goes to the first column no cell from a row above still covers, whichever column of its span that is.
            column = PastCovered(covered, column);

            cellStyle.TableColumn = column < context.ColumnStyles.Count ? context.ColumnStyles[column] : null;
            int columns = (int)Math.Clamp(cellStyle.Number("number-columns-spanned") ?? 1, 1, 1000);
            int rows = (int)Math.Clamp(cellStyle.Number("number-rows-spanned") ?? 1, 1, 10000);
            CheckColumns(column + columns);
            Cell cell = Cell(cellElement, cellStyle, context, column, columns, depth);
            CellSlot slot = new(cell, column, columns, rows);
            if (rows == 1)
            {
                CellHeight(cellStyle, cell, format);
            }
            if (rows > 1)
            {
                cell.Format.VerticalMerge = VerticalMerge.Restart;
            }

            slots.Add(slot);
            column += columns;
        }

        // Cells spanning down from rows above take their place in this row as continuations.
        TakeTableContent(context.Spanning.Count);
        foreach ((int start, (CellSlot slot, int left)) in context.Spanning.ToList())
        {
            Cell continuation = new(document);
            continuation.Format.CopyRaw(slot.Cell.Format);
            continuation.Format.VerticalMerge = VerticalMerge.Continue;
            continuation.AddParagraph();
            slots.Add(new CellSlot(continuation, start, slot.Columns, 1));
            if (left <= 1)
            {
                context.Spanning.Remove(start);
            }
            else
            {
                context.Spanning[start] = (slot, left - 1);
            }
        }

        foreach (CellSlot slot in slots.Where(s => s.Rows > 1 && s.Cell.Format.VerticalMerge == VerticalMerge.Restart))
        {
            context.Spanning[slot.Column] = (slot, slot.Rows - 1);
        }

        // Columns no cell takes (column-number) stay empty: before the first cell in the grid, between cells as a cell.
        int next = 0;
        foreach (CellSlot slot in slots.OrderBy(s => s.Column))
        {
            if (slot.Column > next)
            {
                if (next == 0)
                {
                    format.GridBefore = slot.Column;
                }
                else
                {
                    Cell filler = new(document);
                    if (slot.Column - next > 1)
                    {
                        filler.Format.GridSpan = slot.Column - next;
                    }

                    filler.AddParagraph();
                    row.Cells.Add(filler);
                }
            }

            next = Math.Max(next, slot.Column + slot.Columns);
            row.Cells.Add(slot.Cell);
        }

        if (rowStyle != groupStyle && slots.Count > 0)
        {
            RowBorders(rowStyle, context, slots);
        }

        if (row.Cells.Count > 0)
        {
            context.Table.Rows.Add(row);
        }
    }

    /// <summary>A cell's height (block-progression-dimension or height) is its row's least, when it spans no other row.</summary>
    private static void CellHeight(FoStyle style, Cell cell, RowFormat row)
    {
        if (!style.Has("height") && !style.HasAny("block-progression-dimension"))
        {
            return;
        }

        if ((style.Component("block-progression-dimension", "minimum") is [{ IsNumeric: true } min, ..] ? min.Resolve(0) : style.Length("height")) is > 0 and double height)
        {
            height += (cell.Format.MarginTop ?? 0) + (cell.Format.MarginBottom ?? 0);
            if (height > (row.Height ?? 0))
            {
                row.Height = height;
                row.HeightRule = RowHeightRule.AtLeast;
            }
        }
    }

    // In the collapsing model a row's, a group's and a column's borders stand where the cells have none of their own, the
    // nearest first; the separate model draws only the cells' and the table's (XSL 1.1, 6.7.10).

    private void RowBorders(FoStyle row, TableContext context, List<CellSlot> slots)
    {
        if (!HasBorder(row))
        {
            return;
        }

        if (context.Separate)
        {
            Warn(ConversionWarningKind.FormattingDropped, "Borders of table rows, groups and columns in the separate border model");
            return;
        }

        foreach (CellSlot slot in slots)
        {
            TakeBorders(slot, row, context, top: true, bottom: true);
        }
    }

    private void GroupBorders(FoStyle group, TableContext context, int firstRow)
    {
        NodeCollection<Row> rows = context.Table.Rows;
        if (firstRow >= rows.Count || !HasBorder(group))
        {
            return;
        }

        if (context.Separate)
        {
            Warn(ConversionWarningKind.FormattingDropped, "Borders of table rows, groups and columns in the separate border model");
            return;
        }

        for (int i = firstRow; i < rows.Count; i++)
        {
            int column = rows[i].Format.GridBefore ?? 0;
            foreach (Cell cell in rows[i].Cells)
            {
                int columns = cell.Format.GridSpan ?? 1;
                TakeBorders(new CellSlot(cell, column, columns, 1), group, context, top: i == firstRow, bottom: i == rows.Count - 1);
                column += columns;
            }
        }
    }

    private void ColumnBorders(TableContext context)
    {
        if (!context.ColumnStyles.Exists(s => s is not null && HasBorder(s)))
        {
            return;
        }

        if (context.Separate)
        {
            Warn(ConversionWarningKind.FormattingDropped, "Borders of table rows, groups and columns in the separate border model");
            return;
        }

        NodeCollection<Row> rows = context.Table.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            int column = rows[i].Format.GridBefore ?? 0;
            foreach (Cell cell in rows[i].Cells)
            {
                int columns = cell.Format.GridSpan ?? 1;
                bool rtl = context.Style.RightToLeft;
                if (column < context.ColumnStyles.Count && context.ColumnStyles[column] is { } first)
                {
                    Take(cell.Format, FoEdge.Start, first.Border(FoEdge.Start), rtl);
                    if (i == 0)
                    {
                        Take(cell.Format, FoEdge.Before, first.Border(FoEdge.Before), rtl);
                    }

                    if (i == rows.Count - 1)
                    {
                        Take(cell.Format, FoEdge.After, first.Border(FoEdge.After), rtl);
                    }
                }

                if (column + columns - 1 < context.ColumnStyles.Count && context.ColumnStyles[column + columns - 1] is { } last)
                {
                    Take(cell.Format, FoEdge.End, last.Border(FoEdge.End), rtl);
                }

                column += columns;
            }
        }
    }

    private static bool HasBorder(FoStyle style) =>
        style.HasAny("border") && (style.Border(FoEdge.Before) is not null || style.Border(FoEdge.After) is not null
        || style.Border(FoEdge.Start) is not null || style.Border(FoEdge.End) is not null);

    /// <summary>The borders a row or group gives one of its cells: its sides to the cells at the table's sides.</summary>
    private static void TakeBorders(CellSlot slot, FoStyle from, TableContext context, bool top, bool bottom)
    {
        bool rtl = context.Style.RightToLeft;
        CellFormat format = slot.Cell.Format;
        if (top)
        {
            Take(format, FoEdge.Before, from.Border(FoEdge.Before), rtl);
        }

        if (bottom)
        {
            Take(format, FoEdge.After, from.Border(FoEdge.After), rtl);
        }

        if (slot.Column == 0)
        {
            Take(format, FoEdge.Start, from.Border(FoEdge.Start), rtl);
        }

        if (slot.Column + slot.Columns >= context.Widths.Count)
        {
            Take(format, FoEdge.End, from.Border(FoEdge.End), rtl);
        }
    }

    private static void Take(CellFormat format, FoEdge edge, Border? border, bool rtl)
    {
        if (border is null)
        {
            return;
        }

        switch (edge)
        {
            case FoEdge.Before:
                format.BorderTop ??= border;
                break;
            case FoEdge.After:
                format.BorderBottom ??= border;
                break;
            case FoEdge.Start when !rtl:
            case FoEdge.End when rtl:
                format.BorderLeft ??= border;
                break;
            default:
                format.BorderRight ??= border;
                break;
        }
    }

    /// <summary>A table cell: padding as cell margins, its borders and background, and its blocks read at its width.</summary>
    private Cell Cell(FoElement element, FoStyle style, TableContext context, int column, int columns, int depth)
    {
        Cell cell = new(document);
        CellFormat format = cell.Format;
        bool rtl = context.Style.RightToLeft;
        double width = context.Width(column, columns);
        if (columns > 1)
        {
            format.GridSpan = columns;
        }

        if (width > 0)
        {
            format.Width = TableWidth.Points(width);
        }

        // Borders take room in XSL-FO, where Word draws them in the cell's margin: the separate model gives a cell's content
        // room for its whole border (and the first row for the table's own top border), the collapsing model half of the
        // border that wins at the edge, the table's at the table's sides.
        bool firstRow = context.Table.Rows.Count == 0;
        double Room(FoEdge edge, bool outer) => context.Separate
            ? style.BorderWidth(edge) + (outer && edge == FoEdge.Before ? context.Style.BorderWidth(edge) : 0)
            : Math.Max(style.BorderWidth(edge), outer ? context.Style.BorderWidth(edge) : 0) / 2;
        double paddingStart = style.Padding(FoEdge.Start) + Room(FoEdge.Start, column == 0);
        double paddingEnd = style.Padding(FoEdge.End) + Room(FoEdge.End, column + columns >= context.Widths.Count);
        format.MarginTop = style.Padding(FoEdge.Before) + Room(FoEdge.Before, firstRow);
        format.MarginBottom = style.Padding(FoEdge.After) + Room(FoEdge.After, false);
        format.MarginLeft = rtl ? paddingEnd : paddingStart;
        format.MarginRight = rtl ? paddingStart : paddingEnd;
        format.BorderTop = style.Border(FoEdge.Before);
        format.BorderBottom = style.Border(FoEdge.After);
        format.BorderLeft = style.Border(rtl ? FoEdge.End : FoEdge.Start);
        format.BorderRight = style.Border(rtl ? FoEdge.Start : FoEdge.End);
        Shading? background = Background(style)
            ?? (style.Parent is { } row && row.Element.Is("table-row") ? Background(row) : null)
            ?? (GroupOf(style) is { } group ? Background(group) : null)
            ?? (column < context.ColumnStyles.Count && context.ColumnStyles[column] is { } columnStyle ? Background(columnStyle) : null);
        if (background is not null)
        {
            format.Shading = background;
        }

        format.VerticalAlignment = style.Keyword("display-align") switch
        {
            "center" => VerticalAlignment.Center,
            "after" => VerticalAlignment.Bottom,
            _ => null,
        };

        double content = Math.Max(1, width - paddingStart - paddingEnd);
        Flow inside = new(cell, content) { Static = context.Static };
        inside.PendingIds.AddRange(context.Ids);
        context.Ids.Clear();
        inside.PendingMarkers = context.TakeMarkers();
        AddId(element, inside, false);
        Content(element, style, inside, null, default, depth + 1);
        Finish(inside);
        return cell;
    }

    /// <summary>The table-header, table-footer or table-body a cell's properties come from.</summary>
    private static FoStyle? GroupOf(FoStyle cell)
    {
        for (FoStyle? style = cell.Parent; style is not null && !style.Element.Is("table"); style = style.Parent)
        {
            if (style.Element.IsFo && style.Element.LocalName is "table-header" or "table-footer" or "table-body")
            {
                return style;
            }
        }

        return null;
    }

    // ---- Lists ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// fo:list-block (XSL 1.1, 6.8): each item's body read as blocks; its label goes in front of the body's first line, as
    /// a hanging indent whose tab reaches the body's start, or in a paragraph of its own when it is more than a line of text
    /// or the body starts with something other than a paragraph.
    /// </summary>
    private void ListBlock(FoElement element, FoStyle parentStyle, Flow flow, Frame? frame, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        Close(flow);
        bool span = SpanAll(style, flow);
        BreakBefore(style, flow);
        flow.PendingSpace = Collapse(flow.PendingSpace, style.Space(FoEdge.Before));
        AddId(element, flow, false);
        BlockContainer started = flow.Container;
        int firstBlock = flow.Container.Blocks.Count;
        Paragraph? before = firstBlock > 0 ? flow.Container.Blocks[firstBlock - 1] as Paragraph : null;
        foreach (FoElement marker in element.Fo("marker"))
        {
            Marker(marker, flow);
        }

        foreach (FoElement item in element.Fo("list-item"))
        {
            ListItem(item, style, flow, state, depth + 1);
        }

        if (flow.Container != started)
        {
            firstBlock = 0;
        }

        if (style.Keeps("keep-together") && flow.Container.Blocks.Count - firstBlock > 1)
        {
            Group(flow.Container.Blocks, firstBlock);
        }

        if (style.Keeps("keep-with-previous") && before is not null)
        {
            before.Format.KeepWithNext = true;
        }

        if (style.Keeps("keep-with-next") && flow.Container.Blocks.Count > firstBlock && LastParagraph(flow.Container.Blocks[^1]) is { } last)
        {
            last.Format.KeepWithNext = true;
        }

        flow.PendingSpace = Collapse(flow.PendingSpace, style.Space(FoEdge.After));
        BreakAfter(style, flow);
        if (span)
        {
            EndSpan(flow);
        }
    }

    private void ListItem(FoElement item, FoStyle listStyle, Flow flow, InlineState state, int depth)
    {
        FoStyle style = StyleOf(item, listStyle, flow.Width);
        BreakBefore(style, flow);
        flow.PendingSpace = Collapse(flow.PendingSpace, style.Space(FoEdge.Before));
        AddId(item, flow, false);
        foreach (FoElement marker in item.Fo("marker"))
        {
            Marker(marker, flow);
        }

        FoElement? labelElement = item.FirstFo("list-item-label");
        FoElement? bodyElement = item.FirstFo("list-item-body");

        // The label, read on its own to see what it is.
        Flow scratch = new(new Body(document), flow.Width)
        {
            Origin = flow.Origin,
            EndOrigin = flow.EndOrigin,
            ShiftLeft = flow.ShiftLeft,
            ShiftRight = flow.ShiftRight,
            Static = flow.Static,
        };
        FoStyle? labelStyle = null;
        if (labelElement is not null)
        {
            labelStyle = StyleOf(labelElement, style, flow.Width);
            AddId(labelElement, scratch, false);
            Content(labelElement, labelStyle, scratch, null, state, depth + 1);
            Close(scratch);
        }

        flow.PendingIds.AddRange(scratch.PendingIds);
        flow.PendingFloats.AddRange(scratch.PendingFloats);
        BlockContainer started = flow.Container;
        int firstBlock = flow.Container.Blocks.Count;
        Paragraph? before = firstBlock > 0 ? flow.Container.Blocks[firstBlock - 1] as Paragraph : null;
        if (bodyElement is not null)
        {
            FoStyle bodyStyle = StyleOf(bodyElement, style, flow.Width);
            AddId(bodyElement, flow, false);
            Content(bodyElement, bodyStyle, flow, null, state, depth + 1);
            Close(flow);
        }

        if (flow.Container != started)
        {
            // A page break in the body started a section with other columns: the item starts at its top.
            firstBlock = 0;
        }

        // The label goes after the break before the body, not into the paragraph that makes it.
        while (firstBlock < flow.Container.Blocks.Count && flow.Container.Blocks[firstBlock] is Paragraph anchor && breakAnchors.Contains(anchor))
        {
            firstBlock++;
        }

        List<Block> label = [.. scratch.Container.Blocks];
        bool labelIsText = label.Count == 0 || (label.Count == 1 && label[0] is Paragraph);
        Paragraph? first = flow.Container.Blocks.Count > firstBlock ? FirstParagraph(flow.Container.Blocks[firstBlock]) : null;
        if (label.Count > 0 && labelIsText && first is not null)
        {
            Paragraph labelParagraph = (Paragraph)label[0];
            TrimEnd(labelParagraph.Inlines);
            double bodyStart = first.Format.LeftIndent ?? 0;
            double labelStart = labelParagraph.Format.LeftIndent ?? 0;
            List<Inline> moved = [.. labelParagraph.Inlines];
            int at = 0;
            while (at < first.Inlines.Count && first.Inlines[at] is BookmarkStart)
            {
                at++;
            }

            if (labelParagraph.Format.Alignment is ParagraphAlignment.Right or ParagraphAlignment.Center)
            {
                // An end-aligned label: a right tab stop at the label's end edge.
                double labelEnd = flow.Width - (labelStyle?.EndIndent ?? 0) - flow.Origin + flow.ShiftLeft;
                List<TabStop> stops = [.. first.Format.TabStops ?? []];
                stops.Add(new TabStop(labelEnd, TabAlignment.Right));
                first.Format.TabStops = stops;
                first.Inlines.Insert(at++, new Tab(document));
            }

            foreach (Inline inline in moved)
            {
                inline.Remove();
                first.Inlines.Insert(at++, inline);
            }

            // The label's paragraph goes, and its markers with its text.
            AddMarkers(first, labelParagraph.PageMarkers);
            if (moved.Count > 0)
            {
                first.Inlines.Insert(at, new Tab(document));
                if (labelStart < bodyStart)
                {
                    first.Format.FirstLineIndent = labelStart - bodyStart;
                }
                else
                {
                    // A label that does not hang: the tab goes to a stop just after it.
                    first.Format.FirstLineIndent = 0;
                }
            }
        }
        else if (label.Count > 0)
        {
            if (!labelIsText || first is null)
            {
                Warn(ConversionWarningKind.LayoutApproximated, "List labels that are more than a line of text, placed above their body");
            }

            int index = firstBlock;
            foreach (Block block in label)
            {
                block.Remove();
                flow.Container.Blocks.Insert(index++, block);
                if (block is Paragraph paragraph)
                {
                    paragraph.Format.KeepWithNext = true;
                }
            }

            if (label[0] is Paragraph labelFirst && flow.PendingSpace == 0 && index < flow.Container.Blocks.Count
                && flow.Container.Blocks[index] is Paragraph bodyFirst)
            {
                labelFirst.Format.SpaceBefore = bodyFirst.Format.SpaceBefore;
                bodyFirst.Format.SpaceBefore = 0;
            }
        }

        // Markers left waiting in the label, with no text after them, go with the item's text.
        if (scratch.PendingMarkers is { } unplaced)
        {
            if (first is not null)
            {
                AddMarkers(first, unplaced);
            }
            else
            {
                (flow.PendingMarkers ??= []).AddRange(unplaced);
            }
        }

        if (style.Keeps("keep-together") && flow.Container.Blocks.Count - firstBlock > 1)
        {
            Group(flow.Container.Blocks, firstBlock);
        }

        if (style.Keeps("keep-with-previous") && before is not null)
        {
            before.Format.KeepWithNext = true;
        }

        if (style.Keeps("keep-with-next") && flow.Container.Blocks.Count > firstBlock && LastParagraph(flow.Container.Blocks[^1]) is { } last)
        {
            last.Format.KeepWithNext = true;
        }

        flow.PendingSpace = Collapse(flow.PendingSpace, style.Space(FoEdge.After));
        BreakAfter(style, flow);
    }

    /// <summary>The first paragraph a block starts with, looking into groups; null for a table.</summary>
    private static Paragraph? FirstParagraph(Block block) => block switch
    {
        Paragraph paragraph => paragraph,
        ContentControl { Box: null } group when group.Blocks.Count > 0 => FirstParagraph(group.Blocks[0]),
        _ => null,
    };

    private static Paragraph? LastParagraph(Block block) => block switch
    {
        Paragraph paragraph => paragraph,
        ContentControl group when group.Blocks.Count > 0 => LastParagraph(group.Blocks[^1]),
        _ => null,
    };
}
