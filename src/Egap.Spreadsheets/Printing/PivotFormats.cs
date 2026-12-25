using System.Xml.Linq;

using Egap.Spreadsheets.Pivots;
using Egap.Spreadsheets.Xlsx;

namespace Egap.Spreadsheets.Printing;

/// <summary>
/// The formats the pivot tables of a sheet put on their cells from their styles, as Excel draws them: the header rows, the
/// row labels, subheadings, subtotals, stripes, grand totals and filters, each part as the table's style formats it. A cell's
/// own fill, font colour and borders win over the style's; the style's bold adds to the cell's.
/// </summary>
internal sealed class PivotFormats
{
    // Each table's formats are kept as ranges and worked out for a cell when it is asked for: a table's location may be far
    // larger than what is printed of it.
    private readonly List<Table> tables = [];

    /// <summary>
    /// The pixels Excel keeps left of an outer item's text for its expand and collapse button; in a column with buttons it
    /// steps each level of indent by as much.
    /// </summary>
    public const int ExpandButton = 13;

    private PivotFormats()
    {
    }

    private static readonly IReadOnlyDictionary<PivotStyleElement, PivotStyleFormat> NoStyle = new Dictionary<PivotStyleElement, PivotStyleFormat>();

    /// <summary>The formats and buttons of a sheet's pivot tables; null when it has none.</summary>
    public static PivotFormats? For(Worksheet sheet)
    {
        PivotFormats? formats = null;
        foreach (PivotTable table in sheet.Workbook.Pivots.Tables(sheet))
        {
            // A table that names a field it does not have prints as plain cells.
            if (!table.Definition.NamesOnlyItsFields)
            {
                continue;
            }

            XElement root = table.Definition.Root;
            // A table with no style, or a style of the workbook's own, still has Excel's buttons and label indents.
            XElement info = root.Element(table.Definition.Ns + "pivotTableStyleInfo") ?? new XElement(table.Definition.Ns + "pivotTableStyleInfo");
            IReadOnlyDictionary<PivotStyleElement, PivotStyleFormat> style = (string?)info.Attribute("name") is { } name && PivotStyles.Get(name) is { } named ? named : NoStyle;
            formats ??= new PivotFormats();
            formats.tables.Add(new Table(table.Definition, info, style));
        }

        return formats;
    }

    /// <summary>
    /// The pixels left of a row label's text with an indent of <paramref name="indent"/>: past the expand and collapse
    /// buttons of its column and a button's width for each level of indent; null for a cell Excel indents as any other.
    /// </summary>
    public int? LabelIndent(int row, int column, int indent)
    {
        foreach (Table table in tables)
        {
            if (table.IsButtonLabel(row, column))
            {
                return ExpandButton * (indent + 1);
            }
        }

        return null;
    }

    /// <summary>The pixels left of a column item's text that its expand and collapse button takes; 0 for a cell without one.</summary>
    public int Button(int row, int column)
    {
        foreach (Table table in tables)
        {
            if (table.HasButton(row, column))
            {
                return ExpandButton;
            }
        }

        return 0;
    }

    /// <summary>A cell's style with its pivot table's formats under its own.</summary>
    public CellStyle Style(int row, int column, CellStyle style)
    {
        Format format = default;
        bool formatted = false;
        foreach (Table table in tables)
        {
            formatted |= table.Apply(row, column, ref format);
        }

        if (!formatted)
        {
            return style;
        }

        CellFont font = style.Font;
        if (format.Bold && !font.Bold)
        {
            font = font with { Bold = true };
        }

        if (format.FontColor is { } color && font.Color == CellFont.Default.Color)
        {
            font = font with { Color = color };
        }

        CellFill fill = format.Fill is { } background && style.Fill.Pattern == CellFillPattern.None ? CellFill.Solid(background) : style.Fill;
        CellBorders borders = style.Borders;
        if (format.HasBorders)
        {
            borders = borders with
            {
                Left = borders.Left.Style == CellBorderStyle.None && format.Left is { } left ? left : borders.Left,
                Right = borders.Right.Style == CellBorderStyle.None && format.Right is { } right ? right : borders.Right,
                Top = borders.Top.Style == CellBorderStyle.None && format.Top is { } top ? top : borders.Top,
                Bottom = borders.Bottom.Style == CellBorderStyle.None && format.Bottom is { } bottom ? bottom : borders.Bottom,
            };
        }

        return style with { Font = font, Fill = fill, Borders = borders };
    }

    /// <summary>One pivot table's formats and buttons.</summary>
    private sealed class Table
    {
        private readonly IReadOnlyDictionary<PivotStyleElement, PivotStyleFormat> style;
        private readonly int top, left, bottom, right, firstRow, dataTop, dataLeft, firstHeaderRow;
        private readonly List<(string Type, int Repeated, int Level)> rowItems, columnItems;
        private readonly List<int> columnFields;
        private readonly int lastColumnField;

        /// <summary>The row label columns with expand and collapse buttons.</summary>
        private readonly HashSet<int> buttonColumns = [];

        /// <summary>The ranges the style formats, in the order of their elements: a later one goes over an earlier one.</summary>
        private readonly (PivotStyleElement Element, RangeAddress Area)[] parts;

        // Where to look for a cell's parts: those of one row, of one column, the tabular form's outer items by level and in row
        // order, and the few that cover more.
        private readonly Dictionary<int, List<int>> byRow = [];
        private readonly Dictionary<int, List<int>> byColumn = [];
        private readonly List<int>[] outerItems = [[], [], []];
        private readonly List<int> wide = [];

        public Table(PivotDefinition definition, XElement info, IReadOnlyDictionary<PivotStyleElement, PivotStyleFormat> style)
        {
            this.style = style;
            bool Flag(string name) => XlsxNames.Bool((string?)info.Attribute(name), false);
            bool rowHeaders = Flag("showRowHeaders"), columnHeaders = Flag("showColHeaders");
            bool rowStripes = Flag("showRowStripes"), columnStripes = Flag("showColStripes"), lastColumn = Flag("showLastColumn");

            XNamespace ns = definition.Ns;
            RangeAddress table = definition.Range;
            XElement? location = definition.Location;

            // The location's offsets and the items' numbers are kept within the table.
            int Offset(string name, int size) => Math.Clamp(XlsxNames.Int((string?)location?.Attribute(name), 1), 0, size);
            firstHeaderRow = Offset("firstHeaderRow", table.RowCount);
            int firstDataRow = Offset("firstDataRow", table.RowCount);
            int firstDataColumn = Offset("firstDataCol", table.ColumnCount);
            top = table.First.Row;
            left = table.First.Column;
            bottom = table.Last.Row;
            right = table.Last.Column;
            dataTop = top + firstDataRow;
            dataLeft = left + firstDataColumn;
            List<int> fields = definition.RowFields;
            columnFields = definition.ColumnFields;
            int rowFields = fields.Count;
            rowItems = Items(definition.Root.Element(ns + "rowItems"), ns, bottom - dataTop + 1, rowFields);
            columnItems = Items(definition.Root.Element(ns + "colItems"), ns, right - dataLeft + 1, columnFields.Count);

            List<(PivotStyleElement Element, RangeAddress Area, int Outer)> added = [];
            void Part(PivotStyleElement element, int r1, int c1, int r2, int c2, int outer = -1)
            {
                if (r1 <= r2 && c1 <= c2 && style.ContainsKey(element))
                {
                    added.Add((element, new RangeAddress(r1, c1, r2, c2), outer));
                }
            }

            Part(PivotStyleElement.WholeTable, top, left, bottom, right);

            int pages = definition.PageFields.Count;
            firstRow = Math.Max(0, top - 1 - pages);
            for (int p = 0; p < pages; p++)
            {
                int row = top - 1 - pages + p;
                if (row >= 0)
                {
                    Part(PivotStyleElement.PageFieldLabels, row, left, row, left);
                    if (left + 1 < CellAddress.MaxColumns)
                    {
                        Part(PivotStyleElement.PageFieldValues, row, left + 1, row, left + 1);
                    }
                }
            }

            if (columnHeaders)
            {
                Part(PivotStyleElement.HeaderRow, top, left, dataTop - 1, right);
                Part(PivotStyleElement.FirstHeaderCell, top, left, top, left);
                for (int level = 0; top + firstHeaderRow + level < dataTop - 1 && level < 3; level++)
                {
                    int row = top + firstHeaderRow + level;
                    Part(PivotStyleElement.FirstColumnSubheading + level, row, dataLeft, row, right);
                }
            }

            if (rowHeaders)
            {
                Part(PivotStyleElement.FirstColumn, dataTop, left, bottom, dataLeft - 1);
            }

            // In tabular form an outer field's item heads the rows of its inner items in its own column.
            bool tabular = fields.Count > 1 && fields.All(f => f == PivotDefinition.DataField || !(definition.Fields[f].Compact || definition.Fields[f].Outline));
            for (int k = 0; k < rowItems.Count; k++)
            {
                int row = dataTop + k;
                (string type, int repeated, int level) = rowItems[k];
                if (tabular && rowHeaders && type == "data")
                {
                    for (int l = repeated; l <= level && l < fields.Count - 1 && l < 3; l++)
                    {
                        int end = k + 1;
                        while (end < rowItems.Count && rowItems[end].Type == "data" && rowItems[end].Repeated > l)
                        {
                            end++;
                        }

                        if (left + l <= right)
                            {
                                Part(PivotStyleElement.FirstRowSubheading + l, row, left + l, dataTop + end - 1, left + l, l);
                            }
                    }
                }

                switch (type)
                {
                    case "grand":
                        Part(PivotStyleElement.TotalRow, row, left, row, right);
                        break;
                    case "blank":
                        Part(PivotStyleElement.BlankRow, row, left, row, right);
                        break;
                    case "data":
                        if (rowStripes)
                        {
                            Part(k % 2 == 0 ? PivotStyleElement.FirstRowStripe : PivotStyleElement.SecondRowStripe, row, left, row, right);
                        }

                        // A line that ends at an outer field heads the items of the fields inside it.
                        if (!tabular && rowHeaders && level < rowFields - 1 && level >= 0)
                        {
                            Part(PivotStyleElement.FirstRowSubheading + Math.Min(level, 2), row, left, row, right);
                        }

                        break;
                    default:
                        Part(PivotStyleElement.FirstSubtotalRow + Math.Clamp(level, 0, 2), row, left, row, right);
                        break;
                }
            }

            for (int k = 0; k < columnItems.Count; k++)
            {
                int column = dataLeft + k;
                (string type, _, int level) = columnItems[k];
                switch (type)
                {
                    case "grand":
                        if (lastColumn)
                        {
                            Part(PivotStyleElement.LastColumn, top + firstHeaderRow, column, bottom, column);
                        }

                        break;
                    case "data":
                    case "blank":
                        if (columnStripes)
                        {
                            Part(k % 2 == 0 ? PivotStyleElement.FirstColumnStripe : PivotStyleElement.SecondColumnStripe, dataTop, column, bottom, column);
                        }

                        break;
                    default:
                        Part(PivotStyleElement.FirstSubtotalColumn + Math.Clamp(level, 0, 2), top + firstHeaderRow, column, bottom, column);
                        break;
                }
            }

            // Outer items, row and column, show a button to expand and collapse them; inner fields' columns as the layout puts them.
            int[] labelColumn = new int[fields.Count];
            for (int l = 1; l < fields.Count; l++)
            {
                int previous = fields[l - 1];
                bool shared = previous == PivotDefinition.DataField
                    ? definition.OutlineData && definition.CompactData
                    : definition.Fields[previous].Outline && definition.Fields[previous].Compact;
                labelColumn[l] = labelColumn[l - 1] + (shared ? 0 : 1);
            }

            // A row label column with any button draws all its items, outer and inner, right of the buttons; not the totals.
            int lastRowField = fields.FindLastIndex(f => f != PivotDefinition.DataField);
            foreach ((string type, int repeated, int level) in rowItems)
            {
                for (int l = repeated; type == "data" && l <= level && l < lastRowField; l++)
                {
                    if (fields[l] != PivotDefinition.DataField)
                    {
                        buttonColumns.Add(left + labelColumn[l]);
                    }
                }
            }

            lastColumnField = columnFields.FindLastIndex(f => f != PivotDefinition.DataField);

            // The parts go on in the order of their elements; OrderBy keeps the order of those of one element.
            (PivotStyleElement Element, RangeAddress Area, int Outer)[] ordered = [.. added.OrderBy(p => p.Element)];
            parts = new (PivotStyleElement, RangeAddress)[ordered.Length];
            for (int i = 0; i < ordered.Length; i++)
            {
                (PivotStyleElement element, RangeAddress area, int outer) = ordered[i];
                parts[i] = (element, area);
                if (outer >= 0)
                {
                    outerItems[outer].Add(i);
                }
                else if (area.RowCount == 1)
                {
                    Index(byRow, area.First.Row, i);
                }
                else if (area.ColumnCount == 1)
                {
                    Index(byColumn, area.First.Column, i);
                }
                else
                {
                    wide.Add(i);
                }
            }

            static void Index(Dictionary<int, List<int>> index, int key, int part)
            {
                if (!index.TryGetValue(key, out List<int>? list))
                {
                    index[key] = list = [];
                }

                list.Add(part);
            }
        }

        /// <summary>Whether a cell is a row label in a column with expand and collapse buttons.</summary>
        public bool IsButtonLabel(int row, int column)
        {
            int k = row - dataTop;
            return (uint)k < (uint)rowItems.Count && rowItems[k].Type == "data" && buttonColumns.Contains(column);
        }

        /// <summary>Whether a cell is an outer column item's, whose text Excel draws right of its button.</summary>
        public bool HasButton(int row, int column)
        {
            int k = column - dataLeft, l = row - top - firstHeaderRow;
            if ((uint)k >= (uint)columnItems.Count || row > bottom)
            {
                return false;
            }

            (string type, int repeated, int level) = columnItems[k];
            return type == "data" && l >= repeated && l <= level && l < lastColumnField && columnFields[l] != PivotDefinition.DataField;
        }

        /// <summary>Puts the table's formats for a cell on <paramref name="format"/>; false when it has none there.</summary>
        public bool Apply(int row, int column, ref Format format)
        {
            if (row < firstRow || row > bottom || column < left || column > right + 1)
            {
                return false;
            }

            // A cell is in few parts: the whole table, the header and first column, its row's, its column's and its outer items'.
            Span<int> found = stackalloc int[32];
            int count = 0;
            CellAddress cell = new(row, column);
            if (byRow.TryGetValue(row, out List<int>? rowParts))
            {
                Find(rowParts, cell, found, ref count);
            }

            if (byColumn.TryGetValue(column, out List<int>? columnParts))
            {
                Find(columnParts, cell, found, ref count);
            }

            Find(wide, cell, found, ref count);
            foreach (List<int> level in outerItems)
            {
                // A level's ranges do not overlap: the one that may hold the row is the last to start at or above it.
                int low = 0, high = level.Count - 1;
                while (low <= high)
                {
                    int middle = (low + high) >>> 1;
                    if (parts[level[middle]].Area.First.Row <= row)
                    {
                        low = middle + 1;
                    }
                    else
                    {
                        high = middle - 1;
                    }
                }

                if (high >= 0 && count < found.Length && parts[level[high]].Area.Contains(cell))
                {
                    found[count++] = level[high];
                }
            }

            found = found[..count];
            found.Sort();
            foreach (int part in found)
            {
                (PivotStyleElement element, RangeAddress area) = parts[part];
                format.Put(style[element], row == area.First.Row, row == area.Last.Row, column == area.First.Column, column == area.Last.Column);
            }

            return count > 0;
        }

        private void Find(List<int> candidates, CellAddress cell, Span<int> found, ref int count)
        {
            foreach (int part in candidates)
            {
                if (count < found.Length && parts[part].Area.Contains(cell))
                {
                    found[count++] = part;
                }
            }
        }
    }

    /// <summary>The kind of each line of rowItems or colItems, the fields it repeats from the line before, and the level of the field it ends at.</summary>
    private static List<(string Type, int Repeated, int Level)> Items(XElement? items, XNamespace ns, int lines, int fields)
    {
        List<(string, int, int)> list = [];
        if (items is null)
        {
            return list;
        }

        foreach (XElement i in items.Elements(ns + "i").Take(Math.Max(lines, 0)))
        {
            int repeated = Math.Clamp(XlsxNames.Int((string?)i.Attribute("r"), 0), 0, fields);
            int count = i.Elements(ns + "x").Count();
            list.Add(((string?)i.Attribute("t") ?? "data", repeated, repeated + Math.Max(count, 1) - 1));
        }

        return list;
    }

    /// <summary>What the style's parts have put on one cell so far.</summary>
    private struct Format
    {
        public bool Bold;
        public CellColor? FontColor;
        public CellColor? Fill;
        public CellBorder? Left;
        public CellBorder? Right;
        public CellBorder? Top;
        public CellBorder? Bottom;

        public readonly bool HasBorders => Left is not null || Right is not null || Top is not null || Bottom is not null;

        public void Put(PivotStyleFormat format, bool first, bool last, bool start, bool end)
        {
            Bold |= format.Bold;
            FontColor = format.FontColor ?? FontColor;
            Fill = format.Fill ?? Fill;
            Top = (first ? format.Top : format.Horizontal) ?? Top;
            Bottom = (last ? format.Bottom : format.Horizontal) ?? Bottom;
            Left = (start ? format.Left : format.Vertical) ?? Left;
            Right = (end ? format.Right : format.Vertical) ?? Right;
        }
    }
}
