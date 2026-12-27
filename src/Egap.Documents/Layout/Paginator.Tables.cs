using Egami.Pixels;

namespace Egap.Documents.Layout;

/// <summary>
/// Tables (Phase 6 Build Plan task 18): grid widths, fixed or fitted to their content; cells spanning grid columns and
/// merged down rows; header rows repeated on each page; rows that split across pages unless they may not; and each cell's
/// borders, from its own, the table's inside and outside borders and the table style, and its shading.
/// </summary>
internal sealed partial class Paginator
{
    /// <summary>A table measured for one column width: grid, cells with their borders, and each row's height.</summary>
    private sealed class TablePlan
    {
        public required Table Table { get; init; }

        public required double Left { get; init; }

        public required double Width { get; init; }

        public required List<RowPlan> Rows { get; init; }

        public required int HeaderRows { get; init; }

        /// <summary>How many of the last rows repeat at the bottom of each part the table continues from.</summary>
        public int FooterRows { get; init; }
    }

    private sealed class RowPlan
    {
        public required Row Row { get; init; }

        public required RowFormat Format { get; init; }

        public required List<CellPlan> Cells { get; init; }

        /// <summary>The row's height laid out whole, merges counted.</summary>
        public double Height { get; set; }

        /// <summary>Whether a cell merges down from or into this row.</summary>
        public bool HasMerges { get; set; }

        /// <summary>
        /// The room the horizontal border above the row takes (the table's top border on the first row), which Word adds to the
        /// row's height and puts the content below; 0 in a row of exact height. A float, which fits beside the flag above.
        /// </summary>
        public float Above { get; set; }
    }

    private sealed class CellPlan
    {
        public required Cell Cell { get; init; }

        public required CellFormat Format { get; init; }

        public required int Column { get; init; }

        public required double X { get; init; }

        public required double Width { get; init; }

        public required (double Top, double Left, double Bottom, double Right) Margins { get; init; }

        public required CellBorders Borders { get; init; }

        public required Rgba8? Fill { get; init; }

        /// <summary>The rows a restarting vertical merge covers (1 for a plain cell, 0 for a cell a merge continues into).</summary>
        public int RowSpan { get; set; } = 1;

        public double ContentHeight { get; set; }
    }

    /// <summary>
    /// Where blocks go on after a part of them: the block, and the line of its paragraph or the row of its table, with, for a
    /// row that itself broke, where each of its cells goes on.
    /// </summary>
    internal readonly record struct Cursor(int Block, int Line, Broken? Within = null)
    {
        public Cursor(int block, int line, Cursor[]? cells, Merge[]? merged)
            : this(block, line, cells is null && merged is null ? null : new Broken(cells, merged))
        {
        }

        public Cursor[]? Cells => Within?.Cells;

        public Merge[]? Merged => Within?.Merged;

        /// <summary>A cursor past every block.</summary>
        public static Cursor End => new(int.MaxValue, 0);
    }

    /// <summary>
    /// Where a broken row's cells and merged cells go on: apart from <see cref="Cursor"/>, which every cell of a table has.
    /// </summary>
    internal sealed record Broken(Cursor[]? Cells, Merge[]? Merged);

    /// <summary>A vertically merged cell going on: the row it starts on, its grid column and where its blocks go on.</summary>
    internal readonly record struct Merge(int Row, int Column, Cursor Cursor);

    /// <summary>
    /// The vertically merged cells of the part of a table being placed: the part's foot, those going on from the part
    /// before (placed with the part's first row, then null) and those going on to the next.
    /// </summary>
    private sealed class PartMerges(double foot, List<Merge>? carried)
    {
        public double Foot { get; set; } = foot;

        public List<Merge>? Carried { get; set; } = carried;

        public List<Merge> Next { get; } = [];

        /// <summary>
        /// Rows of the part made taller than planned, for what is left of a merged cell going on that the rows it covers
        /// have no room for.
        /// </summary>
        public Dictionary<int, double>? Taller { get; set; }

        public double ExtraOf(int row) => Taller?.GetValueOrDefault(row) ?? 0;

        /// <summary>Back to how it was before a row part that is not kept.</summary>
        public void Undo(int going, List<Merge>? coming)
        {
            Next.RemoveRange(going, Next.Count - going);
            Carried = coming;
        }
    }

    /// <summary>
    /// Plans made in this pass, by table, position and width: a nested table is planned when its cell is measured and again
    /// when it is placed, which, nested deep, doubles the work at every level.
    /// </summary>
    private readonly Dictionary<(Table Table, double X, double Available), TablePlan> plans = [];

    private TablePlan Plan(Table table, double x, double available)
    {
        if (plans.TryGetValue((table, x, available), out TablePlan? planned))
        {
            return planned;
        }

        TablePlan plan = MakePlan(table, x, available);
        plans[(table, x, available)] = plan;
        return plan;
    }

    /// <summary>
    /// Before Word 2013's layout (compatibility mode 15), a left-aligned table's indent is measured to its first cell's text,
    /// so the table's edge sits the cell's left margin further left: that margin, or 0.
    /// </summary>
    private double LegacyIndent(Table table, TableFormat format, CellFormat? first = null)
    {
        return format.Alignment is null or TableAlignment.Left ? LegacyTextLeft(table, format, first) : 0;
    }

    /// <summary>
    /// Before Word 2013's layout, how far a table's first cell's text starts in from the table's edge (that cell's left margin),
    /// which Word's older layout measures the table by; 0 from mode 15 and for a table in a cell, which Word lays out as mode 15
    /// does.
    /// </summary>
    private double LegacyTextLeft(Table table, TableFormat format, CellFormat? first = null)
    {
        return document.Settings.WordCompatibility.TableIndentFromCellText && table.Parent is not Cell
            && table.Rows.Count > 0 && table.Rows[0].Cells.Count > 0
            ? (first ?? table.Rows[0].Cells[0].GetEffectiveFormat()).MarginLeft ?? format.CellMarginLeft ?? DefaultCellMargin : 0;
    }

    /// <summary>The same for the end of the last cell's text on the first row: its right margin, or 0 (<see cref="LegacyTextLeft"/>).</summary>
    private double LegacyTextRight(Table table, TableFormat format)
    {
        return document.Settings.WordCompatibility.TableIndentFromCellText && table.Parent is not Cell
            && table.Rows.Count > 0 && table.Rows[0].Cells.Count > 0
            ? table.Rows[0].Cells[^1].GetEffectiveFormat().MarginRight ?? format.CellMarginRight ?? DefaultCellMargin : 0;
    }

    /// <summary>
    /// How far a table in the flow moves from where its indent and alignment put it (left negative), before Word 2013's
    /// layout: a left-aligned table left by its <see cref="LegacyIndent"/>, a right-aligned one right by its first cell's left
    /// margin, a centred one not at all, and a table in a cell not at all. From Word 2013's layout, and for a table in a cell
    /// in every mode, a left-aligned table moves right by half its first cell's left border instead (<see cref="HalfLeftBorder"/>).
    /// </summary>
    private double LegacyShift(Table table, TableFormat format, CellFormat? first)
    {
        return format.Alignment switch
        {
            TableAlignment.Center => 0,
            TableAlignment.Right => LegacyTextLeft(table, format, first),
            _ when !document.Settings.WordCompatibility.TableIndentFromCellText || table.Parent is Cell => HalfLeftBorder(table, format, first),
            _ => -LegacyIndent(table, format, first),
        };
    }

    /// <summary>
    /// Half the drawn width of the first cell's left border, by which Word 2013's layout moves a left-aligned table right; 0
    /// where borders take no room of their own (<see cref="WordCompatibility.BordersTakeRowRoom"/>).
    /// </summary>
    private double HalfLeftBorder(Table table, TableFormat format, CellFormat? first = null)
    {
        if (!document.Settings.WordCompatibility.BordersTakeRowRoom || table.Rows.Count == 0 || table.Rows[0].Cells.Count == 0)
        {
            return 0;
        }

        Border? border = (first ?? table.Rows[0].Cells[0].GetEffectiveFormat()).BorderLeft ?? format.BorderLeft;
        return border is null || border.Style == BorderStyle.None || border.Width <= 0 ? 0 : border.Width / 2;
    }

    /// <summary>
    /// How far a floating table's edge goes from the x its position gives the table (left negative). Before Word 2013's layout
    /// the position places the table from its first cell's text (left margin L in) to the end of its last cell's text (right
    /// margin R in), with its indent inside: placed at the left or by an offset the edge goes L left and the indent right,
    /// centred by (indent − L + R) / 2, at the right R right. From Word 2013 the position places the table's edge, a table at the
    /// left or by an offset half its left border right; a floating table in a cell is placed so in every mode.
    /// </summary>
    private double FloatShift(Table table, FloatingAlignment alignment)
    {
        TableFormat format = table.GetEffectiveFormat();
        if (!document.Settings.WordCompatibility.TableIndentFromCellText || table.Parent is Cell)
        {
            return alignment is FloatingAlignment.None or FloatingAlignment.Start or FloatingAlignment.Inside ? HalfLeftBorder(table, format) : 0;
        }

        double left = LegacyTextLeft(table, format);
        double right = LegacyTextRight(table, format);
        double indent = format.Indent ?? 0;
        return alignment switch
        {
            FloatingAlignment.Center => (indent - left + right) / 2,
            FloatingAlignment.End or FloatingAlignment.Outside => right,
            _ => indent - left,
        };
    }

    /// <summary>
    /// The width a percentage table width is a share of: the text width, and before Word 2013's layout also the first cell's
    /// left and the last cell's right margins, since Word's older layout measures the table to its cells' text.
    /// </summary>
    private double PercentBase(Table table, TableFormat format, double available)
    {
        return available + LegacyTextLeft(table, format) + LegacyTextRight(table, format);
    }

    /// <summary>How many grid columns every row of the table leaves empty before its first cell (its rows' least gridBefore).</summary>
    private static int CommonGridBefore(Table table, int columns)
    {
        int common = int.MaxValue;
        foreach (Row row in table.Rows)
        {
            common = Math.Min(common, row.Format.GridBefore ?? 0);
            if (common == 0)
            {
                return 0;
            }
        }

        return common == int.MaxValue ? 0 : Math.Min(common, columns);
    }

    private double DefaultCellMargin => document.Settings.WordCompatibility.DefaultCellMargin;

    private TablePlan MakePlan(Table table, double x, double available)
    {
        TableFormat format = table.GetEffectiveFormat();
        if (format.Position is not null && !MayFloat(table) && !InTextAsWord(table))
        {
            NoteInlineFloat(table);
        }

        double[] grid = GridWidths(table, format, available);

        // Grid columns that every row leaves empty before its first cell (gridBefore) fall away, as in Word: the table's edge
        // is where its first used column starts.
        int dropped = CommonGridBefore(table, grid.Length);
        double width = grid.Sum();
        for (int i = 0; i < dropped; i++)
        {
            width -= grid[i];
        }

        double left = x + (format.Indent ?? 0);

        if (format.Alignment == TableAlignment.Center)
        {
            left = x + ((available - width) / 2);
        }
        else if (format.Alignment == TableAlignment.Right)
        {
            left = x + available - width;
        }

        // The first cell's format, which the shift and the cell's plan both read.
        CellFormat? first = table.Rows.Count > 0 && table.Rows[0].Cells.Count > 0 ? table.Rows[0].Cells[0].GetEffectiveFormat() : null;
        left += LegacyShift(table, format, first);

        // A right-to-left table has its columns from the right, and its left and right formats are those of its start and end:
        // a table in the flow is mirrored in the room it has, a floating one in its own place.
        bool mirrored = format.Bidi == true;
        if (mirrored && format.Position is null)
        {
            left = x + x + available - left - width;
        }

        List<RowPlan> rows = [];
        for (int r = 0; r < table.Rows.Count; r++)
        {
            Row row = table.Rows[r];

            // With deletions in balloons a deleted row leaves the table, as Word prints it; its balloon's anchor goes to the
            // start of the next row (see ParagraphBridge).
            if (balloons == RevisionBalloons.Revisions && row.Revision is { Removes: true } && r + 1 < table.Rows.Count && table.Rows[r + 1].Cells.Count > 0)
            {
                continue;
            }

            // A row with gridBefore starts after those grid columns, their widths from the grid.
            List<CellPlan> cells = [];
            int column = Math.Clamp(row.Format.GridBefore ?? 0, dropped, grid.Length);
            double cx = left;
            for (int i = dropped; i < column; i++)
            {
                cx += grid[i];
            }

            for (int c = 0; c < row.Cells.Count; c++)
            {
                Cell cell = row.Cells[c];
                CellFormat cellFormat = r == 0 && c == 0 && first is not null ? first : cell.GetEffectiveFormat();
                int span = Math.Max(1, cellFormat.GridSpan ?? 1);
                double cellWidth = 0;
                for (int i = column; i < Math.Min(grid.Length, column + span); i++)
                {
                    cellWidth += grid[i];
                }

                bool firstColumn = c == 0;
                bool lastColumn = c == row.Cells.Count - 1;
                CellBorders borders = new(
                    cellFormat.BorderTop ?? (r == 0 ? format.BorderTop : format.BorderInsideHorizontal),
                    cellFormat.BorderLeft ?? (firstColumn ? format.BorderLeft : format.BorderInsideVertical),
                    cellFormat.BorderBottom ?? (r == table.Rows.Count - 1 ? format.BorderBottom : format.BorderInsideHorizontal),
                    cellFormat.BorderRight ?? (lastColumn ? format.BorderRight : format.BorderInsideVertical));
                Shading? shading = cellFormat.Shading ?? format.Shading;
                double start = cellFormat.MarginLeft ?? format.CellMarginLeft ?? DefaultCellMargin;
                double end = cellFormat.MarginRight ?? format.CellMarginRight ?? DefaultCellMargin;
                if (mirrored)
                {
                    (start, end) = (end, start);
                    borders = borders with { Left = borders.Right, Right = borders.Left };
                }

                cells.Add(new CellPlan
                {
                    Cell = cell,
                    Format = cellFormat,
                    Column = column,
                    X = mirrored ? left + left + width - cx - cellWidth : cx,
                    Width = cellWidth,
                    Margins = (cellFormat.MarginTop ?? format.CellMarginTop ?? 0, start, cellFormat.MarginBottom ?? format.CellMarginBottom ?? 0, end),
                    Borders = borders,
                    Fill = shading is { } s && s.Fill.Kind != DocumentColorKind.Auto ? s.Fill.Resolve(document.Theme, default) : null,
                });
                column += span;
                cx += cellWidth;
            }

            rows.Add(new RowPlan { Row = row, Format = row.GetEffectiveFormat(), Cells = cells });
        }

        // Vertical merges: a restarting cell covers the cells below it in the same grid column that continue it.
        for (int r = 0; r < rows.Count; r++)
        {
            foreach (CellPlan cell in rows[r].Cells)
            {
                // A continuing cell no merge above covers starts one itself, so its content shows.
                if (cell.RowSpan == 0 || cell.Format.VerticalMerge is not (VerticalMerge.Restart or VerticalMerge.Continue))
                {
                    continue;
                }

                int span = 1;
                while (r + span < rows.Count && rows[r + span].Cells.Find(c => c.Column == cell.Column) is { Format.VerticalMerge: VerticalMerge.Continue } covered)
                {
                    covered.RowSpan = 0;
                    rows[r + span].HasMerges = true;
                    span++;
                }

                cell.RowSpan = span;
                rows[r].HasMerges |= span > 1;
            }
        }

        // Row heights: each cell's content, merged cells adding what their rows lack to the last row they cover.
        for (int r = 0; r < rows.Count; r++)
        {
            RowPlan row = rows[r];
            double height = 0;
            foreach (CellPlan cell in row.Cells)
            {
                if (cell.RowSpan == 0)
                {
                    continue;
                }

                measuring++;
                double cellWidth = Math.Max(1, cell.Width - cell.Margins.Left - cell.Margins.Right);
                CellScope scope = EnterCell(cell, 0, 0, cellWidth);
                double content = WithFloats(LayBlocks(cell.Cell.Blocks, 0, 0, cellWidth, scope).Height, 0, AreaOf(scope));
                LeaveCell();
                measuring--;

                cell.ContentHeight = content + cell.Margins.Top + cell.Margins.Bottom;
                if (cell.RowSpan == 1)
                {
                    height = Math.Max(height, cell.ContentHeight);
                }
            }

            row.Above = (float)AboveRoom(rows, r);
            row.Height = RowHeight(row.Format, height) + row.Above + BelowRoom(rows, row);
        }

        for (int r = 0; r < rows.Count; r++)
        {
            foreach (CellPlan cell in rows[r].Cells.Where(c => c.RowSpan > 1))
            {
                double covered = 0;
                for (int i = r; i < r + cell.RowSpan; i++)
                {
                    covered += rows[i].Height;
                }

                RowPlan last = rows[r + cell.RowSpan - 1];
                double needed = cell.ContentHeight + rows[r].Above + BelowRoom(rows, last);
                if (needed > covered)
                {
                    last.Height = RowHeight(last.Format, last.Height + (needed - covered));
                }
            }
        }

        int headerRows = 0;
        while (headerRows < rows.Count && rows[headerRows].Format.IsHeader == true)
        {
            headerRows++;
        }

        int footerRows = 0;
        while (footerRows < rows.Count - headerRows && rows[rows.Count - 1 - footerRows].Format.IsFooter == true)
        {
            footerRows++;
        }

        return new TablePlan { Table = table, Left = left, Width = width, Rows = rows, HeaderRows = headerRows, FooterRows = footerRows };
    }

    /// <summary>
    /// Word gives a horizontal border room of its own: the border between two rows (the wider of the upper row's bottom and the
    /// lower row's top borders) adds its width to the lower row's height, above the content, and so do the table's top border
    /// on the first row and its bottom border below the last. A row of exact height keeps its height.
    /// </summary>
    private double AboveRoom(List<RowPlan> rows, int r)
    {
        if (!TakesBorderRoom(rows[r]))
        {
            return 0;
        }

        double above = 0;
        foreach (CellPlan cell in rows[r].Cells)
        {
            above = Math.Max(above, BorderRoom(cell.Borders.Top));
        }

        if (r > 0)
        {
            foreach (CellPlan cell in rows[r - 1].Cells)
            {
                above = Math.Max(above, BorderRoom(cell.Borders.Bottom));
            }
        }

        return above;
    }

    /// <summary>The room the table's bottom border takes below the last row (<see cref="AboveRoom"/>); 0 for the other rows.</summary>
    private double BelowRoom(List<RowPlan> rows, RowPlan row)
    {
        double below = 0;
        if (row == rows[^1] && TakesBorderRoom(row))
        {
            foreach (CellPlan cell in row.Cells)
            {
                below = Math.Max(below, BorderRoom(cell.Borders.Bottom));
            }
        }

        return below;
    }

    private bool TakesBorderRoom(RowPlan row) => row.Format.HeightRule != RowHeightRule.Exactly && document.Settings.WordCompatibility.BordersTakeRowRoom;

    /// <summary>The height a horizontal border takes: its width, three times that for a double border (two lines and the gap).</summary>
    private static double BorderRoom(Border? border)
    {
        return border is null || border.Style == BorderStyle.None || border.Width <= 0 ? 0
            : border.Style == BorderStyle.Double ? border.Width * 3 : border.Width;
    }

    private static double RowHeight(RowFormat format, double content)
    {
        return format.Height is double given
            ? format.HeightRule == RowHeightRule.Exactly ? given : Math.Max(content, given)
            : content;
    }

    /// <summary>Flows a body table down columns and pages, repeating header rows and splitting rows that may split.</summary>
    private void FlowTable(Table table)
    {
        if (Floats(table, out TablePosition position))
        {
            FlowFloatingTable(table, position);
            return;
        }

        TablePlan plan = Plan(table, Column.X, Column.Width);
        double planWidth = Column.Width;
        int r = 0;
        Cursor[]? resume = null;
        List<Merge>? carried = null;
        bool merges = plan.Rows.Exists(row => row.HasMerges);
        bool firstChunk = true;
        while (r < plan.Rows.Count)
        {
            // Another column or page may stand elsewhere across and be another width: the part there is planned for it.
            TablePlan here = Plan(table, Column.X, Column.Width);
            if ((resume is not null && !SameWidths(here.Rows[r], plan.Rows[r]))
                || (carried is not null && !SameWidths(here, plan, carried)))
            {
                // A row or merged cell broken between its lines keeps the widths its lines were counted at.
                here = Plan(table, Column.X, planWidth);
            }
            else
            {
                planWidth = Column.Width;
            }

            plan = here;
            double top = y;
            List<LayoutBox> rows = [];
            double at = top;
            double bottom = ColumnBottom;
            bool startedAtTop = NothingBetter;

            // Header rows repeat at the top of each later part of the table, while they leave room for the rows they head.
            double headers = plan.Rows.Take(plan.HeaderRows).Sum(h => h.Height);
            if (!firstChunk && plan.HeaderRows > 0 && r >= plan.HeaderRows && top + headers + Math.Min(plan.Rows[r].Height, 24) <= bottom)
            {
                for (int h = 0; h < plan.HeaderRows && at + plan.Rows[h].Height <= bottom; h++)
                {
                    rows.Add(PlaceRow(plan, plan.Rows[h], at, plan.Rows[h].Height, null, out _, repeated: true));
                    at += plan.Rows[h].Height;
                }
            }

            // Footer rows repeat at the bottom of each part the table continues from, so the rows above them leave room.
            int footerStart = plan.Rows.Count - plan.FooterRows;
            double footers = plan.Rows.Skip(footerStart).Sum(f => f.Height);
            int placedHere = 0;
            PartMerges? part = merges ? new PartMerges(bottom, carried) : null;
            while (r < plan.Rows.Count)
            {
                RowPlan row = plan.Rows[r];
                // Footnotes placed with the rows above raise the foot, and the row's own must fit under it too.
                double reserve = r < footerStart && plan.FooterRows > 0 ? footers : 0;
                bottom = ColumnBottom - reserve;
                if (part is not null)
                {
                    part.Foot = bottom;
                }

                double needed = resume is null ? row.Height : PartHeight(plan, row, resume, bottom - NotesRoomOf(row) - at);
                if (part is not null)
                {
                    needed = RoomForMerged(plan, part, r, needed, bottom - NotesRoomOf(row) - at);
                }

                if (at + needed <= bottom - NotesRoomOf(row) + 0.01)
                {
                    rows.Add(PlaceRow(plan, row, at, needed, resume, out _, repeated: false, merges: part));
                    at += needed;
                    resume = null;
                    r++;
                    placedHere++;
                    continue;
                }

                // The row does not fit: split it when it may and something of each cell fits; else it starts the next part.
                bool mayBreak = row.Format.CantSplit != true && !row.HasMerges && row.Format.HeightRule != RowHeightRule.Exactly;
                bool emptyHere = placedHere == 0 && startedAtTop;
                if (mayBreak || emptyHere)
                {
                    double room = bottom - at;
                    Cursor[] start = resume ?? new Cursor[row.Cells.Count];
                    int going = part?.Next.Count ?? 0;
                    List<Merge>? coming = part?.Carried;
                    NoteMark notes = MarkNotes();
                    RowBox piece = PlaceRow(plan, row, at, room, start, out Cursor[]? next, repeated: false, mayPlaceNothing: !emptyHere, merges: part, splitting: true);

                    // Footnotes of the part's lines take room under it: laid again in less when they leave too little.
                    for (int again = 0; again < 3 && at + piece.Bounds.Height > ColumnBottom - reserve + 0.01 && NotesAdded(notes); again++)
                    {
                        room -= at + piece.Bounds.Height - (ColumnBottom - reserve);
                        RestoreNotes(notes);
                        part?.Undo(going, coming);
                        piece = PlaceRow(plan, row, at, Math.Max(0, room), start, out next, repeated: false, mayPlaceNothing: !emptyHere, merges: part, splitting: true);
                    }

                    bool fits = emptyHere || !NotesAdded(notes) || at + piece.Bounds.Height <= ColumnBottom - reserve + 0.01;
                    if (fits && next is not null && piece.Bounds.Height > 0.01 && Progressed(start, next) && (emptyHere || EachProgressed(row, start, next)))
                    {
                        rows.Add(piece);
                        at += piece.Bounds.Height;
                        resume = next;
                        placedHere++;
                    }
                    else
                    {
                        RestoreNotes(notes);
                        part?.Undo(going, coming);

                        if (emptyHere)
                        {
                            // Taller than an empty column and cannot split: placed anyway, so layout moves on.
                            if (double.IsPositiveInfinity(needed))
                            {
                                needed = PartHeight(plan, row, resume!, double.PositiveInfinity);
                            }

                            rows.Add(PlaceRow(plan, row, at, needed, resume, out _, repeated: false, merges: part));
                            at += needed;
                            resume = null;
                            r++;
                            placedHere++;
                        }
                    }
                }

                break;
            }

            if (placedHere > 0 && r < footerStart && plan.FooterRows > 0)
            {
                for (int f = footerStart; f < plan.Rows.Count; f++)
                {
                    rows.Add(PlaceRow(plan, plan.Rows[f], at, plan.Rows[f].Height, null, out _, repeated: true));
                    at += plan.Rows[f].Height;
                }
            }

            if (rows.Count > 0 && placedHere > 0)
            {
                page!.Add(column, new TableBox(table, new LayoutRect(plan.Left, top, plan.Width, at - top), rows));
                y = at;
                carried = part?.Next;
            }

            if (placedHere > 0)
            {
                firstChunk = false;
            }

            if (r < plan.Rows.Count)
            {
                NextColumn();
            }
        }
    }

    /// <summary>
    /// The height row <paramref name="r"/> takes: <paramref name="needed"/>, and what a merged cell going on from the part
    /// before needs beyond the rows it covers, added to the last of them. <paramref name="room"/> is what is left of the
    /// part; a cell with more than that left is only measured so far.
    /// </summary>
    private double RoomForMerged(TablePlan plan, PartMerges part, int r, double needed, double room)
    {
        if (part.Carried is { } carried && !double.IsPositiveInfinity(room))
        {
            part.Taller = null;
            foreach (Merge merge in carried)
            {
                if (plan.Rows[merge.Row].Cells.Find(c => c.Column == merge.Column) is not { } cell || merge.Row + cell.RowSpan <= r)
                {
                    continue;
                }

                // A row of exact height keeps it: what does not fit is clipped.
                int last = merge.Row + cell.RowSpan - 1;
                if (plan.Rows[last].Row.Format.HeightRule == RowHeightRule.Exactly)
                {
                    continue;
                }

                double available = needed;
                for (int i = r + 1; i <= last; i++)
                {
                    available += plan.Rows[i].Height;
                }

                double around = cell.Margins.Top + cell.Margins.Bottom + plan.Rows[r].Above + BelowRoom(plan.Rows, plan.Rows[r]);
                measuring++;
                (_, double content, Cursor? stop, _) = LayCell(cell, 0, 0, Math.Max(0, room - around), merge.Cursor);
                measuring--;
                double rest = stop is null ? content + around : Math.Max(available, room) + 1;
                if (rest > available + 0.01)
                {
                    part.Taller ??= [];
                    part.Taller[last] = Math.Max(part.ExtraOf(last), rest - available);
                }
            }
        }

        return needed + part.ExtraOf(r);
    }

    private double NotesRoomOf(RowPlan row)
    {
        return hasFootnotes ? NotesRoomOf(row.Cells.Where(c => c.RowSpan != 0).SelectMany(c => c.Cell.Blocks)) : 0;
    }

    private bool NotesAdded(NoteMark mark) => page!.MarkNotes(column).Count > mark.Count;

    private static bool SameWidths(RowPlan one, RowPlan other)
    {
        for (int i = 0; i < one.Cells.Count; i++)
        {
            if (Math.Abs(one.Cells[i].Width - other.Cells[i].Width) > 0.01)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameWidths(TablePlan one, TablePlan other, List<Merge> merges)
    {
        foreach (Merge merge in merges)
        {
            if (!SameWidths(one.Rows[merge.Row], other.Rows[merge.Row]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Progressed(Cursor from, Cursor to)
    {
        return from.Block != to.Block || from.Line != to.Line || (to.Cells is { } cells && (from.Cells is not { } before || Progressed(before, cells)));
    }

    private static bool Progressed(Cursor[] from, Cursor[] to)
    {
        for (int i = 0; i < from.Length; i++)
        {
            if (Progressed(from[i], to[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether each cell of a row's part either ended in it or got further.</summary>
    private static bool EachProgressed(RowPlan row, Cursor[] from, Cursor[] to)
    {
        for (int i = 0; i < from.Length; i++)
        {
            if (row.Cells[i].RowSpan != 0 && to[i] != Cursor.End && !Progressed(from[i], to[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The height of a row's remaining part from <paramref name="resume"/>, laid out whole; infinite when a cell's content
    /// stops before <paramref name="limit"/>, the rest of a long cell left unread.
    /// </summary>
    private double PartHeight(TablePlan plan, RowPlan row, Cursor[] resume, double limit)
    {
        double height = 0;
        for (int i = 0; i < row.Cells.Count; i++)
        {
            CellPlan cell = row.Cells[i];
            measuring++;
            double within = limit - cell.Margins.Top - cell.Margins.Bottom - row.Above - BelowRoom(plan.Rows, row);
            (_, double content, Cursor? stop, _) = LayCell(cell, 0, 0, within, cell.RowSpan == 0 ? default : resume[i], mayPlaceNothing: !double.IsPositiveInfinity(limit));
            measuring--;
            if (stop is not null)
            {
                return double.PositiveInfinity;
            }

            height = Math.Max(height, content + cell.Margins.Top + cell.Margins.Bottom + row.Above + BelowRoom(plan.Rows, row));
        }

        return height;
    }

    /// <summary>
    /// Places a row (or its part from <paramref name="resume"/>) at <paramref name="top"/> within <paramref name="height"/>;
    /// <paramref name="next"/> is where each cell goes on when the row did not fit whole, null when it did. In a table that
    /// breaks, <paramref name="merges"/> cuts each merged cell at the last row that fits below this one and places those
    /// going on from the part before.
    /// </summary>
    private RowBox PlaceRow(TablePlan plan, RowPlan row, double top, double height, Cursor[]? resume, out Cursor[]? next, bool repeated, bool mayPlaceNothing = false, PartMerges? merges = null, bool splitting = false)
    {
        List<LayoutBox> cells = [];
        Cursor[] cursors = new Cursor[row.Cells.Count];
        double room = row.Above + BelowRoom(plan.Rows, row);
        bool unfinished = false;
        List<Merge>? ended = null;
        double used = 0;
        int index = -1;
        for (int i = 0; i < row.Cells.Count; i++)
        {
            CellPlan cell = row.Cells[i];
            double x = cell.X;
            int first = -1;
            Cursor start = resume?[i] ?? default;
            bool goingOn = false;
            Cursor before = default;
            if (cell.RowSpan == 0)
            {
                cursors[i] = Cursor.End;
                if (merges?.Carried?.FindIndex(m => m.Column == cell.Column) is not (int carried and >= 0))
                {
                    continue;
                }

                // A merged cell going on from the part before: its box and what is left of its blocks, from this row down.
                Merge merge = merges.Carried[carried];
                if (plan.Rows[merge.Row].Cells.Find(c => c.Column == merge.Column) is not { } restart)
                {
                    continue;
                }

                (cell, first, start, goingOn, before) = (restart, merge.Row, merge.Cursor, true, merge.Cursor);
            }

            double cellHeight = height;
            bool cut = false;
            int spanEnd = 0;
            if (cell.RowSpan > 1)
            {
                if (index < 0)
                {
                    index = plan.Rows.IndexOf(row);
                }

                first = goingOn ? first : index;
                spanEnd = first + cell.RowSpan;
                cellHeight = 0;
                for (int r = index; r < spanEnd; r++)
                {
                    // This row takes what it is given: the part of it that is here, where it breaks or goes on.
                    double rowHigh = r == index ? height : plan.Rows[r].Height + (merges?.ExtraOf(r) ?? 0);
                    if (r > index && merges is not null && (resume is null || goingOn) && top + cellHeight + rowHigh > merges.Foot + 0.01)
                    {
                        cut = true;
                        break;
                    }

                    cellHeight += rowHigh;
                }
            }

            // A merged cell going on into a row that breaks takes no more of the page than the row's part does.
            bool breaks = goingOn && !cut && splitting && merges is not null;
            if (breaks)
            {
                cellHeight = height;
            }

            double contentLimit = (cut ? cellHeight : height) - cell.Margins.Top - cell.Margins.Bottom - room;
            (List<LayoutBox> blocks, double content, Cursor? stop, HashSet<LayoutBox>? floating) = LayCell(cell, x + cell.Margins.Left, top + row.Above + cell.Margins.Top,
                cut || breaks || (resume is not null && !goingOn) ? contentLimit : double.PositiveInfinity, start, mayPlaceNothing || cut);
            if (cut)
            {
                merges!.Next.Add(new Merge(first, cell.Column, stop ?? Cursor.End));
            }
            else if (breaks)
            {
                if (stop is { } goesOn)
                {
                    merges!.Next.Add(new Merge(first, cell.Column, goesOn));
                    unfinished = true;
                }
                else
                {
                    (ended ??= []).Add(new Merge(first, cell.Column, Cursor.End));
                }

                // Kept in the row's own cursors too, which tell whether a part got anywhere.
                cursors[i] = stop is not { } at ? Cursor.End : Progressed(before, at) ? at : resume![i];
                used = Math.Max(used, content + cell.Margins.Top + cell.Margins.Bottom + room);
            }
            else if (!goingOn)
            {
                cursors[i] = stop ?? Cursor.End;
                unfinished |= stop is not null;
            }

            // What is left of a merged cell that ends in a row going on holds that row open too.
            if (!goingOn || (resume is not null && !cut && spanEnd == index + 1))
            {
                used = Math.Max(used, content + cell.Margins.Top + cell.Margins.Bottom + room);
            }

            // Vertical alignment moves the content down within the cell; floats stay where they are anchored.
            double free = cellHeight - content - cell.Margins.Top - cell.Margins.Bottom - room;
            double shift = cell.Format.VerticalAlignment switch
            {
                VerticalAlignment.Center => Math.Max(0, free / 2),
                VerticalAlignment.Bottom => Math.Max(0, free),
                _ => 0,
            };
            if (shift > 0 && resume is null && !goingOn && stop is null)
            {
                blocks = [.. blocks.Select(b => floating?.Contains(b) == true ? b : Shift(b, shift))];
            }

            // An exact row keeps its height: what of its content reaches past it is not drawn.
            bool clip = (cell.RowSpan > 1 ? plan.Rows[spanEnd - 1] : row).Format.HeightRule == RowHeightRule.Exactly
                && content + cell.Margins.Top + cell.Margins.Bottom + room > cellHeight + 0.01;
            cells.Add(new CellBox(cell.Cell, new LayoutRect(x, top, cell.Width, cellHeight), blocks, cell.Borders, cell.Fill) { Clips = clip });
        }

        if (merges is not null)
        {
            merges.Carried = null;

            // A merged cell that has no more text keeps its box beside what is left of the row.
            if (unfinished && ended is not null)
            {
                merges.Next.AddRange(ended);
            }
        }

        next = unfinished ? cursors : null;
        double rowHeight = resume is null ? height : Math.Min(height, used);
        if (resume is not null)
        {
            // A merged cell still reaches down over the rows below this one.
            cells = [.. cells.Select(c => (LayoutBox)new CellBox(((CellBox)c).Cell, c.Bounds with { Height = c.Bounds.Height - height + rowHeight }, c.Children, ((CellBox)c).Borders, ((CellBox)c).Fill) { Clips = ((CellBox)c).Clips })];
        }

        return new RowBox(row.Row, new LayoutRect(plan.Left, top, plan.Width, rowHeight), cells, repeated);
    }

    /// <summary>
    /// Lays a cell's blocks out from <paramref name="start"/> within <paramref name="limit"/>; the stop is where it goes on,
    /// null when all fitted. Also the boxes among them that float.
    /// </summary>
    private (List<LayoutBox> Blocks, double Height, Cursor? Stop, HashSet<LayoutBox>? Floating) LayCell(CellPlan cell, double x, double top, double limit, Cursor start, bool mayPlaceNothing = false)
    {
        double width = Math.Max(1, cell.Width - cell.Margins.Left - cell.Margins.Right);
        CellScope scope = EnterCell(cell, x, top, width);
        (List<LayoutBox> blocks, double height, Cursor? stop) = LayBlocksFrom(cell.Cell.Blocks, x, top, width, limit, start, mayPlaceNothing, splitTables: true, cell: scope);
        CellArea? area = AreaOf(scope);
        HashSet<LayoutBox>? floating = null;
        if (area is not null && measuring == 0)
        {
            floating = [.. area.Floats.Select(f => f.Box)];
            AddFloatBoxes(blocks, area);
        }

        LeaveCell();
        return (blocks, WithFloats(height, top, area), stop, floating);
    }

    /// <summary>
    /// Lays blocks out from <paramref name="start"/> within <paramref name="limit"/>, content controls' blocks in their
    /// place, breaking between lines of a paragraph or before a block that does not fit; the stop is where they go on, null
    /// when all fitted. Something is placed even when it does not fit, so a part never comes out empty, unless
    /// <paramref name="mayPlaceNothing"/> says the part may. With <paramref name="splitTables"/>, a table breaks between its
    /// rows, and within a row taller than a page or with nowhere else to go. In a cell (<paramref name="cell"/>), floats are
    /// placed in the cell and the lines wrap around them.
    /// </summary>
    private (List<LayoutBox> Blocks, double Height, Cursor? Stop) LayBlocksFrom(NodeCollection<Block> all, double x, double top, double width, double limit, Cursor start, bool mayPlaceNothing = false, bool splitTables = false, in CellScope cell = default)
    {
        List<LayoutBox> boxes = [];
        double at = top;
        IReadOnlyList<Block> blocks = all;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i] is ContentControl { Box: null })
            {
                blocks = Flatten(all).ToList();
                break;
            }
        }

        if (start.Block >= blocks.Count)
        {
            return (boxes, 0, null);
        }

        for (int b = start.Block; b < blocks.Count; b++)
        {
            switch (blocks[b])
            {
                case Paragraph paragraph:
                    {
                        ParagraphContent content = ContentOf(paragraph);
                        ResolvedParagraphFormat format = content.Format;
                        int firstLine = b == start.Block ? start.Line : 0;
                        Paragraph? previous = b > 0 ? blocks[b - 1] as Paragraph : null;
                        Paragraph? next = b + 1 < blocks.Count ? blocks[b + 1] as Paragraph : null;
                        (double spaceBefore, double spaceAfter, double shared) = Spacing(paragraph, format, previous, next);
                        double before = firstLine > 0 ? 0 : b > start.Block ? spaceBefore - shared : spaceBefore;
                        (double above, double below) = BorderRoom(format, previous, next);
                        before += firstLine > 0 ? 0 : above;

                        // A bordered paragraph's box starts at its first line, so its border is drawn in the room for it.
                        double boxTop = above > 0 && firstLine == 0 ? at + before : at;
                        spaceAfter += below;

                        // Floats that came with a paragraph none of whose lines fit go on to the next part with it.
                        CellFloatMark? floats = null;
                        if (firstLine == 0 && content.Floats.Count > 0)
                        {
                            floats = MarkFloats(cell);
                            PlaceFloats(content, at + before, cell);
                        }

                        // Around the cell's floats each line has its own top; a part going on from a line starts with it, the
                        // rest of the lines as they were wrapped in the part before.
                        WrappedLines? wrapped = null;
                        if (AreaOf(cell) is { Wrapping.Count: > 0 } area)
                        {
                            wrapped = WrapInCell(content, x, at + before, width, area);
                        }
                        else if (firstLine > 0 && cellFloats is not null && cellFloats.WrappedParts.TryGetValue(content, out WrappedLines? part))
                        {
                            wrapped = part;
                        }

                        if (wrapped is not null)
                        {
                            // Laid out apart, so the lines of a cell without floats go through the loop below as they always did.
                            (double end, int? stopLine) = PlaceWrappedLines(paragraph, content, wrapped, boxes, x, boxTop, at + before, width, top, limit, firstLine, mayPlaceNothing);
                            if (stopLine is int stopped)
                            {
                                cellFloats!.WrappedParts[content] = wrapped;
                                if (stopped == 0 && floats is { } unplaced)
                                {
                                    RestoreFloats(cell, unplaced);
                                }

                                return (boxes, end - top, new Cursor(b, stopped));
                            }

                            at = end + spaceAfter;
                            break;
                        }

                        List<PlacedLine> lines = Lines(content, width);
                        List<LineBox> lineBoxes = [];
                        double lineTop = at + before;
                        for (int l = firstLine; l < lines.Count; l++)
                        {
                            PlacedLine line = lines[l];
                            if (lineTop + line.Height - top > limit + 0.01 && (lineBoxes.Count > 0 || boxes.Count > 0 || l > firstLine || mayPlaceNothing))
                            {
                                if (lineBoxes.Count > 0)
                                {
                                    boxes.Add(new ParagraphBox(paragraph, new LayoutRect(x, boxTop, width, lineTop - boxTop), lineBoxes, firstLine > 0, true, InlineObjectBoxes(content, lineBoxes)));
                                }

                                cellFloats?.WrappedParts.Remove(content);
                                if (l == 0 && floats is { } unplaced)
                                {
                                    RestoreFloats(cell, unplaced);
                                }

                                return (boxes, lineTop - top, new Cursor(b, l));
                            }

                            lineBoxes.Add(new LineBox(paragraph, new LayoutRect(x + line.Indent, lineTop, line.Available, line.Height), lineTop + line.Ascent, line.Line, content));
                            TakeNotes(content, line.Line.Start, line.Line.End, lineBottom: lineTop + line.Height, lineHeight: line.Height);
                            lineTop += line.Height;
                        }

                        boxes.Add(new ParagraphBox(paragraph, new LayoutRect(x, boxTop, width, lineTop - boxTop), lineBoxes, firstLine > 0, false, InlineObjectBoxes(content, lineBoxes)));
                        at = lineTop + spaceAfter;
                        break;
                    }

                case Table floating when cell.InCell && FloatsInCell(floating, out TablePosition position):
                    {
                        PlaceCellTable(floating, position, at, cell);
                        break;
                    }

                case Table nested when splitTables:
                    {
                        // Rows from where the table goes on, as many as fit.
                        TablePlan plan = Plan(nested, x, width);
                        int firstRow = b == start.Block ? start.Line : 0;
                        List<LayoutBox> rows = [];
                        double rowTop = at;
                        Merge[]? carried = b == start.Block ? start.Merged : null;
                        PartMerges? part = plan.Rows.Exists(row => row.HasMerges) ? new PartMerges(top + limit, carried is null ? null : [.. carried]) : null;

                        // Where the merged cells go on after a part that ends before row r.
                        Merge[]? Goes() => part is null ? null : rows.Count == 0 ? carried : part.Next.Count == 0 ? null : [.. part.Next];

                        for (int r = firstRow; r < plan.Rows.Count; r++)
                        {
                            RowPlan row = plan.Rows[r];
                            Cursor[]? within = r == firstRow && b == start.Block ? start.Cells : null;
                            double needed = within is null ? row.Height : PartHeight(plan, row, within, limit - (rowTop - top));
                            if (part is not null)
                            {
                                needed = RoomForMerged(plan, part, r, needed, limit - (rowTop - top));
                            }

                            if (rowTop + needed - top > limit + 0.01)
                            {
                                // A row breaks between its lines when no column could hold it, or when nothing is above
                                // it in this part and the part has to hold something.
                                bool forced = rows.Count == 0 && boxes.Count == 0 && !mayPlaceNothing;
                                bool mayBreak = row.Format.CantSplit != true && !row.HasMerges && row.Format.HeightRule != RowHeightRule.Exactly;
                                if (forced || (mayBreak && (within is not null || (page is not null && row.Height > page.Geometry.BodyBottom - page.Geometry.BodyTop + 0.01))))
                                {
                                    Cursor[] from = within ?? new Cursor[row.Cells.Count];
                                    NoteMark notes = measuring == 0 && page is not null ? MarkNotes() : default;
                                    int going = part?.Next.Count ?? 0;
                                    List<Merge>? coming = part?.Carried;
                                    RowBox piece = PlaceRow(plan, row, rowTop, limit - (rowTop - top), from, out Cursor[]? next, repeated: false, mayPlaceNothing: !forced, merges: part, splitting: true);
                                    if (next is not null && piece.Bounds.Height > 0.01 && Progressed(from, next) && (forced || EachProgressed(row, from, next)))
                                    {
                                        rows.Add(piece);
                                        rowTop += piece.Bounds.Height;
                                        boxes.Add(new TableBox(nested, new LayoutRect(plan.Left, at, plan.Width, rowTop - at), rows));
                                        return (boxes, rowTop - top, new Cursor(b, r, next, Goes()));
                                    }

                                    part?.Undo(going, coming);

                                    if (measuring == 0 && page is not null)
                                    {
                                        RestoreNotes(notes);
                                    }
                                }

                                if (rows.Count > 0 || boxes.Count > 0 || mayPlaceNothing)
                                {
                                    if (rows.Count > 0)
                                    {
                                        boxes.Add(new TableBox(nested, new LayoutRect(plan.Left, at, plan.Width, rowTop - at), rows));
                                    }

                                    return (boxes, rowTop - top, new Cursor(b, r, within, Goes()));
                                }
                            }

                            if (double.IsPositiveInfinity(needed))
                            {
                                needed = PartHeight(plan, row, within!, double.PositiveInfinity);
                            }

                            rows.Add(PlaceRow(plan, row, rowTop, needed, within, out _, repeated: false, merges: part));
                            rowTop += needed;
                        }

                        if (rows.Count > 0)
                        {
                            boxes.Add(new TableBox(nested, new LayoutRect(plan.Left, at, plan.Width, rowTop - at), rows));
                        }

                        at = rowTop;
                        break;
                    }

                case Table nested:
                    {
                        TablePlan plan = Plan(nested, x, width);
                        double height = plan.Rows.Sum(r => r.Height);
                        if (at + height - top > limit + 0.01 && (boxes.Count > 0 || mayPlaceNothing))
                        {
                            return (boxes, at - top, new Cursor(b, 0));
                        }

                        boxes.Add(PlaceWholeTable(plan, at));
                        at += height;
                        break;
                    }

                case FlexContainer or GridContainer or ContentControl { Box: not null }:
                    {
                        // Laid out whole: a cell's part ends before one that does not fit.
                        measuring++;
                        LayWhole(blocks[b], x, at, width, out double height);
                        measuring--;
                        if (at + height - top > limit + 0.01 && (boxes.Count > 0 || mayPlaceNothing))
                        {
                            return (boxes, at - top, new Cursor(b, 0));
                        }

                        if (LayWhole(blocks[b], x, at, width, out _) is { } whole)
                        {
                            boxes.Add(whole);
                        }

                        at += height;
                        break;
                    }
            }
        }

        return (boxes, at - top, null);
    }

    /// <summary>A whole table placed at <paramref name="top"/> without breaking (in a header, footer, text box or cell).</summary>
    private TableBox PlaceWholeTable(TablePlan plan, double top)
    {
        List<LayoutBox> rows = [];
        double at = top;
        foreach (RowPlan row in plan.Rows)
        {
            rows.Add(PlaceRow(plan, row, at, row.Height, null, out _, repeated: false));
            at += row.Height;
        }

        return new TableBox(plan.Table, new LayoutRect(plan.Left, top, plan.Width, at - top), rows);
    }

    private TableBox LayTable(Table table, double x, double top, double width)
    {
        return PlaceWholeTable(Plan(table, x, width), top);
    }

    /// <summary>A box and everything in it, moved down by <paramref name="dy"/>.</summary>
    private static LayoutBox Shift(LayoutBox box, double dy)
    {
        LayoutRect bounds = box.Bounds with { Y = box.Bounds.Y + dy };
        return box switch
        {
            LineBox l => new LineBox((Paragraph)l.Node!, bounds, l.Baseline + dy, l.Line, l.Content),
            ParagraphBox p => new ParagraphBox(p.Paragraph, bounds, [.. p.Lines.Select(l => (LineBox)Shift(l, dy))], p.IsContinuation, p.Continues,
                [.. p.Children.Skip(p.Lines.Count).Select(c => Shift(c, dy))]),
            ObjectBox o => new ObjectBox((Inline)o.Node!, bounds, o.IsFloating, Moved(o)),
            TableBox t => new TableBox((Table)t.Node!, bounds, Moved(t)),
            RowBox r => new RowBox((Row)r.Node!, bounds, Moved(r), r.IsRepeatedHeader),
            CellBox c => new CellBox(c.Cell, bounds, Moved(c), c.Borders, c.Fill) { Clips = c.Clips },
            ContainerBox c => new ContainerBox(c.Block, bounds, c.Style, Moved(c), c.IsContinuation, c.Continues),
            ItemBox i => new ItemBox(i.Item, bounds, i.Style, Moved(i), i.IsContinuation, i.Continues),
            ScaledBox s => new ScaledBox((ContentControl)s.Node!, bounds, s.Scale, Moved(s)),
            TurnedBox t => new TurnedBox(bounds, t.Angle, t.Down, Moved(t)),
            AreaBox a => new AreaBox(a.Area, (Story?)a.Node, bounds, Moved(a)),
            _ => box,
        };

        List<LayoutBox> Moved(LayoutBox parent) => [.. parent.Children.Select(c => Shift(c, dy))];
    }

    /// <summary>
    /// The widths of the table's grid columns. A fixed layout or a grid the file gives is used as is, scaled to the table's
    /// preferred width when it has one; otherwise columns are fitted to their content between its narrowest and widest. A
    /// grid does not hold in an autofit table none of whose cells asks for a width: Word fits that table to its content when
    /// it opens the file, the grid being only what the content measured when the file was saved (or an even split a program
    /// wrote), and spans its preferred width, or with none makes it as narrow as the content allows.
    /// </summary>
    private double[] GridWidths(Table table, TableFormat format, double available)
    {
        int columns = Math.Max(1, table.Rows.Count == 0 ? 1
            : table.Rows.Max(r => (r.Format.GridBefore ?? 0) + r.Cells.Sum(c => Math.Max(1, c.Format.GridSpan ?? 1)) + (r.Format.GridAfter ?? 0)));
        double? preferred = format.Width switch
        {
            { Unit: WidthUnit.Points, Value: > 0 } points => points.Value,
            { Unit: WidthUnit.Percent, Value: > 0 } percent => PercentBase(table, format, available) * percent.Value / 100,
            _ => null,
        };
        if (preferred > available && NestedWidth(table) is not null)
        {
            // A table in a cell takes no more than the cell has, so it never runs over the next column.
            preferred = Math.Max(1, available - Math.Max(0, format.Indent ?? 0));
        }

        if (table.Grid is { Count: > 0 } grid && grid.Sum() > 0)
        {
            if (format.Layout != TableLayoutKind.Fixed
                && table.Rows.All(r => r.Cells.All(c => c.GetEffectiveFormat().Width is null or { Unit: WidthUnit.Auto })))
            {
                return AutoFit(table, format, columns, preferred ?? available, fill: preferred is not null);
            }

            double[] widths = [.. grid];
            if (widths.Length < columns)
            {
                widths = [.. widths, .. Enumerable.Repeat(widths.Average(), columns - widths.Length)];
            }

            if (preferred is double target && format.Width?.Unit == WidthUnit.Percent && Math.Abs(widths.Sum() - target) > 0.5)
            {
                double scale = target / widths.Sum();
                widths = [.. widths.Select(w => w * scale)];
            }

            return widths;
        }

        // A table without a grid spans the text width as Word's own new tables do; its columns share it by their content.
        return AutoFit(table, format, columns, preferred ?? available, fill: true);
    }

    /// <summary>
    /// Column widths fitted to content, as browsers and Word's autofit do: each column between its narrowest content (the
    /// longest word) and its widest (no wrapping), the space shared out in proportion. A cell spanning columns gives them
    /// what more it needs than they have, in equal parts.
    /// </summary>
    private double[] AutoFit(Table table, TableFormat format, int columns, double width, bool fill)
    {
        double[] min = new double[columns];
        double[] max = new double[columns];
        double[]? tables = null;
        List<(int Column, int Span, double Min, double Max)> spanning = [];
        foreach (Row row in table.Rows)
        {
            int column = Math.Max(0, row.Format.GridBefore ?? 0);
            foreach (Cell cell in row.Cells)
            {
                CellFormat cellFormat = cell.GetEffectiveFormat();
                int span = Math.Max(1, cellFormat.GridSpan ?? 1);
                double margins = (cellFormat.MarginLeft ?? format.CellMarginLeft ?? DefaultCellMargin) + (cellFormat.MarginRight ?? format.CellMarginRight ?? DefaultCellMargin);
                (double cellMin, double cellMax) = Intrinsic(cell);
                if (cellFormat.Width is { Unit: WidthUnit.Points, Value: > 0 } given)
                {
                    cellMax = Math.Max(cellMin, given.Value - margins);
                }

                if (span == 1 && column < columns)
                {
                    if (NestedWidth(cell.Blocks) is { } nested)
                    {
                        tables ??= new double[columns];
                        tables[column] = Math.Max(tables[column], nested + margins);
                    }

                    min[column] = Math.Max(min[column], cellMin + margins);
                    max[column] = Math.Max(max[column], cellMax + margins);
                }
                else if (column < columns)
                {
                    spanning.Add((column, Math.Min(span, columns - column), cellMin + margins, cellMax + margins));
                }

                column += span;
            }
        }

        foreach ((int column, int span, double cellMin, double cellMax) in spanning)
        {
            double haveMin = 0, haveMax = 0;
            for (int i = column; i < column + span; i++)
            {
                haveMin += min[i];
                haveMax += max[i];
            }

            for (int i = column; i < column + span; i++)
            {
                min[i] += Math.Max(0, cellMin - haveMin) / span;
                max[i] += Math.Max(0, cellMax - haveMax) / span;
            }
        }

        // A table of a width of its own in a cell keeps it where the columns have room for that, the others' text wrapping.
        if (tables is not null && min.Zip(tables, Math.Max).Sum() <= width + 0.01)
        {
            for (int i = 0; i < columns; i++)
            {
                min[i] = Math.Max(min[i], tables[i]);
                max[i] = Math.Max(max[i], min[i]);
            }
        }

        double minSum = min.Sum();
        double maxSum = max.Sum();
        double[] widths = new double[columns];
        if (maxSum <= width && !fill)
        {
            return max;
        }

        if (maxSum <= width)
        {
            double extra = width - maxSum;
            for (int i = 0; i < columns; i++)
            {
                widths[i] = max[i] + (maxSum > 0 ? extra * max[i] / maxSum : extra / columns);
            }

            return widths;
        }

        if (minSum >= width)
        {
            return min;
        }

        // Between the two: each column gets its minimum and a share of the rest in proportion to how much more it wants.
        double room = width - minSum;
        double wants = maxSum - minSum;
        for (int i = 0; i < columns; i++)
        {
            widths[i] = min[i] + (wants > 0 ? room * (max[i] - min[i]) / wants : room / columns);
        }

        return widths;
    }

    /// <summary>A cell's narrowest and widest content widths.</summary>
    private (double Min, double Max) Intrinsic(Cell cell) => IntrinsicOf(cell.Blocks);

    /// <summary>
    /// The width in points that a table in a cell asks for, where it has no grid to say how wide it is; null otherwise.
    /// </summary>
    private static double? NestedWidth(Table table)
    {
        if (table.Grid is { Count: > 0 } || table.GetEffectiveFormat().Width is not { Unit: WidthUnit.Points, Value: > 0 } width)
        {
            return null;
        }

        Node? parent = table.Parent;
        while (parent is ContentControl)
        {
            parent = parent.Parent;
        }

        return parent is Cell ? width.Value : null;
    }

    /// <summary>The widest <see cref="NestedWidth(Table)"/> among a cell's blocks and its content controls' blocks.</summary>
    private static double? NestedWidth(NodeCollection<Block> blocks)
    {
        double? widest = null;

        // By index: an enumerator for every cell of every table would be an allocation each.
        for (int i = 0; i < blocks.Count; i++)
        {
            double? width = blocks[i] switch
            {
                Table table => NestedWidth(table),
                ContentControl group => NestedWidth(group.Blocks),
                _ => null,
            };
            if (width > (widest ?? 0))
            {
                widest = width;
            }
        }

        return widest;
    }
}

/// <summary>A cell's four borders as the layout resolved them; null where there is none.</summary>
/// <param name="Top">The top border.</param>
/// <param name="Left">The left border.</param>
/// <param name="Bottom">The bottom border.</param>
/// <param name="Right">The right border.</param>
public sealed record CellBorders(Border? Top, Border? Left, Border? Bottom, Border? Right);
