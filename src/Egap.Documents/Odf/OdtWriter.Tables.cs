using System.Runtime.CompilerServices;
using System.Xml.Linq;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Documents.Odf;

/// <summary>Tables (ODF 1.3 Part 3, 9): columns, header rows, rows, cells and their spans as covered cells.</summary>
internal sealed partial class OdtWriter
{
    private int tableCount;

    /// <summary>The most columns a table is written with, far more than any text table has; a row with more cells keeps them all.</summary>
    private const int MaxColumns = 1024;

    private void WriteTable(Table table, BlockTarget target)
    {
        if (table.Rows.Count == 0)
        {
            return;
        }

        TableFormat format = table.GetEffectiveFormat();
        if (format.Position is not null)
        {
            warnings.Add(ConversionWarningKind.LayoutApproximated, "Floating tables were written in the text: OpenDocument's tables do not float.");
        }

        double textWidth = Docx.ContainerTables.TextWidth(table);
        List<double> grid = Grid(table, textWidth);
        double width = grid.Sum();

        // The table's style: width, alignment, background, and a master page it starts.
        XElement props = new(StyleNs + "table-properties", new XAttribute(StyleNs + "width", Pt(width)));
        string align = format.Alignment switch
        {
            TableAlignment.Center => "center",
            TableAlignment.Right => "right",
            _ => format.Indent is { } indent && indent != 0 ? "margins" : "left",
        };
        props.Add(new XAttribute(TableNs + "align", align));
        if (align == "margins")
        {
            props.Add(new XAttribute(FoNs + "margin-left", Pt(format.Indent!.Value)),
                new XAttribute(FoNs + "margin-right", Pt(Math.Max(0, textWidth - width - format.Indent.Value))));
        }

        if (format.Shading is { } shading)
        {
            props.Add(new XAttribute(FoNs + "background-color", Background(shading)));
        }

        if (format.Bidi == true)
        {
            props.Add(new XAttribute(StyleNs + "writing-mode", "rl-tb"));
        }

        string? master = null;
        if (target.Main && pendingMaster is { } pending)
        {
            master = pending.Master;
            if (pending.PageNumber is { } number)
            {
                props.Add(new XAttribute(StyleNs + "page-number", Int(Math.Max(0, number))));
            }

            pendingMaster = null;
        }

        string name = "Table" + Int(++tableCount);
        XElement element = new(TableNs + "table", new XAttribute(TableNs + "name", name), new XAttribute(TableNs + "style-name", Auto("table", null, master, props)));
        foreach (double column in grid)
        {
            element.Add(new XElement(TableNs + "table-column",
                new XAttribute(TableNs + "style-name", Auto("table-column", null, null, new XElement(StyleNs + "table-column-properties",
                    new XAttribute(StyleNs + "column-width", Pt(column)))))));
        }

        // Vertical merges: how many rows each restarting cell spans, by its row and grid column.
        List<List<(Cell Cell, int Column, int Span)>> layout = [.. table.Rows.Select(Positions)];
        bool filled = false;
        HashSet<Cell> continued = Continued(layout);
        XElement? header = null;
        bool headerDone = false;
        for (int r = 0; r < table.Rows.Count; r++)
        {
            Row row = table.Rows[r];
            RowFormat rowFormat = row.GetEffectiveFormat();
            XElement rowElement = new(TableNs + "table-row");
            XElement rowProps = new(StyleNs + "table-row-properties");
            if (rowFormat.Height is > 0 and var height)
            {
                rowProps.Add(new XAttribute(StyleNs + (rowFormat.HeightRule == RowHeightRule.Exactly ? "row-height" : "min-row-height"), Pt(height)));
            }

            if (rowFormat.CantSplit == true)
            {
                rowProps.Add(new XAttribute(FoNs + "keep-together", "always"));
            }

            if (row.Revision is not null && allowChanges)
            {
                // LibreOffice's mark of a tracked row: its cells' tracked text changes insert or delete the whole row.
                rowProps.Add(new XAttribute(LoExtNs + "text-changes-only", "false"));
            }

            if (rowProps.HasAttributes)
            {
                rowElement.Add(new XAttribute(TableNs + "style-name", Auto("table-row", null, null, rowProps)));
            }

            int column = 0;
            int before = layout[r] is [var leading, ..] ? leading.Column : 0;
            if (before > 0)
            {
                Fill(rowElement, before, row);
                column = before;
                filled = true;
            }

            foreach ((Cell cell, int start, int span) in layout[r])
            {
                Cover(rowElement, start - column);
                column = start;

                CellFormat cellFormat = cell.GetEffectiveFormat();
                if (continued.Contains(cell))
                {
                    Cover(rowElement, span);

                    column += span;
                    continue;
                }

                int rows = 1;
                while (r + rows < layout.Count && layout[r + rows].Any(c => c.Column == start && continued.Contains(c.Cell)))
                {
                    rows++;
                }

                // Word takes a merged cell's bottom edge from the last cell of the merge.
                Border? lastBottom = rows > 1
                    ? layout[r + rows - 1].First(c => c.Column == start && continued.Contains(c.Cell)).Cell.GetEffectiveFormat().BorderBottom
                    : null;
                XElement cellElement = new(TableNs + "table-cell",
                    new XAttribute(TableNs + "style-name", CellStyle(cellFormat, format, (r, r + rows - 1), table.Rows.Count, start, span, grid.Count, lastBottom)),
                    new XAttribute(OfficeNs + "value-type", "string"));

                if (rows > 1)
                {
                    cellElement.Add(new XAttribute(TableNs + "number-rows-spanned", Int(rows)));
                }

                if (span > 1)
                {
                    cellElement.Add(new XAttribute(TableNs + "number-columns-spanned", Int(span)));
                }

                // ODF tracks no rows: a tracked row's cells are written as inserted or deleted text, which the reader takes
                // back as the row's change.
                Revision? outerRow = rowRevision;
                rowRevision = row.Revision ?? outerRow;
                WriteStory(cell.Blocks, cellElement);
                rowRevision = outerRow;
                if (row.Revision is { } tracked && allowChanges)
                {
                    MarkEmptyCell(cellElement, tracked);
                }
                rowElement.Add(cellElement);
                Cover(rowElement, span - 1);

                column = start + span;
            }

            if (rowFormat.GridAfter is > 0 and var after && grid.Count > column)
            {
                Fill(rowElement, Math.Min(after, grid.Count - column), row);
                column += Math.Min(after, grid.Count - column);
                filled = true;
            }

            Cover(rowElement, grid.Count - column);

            if (!rowElement.Elements().Any(e => e.Name.Namespace == TableNs && e.Name.LocalName.EndsWith("cell", StringComparison.Ordinal)))
            {
                rowElement.Add(new XElement(TableNs + "table-cell", new XElement(TextNs + "p")));
            }

            if (!headerDone && rowFormat.IsHeader == true)
            {
                header ??= new XElement(TableNs + "table-header-rows");
                header.Add(rowElement);
                if (header.Parent is null)
                {
                    element.Add(header);
                }

                continue;
            }

            headerDone = true;
            element.Add(rowElement);
        }

        if (filled)
        {
            warnings.Add(ConversionWarningKind.TableSimplified, "Table rows that start or end partway across the grid were filled with empty cells.");
        }

        target.Container.Add(element);
    }

    /// <summary>An empty cell without borders over grid columns a row skips: ODF's rows cover every column.</summary>
    private void Fill(XElement rowElement, int span, Row row)
    {
        XElement props = new(StyleNs + "table-cell-properties", new XAttribute(FoNs + "border", "none"), new XAttribute(FoNs + "padding", "0pt"));
        XElement cell = new(TableNs + "table-cell", new XAttribute(TableNs + "style-name", Auto("table-cell", null, null, props)));
        if (span > 1)
        {
            cell.Add(new XAttribute(TableNs + "number-columns-spanned", Int(span)));
        }

        cell.Add(new XElement(TextNs + "p"));
        if (row.Revision is { } tracked && allowChanges)
        {
            MarkEmptyCell(cell, tracked);
        }

        rowElement.Add(cell);
        Cover(rowElement, span - 1);
    }

    /// <summary>Adds covered cells; a run longer than any table Word makes is written as one element that repeats.</summary>
    private static void Cover(XElement row, int count)
    {
        if (count > 63)
        {
            row.Add(new XElement(TableNs + "covered-table-cell", new XAttribute(TableNs + "number-columns-repeated", Int(count))));
            return;
        }

        for (int i = 0; i < count; i++)
        {
            row.Add(new XElement(TableNs + "covered-table-cell"));
        }
    }

    /// <summary>An empty cell of a tracked row gets an empty change, so a reader still finds the row's change.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void MarkEmptyCell(XElement cell, Revision revision)
    {
        if (cell.Descendants().Any(e => e.Name.Namespace == TextNs && e.Name.LocalName is "change" or "change-start")
            || cell.Element(TextNs + "p") is not { } paragraph)
        {
            return;
        }

        XElement change = NewRegion(revision);
        string id = change.Parent!.Attribute(TextNs + "id")!.Value;
        if (revision.Removes)
        {
            change.Add(new XElement(TextNs + "p"));
            paragraph.AddFirst(new XElement(TextNs + "change", new XAttribute(TextNs + "change-id", id)));
        }
        else
        {
            paragraph.AddFirst(new XElement(TextNs + "change-start", new XAttribute(TextNs + "change-id", id)), new XElement(TextNs + "change-end", new XAttribute(TextNs + "change-id", id)));
        }
    }

    /// <summary>A row's cells with the grid column each starts at and the columns it spans.</summary>
    private static List<(Cell Cell, int Column, int Span)> Positions(Row row)
    {
        List<(Cell, int, int)> cells = [];
        int column = 0;
        NodeCollection<Cell> each = row.Cells;
        int after = each.Count;
        column = Math.Clamp(row.GetEffectiveFormat().GridBefore ?? 0, 0, Math.Max(0, MaxColumns - after));
        foreach (Cell cell in each)
        {
            // Every cell after this one keeps a column of its own.
            after--;
            int span = Math.Min(Span(cell), Math.Max(1, MaxColumns - column - after));
            cells.Add((cell, column, span));
            column += span;
        }

        return cells;
    }

    private static int Span(Cell cell) => Math.Clamp(cell.Format.GridSpan ?? 1, 1, 1000);

    /// <summary>
    /// The cells that continue a vertical merge from the cell above: same grid column and span as a cell above that starts or
    /// continues one. Others marked to continue start a cell of their own, as ODF's covered cells must lie under a spanning cell.
    /// </summary>
    private static HashSet<Cell> Continued(List<List<(Cell Cell, int Column, int Span)>> layout)
    {
        HashSet<Cell> continued = [];
        for (int r = 1; r < layout.Count; r++)
        {
            foreach ((Cell cell, int column, int span) in layout[r])
            {
                if (cell.GetEffectiveFormat().VerticalMerge == VerticalMerge.Continue
                    && layout[r - 1].Any(a => a.Column == column && a.Span == span
                        && (continued.Contains(a.Cell) || a.Cell.GetEffectiveFormat().VerticalMerge == VerticalMerge.Restart)))
                {
                    continued.Add(cell);
                }
            }
        }

        return continued;
    }

    /// <summary>The table's column widths: its grid, else its first row's cell widths, else the text width shared out.</summary>
    private List<double> Grid(Table table, double textWidth)
    {
        int columns = 1;
        foreach (Row row in table.Rows)
        {
            NodeCollection<Cell> cells = row.Cells;
            int spanned = cells.Sum(Span);
            int written = Math.Min(spanned, Math.Max(MaxColumns, cells.Count));
            if (written < spanned)
            {
                warnings.Add(ConversionWarningKind.LayoutApproximated, "Table cells spanning past 1,024 columns were narrowed.");
            }

            RowFormat format = row.GetEffectiveFormat();
            long skipped = Math.Max(0L, format.GridBefore ?? 0) + Math.Max(0, format.GridAfter ?? 0);
            columns = Math.Max(columns, (int)Math.Min(written + skipped, Math.Max(MaxColumns, written)));
        }
        List<double> grid = table.Grid is { Count: > 0 } g ? [.. g.Take(columns)] : [];
        if (grid.Count < columns)
        {
            double tableWidth = table.Format.Width is { Unit: WidthUnit.Points, Value: > 0 } w ? w.Value
                : table.Format.Width is { Unit: WidthUnit.Percent, Value: > 0 } p ? textWidth * p.Value / 100 : textWidth;
            double known = grid.Sum();
            double each = Math.Max(0, tableWidth - known) / (columns - grid.Count);
            while (grid.Count < columns)
            {
                grid.Add(each);
            }
        }

        for (int i = 0; i < grid.Count; i++)
        {
            if (!(grid[i] > 0))
            {
                grid[i] = 0.75;
            }
        }

        return grid;
    }

    /// <summary>
    /// A cell's style: its borders, with the table's outer and inside borders for those it does not set, its padding,
    /// vertical alignment and background.
    /// </summary>
    private string CellStyle(CellFormat cell, TableFormat table, (int First, int Last) row, int rows, int column, int span, int columns, Border? lastBottom)
    {
        XElement props = new(StyleNs + "table-cell-properties");
        Border? top = cell.BorderTop ?? (row.First == 0 ? table.BorderTop : table.BorderInsideHorizontal);
        Border? bottom = lastBottom ?? cell.BorderBottom ?? (row.Last == rows - 1 ? table.BorderBottom : table.BorderInsideHorizontal);
        Border? left = cell.BorderLeft ?? (column == 0 ? table.BorderLeft : table.BorderInsideVertical);
        Border? right = cell.BorderRight ?? (column + span >= columns ? table.BorderRight : table.BorderInsideVertical);
        Borders(props, top ?? Border.None, bottom ?? Border.None, left ?? Border.None, right ?? Border.None, padding: false);
        props.Add(new XAttribute(FoNs + "padding-top", Pt(Math.Max(0, cell.MarginTop ?? table.CellMarginTop ?? 0))),
            new XAttribute(FoNs + "padding-bottom", Pt(Math.Max(0, cell.MarginBottom ?? table.CellMarginBottom ?? 0))),
            new XAttribute(FoNs + "padding-left", Pt(Math.Max(0, cell.MarginLeft ?? table.CellMarginLeft ?? document.Settings.WordCompatibility.DefaultCellMargin))),
            new XAttribute(FoNs + "padding-right", Pt(Math.Max(0, cell.MarginRight ?? table.CellMarginRight ?? document.Settings.WordCompatibility.DefaultCellMargin))));
        if (cell.VerticalAlignment is { } vertical)
        {
            props.Add(new XAttribute(StyleNs + "vertical-align", vertical switch
            {
                VerticalAlignment.Center => "middle",
                VerticalAlignment.Bottom => "bottom",
                _ => "top",
            }));
        }

        if (cell.Shading is { } shading)
        {
            props.Add(new XAttribute(FoNs + "background-color", Background(shading)));
        }

        if (cell.TextDirection == TextDirection.TopToBottom)
        {
            props.Add(new XAttribute(StyleNs + "writing-mode", "tb-rl"));
        }
        else if (cell.TextDirection == TextDirection.BottomToTop)
        {
            // ODF 1.3 has no value for bottom to top: LibreOffice's attribute says it.
            props.Add(new XAttribute(LoExtNs + "writing-mode", "bt-lr"));
        }

        return Auto("table-cell", null, null, props);
    }
}
