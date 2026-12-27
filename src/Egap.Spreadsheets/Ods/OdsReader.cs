using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Odf;
using Egap.Spreadsheets.Formulas;
using Egap.Spreadsheets.Storage;
using Egap.Spreadsheets.Xlsx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Spreadsheets.Ods;

/// <summary>
/// Reads an OpenDocument spreadsheet (ODS, OTS or flat FODS; ODF 1.3 Part 3, chapter 9) into a <see cref="Workbook"/>: its
/// tables as worksheets, cells with their values, formulas translated from OpenFormula, styles and number formats, merged
/// and array ranges, column widths and row heights, hidden and grouped rows and columns, and named ranges and expressions.
/// </summary>
internal static class OdsReader
{
    /// <summary>A run of empty rows or cells longer than this is the filler ODF writers put to the sheet's end, and is skipped.</summary>
    private const int FillerRun = 1024;

    /// <summary>The most cells a file may make, against a small file whose repeated runs fill the whole sheet.</summary>
    private const long MaxRepeatedCells = 1L << 26;

    /// <summary>
    /// The most row records, and the most formulas, a file may make by repeating a row or a cell: each takes an object of its
    /// own, far more memory than a repeated value.
    /// </summary>
    private const long MaxRepeats = 1L << 23;

    /// <summary>The longest sheet name Excel allows, and the characters it forbids in one.</summary>
    private const int MaxSheetName = 31;

    private static readonly System.Buffers.SearchValues<char> ForbiddenInSheetNames = System.Buffers.SearchValues.Create(":\\/?*[]");

    private static readonly XNamespace CalcExtNs = "urn:org:documentfoundation:names:experimental:calc:xmlns:calcext:1.0";

    private static readonly System.Buffers.SearchValues<char> FoldedSpace = System.Buffers.SearchValues.Create("\t\r\n");

    public static void Read(Workbook book, byte[] bytes, DocumentLimits limits, string? password = null, long maxRepeats = MaxRepeats)
    {
        OdfPackage package = OdfPackage.Read(bytes, limits, password, spreadsheet: true);
        XElement spreadsheet = package.Content.Element(OfficeNs + "body")?.Element(OfficeNs + "spreadsheet")
            ?? throw new DocumentException("The OpenDocument spreadsheet has no office:spreadsheet body.");
        book.Format = package.IsFlat ? WorkbookFormat.Fods : package.MediaType == SpreadsheetTemplateMediaType ? WorkbookFormat.Ots : WorkbookFormat.Ods;

        // The workbook has Excel's two date systems: a file of another null date keeps its dates, counted in the 1900 one.
        if (spreadsheet.Element(TableNs + "calculation-settings")?.Element(TableNs + "null-date")?.Attr(TableNs, "date-value") is { } nullText
            && DateTime.TryParse(nullText, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
        {
            book.Date1904 = parsed.Date == new DateTime(1904, 1, 1);
        }

        DateTime epoch = book.Date1904 ? new DateTime(1904, 1, 1) : new DateTime(1899, 12, 30);

        OdsStyles styles = new(book, package.Styles, package.IsFlat ? null : package.Content);
        // A copy of another file's sheet that office suites keep for the formulas that refer to it, named for the file and
        // sheet, is not a sheet of this workbook: its values become the linked book's, which Excel numbers in formulas.
        List<XElement> tables = [];
        List<(string File, string Sheet, XElement Table)> copies = [];
        foreach (XElement table in spreadsheet.Elements(TableNs + "table"))
        {
            if (table.Element(TableNs + "table-source") is not null && CopyOf(table.Attr(TableNs, "name")) is (string file, string sheet))
            {
                copies.Add((file, sheet, table));
            }
            else
            {
                tables.Add(table);
            }
        }

        HashSet<string> sheetNames = new(tables.Select(t => t.Attr(TableNs, "name")).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> files = [];
        int Linked(string file, string sheet)
        {
            if (!files.TryGetValue(file, out int number))
            {
                book.ExternalBooks.Add(new ExternalBook(book, file));
                number = files[file] = book.ExternalBooks.Count;
            }

            if (sheet.Length > 0)
            {
                book.ExternalBooks[number - 1].MakeSheet(book, sheet);
            }

            return number;
        }

        // Every sheet's name is settled first, so that the formulas of any table can follow a sheet that takes another one.
        List<string> finalNames = SheetNamesFor(tables, out Dictionary<string, string>? renamed);
        Context context = new(book, styles, epoch, sheetNames, Linked, renamed, limits.MaxDepth, maxRepeats);
        foreach ((string file, string sheet, XElement table) in copies)
        {
            ReadTable(context, book.ExternalBooks[Linked(file, sheet) - 1].MakeSheet(book, sheet), table);
        }

        List<(Worksheet Sheet, XElement Table)> sheets = [];
        for (int i = 0; i < tables.Count; i++)
        {
            XElement table = tables[i];
            Worksheet sheet = book.Worksheets.Add(finalNames[i]);
            sheets.Add((sheet, table));
            ReadTable(context, sheet, table);
        }

        if (sheets.Count == 0)
        {
            throw new DocumentException("The OpenDocument spreadsheet has no tables.");
        }

        ReadNames(context, spreadsheet.Element(TableNs + "named-expressions"), null);
        foreach ((Worksheet sheet, XElement table) in sheets)
        {
            ReadNames(context, table.Element(TableNs + "named-expressions"), sheet);
            if (table.Attr(TableNs, "print-ranges") is { Length: > 0 } print && Ranges(print, context.Renamed, whole: true) is { } area
                && !book.Names.TryGet("_xlnm.Print_Area", sheet, out _))
            {
                book.Names.AddRead(new DefinedName("_xlnm.Print_Area", area, sheet));
            }
        }

        if (book.Worksheets.All(s => s.Visibility != SheetVisibility.Visible))
        {
            book.Worksheets[0].Visibility = SheetVisibility.Visible;
        }
    }

    /// <summary>Whether a file's first bytes are an ODS or OTS package, or a flat FODS document.</summary>
    public static bool Sniff(ReadOnlySpan<byte> head) =>
        IsSpreadsheet(OdfPackage.MediaTypeOfZip(head)) || OdfPackage.IsFlatSpreadsheet(head);

    /// <summary>The file and sheet a copied sheet's name gives, as in <c>'file:///c:/other.ods'#$Sheet1</c>; null for another name.</summary>
    private static (string File, string Sheet)? CopyOf(string? name)
    {
        if (name is not ['\'', ..])
        {
            return null;
        }

        // The file name ends at the first quote before a # that an even number of quotes comes before.
        int end = 0;
        bool odd = false;
        for (int i = 1; i < name.Length; i++)
        {
            if (name[i] != '\'')
            {
                continue;
            }

            if (!odd && i + 1 < name.Length && name[i + 1] == '#')
            {
                end = i;
                break;
            }

            odd = !odd;
        }

        if (end <= 0)
        {
            return null;
        }

        string sheet = name[(end + 2)..].TrimStart('$');
        if (sheet is ['\'', .., '\''])
        {
            sheet = sheet[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }

        return sheet.Length == 0 ? null : (name[1..end].Replace("''", "'", StringComparison.Ordinal), sheet);
    }

    /// <summary>
    /// Each table's sheet name, in order: its own, or the next free <c>SheetN</c> that no table is named for one without a
    /// name, with a name an earlier table has, or with a name Excel does not allow, such as one longer than 31 characters or
    /// with a bracket. <paramref name="renamed"/> gives the new name of each name Excel does not allow, or null for none.
    /// </summary>
    private static List<string> SheetNamesFor(List<XElement> tables, out Dictionary<string, string>? renamed)
    {
        renamed = null;
        static bool Allowed(string? name) => name is { Length: > 0 and <= MaxSheetName } && name[0] != '\'' && name[^1] != '\''
            && !name.AsSpan().ContainsAny(ForbiddenInSheetNames);

        HashSet<string> own = new(tables.Select(t => t.Attr(TableNs, "name")).Where(Allowed).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);
        List<string> names = new(tables.Count);
        int next = 0;
        foreach (XElement table in tables)
        {
            string? name = table.Attr(TableNs, "name");
            if (Allowed(name) && used.Add(name!))
            {
                names.Add(name!);
                continue;
            }

            string free;
            next = Math.Max(next, names.Count);
            do
            {
                free = "Sheet" + (++next).ToString(CultureInfo.InvariantCulture);
            }
            while (own.Contains(free) || used.Contains(free));

            used.Add(free);
            names.Add(free);
            if (!string.IsNullOrEmpty(name) && !Allowed(name))
            {
                (renamed ??= new(StringComparer.OrdinalIgnoreCase)).TryAdd(name, free);
            }
        }

        return names;
    }

    private sealed class Context(Workbook book, OdsStyles styles, DateTime epoch, IReadOnlySet<string> sheetNames, Func<string, string, int> linked,
        IReadOnlyDictionary<string, string>? renamed, int maxDepth, long maxRepeats)
    {
        public IReadOnlySet<string> SheetNames { get; } = sheetNames;

        /// <summary>The number of the linked book for a file, its sheet added to it.</summary>
        public Func<string, string, int> Linked { get; } = linked;

        public Workbook Book { get; } = book;

        public OdsStyles Styles { get; } = styles;

        /// <summary>The day date values are counted from: the one of the workbook's date system.</summary>
        public DateTime Epoch { get; } = epoch;

        /// <summary>The new names of the sheets whose own names Excel does not allow, or null for none.</summary>
        public IReadOnlyDictionary<string, string>? Renamed { get; } = renamed;

        public int MaxDepth { get; } = maxDepth;

        public long MaxRepeats { get; } = maxRepeats;

        public long Repeated;

        public long RepeatedRows;

        public long RepeatedFormulas;

        public long RepeatedMerges;

        public StringBuilder Text { get; } = new();
    }

    private sealed class TableState(Worksheet sheet)
    {
        public Worksheet Sheet { get; } = sheet;

        public int Row;

        public int Column;

        /// <summary>The sheet's MULTIPLE.OPERATIONS cells, placed as data tables once the sheet is read.</summary>
        public Dictionary<(int Row, int Column), OdsDataTables.Operation> Operations { get; } = [];

        /// <summary>Each column's default cell style index, for its cells without a style of their own.</summary>
        public List<(int First, int Last, int Style)> ColumnStyles { get; } = [];

        /// <summary>Adds a run of columns after those there are, joined to the run before when both have the same style.</summary>
        public void AddColumnStyle(int first, int last, int style)
        {
            if (ColumnStyles.Count > 0 && ColumnStyles[^1] is var previous && previous.Style == style && previous.Last + 1 == first)
            {
                ColumnStyles[^1] = (previous.First, last, style);
            }
            else
            {
                ColumnStyles.Add((first, last, style));
            }
        }

        public int ColumnStyle(int column) => ColumnStyle(column, out _);

        /// <summary>A column's default style, and the last column of the run from it on that has the same.</summary>
        public int ColumnStyle(int column, out int last)
        {
            int at = FirstRunTo(column);
            if (at == ColumnStyles.Count)
            {
                last = CellAddress.MaxColumns - 1;
                return 0;
            }

            (int first, int end, int style) = ColumnStyles[at];
            last = column >= first ? end : first - 1;
            return column >= first ? style : 0;
        }

        /// <summary>Whether any of the columns has a default style.</summary>
        public bool HasColumnStyle(int first, int last) => FirstRunTo(first) is int at && at < ColumnStyles.Count && ColumnStyles[at].First <= last;

        /// <summary>The first run that ends at <paramref name="column"/> or after it; the runs are in column order.</summary>
        private int FirstRunTo(int column)
        {
            int low = 0, high = ColumnStyles.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (ColumnStyles[middle].Last < column)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }

    private static void ReadTable(Context context, Worksheet sheet, XElement table)
    {
        (bool hidden, Egami.Pixels.Rgba8? tab) = context.Styles.Table(table.Attr(TableNs, "style-name"));
        if (hidden)
        {
            sheet.Visibility = SheetVisibility.Hidden;
        }

        if (tab is { } colour)
        {
            sheet.TabColor = CellColor.FromRgb(colour.R, colour.G, colour.B);
        }

        TableState state = new(sheet);
        Columns(context, state, table, 0, 0);
        state.Column = 0;
        Rows(context, state, table, 0, 0);
        if (state.Operations.Count > 0)
        {
            OdsDataTables.Place(sheet, state.Operations);
        }
    }

    /// <summary>The table's columns, inside their groups and header sections, in order.</summary>
    private static void Columns(Context context, TableState state, XElement parent, int level, int depth)
    {
        CheckDepth(context, depth);
        foreach (XElement element in parent.Elements())
        {
            if (element.Name.Namespace != TableNs)
            {
                continue;
            }

            switch (element.Name.LocalName)
            {
                case "table-column-group":
                    Columns(context, state, element, Math.Min(level + 1, 7), depth + 1);
                    break;
                case "table-header-columns" or "table-columns":
                    Columns(context, state, element, level, depth + 1);
                    break;
                case "table-column":
                    int count = Math.Max(1, OdfUnits.Int(element.Attr(TableNs, "number-columns-repeated")) ?? 1);
                    int first = state.Column;
                    if (first >= CellAddress.MaxColumns)
                    {
                        break;
                    }

                    int last = (int)Math.Min((long)first + count - 1, CellAddress.MaxColumns - 1);
                    state.Column = last + 1;
                    int style = element.Attr(TableNs, "default-cell-style-name") is { } styleName ? context.Styles.Index(styleName) : 0;
                    if (style != 0)
                    {
                        state.AddColumnStyle(first, last, style);
                    }

                    double? width = context.Styles.ColumnWidth(element.Attr(TableNs, "style-name"));
                    bool hidden = element.Attr(TableNs, "visibility") is "collapse" or "filter";
                    if (width is null && !hidden && level == 0 && style == 0)
                    {
                        break;
                    }

                    state.Sheet.ColumnSpans.AddRead(new ColumnSpan
                    {
                        First = first,
                        Last = last,
                        Width = width is double points ? Characters(points) : double.NaN,
                        Hidden = hidden,
                        OutlineLevel = level,
                        Style = style == 0 ? -1 : style,
                    });
                    break;
            }
        }
    }

    /// <summary>A column width in points as Excel's width in characters: seven pixels a character and five of padding, at 96 dpi.</summary>
    private static double Characters(double points)
    {
        double pixels = points * 96 / 72;
        return Math.Clamp(Math.Round(Math.Max(0, pixels - 5) / 7 * 256) / 256, 0, 255);
    }

    /// <summary>Refuses groups and header sections of rows or columns that nest past the depth limit.</summary>
    private static void CheckDepth(Context context, int depth)
    {
        if (depth > context.MaxDepth)
        {
            throw new DocumentLimitException($"The spreadsheet nests its rows or columns more than {context.MaxDepth:N0} deep.");
        }
    }

    private static void Rows(Context context, TableState state, XElement parent, int level, int depth)
    {
        CheckDepth(context, depth);
        foreach (XElement element in parent.Elements())
        {
            if (element.Name.Namespace != TableNs)
            {
                continue;
            }

            switch (element.Name.LocalName)
            {
                case "table-row-group":
                    Rows(context, state, element, Math.Min(level + 1, 7), depth + 1);
                    break;
                case "table-header-rows" or "table-rows":
                    Rows(context, state, element, level, depth + 1);
                    break;
                case "table-row":
                    Row(context, state, element, level);
                    break;
            }
        }
    }

    private static void Row(Context context, TableState state, XElement row, int level)
    {
        int count = Math.Max(1, OdfUnits.Int(row.Attr(TableNs, "number-rows-repeated")) ?? 1);
        int first = state.Row;
        if (first >= CellAddress.MaxRows)
        {
            return;
        }

        int last = (int)Math.Min((long)first + count - 1, CellAddress.MaxRows - 1);
        state.Row = last + 1;
        string? visibility = row.Attr(TableNs, "visibility");
        bool hidden = visibility is "collapse" or "filter";
        if (visibility == "filter")
        {
            // Rows a filter hides: SUBTOTAL and AGGREGATE leave them out.
            state.Sheet.HasFilterCriteria = true;
        }

        bool empty = !row.Elements().Any(c => HasContent(c));
        if (empty && count > FillerRun)
        {
            return;
        }

        (double? height, bool custom) = context.Styles.RowHeight(row.Attr(TableNs, "style-name"));
        // -1 for a row that names no style: its cells take their columns'. The default style, stated, wins over those.
        int rowStyle = row.Attr(TableNs, "default-cell-style-name") is { } styleName ? context.Styles.Index(styleName) : -1;
        if (hidden || custom || level > 0 || rowStyle > 0 || (rowStyle == 0 && state.HasColumnStyle(0, CellAddress.MaxColumns - 1)))
        {
            context.RepeatedRows += last - first;
            if (context.RepeatedRows > context.MaxRepeats)
            {
                throw new DocumentLimitException($"The spreadsheet repeats more than {context.MaxRepeats:N0} hidden, grouped or styled rows.");
            }

            for (int index = first; index <= last; index++)
            {
                state.Sheet.RowRecords[index] = new RowRecord
                {
                    Height = custom && height is double points ? Math.Round(points * 4) / 4 : double.NaN,
                    Hidden = hidden,
                    OutlineLevel = level,
                    Style = rowStyle,
                };
            }
        }

        // Cells are read once for the first row of the run and copied to the others.
        int column = 0;
        foreach (XElement cell in row.Elements())
        {
            if (cell.Name.Namespace != TableNs || cell.Name.LocalName is not ("table-cell" or "covered-table-cell"))
            {
                continue;
            }

            int repeat = Math.Max(1, OdfUnits.Int(cell.Attr(TableNs, "number-columns-repeated")) ?? 1);
            if (column >= CellAddress.MaxColumns)
            {
                break;
            }

            int lastColumn = (int)Math.Min((long)column + repeat - 1, CellAddress.MaxColumns - 1);
            Cell(context, state, cell, first, last, column, lastColumn, rowStyle);
            column = lastColumn + 1;
        }
    }

    private static bool HasContent(XElement cell) =>
        cell.HasElements || cell.Attribute(OfficeNs + "value-type") is not null || cell.Attribute(TableNs + "formula") is not null
        || cell.Attribute(TableNs + "number-columns-spanned") is not null;

    private static void Cell(Context context, TableState state, XElement cell, int firstRow, int lastRow, int firstColumn, int lastColumn, int rowStyle)
    {
        string? styleName = cell.Attr(TableNs, "style-name");
        bool content = HasContent(cell);
        bool covered = cell.Name.LocalName == "covered-table-cell";
        long cells = (long)(lastRow - firstRow + 1) * (lastColumn - firstColumn + 1);
        if (!content && styleName is null)
        {
            return;
        }

        // An empty cell only carries a style. Long runs of them are whole rows formatted, which the model keeps no cells for,
        // and a run in the style its row or columns give anyway adds nothing.
        if (!content && (lastColumn - firstColumn >= FillerRun || cells > FillerRun * 16
            || (context.Styles.Index(styleName) == Math.Max(rowStyle, 0) && (rowStyle >= 0 || !state.HasColumnStyle(firstColumn, lastColumn)))))
        {
            return;
        }

        CellRecord record = default;
        FormulaEntry? formula = null;
        CellValue result = CellValue.Empty;
        // A covered cell's value and formula are kept, as Excel keeps the cells under a merged range.
        if (content)
        {
            result = Value(context, cell, out bool text);
            // LibreOffice writes a TRUE or FALSE typed into a cell as the formula TRUE() or FALSE() of a boolean cell:
            // those are values. A cell that only shows a number as TRUE or FALSE keeps the formula as it was written. An error
            // typed into a cell and a formula of that error alone are both written as the formula, so it stays one, and its
            // result is that error whatever value the file stored with it.
            string? source = cell.Attr(TableNs, "formula");
            string? excel = source is null ? null : OpenFormula.ToExcel(source, out _, context.SheetNames, context.Linked, context.Renamed);
            if (excel is ['#', ..] && !source!.Contains('[', StringComparison.Ordinal) && CellValue.TryParseError(excel, out CellError typed))
            {
                result = CellValue.FromError(typed);
            }

            if (excel is not null && firstRow == lastRow && firstColumn == lastColumn && OdsDataTables.Parse(excel, result) is { } operation)
            {
                // A what-if table's cell keeps its value here; the table goes on its first cell once the sheet is read.
                Store(context.Book, result, text, ref record);
                state.Operations[(firstRow, firstColumn)] = operation;
            }
            else if (excel is { Length: > 0 } && !(cell.Attr(OfficeNs, "value-type") == "boolean" && excel is "TRUE" or "FALSE"))
            {
                if (excel is "TRUE" or "FALSE")
                {
                    excel += "()";
                    result = CellValue.FromBoolean(excel == "TRUE()");
                }

                formula = new FormulaEntry(excel, result);
                int matrixColumns = OdfUnits.Int(cell.Attr(TableNs, "number-matrix-columns-spanned")) ?? 0;
                int matrixRows = OdfUnits.Int(cell.Attr(TableNs, "number-matrix-rows-spanned")) ?? 0;
                if (matrixColumns > 0 && matrixRows > 0)
                {
                    RangeAddress range = new(firstRow, firstColumn, SpanEnd(firstRow, matrixRows, CellAddress.MaxRows),
                        SpanEnd(firstColumn, matrixColumns, CellAddress.MaxColumns));
                    formula.Attributes = [new XAttribute("t", "array"), new XAttribute("ref", range.ToString())];
                }
            }
            else
            {
                Store(context.Book, result, text, ref record);
            }

            int spanColumns = OdfUnits.Int(cell.Attr(TableNs, "number-columns-spanned")) ?? 1;
            int spanRows = OdfUnits.Int(cell.Attr(TableNs, "number-rows-spanned")) ?? 1;
            // A repeated cell merges at each repeat, unless its merged ranges would then lie over one another.
            if (!covered && (spanColumns > 1 || spanRows > 1) && (spanRows <= 1 || firstRow == lastRow) && (spanColumns <= 1 || firstColumn == lastColumn))
            {
                context.RepeatedMerges += cells - 1;
                if (context.RepeatedMerges > context.MaxRepeats)
                {
                    throw new DocumentLimitException($"The spreadsheet repeats merged cells more than {context.MaxRepeats:N0} times.");
                }

                for (int row = firstRow; row <= lastRow; row++)
                {
                    for (int column = firstColumn; column <= lastColumn; column++)
                    {
                        state.Sheet.MergedCells.AddRead(new RangeAddress(row, column,
                            SpanEnd(row, Math.Max(1, spanRows), CellAddress.MaxRows),
                            SpanEnd(column, Math.Max(1, spanColumns), CellAddress.MaxColumns)));
                    }
                }
            }
        }

        if (record.Kind == CellKind.Empty && formula is null && styleName is null)
        {
            return;
        }

        if ((record.Kind != CellKind.Empty || formula is not null) && context.Repeated + cells > MaxRepeatedCells)
        {
            throw new DocumentLimitException($"The spreadsheet makes more than {MaxRepeatedCells:N0} cells.");
        }

        if (formula is not null)
        {
            context.RepeatedFormulas += cells - 1;
            if (context.RepeatedFormulas > context.MaxRepeats)
            {
                throw new DocumentLimitException($"The spreadsheet repeats formulas more than {context.MaxRepeats:N0} times.");
            }
        }

        bool empty = record.Kind == CellKind.Empty && formula is null;
        int ownStyle = styleName is null ? 0 : context.Styles.Index(styleName);
        for (int column = firstColumn; column <= lastColumn; column++)
        {
            int runEnd = CellAddress.MaxColumns - 1;
            int given = rowStyle >= 0 ? rowStyle : state.ColumnStyle(column, out runEnd);
            int style = styleName is not null ? ownStyle : given;
            if (empty && style == given)
            {
                // Nothing to keep here, nor in the columns after it whose default is the same.
                column = runEnd;
                continue;
            }

            record.Style = style;

            // An empty cell in the default style, where its row or column gives another, is a cell of its own.
            record.Stated = empty && style == 0;
            context.Repeated += lastRow - firstRow + 1;
            if (context.Repeated > MaxRepeatedCells)
            {
                throw new DocumentLimitException($"The spreadsheet makes more than {MaxRepeatedCells:N0} cells.");
            }

            for (int row = firstRow; row <= lastRow; row++)
            {
                FormulaEntry? entry = formula is null ? null : row == firstRow && column == firstColumn
                    ? formula : new FormulaEntry(formula.Text, formula.Result) { Attributes = formula.Attributes };
                state.Sheet.SetRead(row, column, record, entry);
            }
        }
    }

    /// <summary>The last row or column of a span from <paramref name="first"/>, kept on the sheet.</summary>
    private static int SpanEnd(int first, int span, int size) => (int)Math.Min((long)first + span - 1, size - 1);

    private static void Store(Workbook book, CellValue value, bool text, ref CellRecord record)
    {
        switch (value.Kind)
        {
            case CellValueKind.Number:
                record.Kind = CellKind.Number;
                record.Payload = BitConverter.DoubleToInt64Bits(value.Number == 0 ? 0 : value.Number);
                break;
            case CellValueKind.Boolean:
                record.Kind = CellKind.Boolean;
                record.Payload = value.Boolean ? 1 : 0;
                break;
            case CellValueKind.Error:
                record.Kind = CellKind.Error;
                record.Payload = (long)value.Error;
                break;
            case CellValueKind.Text when text:
                record.Kind = CellKind.SharedString;
                record.Payload = book.SharedStrings.Add(value.Text);
                break;
        }
    }

    /// <summary>A cell's value as its value type gives it (ODF 1.3 Part 3, 19.385), or its text for a cell without one.</summary>
    private static CellValue Value(Context context, XElement cell, out bool text)
    {
        text = false;
        string? type = cell.Attr(OfficeNs, "value-type");
        if (cell.Attr(CalcExtNs, "value-type") == "error")
        {
            string shown = Paragraphs(context, cell);
            return CellValue.TryParseError(shown, out CellError error) ? CellValue.FromError(error) : CellValue.FromError(CellError.Value);
        }

        switch (type)
        {
            case "float" or "percentage" or "currency":
                if (!double.TryParse(cell.Attr(OfficeNs, "value"), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number))
                {
                    return CellValue.Empty;
                }

                // A number shown with a boolean data style is a boolean, as office suites keep the results of logical formulas.
                return context.Styles.IsBoolean(cell.Attr(TableNs, "style-name")) ? CellValue.FromBoolean(number != 0) : CellValue.FromNumber(number);
            case "date":
                if (Date(cell.Attr(OfficeNs, "date-value"), context.Epoch) is not double serial)
                {
                    return CellValue.Empty;
                }

                // The 1900 system counts a 29 February 1900 that never was, so its days before March are one lower.
                return CellValue.FromNumber(!context.Book.Date1904 && serial is >= 2 and < 61 ? serial - 1 : serial);
            case "time":
                return Time(cell.Attr(OfficeNs, "time-value")) is double days ? CellValue.FromNumber(days) : CellValue.Empty;
            case "boolean":
                return CellValue.FromBoolean(cell.Attr(OfficeNs, "boolean-value") is "true" or "1");
            case "string":
            case null when cell.Element(TextNs + "p") is not null:
                string value = cell.Attr(OfficeNs, "string-value") ?? Paragraphs(context, cell);
                if (value.Length == 0 && type is null)
                {
                    return CellValue.Empty;
                }

                text = true;
                // Cut between characters, not inside a surrogate pair.
                return CellValue.FromText(value.Length <= CellValue.MaxTextLength ? value
                    : value[..(CellValue.MaxTextLength - (char.IsHighSurrogate(value[CellValue.MaxTextLength - 1]) ? 1 : 0))]);
            default:
                return CellValue.Empty;
        }
    }

    /// <summary>A date value, with or without a time, as days since <paramref name="nullDate"/>.</summary>
    public static double? Date(string? value, DateTime nullDate)
    {
        // Dates are read by hand, not with DateTime: office suites write numbers shown as dates far outside its years
        // 1 to 9999, with a minus sign or five digits, and those are days like any other.
        if (value is null || DayNumber(value.AsSpan().Trim()) is not double days)
        {
            return null;
        }

        return days - DaysFromCivil(nullDate.Year, nullDate.Month, nullDate.Day);
    }

    /// <summary>
    /// A date such as <c>2024-03-01</c>, <c>-0045-01-01</c> or <c>12345-06-07T08:09:10.5</c> (xsd:date or xsd:dateTime, years
    /// counted astronomically) as days on a proleptic Gregorian scale, with the time of day as a fraction; null when malformed.
    /// </summary>
    private static double? DayNumber(ReadOnlySpan<char> text)
    {
        bool negative = text is ['-', ..];
        if (negative)
        {
            text = text[1..];
        }

        int dash = text.IndexOf('-');
        if (dash < 4 || dash > 9 || text.Length < dash + 6 || text[dash + 3] != '-'
            || !long.TryParse(text[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out long year)
            || !int.TryParse(text.Slice(dash + 1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int month)
            || !int.TryParse(text.Slice(dash + 4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int day)
            || month is < 1 or > 12 || day is < 1 or > 31)
        {
            return null;
        }

        double days = DaysFromCivil(negative ? -year : year, month, day);
        ReadOnlySpan<char> rest = text[(dash + 6)..];
        if (rest is ['T', ..])
        {
            rest = rest[1..];
            int zone = rest.IndexOfAny('Z', '+', '-');
            ReadOnlySpan<char> clock = zone >= 0 ? rest[..zone] : rest;
            if (clock.Length < 8 || clock[2] != ':' || clock[5] != ':'
                || !int.TryParse(clock[..2], NumberStyles.None, CultureInfo.InvariantCulture, out int hours)
                || !int.TryParse(clock.Slice(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
                || !double.TryParse(clock[6..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds)
                || hours > 24 || minutes > 59 || seconds >= 61)
            {
                return null;
            }

            days += (hours * 3600 + minutes * 60 + seconds) / 86400;
        }
        else if (rest.Length > 0 && rest is not (['Z', ..] or ['+', ..] or ['-', ..]))
        {
            return null;
        }

        return days;
    }

    /// <summary>Days from 1970-01-01 to a proleptic Gregorian date, by the civil calendar's 400-year cycle.</summary>
    private static double DaysFromCivil(long year, int month, int day)
    {
        year -= month <= 2 ? 1 : 0;
        long era = (year >= 0 ? year : year - 399) / 400;
        long yearOfEra = year - era * 400;
        long dayOfYear = (153 * (month + (month > 2 ? -3 : 9)) + 2) / 5 + day - 1;
        long dayOfEra = yearOfEra * 365 + yearOfEra / 4 - yearOfEra / 100 + dayOfYear;
        return era * 146097 + dayOfEra - 719468;
    }

    /// <summary>A time value, an ISO 8601 duration such as <c>PT12H30M00S</c>, as a fraction of a day.</summary>
    public static double? Time(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return XmlConvert.ToTimeSpan(value).TotalDays;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>A cell's paragraphs as text, one line each.</summary>
    private static string Paragraphs(Context context, XElement cell)
    {
        StringBuilder text = context.Text.Clear();
        bool first = true;
        foreach (XElement paragraph in cell.Elements(TextNs + "p"))
        {
            if (!first)
            {
                text.Append('\n');
            }

            first = false;
            WhiteSpace space = new();
            Inline(text, paragraph, 0, ref space);
            if (space.Last)
            {
                text.Length--;
            }

            if (text.Length > CellValue.MaxTextLength)
            {
                break;
            }
        }

        return text.ToString();
    }

    /// <summary>Where a paragraph's collapsing of white space is: whether it has text yet, and whether that ends in a space.</summary>
    private struct WhiteSpace
    {
        public bool Text;

        public bool Last;
    }

    /// <summary>
    /// A paragraph's character data, its white space collapsed as ODF 1.3 Part 3, 6.1.2 says: runs of spaces, tabs and line
    /// ends are one space, none at the paragraph's start or end. text:s, text:tab and text:line-break stand for themselves.
    /// </summary>
    private static void Collapse(StringBuilder text, string run, ref WhiteSpace space)
    {
        if (run.Length == 0)
        {
            return;
        }

        if ((run[0] != ' ' || (space.Text && !space.Last)) && !run.AsSpan().ContainsAny(FoldedSpace) && !run.Contains("  ", StringComparison.Ordinal))
        {
            text.Append(run);
            space.Text = true;
            space.Last = run[^1] == ' ';
            return;
        }

        foreach (char c in run)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                if (space.Text && !space.Last)
                {
                    text.Append(' ');
                    space.Last = true;
                }
            }
            else
            {
                text.Append(c);
                space.Text = true;
                space.Last = false;
            }
        }
    }

    private static void Inline(StringBuilder text, XElement element, int depth, ref WhiteSpace space)
    {
        foreach (XNode node in element.Nodes())
        {
            if (node is XText run)
            {
                Collapse(text, run.Value, ref space);
            }
            else if (node is XElement child && child.Name.Namespace == TextNs && depth < 32)
            {
                switch (child.Name.LocalName)
                {
                    case "s":
                        // Never past the longest text a cell holds, so a huge count cannot use memory.
                        text.Append(' ', Math.Clamp(OdfUnits.Int(child.Attr(TextNs, "c")) ?? 1, 1, Math.Max(1, CellValue.MaxTextLength + 1 - text.Length)));
                        space = new WhiteSpace { Text = true };
                        break;
                    case "tab":
                        text.Append('\t');
                        space = new WhiteSpace { Text = true };
                        break;
                    case "line-break":
                        text.Append('\n');
                        space = new WhiteSpace { Text = true };
                        break;
                    case "note" or "annotation" or "bookmark" or "bookmark-start" or "bookmark-end" or "soft-page-break":
                        break;
                    default:
                        Inline(text, child, depth + 1, ref space);
                        break;
                }
            }
        }
    }

    /// <summary>Named ranges and expressions (ODF 1.3 Part 3, 9.4), global or local to a sheet, as defined names.</summary>
    private static void ReadNames(Context context, XElement? names, Worksheet? sheet)
    {
        Workbook book = context.Book;
        foreach (XElement element in names?.Elements() ?? [])
        {
            string? name = element.Attr(TableNs, "name");

            // Excel's built-in names, such as Print_Titles, as LibreOffice names them when it converts a workbook.
            if (name is not null && name.StartsWith("Excel_BuiltIn_", StringComparison.Ordinal))
            {
                name = "_xlnm." + name["Excel_BuiltIn_".Length..];
            }

            string? formula = element.Name.LocalName switch
            {
                "named-range" => element.Attr(TableNs, "cell-range-address") is { } address ? Ranges(address, context.Renamed) : null,
                "named-expression" => element.Attr(TableNs, "expression") is { } expression ? OpenFormula.ToExcel(expression, out _, context.SheetNames, context.Linked, context.Renamed) : null,
                _ => null,
            };
            if (formula is not null && element.Attr(TableNs, "base-cell-address") is { } baseCell)
            {
                formula = FromBase(formula, baseCell, Ranges(baseCell, context.Renamed));
            }

            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(formula) || book.Names.TryGet(name, sheet, out _))
            {
                continue;
            }

            try
            {
                book.Names.AddRead(new DefinedName(name, formula, sheet));
            }
            catch (ArgumentException)
            {
                // A name Excel does not allow is left out.
            }
        }
    }

    /// <summary>
    /// A name's formula with its relative references as Excel counts them, from A1: ODF counts them from the name's
    /// table:base-cell-address (ODF 1.3 Part 3, 19.590), and both wrap round the sheet's edges. A reference that names no
    /// sheet gets the base cell's, as an Excel name's references name theirs.
    /// </summary>
    private static string FromBase(string formula, string baseCell, string? baseAddress)
    {
        if (!CellAddress.TryParse(baseCell[(baseCell.LastIndexOf('.') + 1)..].Replace("$", "", StringComparison.Ordinal), out CellAddress origin))
        {
            return formula;
        }

        string? sheet = baseAddress?.LastIndexOf('!') is int mark and > 0 ? baseAddress[..(mark + 1)] : null;

        static int Moved(int value, bool absolute, int delta, int count) => absolute ? value : (value - delta + count) % count;

        Area? Rebased(ReferenceNode reference)
        {
            Area area = reference.Area;
            if (area.Kind == AreaKind.Error)
            {
                return null;
            }

            bool rows = area.Kind != AreaKind.Columns;
            bool columns = area.Kind != AreaKind.Rows;
            Area moved = area with
            {
                FirstRow = rows ? Moved(area.FirstRow, area.FirstRowAbsolute, origin.Row, CellAddress.MaxRows) : area.FirstRow,
                LastRow = rows ? Moved(area.LastRow, area.LastRowAbsolute, origin.Row, CellAddress.MaxRows) : area.LastRow,
                FirstColumn = columns ? Moved(area.FirstColumn, area.FirstColumnAbsolute, origin.Column, CellAddress.MaxColumns) : area.FirstColumn,
                LastColumn = columns ? Moved(area.LastColumn, area.LastColumnAbsolute, origin.Column, CellAddress.MaxColumns) : area.LastColumn,
            };
            return moved == area ? null : moved;
        }

        // Each area of a list of them by itself, as a comma outside parentheses is no formula.
        return string.Join(',', OdsWriter.TopLevel(formula).Select(part =>
            FormulaParser.TryParse(part, r1c1: false, default) is { } parsed
                ? FormulaPrinter.Print(parsed, Rebased, reference => reference.Prefix is null && reference.Area.Kind != AreaKind.Error ? sheet : null)
                : part));
    }

    /// <summary>
    /// A list of cell range addresses, as table:cell-range-address and table:print-ranges hold them, as Excel's formula text.
    /// With <paramref name="whole"/>, a range of all rows or all columns is written as whole columns or rows.
    /// </summary>
    private static string? Ranges(string addresses, IReadOnlyDictionary<string, string>? renamed, bool whole = false)
    {
        List<string> parts = [];
        int start = 0;
        bool quoted = false;
        for (int i = 0; i <= addresses.Length; i++)
        {
            if (i < addresses.Length && addresses[i] == '\'')
            {
                quoted = !quoted;
            }
            else if (i == addresses.Length || (addresses[i] == ' ' && !quoted))
            {
                if (i > start)
                {
                    string part = OpenFormula.ToExcel("[" + addresses[start..i] + "]", out _, renamed: renamed) ?? "#REF!";
                    parts.Add(whole ? Whole(part) : part);
                }

                start = i + 1;
            }
        }

        return parts.Count == 0 ? null : string.Join(',', parts);
    }

    /// <summary><c>Sheet1!$A$1:$F$1048576</c> as <c>Sheet1!$A:$F</c>, and a range of all columns as its rows.</summary>
    private static string Whole(string reference)
    {
        int bang = reference.LastIndexOf('!');
        if (!RangeAddress.TryParse(reference[(bang + 1)..].Replace("$", "", StringComparison.Ordinal), out RangeAddress range))
        {
            return reference;
        }

        string prefix = reference[..(bang + 1)];
        if (range.First.Row == 0 && range.Last.Row == CellAddress.MaxRows - 1)
        {
            return prefix + "$" + CellAddress.ColumnName(range.First.Column) + ":$" + CellAddress.ColumnName(range.Last.Column);
        }

        return range.First.Column == 0 && range.Last.Column == CellAddress.MaxColumns - 1
            ? string.Create(CultureInfo.InvariantCulture, $"{prefix}${range.First.Row + 1}:${range.Last.Row + 1}")
            : reference;
    }
}
