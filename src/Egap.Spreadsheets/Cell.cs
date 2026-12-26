using System.Data;
using System.Diagnostics.CodeAnalysis;

using Egap.Spreadsheets.Formulas;

namespace Egap.Spreadsheets;

/// <summary>
/// A cell of a sheet: a small handle that reads and writes the sheet's store, made by <c>sheet["B4"]</c> or
/// <c>sheet.Cells[row, column]</c>. The sheet keeps no handles; a cell with no value and the default style takes no room.
/// Two handles for the same cell are equal. For bulk work, <see cref="WorksheetCells.GetValue"/> and
/// <see cref="WorksheetCells.SetValue"/> read and write values without a handle.
/// </summary>
public sealed class Cell : IEquatable<Cell>
{
    private readonly Worksheet sheet;

    internal Cell(Worksheet sheet, int row, int column)
    {
        this.sheet = sheet;
        Row = row;
        Column = column;
    }

    /// <summary>The sheet the cell is on.</summary>
    public Worksheet Worksheet => sheet;

    /// <summary>The zero-based row: 0 is row 1.</summary>
    public int Row { get; }

    /// <summary>The zero-based column: 0 is column A.</summary>
    public int Column { get; }

    /// <summary>The cell's address, such as <c>B4</c>.</summary>
    public CellAddress Address => new(Row, Column);

    /// <summary>
    /// The cell's value: a number, text, TRUE or FALSE, an error, or empty. A formula cell gives the result it last had.
    /// Setting a value replaces any formula and keeps the cell's style.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A number set is NaN or infinite.</exception>
    /// <exception cref="ArgumentException">Text set is longer than 32,767 characters.</exception>
    public CellValue Value
    {
        get => sheet.GetValue(Row, Column);
        set => sheet.SetValue(Row, Column, value);
    }

    /// <summary>What kind of value the cell holds; for a formula, the kind of its last result.</summary>
    public CellValueKind ValueKind => sheet.GetKind(Row, Column);

    /// <summary>
    /// The cell's formula in Excel's stored form, English function names and commas, without the leading <c>=</c>; null
    /// when the cell holds none. A leading <c>=</c> given is dropped. Setting a formula keeps the cell's style; its result
    /// is empty until the workbook is calculated (see <see cref="Workbook.Calculate"/>). Setting null or an empty string removes
    /// the formula and its result. A cell that shares the formula of another cell (a shared formula in an XLSX file) gives
    /// that formula with its relative references moved to this cell, as Excel shows it; changing the first cell of a shared
    /// formula leaves the others their formulas. A formula set here means what it means typed in Excel: one that can give more
    /// than one value spills (see <see cref="SpillRange"/>), and <c>@</c> asks for the old implicit intersection.
    /// </summary>
    /// <exception cref="ArgumentException">The formula is longer than 8,192 characters.</exception>
    /// <exception cref="FormulaException">The formula does not follow Excel's grammar.</exception>
    public string? Formula
    {
        get => sheet.GetFormula(Row, Column);
        set
        {
            bool dynamic = false;
            if (!string.IsNullOrEmpty(value) && value != "=")
            {
                string text = value[0] == '=' ? value[1..] : value;
                if (text.Length <= 8192)
                {
                    dynamic = ArrayAnalysis.Spills(FormulaParser.Parse(text, r1c1: false, Address));
                }
            }

            sheet.SetFormula(Row, Column, value, CellValue.Empty, dynamic: dynamic);
        }
    }

    /// <summary>
    /// The cell's formula with its references in R1C1 style, relative ones counted from this cell: <c>SUM(R1C1:R[-1]C)</c>
    /// for <c>SUM($A$1:B3)</c> in B4. Null when the cell holds no formula; a stored formula Egap cannot read is given as
    /// stored. Setting one stores it in A1 style, as <see cref="Formula"/> does.
    /// </summary>
    /// <exception cref="ArgumentException">The formula is longer than 8,192 characters.</exception>
    /// <exception cref="FormulaException">The formula does not follow Excel's grammar in R1C1 style.</exception>
    public string? FormulaR1C1
    {
        get
        {
            if (Formula is not { } formula)
            {
                return null;
            }

            return FormulaParser.TryParse(formula, r1c1: false, Address) is { } parsed
                ? FormulaPrinter.Print(parsed, ReferenceStyle.R1C1)
                : formula;
        }

        set
        {
            if (string.IsNullOrEmpty(value) || value == "=")
            {
                sheet.SetFormula(Row, Column, null, CellValue.Empty);
                return;
            }

            string text = value[0] == '=' ? value[1..] : value;
            if (text.Length > 8192)
            {
                throw new ArgumentException("A formula is at most 8,192 characters.", nameof(value));
            }

            ParsedFormula parsed = FormulaParser.Parse(text, r1c1: true, Address);
            sheet.SetFormula(Row, Column, FormulaPrinter.Print(parsed, ReferenceStyle.A1, Address), CellValue.Empty, dynamic: ArrayAnalysis.Spills(parsed));
        }
    }

    /// <summary>Whether the cell holds a formula.</summary>
    public bool HasFormula => sheet.HasFormula(Row, Column);

    /// <summary>
    /// The range of the array formula the cell is part of, or null when it is part of none. The formula itself is the
    /// <see cref="Formula"/> of the range's first cell; see <see cref="CellRange.SetArrayFormula"/>.
    /// </summary>
    public CellRange? ArrayRange => sheet.ArrayRangeAt(Row, Column) is { } range ? new CellRange(sheet, range) : null;

    /// <summary>
    /// The range this cell's dynamic array formula fills, as last calculated, what <c>A1#</c> stands for in a formula; null
    /// when the cell does not hold one. A formula set through <see cref="Formula"/> is one when, as typed in Excel, it can
    /// give more than one value.
    /// </summary>
    public CellRange? SpillRange => sheet.SpillRangeAt(Row, Column) is { } range ? new CellRange(sheet, range) : null;

    /// <summary>Whether the cell holds no value and no formula; it may still have a style.</summary>
    public bool IsEmpty => sheet.GetKind(Row, Column) == CellValueKind.Empty && !HasFormula;

    /// <summary>The cell's style. Setting one keeps the value; the workbook keeps each distinct style once.</summary>
    /// <exception cref="ArgumentNullException">The style set is null.</exception>
    public CellStyle Style
    {
        get => sheet.Workbook.Styles[sheet.GetStyleIndex(Row, Column)];
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            sheet.SetStyleIndex(Row, Column, sheet.Workbook.Styles.Add(value, sheet.GetStyleIndex(Row, Column)));
        }
    }

    /// <summary>
    /// The cell's number format code, such as <c>0.00</c> or <c>yyyy-mm-dd</c>; the same as <c>Style.NumberFormat</c>.
    /// Setting it changes only the number format of the cell's style.
    /// </summary>
    public string NumberFormat
    {
        get => Style.NumberFormat;
        set => Style = Style with { NumberFormat = value };
    }

    /// <summary>
    /// The value as Excel shows it in the cell, through the cell's number format and the workbook's
    /// <see cref="Workbook.Culture"/>, and dates in its <see cref="Workbook.Date1904"/> system: <c>1,234.50</c> for 1234.5 with <c>#,##0.00</c>, <c>2024-03-15</c> for a date. A formula
    /// shows its last calculated value. The text is not cut to the column's width, as Excel's <c>###</c> is.
    /// </summary>
    public string Text => NumberFormatCode.Get(NumberFormat).Format(Value, sheet.Workbook.Culture, sheet.Workbook.Date1904);

    /// <summary>Sets the cell's value to a number; the same as setting <see cref="Value"/>, without building a <see cref="CellValue"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The number is NaN or infinite.</exception>
    public void SetNumber(double number)
    {
        if (!double.IsFinite(number))
        {
            throw new ArgumentOutOfRangeException(nameof(number), number, "A cell holds finite numbers only.");
        }

        sheet.SetNumber(Row, Column, number == 0 ? 0 : number);
    }

    /// <summary>Changes the cell's style with a function of the style it has, such as <c>s =&gt; s with { NumberFormat = "0.00" }</c>.</summary>
    public void UpdateStyle(Func<CellStyle, CellStyle> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Style = change(Style);
    }

    /// <summary>
    /// Writes a list of objects into the cells from this one down and to the right: a header row of property names, then one
    /// row per item with one column per public property, in declaration order. A list of plain values, such as numbers or
    /// strings, fills one column named <c>Value</c>.
    /// </summary>
    /// <remarks>
    /// Numbers become numbers, <see cref="bool"/> becomes TRUE or FALSE, and strings, characters, enums and GUIDs become text.
    /// <see cref="DateTime"/>, <see cref="DateOnly"/> and <see cref="DateTimeOffset"/> (its clock time) become date serial
    /// numbers with <see cref="DataImportOptions.DateFormat"/> or <see cref="DataImportOptions.DateTimeFormat"/>, and
    /// <see cref="TimeSpan"/> and <see cref="TimeOnly"/> fractions of a day with <see cref="DataImportOptions.TimeFormat"/>.
    /// Null leaves the cell empty; NaN and infinity become #NUM!. A date before the date system's first day becomes ISO text.
    /// </remarks>
    /// <returns>The cells written, header included.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
    /// <exception cref="ArgumentException">A column in <see cref="DataImportOptions.Columns"/> does not exist, the type has no columns, or they run past the sheet's edge.</exception>
    /// <example>
    /// <code>
    /// CellRange written = sheet["A1"].ImportData(orders, new DataImportOptions { TableName = "Orders" });
    /// </code>
    /// </example>
    public CellRange ImportData<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(IEnumerable<T> items, DataImportOptions? options = null) =>
        DataTransfer.Import(this, items, options);

    /// <summary>Writes a table's rows into the cells from this one down and to the right, with its column names as the header row.</summary>
    /// <remarks>Values map as for <see cref="ImportData{T}(IEnumerable{T}, DataImportOptions?)"/>; <see cref="DBNull"/> leaves the cell empty, and deleted rows are left out.</remarks>
    /// <returns>The cells written, header included.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="table"/> is null.</exception>
    /// <exception cref="ArgumentException">A column in <see cref="DataImportOptions.Columns"/> does not exist, or the columns run past the sheet's edge.</exception>
    public CellRange ImportData(DataTable table, DataImportOptions? options = null) => DataTransfer.Import(this, table, options);

    /// <summary>
    /// Reads every remaining row of a data reader into the cells from this one down and to the right, with its field names as
    /// the header row. The reader is left at its end and stays open.
    /// </summary>
    /// <remarks>Values map as for <see cref="ImportData{T}(IEnumerable{T}, DataImportOptions?)"/>; <see cref="DBNull"/> leaves the cell empty.</remarks>
    /// <returns>The cells written, header included.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is null.</exception>
    /// <exception cref="ArgumentException">A column in <see cref="DataImportOptions.Columns"/> does not exist, or the columns run past the sheet's edge.</exception>
    public CellRange ImportData(IDataReader reader, DataImportOptions? options = null) => DataTransfer.Import(this, reader, options);

    /// <summary>Removes the cell's value, formula and style, so it takes no room.</summary>
    public void Clear() => sheet.Clear(Row, Column);

    /// <summary>Whether both handles are for the same cell of the same sheet.</summary>
    public bool Equals(Cell? other) => other is not null && ReferenceEquals(sheet, other.sheet) && Row == other.Row && Column == other.Column;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Cell other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(sheet, Row, Column);

    /// <summary>Whether both handles are for the same cell.</summary>
    public static bool operator ==(Cell? left, Cell? right) => left is null ? right is null : left.Equals(right);

    /// <summary>Whether the handles are for different cells.</summary>
    public static bool operator !=(Cell? left, Cell? right) => !(left == right);

    /// <summary>The cell's address and value, such as <c>B4: 42</c>.</summary>
    public override string ToString() => $"{Address}: {Value}";
}
