using System.Xml.Linq;

using Egap.Spreadsheets.Formulas;
using Egap.Spreadsheets.Storage;

namespace Egap.Spreadsheets;

/// <summary>Putting rows and columns into a sheet and taking them out, with every reference to the cells that move fixed.</summary>
public sealed partial class Worksheet
{
    /// <summary>
    /// Puts empty rows in before a row, as Excel's Insert does: the cells from that row down move down, and every formula,
    /// name, rule, link, table, merge, note, drawing and chart of the workbook that refers to them follows. A range the new
    /// rows fall inside grows. The new rows take the formatting of the row above.
    /// </summary>
    /// <param name="row">The zero-based row the new rows go before.</param>
    /// <param name="count">How many rows to put in.</param>
    /// <exception cref="ArgumentOutOfRangeException">The row is off the sheet, or the count is below 1 or more than the sheet has room for.</exception>
    /// <exception cref="InvalidOperationException">
    /// Cells with a value or style would be pushed off the end of the sheet, the new rows would split an array formula, or a
    /// pivot table would move.
    /// </exception>
    /// <remarks>Sheet protection does not block the edit: it guards what a person does in Excel, not what code does, as for writing cells.</remarks>
    public void InsertRows(int row, int count = 1) => Edit(new SheetEdit(true, row, count, true), nameof(row), nameof(count));

    /// <summary>
    /// Takes rows out, as Excel's Delete does: their cells go, the cells below move up, and whatever refers to the cells that
    /// move follows. A reference to a cell that goes becomes <c>#REF!</c>, and a range loses the rows it had among them.
    /// A table needs a data row: when the rows are all of a table's data but not its header, the first of them stays,
    /// emptied, and one row fewer is taken out.
    /// </summary>
    /// <param name="row">The zero-based first row to take out.</param>
    /// <param name="count">How many rows to take out.</param>
    /// <exception cref="ArgumentOutOfRangeException">The row is off the sheet, or the count is below 1 or runs past the sheet's end.</exception>
    /// <exception cref="InvalidOperationException">The rows would take part of an array formula or a table's header row but not all of the table, or a pivot table would move or change.</exception>
    /// <remarks>Sheet protection does not block the edit: it guards what a person does in Excel, not what code does, as for writing cells.</remarks>
    public void DeleteRows(int row, int count = 1) => Edit(new SheetEdit(true, row, count, false), nameof(row), nameof(count));

    /// <summary>
    /// Puts empty columns in before a column, as <see cref="InsertRows"/> does rows. Columns put in inside a table become
    /// columns of the table, named <c>Column1</c>, <c>Column2</c> and so on. The new columns take the formatting of the column
    /// to their left.
    /// </summary>
    /// <param name="column">The zero-based column the new columns go before.</param>
    /// <param name="count">How many columns to put in.</param>
    /// <exception cref="ArgumentOutOfRangeException">The column is off the sheet, or the count is below 1 or more than the sheet has room for.</exception>
    /// <exception cref="InvalidOperationException">
    /// Cells with a value or style would be pushed off the end of the sheet, the new columns would split an array formula,
    /// or a pivot table would move.
    /// </exception>
    /// <remarks>Sheet protection does not block the edit: it guards what a person does in Excel, not what code does, as for writing cells.</remarks>
    public void InsertColumns(int column, int count = 1) => Edit(new SheetEdit(false, column, count, true), nameof(column), nameof(count));

    /// <summary>Puts empty columns in before a column given by its name, such as <c>C</c>; see <see cref="InsertColumns(int, int)"/>.</summary>
    /// <exception cref="FormatException">The text is not a column name.</exception>
    public void InsertColumns(string column, int count = 1) => InsertColumns(ColumnIndex(column), count);

    /// <summary>
    /// Takes columns out, as <see cref="DeleteRows"/> does rows. A table loses its columns among them, and a structured
    /// reference to one of those becomes <c>#REF!</c>.
    /// </summary>
    /// <param name="column">The zero-based first column to take out.</param>
    /// <param name="count">How many columns to take out.</param>
    /// <exception cref="ArgumentOutOfRangeException">The column is off the sheet, or the count is below 1 or runs past the sheet's end.</exception>
    /// <exception cref="InvalidOperationException">The columns would take part of an array formula, or a pivot table would move or change.</exception>
    /// <remarks>Sheet protection does not block the edit: it guards what a person does in Excel, not what code does, as for writing cells.</remarks>
    public void DeleteColumns(int column, int count = 1) => Edit(new SheetEdit(false, column, count, false), nameof(column), nameof(count));

    /// <summary>Takes columns out from a column given by its name, such as <c>C</c>; see <see cref="DeleteColumns(int, int)"/>.</summary>
    /// <exception cref="FormatException">The text is not a column name.</exception>
    public void DeleteColumns(string column, int count = 1) => DeleteColumns(ColumnIndex(column), count);

    private static int ColumnIndex(string column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return CellAddress.ColumnIndex(column);
    }

    /// <summary>The cells of the rows or columns from <paramref name="first"/> to <paramref name="last"/>.</summary>
    private static RangeAddress Band(SheetEdit edit, int first, int last) => edit.Rows
        ? new RangeAddress(first, 0, last, CellAddress.MaxColumns - 1)
        : new RangeAddress(0, first, CellAddress.MaxRows - 1, last);

    private void Edit(SheetEdit edit, string parameter, string countParameter)
    {
        if (edit.At < 0 || edit.At >= edit.Limit)
        {
            throw new ArgumentOutOfRangeException(parameter, edit.At, edit.Rows ? "The row is off the sheet." : "The column is off the sheet.");
        }

        if (edit.Count < 1 || edit.At + edit.Count > edit.Limit)
        {
            throw new ArgumentOutOfRangeException(countParameter, edit.Count, "The count is below 1 or runs past the sheet's end.");
        }

        Workbook book = Workbook;
        Check(edit);

        List<SheetTable> gone = [];
        if (TakesAllTableData(edit))
        {
            // A table whose header is in the row that stays, and whose rows are all to go, goes with them.
            gone = [.. Tables.Where(t => t.ShowHeaderRow && t.Range.First.Row == edit.At && t.Range.Last.Row <= edit.End)];

            // A table needs a data row: the first one stays, emptied, as Excel does.
            EmptyRow(edit.At);
            if (edit.Count == 1)
            {
                return;
            }

            edit = new SheetEdit(true, edit.At + 1, edit.Count - 1, false);
        }

        // Each cell gets its own formula, as the cells of a shared formula need not move alike.
        UnshareAll(false);
        foreach (Worksheet other in book.Worksheets)
        {
            if (other != this)
            {
                other.UnshareAll(true);
            }
        }

        List<KeptPlace> places = KeptPlaces(edit);
        Dictionary<string, HashSet<string>?> lost = LostTables(edit);
        foreach (SheetTable table in gone)
        {
            lost[table.Name] = null;
        }

        book.CellsMoving(this, edit, lost);
        foreach (SheetTable table in gone)
        {
            Tables.Remove(table);
        }

        MoveCells(edit);
        MoveFormulaRanges(edit);
        MoveRanges(edit);
        MoveTables(edit);
        MoveObjects(edit);
        RestorePlaces(edit, places);
        MoveKept(edit);
        if (edit.Insert && edit.At > 0)
        {
            CopyFormatting(edit);
        }

        sharedMasters = null;
    }

    /// <summary>
    /// A drawing anchored to two cells that the file says is not to size with them: its extent in the edit's direction, in
    /// EMUs, and for one that is not to move either, its start too, as they were before the edit.
    /// </summary>
    private readonly record struct KeptPlace(SheetDrawing Drawing, long? Start, long Size);

    /// <summary>Where the drawings that keep their size stand before an edit.</summary>
    private List<KeptPlace> KeptPlaces(SheetEdit edit)
    {
        List<KeptPlace> places = [];
        Ruler? ruler = null;
        foreach (SheetDrawing drawing in Drawings)
        {
            string? editAs = drawing.AnchorKind == DrawingAnchorKind.TwoCell ? (string?)drawing.Source?.Attribute("editAs") : null;

            // An edit past the drawing changes neither.
            if (editAs is not ("oneCell" or "absolute") || edit.At > (edit.Rows ? drawing.To.Cell.Row : drawing.To.Cell.Column))
            {
                continue;
            }

            ruler ??= new Ruler(this, edit.Rows);
            long start = ruler.Place(drawing.From);
            places.Add(new KeptPlace(drawing, editAs == "absolute" ? start : null, Math.Max(0, ruler.Place(drawing.To) - start)));
        }

        return places;
    }

    /// <summary>Gives the drawings that keep their size, or their place too, the corners that do so after the edit.</summary>
    private void RestorePlaces(SheetEdit edit, List<KeptPlace> places)
    {
        if (places.Count == 0)
        {
            return;
        }

        Ruler ruler = new(this, edit.Rows);
        foreach ((SheetDrawing drawing, long? start, long size) in places)
        {
            if (start is { } place)
            {
                drawing.From = ruler.At(drawing.From, place);
            }

            drawing.To = ruler.At(drawing.To, ruler.Place(drawing.From) + size);
        }

        Drawings.Changed = true;
    }

    /// <summary>
    /// How far down the rows, or across the columns, each one starts, in EMUs: the default size for each, put right for the
    /// ones with a size of their own, so that a place far down the sheet costs no more than one near its top.
    /// </summary>
    private sealed class Ruler
    {
        private readonly bool rows;
        private readonly long usual;
        private readonly int[] odd;

        /// <summary>For each of <see cref="odd"/> and one past them, how much those before it add to the usual size.</summary>
        private readonly long[] added;

        public Ruler(Worksheet sheet, bool rows)
        {
            this.rows = rows;
            Printing.TextMeter meter = new(sheet.Workbook);

            // A row or column past the sheet's used ones, with no settings, has the default size.
            usual = rows ? sheet.RowPixels(-1, meter) * 9525L : sheet.ColumnPixels(-1, meter) * 9525L;
            odd = rows
                ? [.. sheet.RowRecords.Keys.Order()]
                : [.. sheet.ColumnSpans.Spans.SelectMany(s => Enumerable.Range(s.First, Math.Min(s.Last, CellAddress.MaxColumns - 1) - s.First + 1))];
            added = new long[odd.Length + 1];
            for (int i = 0; i < odd.Length; i++)
            {
                int index = odd[i];
                long extent = rows
                    ? sheet.IsRowHidden(index) ? 0 : sheet.RowPixels(index, meter) * 9525L
                    : sheet.IsColumnHidden(index) ? 0 : sheet.ColumnPixels(index, meter) * 9525L;
                added[i + 1] = added[i] + extent - usual;
            }
        }

        /// <summary>How far down or across the sheet a drawing's corner is.</summary>
        public long Place(DrawingPosition corner) => rows ? Start(corner.Cell.Row) + corner.OffsetY : Start(corner.Cell.Column) + corner.OffsetX;

        /// <summary>The corner at a distance down or across the sheet, its other direction kept.</summary>
        public DrawingPosition At(DrawingPosition corner, long distance)
        {
            // The last row or column that starts no further on than the distance.
            int low = 0, high = (rows ? CellAddress.MaxRows : CellAddress.MaxColumns) - 1;
            while (low < high)
            {
                int middle = (low + high + 1) >>> 1;
                if (Start(middle) <= distance)
                {
                    low = middle;
                }
                else
                {
                    high = middle - 1;
                }
            }

            long offset = distance - Start(low);
            return rows
                ? new DrawingPosition(new CellAddress(low, corner.Cell.Column), corner.OffsetX, offset)
                : new DrawingPosition(new CellAddress(corner.Cell.Row, low), offset, corner.OffsetY);
        }

        private long Start(int index)
        {
            int found = Array.BinarySearch(odd, index);
            return (index * usual) + added[found < 0 ? ~found : found];
        }
    }

    /// <summary>Whether deleting rows would take every data row of a table and leave its header.</summary>
    private bool TakesAllTableData(SheetEdit edit) => edit.Rows && !edit.Insert && Tables.Any(t =>
        t.ShowHeaderRow && edit.At == t.Range.First.Row + 1 && t.Range.Last.Row - (t.ShowTotalsRow ? 1 : 0) is var last && last >= edit.At && edit.End >= last);

    /// <summary>Takes out what a row holds, keeping its formatting.</summary>
    private void EmptyRow(int row)
    {
        foreach ((int r, int c) in store.Occupied(new RangeAddress(row, 0, row, CellAddress.MaxColumns - 1)).ToList())
        {
            if (HasFormula(r, c) || GetKind(r, c) != CellValueKind.Empty)
            {
                SetValue(r, c, CellValue.Empty);
            }
        }

        foreach (CellComment comment in Comments.Where(c => c.Cell.Row == row).ToList())
        {
            Comments.Remove(comment);
        }

        foreach (Hyperlink link in Hyperlinks.Where(h => h.Range.First.Row == row && h.Range.Last.Row == row).ToList())
        {
            Hyperlinks.Remove(link);
        }
    }

    /// <summary>Refuses an edit Excel refuses.</summary>
    private void Check(SheetEdit edit)
    {
        if (edit.Insert && store.Occupied(Band(edit, edit.Limit - edit.Count, edit.Limit - 1)).Any())
        {
            throw new InvalidOperationException("Cells with a value or style would be pushed off the end of the sheet.");
        }

        foreach (FormulaEntry entry in formulas.Entries)
        {
            if (IsFixedArray(entry) && !IsDynamic(entry)
                && RangeAddress.TryParse(entry.Attribute("ref"), out RangeAddress range) && Splits(edit, range))
            {
                throw new InvalidOperationException("Part of an array formula can't be changed.");
            }
        }

        // Egap keeps pivot tables as they were read, so one the edit would move or change would be left in the wrong place.
        // Excel refuses an edit through a pivot table too.
        foreach (RangeAddress pivot in Xlsx.SheetObjectReader.PivotTables(this))
        {
            if ((edit.Rows ? pivot.Last.Row : pivot.Last.Column) >= edit.At)
            {
                throw new InvalidOperationException($"The edit would move or change the pivot table at {pivot}, which Egap does not change.");
            }
        }

        if (!edit.Insert && edit.Rows)
        {
            foreach (SheetTable table in Tables)
            {
                int header = table.Range.First.Row;
                if (table.ShowHeaderRow && header >= edit.At && header <= edit.End && edit.Moved(table.Range) is not null)
                {
                    throw new InvalidOperationException($"The rows take the header row of the table {table.Name} but not all of the table.");
                }
            }
        }
    }

    /// <summary>Whether an edit would change part of a range and not all of it.</summary>
    private static bool Splits(SheetEdit edit, RangeAddress range)
    {
        int first = edit.Rows ? range.First.Row : range.First.Column;
        int last = edit.Rows ? range.Last.Row : range.Last.Column;
        return edit.Insert
            ? first < edit.At && edit.At <= last
            : first <= edit.End && last >= edit.At && !(first >= edit.At && last <= edit.End);
    }

    /// <summary>
    /// Gives each cell of the sheet's shared formulas its own formula; with <paramref name="named"/>, only those whose
    /// formula names a sheet.
    /// </summary>
    private void UnshareAll(bool named)
    {
        foreach ((int index, FormulaEntry entry) in formulas.Indexed().ToList())
        {
            if (entry.Text.Length > 0 && entry.SharedIndex is not null && (!named || entry.Text.Contains('!', StringComparison.Ordinal))
                && FindFormula(index, entry) is { } cell)
            {
                Unshare(cell.Row, cell.Column, index);
                entry.Attributes = Without(entry.Attributes, "t", "ref", "si");
            }
        }

        sharedMasters = null;
    }

    private static XAttribute[]? Without(XAttribute[]? attributes, params string[] names)
    {
        XAttribute[] kept = [.. (attributes ?? []).Where(a => !names.Contains(a.Name.LocalName))];
        return kept.Length == 0 ? null : kept;
    }

    /// <summary>Calls <paramref name="rewrite"/> with the text and cell of each formula of the sheet, and keeps the text it gives.</summary>
    internal void RewriteCellFormulas(Func<string, CellAddress, string> rewrite)
    {
        if (formulas.Count == 0 || store.Bounds() is not { } bounds)
        {
            return;
        }

        foreach ((int row, int column) in store.Occupied(bounds))
        {
            ref readonly CellRecord record = ref store.Get(row, column);
            if (record.Kind == CellKind.Formula && formulas[(int)record.Payload] is { Text.Length: > 0 } entry)
            {
                entry.Text = rewrite(entry.Text, new CellAddress(row, column));
            }
        }

        // The cells that share a formula take it from its master's text.
        sharedMasters = null;
    }

    /// <summary>The tables the edit takes columns from, with the names of those columns, or null for a table it takes all of.</summary>
    private Dictionary<string, HashSet<string>?> LostTables(SheetEdit edit)
    {
        Dictionary<string, HashSet<string>?> lost = new(StringComparer.OrdinalIgnoreCase);
        if (edit.Insert)
        {
            return lost;
        }

        foreach (SheetTable table in Tables)
        {
            if (edit.Moved(table.Range) is null)
            {
                lost[table.Name] = null;
            }
            else if (!edit.Rows)
            {
                HashSet<string> columns = new(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < table.Columns.Count; i++)
                {
                    int column = table.Range.First.Column + i;
                    if (column >= edit.At && column <= edit.End)
                    {
                        columns.Add(table.Columns[i].Name);
                    }
                }

                if (columns.Count > 0)
                {
                    lost[table.Name] = columns;
                }
            }
        }

        return lost;
    }

    /// <summary>Takes out the cells an edit deletes and moves the cells after them, with their file extras and row or column settings.</summary>
    private void MoveCells(SheetEdit edit)
    {
        if (!edit.Insert)
        {
            foreach ((int row, int column) in store.Occupied(Band(edit, edit.At, edit.End)).ToList())
            {
                ref readonly CellRecord old = ref store.Get(row, column);
                if (old.Kind == CellKind.Formula)
                {
                    spills.Remove(formulas[(int)old.Payload]);
                    formulas.Remove((int)old.Payload);
                }

                store.Set(row, column, default);
            }
        }

        int from = edit.Insert ? edit.At : edit.End + 1;
        if (from < edit.Limit)
        {
            List<(int Row, int Column, CellRecord Record)> moving = [];
            foreach ((int row, int column) in store.Occupied(Band(edit, from, edit.Limit - 1)))
            {
                moving.Add((row, column, store.Get(row, column)));
            }

            foreach ((int row, int column, _) in moving)
            {
                store.Set(row, column, default);
            }

            foreach ((int row, int column, CellRecord record) in moving)
            {
                CellAddress to = edit.Moved(new CellAddress(row, column))!.Value;
                store.Set(to.Row, to.Column, record);
            }
        }

        if (CellExtras.Count > 0)
        {
            List<(long Key, XElement Extra)> extras = [.. CellExtras.Select(p => (p.Key, p.Value))];
            CellExtras.Clear();
            foreach ((long key, XElement extra) in extras)
            {
                if (edit.Moved(new CellAddress((int)(key >> 14), (int)(key & 0x3FFF))) is { } to)
                {
                    CellExtras[Key(to.Row, to.Column)] = extra;
                }
            }
        }

        if (edit.Rows)
        {
            List<(int Row, RowRecord Record)> rows = [.. RowRecords.Select(p => (p.Key, p.Value))];
            RowRecords.Clear();
            foreach ((int row, RowRecord record) in rows)
            {
                if (edit.Moved(row) is var to and >= 0)
                {
                    RowRecords[to] = record;
                }
            }
        }
        else
        {
            List<ColumnSpan> spans = ColumnSpans.Spans;
            for (int i = spans.Count - 1; i >= 0; i--)
            {
                if (edit.Moved(spans[i].First, spans[i].Last) is { } to)
                {
                    (spans[i].First, spans[i].Last) = to;
                }
                else
                {
                    spans.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>Moves the ranges of the sheet's array, data table and dynamic array formulas, and a data table's input cells.</summary>
    private void MoveFormulaRanges(SheetEdit edit)
    {
        foreach (FormulaEntry entry in formulas.Entries)
        {
            if (entry.Attributes is not { } attributes)
            {
                continue;
            }

            foreach (XAttribute attribute in attributes)
            {
                string name = attribute.Name.LocalName;
                if (name == "ref" && RangeAddress.TryParse(attribute.Value, out RangeAddress range))
                {
                    attribute.Value = (edit.Moved(range) ?? range).ToString();
                }
                else if (name is "r1" or "r2" && CellAddress.TryParse(attribute.Value, out CellAddress cell))
                {
                    attribute.Value = edit.Moved(cell) is { } to ? to.ToString() : "#REF!";
                }
            }
        }
    }

    /// <summary>Moves the merges, links, rules, page breaks and frozen panes.</summary>
    private void MoveRanges(SheetEdit edit)
    {
        List<RangeAddress> merges = [.. MergedCells];
        MergedCells.Clear();
        foreach (RangeAddress merge in merges)
        {
            if (edit.Moved(merge) is { } moved && moved.First != moved.Last)
            {
                MergedCells.AddRead(moved);
            }
        }

        foreach (Hyperlink link in Hyperlinks.ToList())
        {
            if (edit.Moved(link.Range) is { } moved)
            {
                link.Range = moved;
            }
            else
            {
                Hyperlinks.Remove(link);
            }
        }

        foreach (DataValidation rule in DataValidations.ToList())
        {
            if (!MoveAll(rule.RangeList, edit))
            {
                DataValidations.Remove(rule);
            }
        }

        foreach (ConditionalFormat format in ConditionalFormats.ToList())
        {
            if (!MoveAll(format.RangeList, edit))
            {
                ConditionalFormats.Remove(format);
            }
        }

        foreach (EditableRange range in Protection.EditableRanges.ToList())
        {
            if (!MoveAll(range.RangeList, edit))
            {
                Protection.EditableRanges.Remove(range);
            }
        }

        PageBreakCollection breaks = edit.Rows ? PageSetup.RowBreaks : PageSetup.ColumnBreaks;
        List<int> old = [.. breaks];
        breaks.Clear();
        foreach (int place in old)
        {
            if (edit.Moved(place) is var to and > 0)
            {
                breaks.Add(to);
            }
        }

        int frozen = edit.Rows ? View.FrozenRows : View.FrozenColumns;
        if (edit.At < frozen)
        {
            frozen = edit.Insert ? Math.Min(frozen + edit.Count, edit.Limit - 1) : frozen - (Math.Min(edit.End + 1, frozen) - edit.At);
            if (edit.Rows)
            {
                View.FrozenRows = frozen;
            }
            else
            {
                View.FrozenColumns = frozen;
            }
        }
    }

    /// <summary>
    /// Moves each range of a validation or conditional format, dropping those the edit takes; false when none is left. As
    /// in Excel, rows or columns put in just after a range take its rules with the rest of its formatting, so the range
    /// grows over them.
    /// </summary>
    private static bool MoveAll(List<RangeAddress> ranges, SheetEdit edit)
    {
        for (int i = ranges.Count - 1; i >= 0; i--)
        {
            RangeAddress range = ranges[i];
            if (edit.Insert && edit.At > 0 && (edit.Rows ? range.Last.Row : range.Last.Column) == edit.At - 1)
            {
                // It ends just before the new rows or columns, so the edit does not move it; it only grows.
                int end = edit.At - 1 + edit.Count;
                ranges[i] = edit.Rows
                    ? new RangeAddress(range.First.Row, range.First.Column, end, range.Last.Column)
                    : new RangeAddress(range.First.Row, range.First.Column, range.Last.Row, end);
            }
            else if (edit.Moved(range) is { } moved)
            {
                ranges[i] = moved;
            }
            else
            {
                ranges.RemoveAt(i);
            }
        }

        return ranges.Count > 0;
    }

    /// <summary>Moves the tables: a table the edit takes goes, and columns put in or taken out inside a table are its columns.</summary>
    private void MoveTables(SheetEdit edit)
    {
        foreach (SheetTable table in Tables.ToList())
        {
            RangeAddress range = table.Range;
            if (edit.Moved(range) is not { } moved)
            {
                Tables.Remove(table);
                continue;
            }

            if (table.Source?.Element is { } read)
            {
                // The table's filter and sort are written as they were read, so they move here.
                // Each edit reads the filter's range, so it moves too, or a second edit would count from the old first column.
                foreach (XElement filter in read.Elements().Where(e => e.Name.LocalName == "autoFilter"))
                {
                    MoveFilterColumns(filter, edit);
                    if ((string?)filter.Attribute("ref") is { } text && MovedList(text, edit) is { } movedFilter)
                    {
                        filter.SetAttributeValue("ref", movedFilter);
                    }
                }

                foreach (XElement sort in read.Elements().Where(e => e.Name.LocalName == "sortState").ToList())
                {
                    if (!MoveSort(sort, edit))
                    {
                        sort.Remove();
                    }
                }
            }

            if (edit.Rows)
            {
                if (!edit.Insert && table.ShowTotalsRow && range.Last.Row >= edit.At && range.Last.Row <= edit.End)
                {
                    table.ShowTotalsRow = false;
                }

                table.Range = moved;
                continue;
            }

            int first = range.First.Column;
            if (edit.Insert && first < edit.At && edit.At <= range.Last.Column)
            {
                for (int i = 0; i < edit.Count; i++)
                {
                    int n = 1;
                    while (table.ColumnList.Exists(c => string.Equals(c.Name, "Column" + n, StringComparison.OrdinalIgnoreCase)))
                    {
                        n++;
                    }

                    table.ColumnList.Insert(edit.At - first + i, new SheetTableColumn("Column" + n));
                }
            }
            else if (!edit.Insert)
            {
                for (int i = table.Columns.Count - 1; i >= 0; i--)
                {
                    if (first + i >= edit.At && first + i <= edit.End)
                    {
                        table.ColumnList.RemoveAt(i);
                    }
                }
            }

            table.Range = moved;
            if (table.Columns.Count != moved.ColumnCount || edit.Insert)
            {
                table.SyncColumns();
            }
        }
    }

    /// <summary>Moves the notes and the drawing layer's objects; a note on a cell the edit takes goes.</summary>
    private void MoveObjects(SheetEdit edit)
    {
        foreach (CellComment comment in Comments.ToList())
        {
            if (edit.Moved(comment.Cell) is { } to)
            {
                if (to != comment.Cell)
                {
                    comment.Cell = to;
                    Comments.Changed = true;
                }
            }
            else
            {
                Comments.Remove(comment);
            }
        }

        foreach (SheetDrawing drawing in Drawings)
        {
            if (drawing.AnchorKind == DrawingAnchorKind.Absolute)
            {
                continue;
            }

            DrawingPosition from = Moved(drawing.From, edit);
            DrawingPosition to = drawing.AnchorKind == DrawingAnchorKind.TwoCell ? Moved(drawing.To, edit) : drawing.To;
            if (from != drawing.From || to != drawing.To)
            {
                drawing.From = from;
                drawing.To = to;
                Drawings.Changed = true;
            }
        }
    }

    /// <summary>Where a drawing's corner goes: with its cell, or to the start of what a delete takes when it takes the cell.</summary>
    private static DrawingPosition Moved(DrawingPosition position, SheetEdit edit)
    {
        if (edit.Moved(position.Cell) is { } cell)
        {
            return position with { Cell = cell };
        }

        return edit.Rows
            ? new DrawingPosition(new CellAddress(edit.At, position.Cell.Column), position.OffsetX, 0)
            : new DrawingPosition(new CellAddress(position.Cell.Row, edit.At), 0, position.OffsetY);
    }

    /// <summary>Moves the ranges in what the sheet's part held that the model does not, such as its filter and sort.</summary>
    private void MoveKept(SheetEdit edit)
    {
        List<(double Rank, XElement Element)> held = Kept;
        for (int i = held.Count - 1; i >= 0; i--)
        {
            XElement kept = held[i].Element;

            // A filter's columns are counted from its first column, so they move before its range does.
            foreach (XElement filter in kept.DescendantsAndSelf().Where(e => e.Name.LocalName == "autoFilter"))
            {
                MoveFilterColumns(filter, edit);
            }

            foreach (XElement sort in kept.DescendantsAndSelf().Where(e => e.Name.LocalName == "sortState").ToList())
            {
                if (!MoveSort(sort, edit))
                {
                    if (sort == kept)
                    {
                        held.RemoveAt(i);
                    }
                    else
                    {
                        sort.Remove();
                    }
                }
            }

            if (i >= held.Count || held[i].Element != kept)
            {
                continue;
            }

            foreach (XElement element in kept.DescendantsAndSelf().Where(e => e.Name.LocalName is not ("sortState" or "sortCondition")).ToList())
            {
                foreach (XAttribute attribute in element.Attributes().Where(a => a.Name.LocalName is "ref" or "sqref").ToList())
                {
                    if (MovedList(attribute.Value, edit) is { } moved)
                    {
                        attribute.Value = moved;
                    }
                    else if (element == kept)
                    {
                        held.RemoveAt(i);
                    }
                    else
                    {
                        element.Remove();
                    }
                }

                if (element.Name.LocalName == "sqref" && !element.HasElements && element.Parent is not null)
                {
                    if (MovedList(element.Value, edit) is { } moved)
                    {
                        element.Value = moved;
                    }
                    else
                    {
                        XElement? container = element.Parent.Parent;
                        element.Parent.Remove();
                        DropEmptied(container);
                    }
                }
            }

            // An extension list left with nothing in it goes too.
            if (kept.Name.LocalName == "extLst" && !kept.HasElements && i < held.Count && held[i].Element == kept)
            {
                held.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Takes out what the last validation, format or sparkline of an extension list leaves behind, which the schema does not
    /// allow empty, and puts the counts right.
    /// </summary>
    private static void DropEmptied(XElement? container)
    {
        while (container is not null && container.Name.LocalName != "extLst")
        {
            bool empty = container.Name.LocalName == "sparklineGroup"
                ? !container.Elements().Any(e => e.Name.LocalName == "sparklines")
                : !container.HasElements;
            if (!empty)
            {
                if (container.Attribute("count") is { } count)
                {
                    count.Value = container.Elements().Count().ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                return;
            }

            XElement? up = container.Parent;
            if (up is null)
            {
                return;
            }

            container.Remove();
            container = up;
        }
    }

    /// <summary>A space-separated list of ranges moved, or null when the edit takes all of them; text that is no range list stays.</summary>
    /// <summary>
    /// Moves the columns of a filter, which are counted from the first column of its range: a filter on a column the edit
    /// takes out goes, as in Excel. Its range itself is moved with the other references.
    /// </summary>
    private static void MoveFilterColumns(XElement filter, SheetEdit edit)
    {
        if (edit.Rows || !RangeAddress.TryParse((string?)filter.Attribute("ref"), out RangeAddress range) || edit.Moved(range) is not { } moved)
        {
            return;
        }

        foreach (XElement column in filter.Elements().Where(e => e.Name.LocalName == "filterColumn").ToList())
        {
            int id = Xlsx.XlsxNames.Int((string?)column.Attribute("colId"), -1);
            if (id < 0)
            {
                continue;
            }

            int to = edit.Moved(range.First.Column + id);
            if (to < 0)
            {
                column.Remove();
            }
            else
            {
                column.SetAttributeValue("colId", (to - moved.First.Column).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>
    /// Moves a sort's range and its conditions' ranges; a condition on cells the edit takes out goes. False when the sort's
    /// range is gone or no condition is left, so the sort goes.
    /// </summary>
    private static bool MoveSort(XElement sort, SheetEdit edit)
    {
        foreach (XElement condition in sort.Elements().Where(e => e.Name.LocalName == "sortCondition").ToList())
        {
            if ((string?)condition.Attribute("ref") is not { } text)
            {
                continue;
            }

            if (MovedList(text, edit) is { } moved)
            {
                condition.SetAttributeValue("ref", moved);
            }
            else
            {
                condition.Remove();
            }
        }

        if ((string?)sort.Attribute("ref") is { } own)
        {
            if (MovedList(own, edit) is not { } moved)
            {
                return false;
            }

            sort.SetAttributeValue("ref", moved);
        }

        return sort.Elements().Any(e => e.Name.LocalName == "sortCondition");
    }

    private static string? MovedList(string text, SheetEdit edit)
    {
        string[] items = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<string> moved = [];
        foreach (string item in items)
        {
            if (!RangeAddress.TryParse(item, out RangeAddress range))
            {
                return text;
            }

            if (edit.Moved(range) is { } to)
            {
                moved.Add(to.ToString());
            }
        }

        return moved.Count == 0 && items.Length > 0 ? null : string.Join(' ', moved);
    }

    /// <summary>Gives the new rows the formatting of the row above, or the new columns that of the column to the left.</summary>
    private void CopyFormatting(SheetEdit edit)
    {
        int source = edit.At - 1;
        if (edit.Rows)
        {
            if (RowRecords.TryGetValue(source, out RowRecord? above) && above.Style >= 0)
            {
                for (int row = edit.At; row < edit.At + edit.Count; row++)
                {
                    RowRecords[row] = new RowRecord { Style = above.Style };
                }
            }
        }
        else if (ColumnSpans.Find(source) is { } left && left.Style >= 0)
        {
            for (int column = edit.At; column < edit.At + edit.Count; column++)
            {
                ColumnSpans.Change(column, span => span.Style = left.Style);
            }
        }

        foreach ((int row, int column) in store.Occupied(Band(edit, source, source)).ToList())
        {
            int style = store.Get(row, column).Style;
            if (style == 0)
            {
                continue;
            }

            for (int i = 0; i < edit.Count; i++)
            {
                int r = edit.Rows ? edit.At + i : row;
                int c = edit.Rows ? column : edit.At + i;

                // A new cell may hold something already, such as the header of a column inserted in a table.
                CellRecord record = store.Get(r, c);
                record.Style = style;
                store.Set(r, c, record);
            }
        }
    }
}
