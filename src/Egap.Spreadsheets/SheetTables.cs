using System.Collections;
using System.Xml.Linq;

using Egap.Spreadsheets.Formulas;

namespace Egap.Spreadsheets;

/// <summary>The function a table's totals row shows for a column.</summary>
public enum TableTotalsFunction
{
    /// <summary>No total, or <see cref="SheetTableColumn.TotalsRowLabel"/>.</summary>
    None,

    /// <summary>The sum.</summary>
    Sum,

    /// <summary>The smallest value.</summary>
    Min,

    /// <summary>The largest value.</summary>
    Max,

    /// <summary>The average.</summary>
    Average,

    /// <summary>The number of cells that are not empty.</summary>
    Count,

    /// <summary>The number of cells that hold numbers.</summary>
    CountNumbers,

    /// <summary>The sample standard deviation.</summary>
    StandardDeviation,

    /// <summary>The sample variance.</summary>
    Variance,

    /// <summary>The formula in <see cref="SheetTableColumn.TotalsRowFormula"/>.</summary>
    Custom,
}

/// <summary>A column of a <see cref="SheetTable"/>: its name, which the header cell shows, and its totals.</summary>
public sealed class SheetTableColumn
{
    internal SheetTableColumn(string name)
    {
        this.name = name;
    }

    private string name;

    /// <summary>The column's name, unique in the table; the header row shows it.</summary>
    /// <remarks>
    /// Setting the name of a column of a table with a header row writes it into the header cell and into the formulas that
    /// refer to the column, as renaming it in Excel does. A name another column has gets a number after it.
    /// </remarks>
    public string Name
    {
        get => name;
        set
        {
            if (value == name)
            {
                return;
            }

            if (Table is { } table)
            {
                table.Rename(this, value);
            }
            else
            {
                name = value;
            }
        }
    }

    /// <summary>The table the column is in, once it is in one.</summary>
    internal SheetTable? Table { get; set; }

    /// <summary>Sets the name alone, leaving the header cell and formulas.</summary>
    internal void SetName(string value) => name = value;

    /// <summary>What the totals row shows for the column.</summary>
    /// <remarks>
    /// Where the totals row's cell holds something, saving sets this, <see cref="TotalsRowLabel"/> and
    /// <see cref="TotalsRowFormula"/> to agree with it. Saving writes a custom column's formula into its totals cell when the
    /// cell is empty; after the cell that held it was cleared, the column has no function.
    /// </remarks>
    public TableTotalsFunction TotalsRowFunction { get; set; }

    /// <summary>Text the totals row shows for the column, such as <c>Total</c>, or null.</summary>
    public string? TotalsRowLabel { get; set; }

    /// <summary>The totals row's formula for <see cref="TableTotalsFunction.Custom"/>, without the leading <c>=</c>.</summary>
    public string? TotalsRowFormula
    {
        get => totalsRowFormula;
        set
        {
            TotalsFormulaInCell &= value == totalsRowFormula;
            totalsRowFormula = value;
        }
    }

    private string? totalsRowFormula;

    /// <summary>
    /// Takes the formula with its text rewritten for moved cells or new names: the same formula, so a totals cell that held it
    /// still counts as having held it.
    /// </summary>
    internal void RewriteTotalsRowFormula(string? value) => totalsRowFormula = value;

    /// <summary>Whether the totals cell has held <see cref="TotalsRowFormula"/>, so that an empty cell now was cleared.</summary>
    internal bool TotalsFormulaInCell { get; set; }

    /// <summary>The formula every data cell of the column holds, if the column is calculated; null otherwise.</summary>
    public string? CalculatedFormula { get; set; }

    /// <summary>The file's tableColumn element, for the attributes and children the model does not hold.</summary>
    internal XElement? Source { get; set; }
}

/// <summary>
/// An Excel table: a named range with a header row, optional totals row, filter buttons and a table style. Formulas can
/// refer to it by name, as in <c>SUM(Sales[Amount])</c>.
/// </summary>
public sealed class SheetTable
{
    internal SheetTable(Worksheet sheet, string name, RangeAddress range)
    {
        Worksheet = sheet;
        this.name = name;
        Range = range;
    }

    private string name;

    /// <summary>The sheet the table is on.</summary>
    public Worksheet Worksheet { get; }

    /// <summary>
    /// The table's name, used in formulas: letters, digits, underscores and periods, starting with a letter or underscore,
    /// unique among the workbook's tables, case ignored.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not one Excel allows, or another table has it.</exception>
    public string Name
    {
        get => name;
        set
        {
            if (value == name)
            {
                return;
            }

            Workbook book = Worksheet.Workbook;
            SheetTableCollection.CheckName(book, value, this);
            book.TableRenamed(name, value);
            name = value;
        }
    }

    /// <summary>The cells of the table: header row, data and totals row.</summary>
    public RangeAddress Range { get; set; }

    /// <summary>The columns, one for each column of <see cref="Range"/>; the writer adds or drops columns to match.</summary>
    public IReadOnlyList<SheetTableColumn> Columns => ColumnList;

    /// <summary>The columns, for the readers and the writer to fill.</summary>
    internal List<SheetTableColumn> ColumnList { get; } = [];

    /// <summary>Whether the first row is a header row. Default true.</summary>
    public bool ShowHeaderRow { get; set; } = true;

    /// <summary>Whether the last row is a totals row.</summary>
    public bool ShowTotalsRow { get; set; }

    /// <summary>Whether the header row has filter buttons. Default true.</summary>
    public bool ShowFilterButtons { get; set; } = true;

    /// <summary>
    /// The table's filter, as its file held it; null when the table has none, or has a header row without filter buttons.
    /// <see cref="AutoFilter.Apply"/> hides the table's rows that fail its criteria.
    /// </summary>
    public AutoFilter? AutoFilter =>
        ShowHeaderRow && ShowFilterButtons && Source?.Element.Elements().FirstOrDefault(e => e.Name.LocalName == "autoFilter") is { } element
            ? new AutoFilter(Worksheet, element, this)
            : null;

    /// <summary>The table style, such as <c>TableStyleMedium2</c>, Excel's default; null for none.</summary>
    public string? StyleName { get; set; } = "TableStyleMedium2";

    /// <summary>Whether rows are banded. Default true.</summary>
    public bool ShowRowStripes { get; set; } = true;

    /// <summary>Whether columns are banded.</summary>
    public bool ShowColumnStripes { get; set; }

    /// <summary>Whether the first column is set apart.</summary>
    public bool ShowFirstColumn { get; set; }

    /// <summary>Whether the last column is set apart.</summary>
    public bool ShowLastColumn { get; set; }

    /// <summary>The file's table part and its element, for what the model does not hold; null for a table made in code.</summary>
    internal (string PartName, XElement Element, List<Egap.Documents.Docx.OpcRelationship> Relationships)? Source { get; set; }

    /// <summary>The relationship id the sheet's tableParts used for the table.</summary>
    internal string? RelationshipId { get; set; }

    /// <summary>What the model held when the file was read, to tell whether the part can be written back as it was.</summary>
    internal string? ReadState { get; set; }

    /// <summary>Gives a column a new name, in its header cell and the formulas that refer to it too.</summary>
    internal void Rename(SheetTableColumn column, string value)
    {
        int at = ColumnList.IndexOf(column);
        if (at < 0 || !ShowHeaderRow || at >= Range.ColumnCount || string.IsNullOrEmpty(value))
        {
            column.SetName(value);
            return;
        }

        HashSet<string> others = new(ColumnList.Where(c => c != column).Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        string unique = value;
        for (int n = 2; others.Contains(unique); n++)
        {
            unique = value + n;
        }

        string old = column.Name;
        column.SetName(unique);
        Worksheet[Range.First.Row, Range.First.Column + at].Value = unique;
        Worksheet.Workbook.TableColumnsRenamed(this, new(StringComparer.OrdinalIgnoreCase) { [old] = unique });
    }

    /// <summary>
    /// Makes the columns' totals say what the totals row's cells hold, since Excel reports a file where they differ as
    /// damaged. As in Excel, a number or other value in a column with no function becomes text, its label. An empty cell
    /// leaves its column as it is.
    /// </summary>
    internal void SyncTotals()
    {
        if (!ShowTotalsRow || Range.RowCount < 2)
        {
            return;
        }

        int row = Range.Last.Row;
        int width = Math.Min(Columns.Count, Range.ColumnCount);
        for (int i = 0; i < width; i++)
        {
            SheetTableColumn column = ColumnList[i];
            int at = Range.First.Column + i;
            bool formula = Worksheet.HasFormula(row, at);
            CellValue value = Worksheet.Cells.GetValue(row, at);
            if (formula)
            {
                column.TotalsRowLabel = null;
                SyncTotalsFormula(column, Worksheet[row, at]);
                continue;
            }

            if (value.Kind == CellValueKind.Empty)
            {
                if (column.TotalsRowFunction == TableTotalsFunction.Custom)
                {
                    FillTotalsFormula(column, Worksheet[row, at]);
                }

                continue;
            }

            if (column.TotalsRowFunction == TableTotalsFunction.Custom)
            {
                column.TotalsRowFunction = TableTotalsFunction.None;
                column.TotalsRowFormula = null;
            }

            if (value.Kind == CellValueKind.Text)
            {
                if (column.TotalsRowLabel is { } label && label != value.Text)
                {
                    column.TotalsRowLabel = value.Text.Length > 0 ? value.Text : null;
                }
            }
            else if (column.TotalsRowFunction == TableTotalsFunction.None)
            {
                Cell cell = Worksheet[row, at];
                column.TotalsRowLabel = cell.Text;
                cell.Value = column.TotalsRowLabel;
            }
            else
            {
                column.TotalsRowLabel = null;
            }
        }
    }

    /// <summary>
    /// A custom column's empty totals cell takes the column's formula, as Excel does not open a table whose cell lacks it. A
    /// cell that held the formula and was cleared, or a formula that cannot be read, leaves the column with no function.
    /// </summary>
    private void FillTotalsFormula(SheetTableColumn column, Cell cell)
    {
        string text = column.TotalsRowFormula is { } formula ? ConditionalFormatRule.Stored(formula) : "";
        if (!column.TotalsFormulaInCell && text.Length is > 0 and <= 8192 && FormulaParser.TryParse(text, r1c1: false, cell.Address) is not null)
        {
            cell.Formula = text;
            SyncTotalsFormula(column, cell);
        }
        else
        {
            column.TotalsRowFunction = TableTotalsFunction.None;
            column.TotalsRowFormula = null;
        }
    }

    /// <summary>A built-in function stands for its SUBTOTAL over the column's data; any other formula is a custom one.</summary>
    private void SyncTotalsFormula(SheetTableColumn column, Cell cell)
    {
        string formula = cell.Formula!;
        TableTotalsFunction function = column.TotalsRowFunction == TableTotalsFunction.Custom
            ? TableTotalsFunction.Custom
            : BuiltInTotal(formula, cell.Address, column.Name);
        column.TotalsRowFunction = function;
        column.TotalsRowFormula = function == TableTotalsFunction.Custom ? formula : null;
        column.TotalsFormulaInCell = function == TableTotalsFunction.Custom;
    }

    private TableTotalsFunction BuiltInTotal(string formula, CellAddress cell, string column)
    {
        if (FormulaParser.TryParse(formula, r1c1: false, cell)?.Root is not FunctionNode { Arguments: [{ Node: NumberNode code }, { Node: var over }] } call
            || !call.Name.Equals("SUBTOTAL", StringComparison.OrdinalIgnoreCase) || !IsData(over, column, cell))
        {
            return TableTotalsFunction.Custom;
        }

        return code.Value switch
        {
            101 => TableTotalsFunction.Average,
            102 => TableTotalsFunction.CountNumbers,
            103 => TableTotalsFunction.Count,
            104 => TableTotalsFunction.Max,
            105 => TableTotalsFunction.Min,
            107 => TableTotalsFunction.StandardDeviation,
            109 => TableTotalsFunction.Sum,
            110 => TableTotalsFunction.Variance,
            _ => TableTotalsFunction.Custom,
        };
    }

    /// <summary>Whether a reference covers exactly the data of the column the totals cell is in.</summary>
    private bool IsData(FormulaNode node, string column, CellAddress cell)
    {
        if (node is StructuredNode structured)
        {
            return (structured.Table is null || structured.Table.Equals(Name, StringComparison.OrdinalIgnoreCase))
                && structured.Items == TableItems.None
                && column.Equals(structured.FirstColumn, StringComparison.OrdinalIgnoreCase)
                && (structured.LastColumn is null || column.Equals(structured.LastColumn, StringComparison.OrdinalIgnoreCase));
        }

        return node is ReferenceNode { Prefix: null, Area: { Kind: AreaKind.Range or AreaKind.Cell } area }
            && area.FirstColumn == cell.Column && area.LastColumn == cell.Column
            && area.FirstRow == Range.First.Row + (ShowHeaderRow ? 1 : 0) && area.LastRow == cell.Row - 1;
    }

    /// <summary>The columns' names made unique and as many as the range is wide, taking header cells' text where there is some and writing the names into the others.</summary>
    internal void SyncColumns()
    {
        int width = Range.ColumnCount;
        int had = Math.Min(Columns.Count, width);
        while (Columns.Count > width)
        {
            ColumnList.RemoveAt(ColumnList.Count - 1);
        }

        while (Columns.Count < width)
        {
            ColumnList.Add(new SheetTableColumn("Column" + (Columns.Count + 1)));
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> renamed = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < width; i++)
        {
            SheetTableColumn column = Columns[i];
            string old = column.Name;
            string given = old;
            if (ShowHeaderRow)
            {
                // Whatever the header cell holds names the column, as Excel makes text of a number or date typed there.
                Cell header = Worksheet[Range.First.Row, Range.First.Column + i];
                CellValue held = header.Value;
                string shown = held.Kind == CellValueKind.Text ? held.Text : held.Kind == CellValueKind.Empty ? "" : header.Text;
                if (shown.Length > 0)
                {
                    given = shown;
                }
            }

            string unique = given.Length == 0 ? "Column" + (i + 1) : given;
            for (int n = 2; !seen.Add(unique); n++)
            {
                unique = given + n;
            }

            column.SetName(unique);
            column.Table = this;
            // A column made just now has had no formulas naming it.
            if (i < had && unique != old && old.Length > 0)
            {
                renamed.TryAdd(old, unique);
            }

            if (ShowHeaderRow && Worksheet.Cells.GetValue(Range.First.Row, Range.First.Column + i) is var value && (value.Kind != CellValueKind.Text || value.Text != unique))
            {
                // Excel repairs a file whose header cells do not show the column names.
                Worksheet[Range.First.Row, Range.First.Column + i].Value = unique;
            }
        }

        // A name another column has now still means a column, so only names that are gone are written over.
        foreach (string old in renamed.Keys.Where(k => Columns.Any(c => c.Name.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            renamed.Remove(old);
        }

        if (renamed.Count > 0)
        {
            Worksheet.Workbook.TableColumnsRenamed(this, renamed);
        }
    }
}

/// <summary>A sheet's tables.</summary>
public sealed class SheetTableCollection : IReadOnlyList<SheetTable>
{
    private readonly List<SheetTable> tables = [];
    private readonly Worksheet sheet;

    internal SheetTableCollection(Worksheet sheet)
    {
        this.sheet = sheet;
    }

    /// <summary>How many tables the sheet has.</summary>
    public int Count => tables.Count;

    /// <summary>The table at a position.</summary>
    public SheetTable this[int index] => tables[index];

    /// <summary>The table of a name, case ignored.</summary>
    /// <exception cref="KeyNotFoundException">The sheet has no table of that name.</exception>
    public SheetTable this[string name] =>
        tables.Find(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new KeyNotFoundException($"The sheet has no table named {name}.");

    /// <summary>
    /// Makes a table of a range. With a header row, header cells that are empty get the names <c>Column1</c>,
    /// <c>Column2</c> and so on, and the others name their columns.
    /// </summary>
    /// <param name="range">The cells, header row included; at least two rows with a header row.</param>
    /// <param name="name">The table's name, or null for the next free <c>TableN</c>.</param>
    /// <param name="hasHeaderRow">Whether the first row holds the column names.</param>
    /// <exception cref="ArgumentException">The name is not one Excel allows or is taken, the range is too small, or it overlaps another table.</exception>
    public SheetTable Add(RangeAddress range, string? name = null, bool hasHeaderRow = true)
    {
        if (hasHeaderRow && range.RowCount < 2)
        {
            throw new ArgumentException("A table with a header row has at least two rows.", nameof(range));
        }

        foreach (Worksheet other in sheet.Workbook.Worksheets)
        {
            foreach (SheetTable table in other.Tables)
            {
                if (other == sheet && table.Range.Intersects(range))
                {
                    throw new ArgumentException($"{range} overlaps the table {table.Name}.", nameof(range));
                }
            }
        }

        name ??= NextName(sheet.Workbook);
        CheckName(sheet.Workbook, name, null);
        SheetTable added = new(sheet, name, range) { ShowHeaderRow = hasHeaderRow };
        if (hasHeaderRow)
        {
            for (int i = 0; i < range.ColumnCount; i++)
            {
                Cell header = sheet[range.First.Row, range.First.Column + i];
                if (header.Value.Kind == CellValueKind.Empty)
                {
                    header.Value = "Column" + (i + 1);
                }
                else if (header.Value.Kind != CellValueKind.Text)
                {
                    header.Value = header.Text;
                }
            }
        }

        added.SyncColumns();
        tables.Add(added);
        return added;
    }

    /// <summary>Makes a table of a range given in A1 form.</summary>
    /// <exception cref="FormatException">The range is not an A1 reference.</exception>
    /// <exception cref="ArgumentException">The name is not one Excel allows or is taken, the range is too small, or it overlaps another table.</exception>
    public SheetTable Add(string range, string? name = null, bool hasHeaderRow = true) => Add(RangeAddress.Parse(range), name, hasHeaderRow);

    /// <summary>The table that holds a cell, or null.</summary>
    public SheetTable? Find(CellAddress cell) => tables.Find(t => t.Range.Contains(cell));

    /// <summary>Removes a table; its cells keep their values and styles.</summary>
    /// <returns>Whether the table was on the sheet.</returns>
    public bool Remove(SheetTable table) => tables.Remove(table);

    /// <inheritdoc/>
    public IEnumerator<SheetTable> GetEnumerator() => tables.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal void AddRead(SheetTable table)
    {
        foreach (SheetTableColumn column in table.ColumnList)
        {
            column.Table = table;
        }

        tables.Add(table);
    }

    internal static void CheckName(Workbook book, string name, SheetTable? renamed)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        bool valid = name.Length <= 255 && FormulaParser.IsNameStart(name[0])
            && name.All(c => c is not ('?' or '$') && FormulaParser.IsWordChar(c))
            && !CellAddress.TryParse(name, out _) && !name.Equals("R", StringComparison.OrdinalIgnoreCase) && !name.Equals("C", StringComparison.OrdinalIgnoreCase);
        if (!valid)
        {
            throw new ArgumentException($"'{name}' is not a table name Excel allows: letters, digits, underscores and periods, starting with a letter or underscore, and not a cell reference.", nameof(name));
        }

        foreach (Worksheet sheet in book.Worksheets)
        {
            foreach (SheetTable table in sheet.Tables)
            {
                if (table != renamed && table.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException($"The workbook has a table named {table.Name} already.", nameof(name));
                }
            }
        }

        foreach (DefinedName defined in book.Names)
        {
            if (defined.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"The workbook has a defined name {defined.Name} already.", nameof(name));
            }
        }
    }

    private static string NextName(Workbook book)
    {
        HashSet<string> taken = new(book.Worksheets.SelectMany(s => s.Tables).Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++)
        {
            string name = "Table" + i;
            if (!taken.Contains(name))
            {
                return name;
            }
        }
    }
}
