using System.Collections;
using System.Data;
using System.Diagnostics.CodeAnalysis;

namespace Egap.Spreadsheets;

/// <summary>
/// A rectangle of cells on a sheet, such as <c>sheet.Range("A1:D20")</c>: a cheap value that reads and writes the sheet's
/// cells. Enumerating it gives every cell in it, empty ones too, row by row; <see cref="UsedCells"/> gives only the cells
/// that hold something.
/// </summary>
public readonly struct CellRange : IEnumerable<Cell>, IEquatable<CellRange>
{
    private readonly Worksheet sheet;

    internal CellRange(Worksheet sheet, RangeAddress address)
    {
        this.sheet = sheet;
        Address = address;
    }

    /// <summary>The sheet the range is on.</summary>
    public Worksheet Worksheet => sheet;

    /// <summary>The range's address, such as <c>A1:D20</c>.</summary>
    public RangeAddress Address { get; }

    /// <summary>The number of rows.</summary>
    public int RowCount => Address.RowCount;

    /// <summary>The number of columns.</summary>
    public int ColumnCount => Address.ColumnCount;

    /// <summary>The cell at a zero-based row and column within the range: <c>[0, 0]</c> is the top-left cell.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The position is outside the range.</exception>
    public Cell this[int row, int column]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)row, (uint)RowCount, nameof(row));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)column, (uint)ColumnCount, nameof(column));
            return new Cell(sheet, Address.First.Row + row, Address.First.Column + column);
        }
    }

    /// <summary>The cells in the range that hold a value, a formula or a style, row by row.</summary>
    public IEnumerable<Cell> UsedCells
    {
        get
        {
            Worksheet owner = sheet;
            return owner.Store.Occupied(Address).Select(cell => new Cell(owner, cell.Row, cell.Column));
        }
    }

    /// <summary>
    /// Makes the range an array formula, as Ctrl+Shift+Enter does in Excel: one formula, stored in the range's first cell,
    /// that works on arrays and gives each cell of the range one element of its result. A result smaller than the range
    /// gives #N/A past its end, and a single row or column is repeated across it. The cells' values are cleared until the
    /// workbook is calculated; their styles stay. Setting another formula or value in the first cell ends the array formula.
    /// </summary>
    /// <param name="formula">The formula, in Excel's stored form; a leading <c>=</c> is dropped.</param>
    /// <exception cref="ArgumentNullException">The formula is null.</exception>
    /// <exception cref="ArgumentException">The formula is empty or longer than 8,192 characters.</exception>
    /// <exception cref="FormulaException">The formula does not follow Excel's grammar.</exception>
    /// <example>
    /// <code>
    /// sheet.Range("C1:C3").SetArrayFormula("A1:A3*B1:B3");
    /// </code>
    /// </example>
    public void SetArrayFormula(string formula)
    {
        ArgumentNullException.ThrowIfNull(formula);
        string text = formula.StartsWith('=') ? formula[1..] : formula;
        ArgumentException.ThrowIfNullOrEmpty(text, nameof(formula));
        if (text.Length > 8192)
        {
            throw new ArgumentException("A formula is at most 8,192 characters.", nameof(formula));
        }

        CellAddress first = Address.First;
        Formulas.FormulaParser.Parse(text, r1c1: false, first);
        Worksheet owner = sheet;
        ForEach((row, column) => owner.SetValue(row, column, CellValue.Empty), occupiedOnly: true);
        owner.SetFormula(first.Row, first.Column, text, CellValue.Empty,
            [new System.Xml.Linq.XAttribute("t", "array"), new System.Xml.Linq.XAttribute("ref", Address.ToString())]);
    }

    /// <summary>Sets every cell in the range to one value, keeping their styles.</summary>
    public void SetValue(CellValue value)
    {
        Worksheet owner = sheet;
        ForEach((row, column) => owner.SetValue(row, column, value), value.IsEmpty);
    }

    /// <summary>
    /// The values of the range, row by row, as a <c>[row, column]</c> array; formula cells give their last results.
    /// </summary>
    /// <exception cref="InvalidOperationException">The range has more than 16,777,216 cells.</exception>
    public CellValue[,] GetValues()
    {
        CheckSize();
        CellValue[,] values = new CellValue[RowCount, ColumnCount];
        foreach ((int row, int column) in sheet.Store.Occupied(Address))
        {
            values[row - Address.First.Row, column - Address.First.Column] = sheet.GetValue(row, column);
        }

        return values;
    }

    /// <summary>
    /// Sets the cells from a <c>[row, column]</c> array, starting at the range's top-left cell; the array may be smaller than
    /// the range but not larger.
    /// </summary>
    /// <exception cref="ArgumentException">The array is larger than the range.</exception>
    public void SetValues(CellValue[,] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.GetLength(0) > RowCount || values.GetLength(1) > ColumnCount)
        {
            throw new ArgumentException($"The array is {values.GetLength(0)} by {values.GetLength(1)}; the range is {RowCount} by {ColumnCount}.", nameof(values));
        }

        for (int r = 0; r < values.GetLength(0); r++)
        {
            for (int c = 0; c < values.GetLength(1); c++)
            {
                sheet.SetValue(Address.First.Row + r, Address.First.Column + c, values[r, c]);
            }
        }
    }

    /// <summary>Gives every cell in the range one style, keeping their values.</summary>
    /// <remarks><see cref="CellStyle.Default"/> also takes the styles of whole columns and rows in the range away.</remarks>
    public void SetStyle(CellStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        int index = sheet.Workbook.Styles.Add(style);
        Worksheet owner = sheet;
        ForEach((row, column) => owner.SetStyleIndex(row, column, index), index == 0);
        if (index == 0)
        {
            owner.ClearInheritedStyles(Address);
        }
    }

    /// <summary>
    /// Changes the style of every cell in the range with a function of the style it has, such as
    /// <c>s =&gt; s with { Font = s.Font with { Bold = true } }</c>. The function runs once for each distinct style in the range.
    /// </summary>
    public void UpdateStyle(Func<CellStyle, CellStyle> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Dictionary<int, int> changed = [];
        Worksheet owner = sheet;
        Storage.StyleTable styles = sheet.Workbook.Styles;
        ForEach((row, column) =>
        {
            // An empty cell with no style of its own starts from the one its row or column gives it.
            Storage.CellRecord record = owner.Store.Get(row, column);
            bool vacant = record.IsVacant;
            int from = vacant ? owner.InheritedStyleIndex(row, column) : record.Style;
            if (!changed.TryGetValue(from, out int to))
            {
                to = styles.Add(change(styles[from]), from);
                changed.Add(from, to);
            }

            if (!vacant || to != from)
            {
                owner.SetStyleIndex(row, column, to);
            }
        }, false);
    }

    /// <summary>
    /// Fits each column of the range to the widest text of its cells in the range, as Excel's <c>Columns.AutoFit</c> on a
    /// range does: the text as <see cref="Cell.Text"/> shows it, in each cell's font, indent and rotation, wrapped at the
    /// column's width when the cell wraps. Merged cells are left out, and a column with no text in the range keeps its width.
    /// </summary>
    /// <remarks>
    /// Widths are Excel's on Windows at 96 dpi: characters in the fonts sheets use most (Arial, Calibri, Times New Roman,
    /// Verdana, Tahoma and others, at their common sizes) take the pixels Excel measured for them; other fonts are measured
    /// from the font through <c>FontSettings.Default</c>, and may come out a pixel or two from Excel's. Formulas count with
    /// their last results, so calculate first when they have changed.
    /// </remarks>
    /// <example>
    /// <code>
    /// sheet.Range("A1:D20").AutoFitColumns();
    /// </code>
    /// </example>
    public void AutoFitColumns()
    {
        Printing.TextMeter meter = new(sheet.Workbook);
        for (int column = Address.First.Column; column <= Address.Last.Column; column++)
        {
            sheet.AutoFitColumn(column, Address.First.Row, Address.Last.Row, meter);
        }
    }

    /// <summary>
    /// Fits each row of the range to its tallest text, as Excel's <c>Rows.AutoFit</c> does: a line of each cell's font, as
    /// many lines as a wrapping cell takes at its column's width, and the height a rotated text takes; never lower than a
    /// line of the normal font. Merged cells are left out. See <see cref="SheetRow.AutoFit"/>.
    /// </summary>
    /// <example>
    /// <code>
    /// sheet.Range("A1:A10").AutoFitRows();
    /// </code>
    /// </example>
    public void AutoFitRows()
    {
        Printing.TextMeter meter = new(sheet.Workbook);
        for (int row = Address.First.Row; row <= Address.Last.Row; row++)
        {
            sheet.AutoFitRow(row, meter);
        }
    }

    /// <summary>Removes the values, formulas and styles of every cell in the range.</summary>
    public void Clear()
    {
        Worksheet owner = sheet;
        foreach ((int row, int column) in sheet.Store.Occupied(Address).ToList())
        {
            owner.Clear(row, column);
        }
    }

    /// <summary>Removes the values and formulas of every cell in the range, keeping their styles.</summary>
    public void ClearContents()
    {
        Worksheet owner = sheet;
        foreach ((int row, int column) in sheet.Store.Occupied(Address).ToList())
        {
            owner.SetValue(row, column, CellValue.Empty);
        }
    }

    /// <summary>
    /// Copies the range's cells to a place on a sheet of the same workbook, as Excel's Copy and Paste do: values, formulas,
    /// styles, merges, notes, links, validations and conditional formats. A formula's relative references move with it, and
    /// one that would move off the sheet becomes <c>#REF!</c>; absolute ones stay. What was in the cells written over goes,
    /// though, as in Excel, a copy onto part of itself keeps the conditional formats of the cells written over and, when it
    /// takes no links, their links. A merge the range cuts is copied as the part of it in the range when its first cell is
    /// in the range, and a link the range cuts as the part of it in the range. On a sheet whose filter hides rows, only the
    /// rows that show are copied, one under another; when they come in more than one run, formulas are pasted as their
    /// results.
    /// </summary>
    /// <param name="destination">The cell the range's first cell goes to.</param>
    /// <exception cref="ArgumentNullException">The destination is null.</exception>
    /// <exception cref="ArgumentException">The destination is in another workbook, or the cells would run past the end of the sheet.</exception>
    /// <exception cref="InvalidOperationException">
    /// The copy would take part of an array formula, write over part of an array formula or merged cell, cut a merge while
    /// going onto its own cells, or write over a pivot table; or it copies rows a filter shows in more than one run onto its
    /// own cells.
    /// </exception>
    /// <example>
    /// <code>
    /// sheet.Range("A1:B3").CopyTo(sheet["D1"]);
    /// </code>
    /// </example>
    public void CopyTo(Cell destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        sheet.CopyRange(Address, destination.Worksheet, destination.Address);
    }

    /// <summary>
    /// Moves the range's cells to a place on a sheet of the same workbook, as Excel's Cut and Paste do: everything
    /// <see cref="CopyTo"/> copies, and tables wholly in the range on the same sheet. Formulas that move keep their text, and
    /// every reference in the workbook to the cells that move follows them; a reference to a cell written over becomes
    /// <c>#REF!</c>. A range with only an edge in the cells that move, or in the cells written over, changes as in Excel:
    /// moved to another sheet, it loses that edge; moved straight along its rows or columns on the sheet, its ends follow the
    /// cells that move and pull back from the cells written over. Merges the cells land on are unmerged, as in Excel.
    /// </summary>
    /// <param name="destination">The cell the range's first cell goes to.</param>
    /// <exception cref="ArgumentNullException">The destination is null.</exception>
    /// <exception cref="ArgumentException">The destination is in another workbook, or the cells would run past the end of the sheet.</exception>
    /// <exception cref="InvalidOperationException">
    /// The move would take or write over part of an array formula, take part of a merged cell or table, take a table to
    /// another sheet, or change a pivot table.
    /// </exception>
    /// <remarks>Sheet protection does not block the move: it guards what a person does in Excel, not what code does, as for writing cells.</remarks>
    /// <example>
    /// <code>
    /// sheet.Range("A5:A6").MoveTo(sheet["C40"]);
    /// </code>
    /// </example>
    public void MoveTo(Cell destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        sheet.MoveRange(Address, destination.Worksheet, destination.Address);
    }

    /// <summary>
    /// Sorts the range's rows by the values in key columns, smallest first unless a key says otherwise, as Excel's Sort does;
    /// see <see cref="Sort(SortOptions, SortField[])"/>.
    /// </summary>
    /// <param name="keys">The keys, most important first.</param>
    /// <exception cref="ArgumentException">No key is given.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A key is outside the range.</exception>
    /// <exception cref="InvalidOperationException">The range has merged cells, part of an array formula or spilled array, or a pivot table.</exception>
    /// <example>
    /// <code>
    /// sheet.Range("A2:C20").Sort(new SortField(2, Descending: true), new SortField(0));
    /// </code>
    /// </example>
    public void Sort(params SortField[] keys) => Sort(new SortOptions(), keys);

    /// <summary>
    /// Sorts the range's rows, or its columns, by the values in key columns (or key rows), as Excel's Sort does. Numbers come
    /// first, then text, then FALSE and TRUE, then errors; empty cells come last either way, and rows whose keys are equal
    /// keep their order. Text sorts by the rules of <see cref="Workbook.Culture"/>, ignoring case unless
    /// <see cref="SortOptions.MatchCase"/> is set, and leaving out hyphens and apostrophes but for breaking a tie. A formula
    /// sorts by its last result.
    /// </summary>
    /// <remarks>
    /// Each row moves as Excel moves it: as if copied, with its values, styles, notes and links, and with its formulas'
    /// relative references without a sheet name moved by as many rows as the formula moves: a cell that would leave the sheet
    /// becomes <c>#REF!</c>, and a range with one edge off is cut back to the sheet's edge. References with a sheet name, even
    /// the formula's own sheet, don't move, nor do references from other cells to the sorted cells. Text compares by its first
    /// 255 characters, as in Excel; a header's merged cells stay where they are. Conditional formats and validation rules
    /// stay on their cells. Hidden rows (hidden columns, when columns are sorted) stay where they are, and the rest sort around
    /// them.
    /// </remarks>
    /// <param name="options">How to sort.</param>
    /// <param name="keys">The keys, most important first.</param>
    /// <exception cref="ArgumentNullException">The options are null.</exception>
    /// <exception cref="ArgumentException">No key is given.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A key is outside the range.</exception>
    /// <exception cref="InvalidOperationException">The range has merged cells, part of an array formula or spilled array, or a pivot table.</exception>
    /// <example>
    /// <code>
    /// sheet.Range("A1:D50").Sort(new SortOptions { HasHeader = true }, new SortField(1));
    /// </code>
    /// </example>
    public void Sort(SortOptions options, params SortField[] keys)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(keys);
        sheet.SortRange(Address, options, keys);
    }

    /// <summary>
    /// Finds the cells of the range whose text matches, as Excel's Find All does with the range selected; see
    /// <see cref="Worksheet.FindAll(string, FindOptions?)"/>.
    /// </summary>
    /// <param name="what">The text to find; <c>*</c>, <c>?</c> and <c>~</c> are Excel's wildcards.</param>
    /// <param name="options">How to match; null for Excel's defaults.</param>
    /// <returns>The matching cells, in the order <see cref="FindOptions.Order"/> gives.</returns>
    /// <exception cref="ArgumentException">The text is null or empty.</exception>
    /// <example>
    /// <code>
    /// IReadOnlyList&lt;Cell&gt; found = sheet.Range("A1:D100").Find("apple");
    /// </code>
    /// </example>
    public IReadOnlyList<Cell> FindAll(string what, FindOptions? options = null) => sheet.FindCells(Address, what, options ?? new FindOptions());

    /// <summary>
    /// Replaces matching text in the range's formulas and values, as Excel's Replace All does with the range selected, and
    /// gives how many cells changed. Each match is replaced, left to right, and a <c>*</c> takes as much as it can. A cell
    /// whose text starts with <c>=</c> afterwards gets that formula; other text is taken as typed, so that <c>12</c> becomes a
    /// number, unless the cell is formatted as text. Constants are matched as the formula bar shows them (see
    /// <see cref="FindLookIn.Formulas"/>). Notes are not changed.
    /// </summary>
    /// <param name="what">The text to find; <c>*</c>, <c>?</c> and <c>~</c> are Excel's wildcards.</param>
    /// <param name="replacement">The text to put in its place, taken as it is.</param>
    /// <param name="options">How to match; null for Excel's defaults. Only <see cref="FindLookIn.Formulas"/> can be replaced.</param>
    /// <returns>How many cells changed.</returns>
    /// <exception cref="ArgumentException">The text is null or empty, the replacement is null, or the options look in values or notes.</exception>
    /// <exception cref="InvalidOperationException">
    /// A replacement makes a formula Excel's grammar refuses, or changes part of an array formula; the cells before it stay
    /// replaced, as in Excel.
    /// </exception>
    /// <remarks>Changed formulas have no result until the workbook is calculated.</remarks>
    /// <example>
    /// <code>
    /// int changed = sheet.Range("A1:A50").Replace("SUM(", "SUBTOTAL(9,");
    /// </code>
    /// </example>
    public int Replace(string what, string replacement, FindOptions? options = null) => sheet.ReplaceCells(Address, what, replacement, options ?? new FindOptions());

    /// <summary>Every cell in the range, empty ones too, row by row and left to right.</summary>
    public IEnumerator<Cell> GetEnumerator()
    {
        for (int row = Address.First.Row; row <= Address.Last.Row; row++)
        {
            for (int column = Address.First.Column; column <= Address.Last.Column; column++)
            {
                yield return new Cell(sheet, row, column);
            }
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Whether both ranges are the same cells of the same sheet.</summary>
    public bool Equals(CellRange other) => ReferenceEquals(sheet, other.sheet) && Address == other.Address;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is CellRange other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(sheet, Address);

    /// <summary>Whether both ranges are the same cells.</summary>
    public static bool operator ==(CellRange left, CellRange right) => left.Equals(right);

    /// <summary>Whether the ranges differ.</summary>
    public static bool operator !=(CellRange left, CellRange right) => !left.Equals(right);

    /// <summary>The sheet's name and the range's address, such as <c>Sheet1!A1:D20</c>.</summary>
    public override string ToString() => $"{sheet.Name}!{Address}";

    /// <summary>
    /// Runs <paramref name="action"/> on the rows and columns of the range's cells: only on the cells that hold something when
    /// <paramref name="occupiedOnly"/> is set (an empty value or the default style changes nothing elsewhere), else on all.
    /// </summary>
    private void ForEach(Action<int, int> action, bool occupiedOnly)
    {
        if (occupiedOnly)
        {
            foreach ((int row, int column) in sheet.Store.Occupied(Address).ToList())
            {
                action(row, column);
            }

            return;
        }

        for (int row = Address.First.Row; row <= Address.Last.Row; row++)
        {
            for (int column = Address.First.Column; column <= Address.Last.Column; column++)
            {
                action(row, column);
            }
        }
    }

    private void CheckSize()
    {
        if (Address.CellCount > 1 << 24)
        {
            throw new InvalidOperationException($"The range {Address} has {Address.CellCount:N0} cells, more than an array of values takes.");
        }
    }

    /// <summary>
    /// Reads the range into a new table: the first row names the columns, and each further row that holds something is a row
    /// of the table. A whole-column range reads only as far down as the sheet holds anything.
    /// </summary>
    /// <remarks>
    /// Each column takes the type its cells share: <see cref="double"/> for numbers, <see cref="DateTime"/> for numbers with a
    /// date format, <see cref="TimeSpan"/> for numbers with a time-only format, <see cref="bool"/> for TRUE and FALSE, and
    /// <see cref="string"/> for text and errors, shown as the cells show them. A column that mixes them is <see cref="object"/>
    /// and holds each cell's own type. Empty cells are <see cref="DBNull"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// DataTable table = sheet.Range("A1:D100").ToDataTable();
    /// </code>
    /// </example>
    public DataTable ToDataTable(DataExportOptions? options = null) => DataTransfer.ToDataTable(this, options);

    /// <summary>
    /// Reads the range's rows as objects: each header in the first row picks the property, or the constructor parameter of a
    /// record, of the same name, ignoring case, spaces, hyphens and underscores. Columns with no matching property are left
    /// alone, and properties with no column keep their default.
    /// </summary>
    /// <remarks>
    /// Numbers, text in the workbook's culture, and TRUE and FALSE convert to the property's type; date serial numbers to
    /// <see cref="DateTime"/>, <see cref="DateOnly"/> or <see cref="DateTimeOffset"/>, and day fractions to
    /// <see cref="TimeSpan"/> or <see cref="TimeOnly"/>. A string property takes the cell's text as shown. An empty cell gives
    /// null or the default. A whole-number property takes only whole numbers. A list of a plain type, such as
    /// <see cref="string"/> or <see cref="double"/>, reads the first column.
    /// </remarks>
    /// <exception cref="FormatException">A cell's value cannot be its property's type; the message names the cell.</exception>
    /// <exception cref="InvalidOperationException">The type has neither a constructor without parameters nor one whose parameters are named as its properties.</exception>
    /// <example>
    /// <code>
    /// List&lt;Order&gt; orders = sheet.Range("A1:D100").ToList&lt;Order&gt;();
    /// </code>
    /// </example>
    public List<T> ToList<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicConstructors)] T>(DataExportOptions? options = null) =>
        DataTransfer.ToList<T>(this, options);
}
