using System.Text.RegularExpressions;
using System.Xml.Linq;

using Egap.Spreadsheets.Storage;

namespace Egap.Spreadsheets.Ods;

/// <summary>
/// What-if tables: OpenFormula's MULTIPLE.OPERATIONS in each cell of a table (ODF 1.3 Part 4, 6.15.48), which Excel keeps as
/// one data table over the cells, its input cells named on the first (ECMA-376 Part 1, 18.3.1.40).
/// </summary>
internal static partial class OdsDataTables
{
    /// <summary>A MULTIPLE.OPERATIONS cell: the formula's cell, then each input cell with the cell its values come from.</summary>
    internal sealed record Operation(string Formula, string Input1, string From1, string? Input2, string? From2, CellValue Result)
    {
        public string Key => Strip(Input1) + "," + (Input2 is null ? "" : Strip(Input2));
    }

    /// <summary>The cell's operation, or null when the formula is not MULTIPLE.OPERATIONS of plain cell references.</summary>
    public static Operation? Parse(string excel, CellValue result)
    {
        if (!excel.StartsWith("MULTIPLE.OPERATIONS(", StringComparison.OrdinalIgnoreCase) || !excel.EndsWith(')'))
        {
            return null;
        }

        string[] parts = excel["MULTIPLE.OPERATIONS(".Length..^1].Split(',');
        if (parts.Length is not (3 or 5) || !parts.All(p => CellReference().IsMatch(p)))
        {
            return null;
        }

        return parts.Length == 3
            ? new Operation(parts[0], parts[1], parts[2], null, null, result)
            : new Operation(parts[0], parts[1], parts[2], parts[3], parts[4], result);
    }

    /// <summary>
    /// Stores the operations of a sheet: each rectangle of cells whose formula and values are where Excel's data table looks
    /// for them, in the row above and the column left of the rectangle, as a data table on its first cell, the other cells
    /// keeping their values. Cells that make no data table keep MULTIPLE.OPERATIONS as their formula.
    /// </summary>
    public static void Place(Worksheet sheet, Dictionary<(int Row, int Column), Operation> operations)
    {
        HashSet<(int, int)> done = [];
        foreach (((int row, int column), Operation first) in operations.OrderBy(o => o.Key.Row).ThenBy(o => o.Key.Column))
        {
            if (done.Contains((row, column)))
            {
                continue;
            }

            int top = row - 1, left = column - 1;
            Shape shape = ShapeOf(first, row, column, top, left);
            if (shape == Shape.None)
            {
                done.Add((row, column));
                sheet.SetRead(row, column, new CellRecord { Style = sheet.GetStyleIndex(row, column) }, new FormulaEntry(MultipleOperations(first), first.Result));
                continue;
            }

            bool Fits(int r, int c) => !done.Contains((r, c)) && operations.TryGetValue((r, c), out Operation? operation)
                && operation.Key == first.Key && ShapeOf(operation, r, c, top, left) == shape;

            int lastColumn = column;
            while (Fits(row, lastColumn + 1))
            {
                lastColumn++;
            }

            int lastRow = row;
            while (Enumerable.Range(column, lastColumn - column + 1).All(c => Fits(lastRow + 1, c)))
            {
                lastRow++;
            }

            for (int r = row; r <= lastRow; r++)
            {
                for (int c = column; c <= lastColumn; c++)
                {
                    done.Add((r, c));
                }
            }

            sheet.SetRead(row, column, new CellRecord { Style = sheet.GetStyleIndex(row, column) },
                new FormulaEntry("", first.Result) { Attributes = Attributes(first, shape, new RangeAddress(row, column, lastRow, lastColumn)) });
        }
    }

    /// <summary>How a data table's cell reads: one input down a column or along a row, or two, whichever is the row's.</summary>
    private enum Shape
    {
        None,
        Down,
        Across,
        RowInputFirst,
        ColumnInputFirst,
    }

    /// <summary>
    /// The table a cell of one with its corner above <paramref name="top"/> and left of <paramref name="left"/> fits: Excel
    /// takes a table's formulas and input values from that row and column alone.
    /// </summary>
    private static Shape ShapeOf(Operation operation, int row, int column, int top, int left)
    {
        if (top < 0 || left < 0)
        {
            return Shape.None;
        }

        static bool At(string reference, int r, int c) => CellAddress.TryParse(Strip(reference), out CellAddress cell) && cell.Row == r && cell.Column == c;

        if (operation.Input2 is null)
        {
            return At(operation.Formula, top, column) && At(operation.From1, row, left) ? Shape.Down
                : At(operation.Formula, row, left) && At(operation.From1, top, column) ? Shape.Across
                : Shape.None;
        }

        return !At(operation.Formula, top, left) ? Shape.None
            : At(operation.From1, top, column) && At(operation.From2!, row, left) ? Shape.RowInputFirst
            : At(operation.From1, row, left) && At(operation.From2!, top, column) ? Shape.ColumnInputFirst
            : Shape.None;
    }

    /// <summary>
    /// Excel's attributes for the table: a table of one input takes its values down a column or along a row; a table of two
    /// takes the row input's values along its top row and the column input's down its left column.
    /// </summary>
    private static XAttribute[] Attributes(Operation first, Shape shape, RangeAddress range)
    {
        XAttribute type = new("t", "dataTable");
        XAttribute reference = new("ref", range.ToString());
        if (first.Input2 is null)
        {
            return [type, reference, new XAttribute("dt2D", "0"), new XAttribute("dtr", shape == Shape.Across ? "1" : "0"), new XAttribute("r1", Strip(first.Input1))];
        }

        (string row, string column) = shape == Shape.RowInputFirst ? (first.Input1, first.Input2) : (first.Input2, first.Input1);
        return [type, reference, new XAttribute("dt2D", "1"), new XAttribute("dtr", "0"), new XAttribute("r1", Strip(row)), new XAttribute("r2", Strip(column))];
    }

    private static string Strip(string reference) => reference.Replace("$", "", StringComparison.Ordinal);

    private static string MultipleOperations(Operation o) =>
        "MULTIPLE.OPERATIONS(" + string.Join(",", new[] { o.Formula, o.Input1, o.From1, o.Input2, o.From2 }.OfType<string>()) + ")";

    [GeneratedRegex(@"^\$?[A-Z]{1,3}\$?[0-9]{1,7}$")]
    private static partial Regex CellReference();
}
