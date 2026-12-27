using System.Buffers;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;
using Egap.Documents.Docx;

namespace Egap.Presentations.Pptx;

/// <summary>
/// The workbook a chart keeps its data in (<c>c:externalData</c>, an embedded XLSX package): brought into line with the
/// values the chart caches, so that PowerPoint's Edit Data shows what the chart draws. Series without cells get them in
/// PowerPoint's layout (categories down column A, each series' name at the top of a column of its own and its values under
/// it); references whose length no longer matches their values are cut or grown from where they start; a table over the
/// data grows with it.
/// </summary>
internal static class EmbeddedWorkbook
{
    private const string PackageRelationship = PptxNames.Office + "package";
    private const string WorkbookContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string OfficeDocument = PptxNames.Office + "officeDocument";
    private const string WorksheetRelationship = PptxNames.Office + "worksheet";
    private const string TableRelationship = PptxNames.Office + "table";
    private const string CalcChainRelationship = PptxNames.Office + "calcChain";
    private const string SheetContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    /// <summary>Writes <paramref name="chart"/>'s cached values into its workbook, making one when it has none.</summary>
    public static void Sync(PptxPackage package, Chart chart, XmlPart chartPart)
    {
        XElement root = chartPart.Root;
        XElement? external = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "externalData");
        PackagePart? workbookPart = (string?)external?.Attribute(PptxNames.R + "id") is { } id ? package.Target(chartPart.Part.Name, id) : null;
        if (external is not null && workbookPart is null)
        {
            // The chart names a workbook that is not here, or is linked: its cells are someone else's.
            return;
        }

        if (workbookPart is not null && !workbookPart.ContentType.Contains("spreadsheetml.sheet", StringComparison.OrdinalIgnoreCase))
        {
            // An Excel 97-2003 workbook or another object: left as it is.
            return;
        }

        PptxPackage workbook;
        try
        {
            workbook = workbookPart is null ? NewWorkbook(SheetsNamed(chart)) : PptxPackage.Read(new MemoryStream(workbookPart.Data, writable: false), package.Limits);
        }
        catch (DocumentException)
        {
            return;
        }

        Book book = new(workbook);
        if (book.Sheets.Count == 0)
        {
            return;
        }

        Lay(chart, book);
        book.Finish();
        using MemoryStream bytes = new();
        workbook.Save(bytes, new PackageSave(null, null, DropMacros: false));
        if (workbookPart is not null)
        {
            package.SetData(workbookPart, bytes.ToArray());
            return;
        }

        string name = package.UniqueName("/ppt/embeddings/Microsoft_Excel_Worksheet", ".xlsx");
        package.AddPart(name, WorkbookContentType, bytes.ToArray());
        string rid = package.AddRelationship(chartPart.Part.Name, PackageRelationship, name);
        if (chart.IsExtended)
        {
            XElement? data = root.Elements().FirstOrDefault(e => e.Name.LocalName == "chartData");
            data?.AddFirst(new XElement(data.Name.Namespace + "externalData", new XAttribute(PptxNames.R + "id", rid), new XAttribute(data.Name.Namespace + "autoUpdate", "0")));
        }
        else
        {
            ChartOrder.Insert(root, new XElement(C + "externalData", new XAttribute(PptxNames.R + "id", rid), new XElement(C + "autoUpdate", new XAttribute("val", "0"))));
        }

        chartPart.MarkChanged();
    }

    /// <summary>Excel's longest sheet name.</summary>
    private const int MaxSheetName = 31;

    /// <summary>The most sheets a new workbook is made with for the cells a chart already names.</summary>
    private const int MaxNewSheets = 32;

    private static readonly SearchValues<char> SheetNameForbidden = SearchValues.Create("[]:*?/\\");

    /// <summary>
    /// The sheets the chart's references name, so that a chart copied from a workbook or a document finds its cells in the
    /// workbook made for it; <c>Sheet1</c> when it names none.
    /// </summary>
    private static List<string> SheetsNamed(Chart chart)
    {
        List<string> names = [];
        foreach (ChartSeries s in chart.Series)
        {
            foreach (string? reference in References(s))
            {
                if (names.Count < MaxNewSheets && Range.Parse(reference) is { Sheet: { Length: > 0 and <= MaxSheetName } name }
                    && !name.AsSpan().ContainsAny(SheetNameForbidden) && OpcPackageWriter.XmlSafe(name) == name
                    && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(name);
                }
            }
        }

        return names.Count > 0 ? names : ["Sheet1"];
    }

    /// <summary>The cells a series names: its name's, and those of its categories, values and bubble sizes.</summary>
    private static IEnumerable<string?> References(ChartSeries series) => series.Data().Select(d => d.Reference).Prepend(series.NameReference);

    /// <summary>Gives each series' name, categories, values and bubble sizes cells, and writes what the chart caches into them.</summary>
    private static void Lay(Chart chart, Book book)
    {
        IReadOnlyList<ChartSeries> series = chart.Series;
        Sheet first = book.Sheets[0];

        // New columns go after every column the chart reads already, from B; new categories go in column A. Labels in levels
        // take a column a level from there, the values after them, where the chart reads no cells yet.
        bool unplaced = series.SelectMany(References).All(r => Range.Parse(r) is null);
        int nextColumn = unplaced
            ? series.Select(s => s.Categories).Where(c => c.Count > 0).Select(c => c.TextLevels.Count).FirstOrDefault() is > 1 and var depth ? depth + 1 : 2
            : 2;
        foreach (ChartSeries s in series)
        {
            foreach (string? reference in References(s))
            {
                if (Range.Parse(reference) is { } range)
                {
                    nextColumn = Math.Max(nextColumn, range.Right + 1);
                }
            }
        }

        ChartData? sharedData = series.Select(s => s.Categories).FirstOrDefault(c => c.Reference is not null);
        string? sharedCategories = sharedData?.Reference;
        Dictionary<string, ChartData> writtenCategories = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> moved = new(StringComparer.OrdinalIgnoreCase);
        foreach (ChartSeries s in series)
        {
            ChartData values = s.Values;
            int count = values.Count;
            if (values.Reference is null && count > 0)
            {
                values.Reference = new Range(first.Name, nextColumn, 2, nextColumn, count + 1).ToString();
                if (s.NameReference is null && s.Name is not null)
                {
                    s.NameReference = new Range(first.Name, nextColumn, 1, nextColumn, 1).ToString();
                }

                nextColumn++;
            }
            else if (s.NameReference is null && s.Name is not null && Range.Parse(values.Reference) is { Top: > 1 } cells && cells.Left == cells.Right)
            {
                // A name written in the chart (a series renamed) goes in the cell above its values, where Edit Data shows it.
                s.NameReference = new Range(cells.Sheet, cells.Left, cells.Top - 1, cells.Left, cells.Top - 1).ToString();
            }

            // A series shares the first categories' cells only where its own are the same; other categories or X values get a
            // column of their own. A scatter or bubble series reads its X values, so those it shared and no longer matches move out.
            ChartData categories = s.Categories;
            if (categories.Reference is null && categories.Count > 0)
            {
                if (sharedCategories is null)
                {
                    sharedData = categories;
                    sharedCategories = new Range(first.Name, 1, 2, unplaced ? Math.Max(1, categories.TextLevels.Count) : 1, categories.Count + 1).ToString();
                    categories.Reference = sharedCategories;
                }
                else if (SameData(categories, sharedData!))
                {
                    categories.Reference = sharedCategories;
                }
                else
                {
                    categories.Reference = OwnColumn(categories.Count);
                }
            }
            else if (categories.Count > 0 && s.Element.Parent?.Name.LocalName is "scatterChart" or "bubbleChart"
                && categories.Reference is { } taken && writtenCategories.TryGetValue(taken, out ChartData? other) && !SameData(categories, other))
            {
                categories.Reference = OwnColumn(categories.Count);
            }

            // Cells that other series' labels were moved from are theirs too; labels in levels without a block of cells to
            // hold them get one of their own.
            if (categories.Reference is { } from && moved.TryGetValue(from, out string? to))
            {
                categories.Reference = to;
            }
            else if (categories.TextLevels.Count is > 1 and var levels && Range.Parse(categories.Reference) is { } block
                && block.Right - block.Left + 1 < levels && (block.Left == block.Right || block.Bottom - block.Top + 1 != levels))
            {
                moved[categories.Reference!] = categories.Reference = new Range(block.Sheet, nextColumn, 2, nextColumn + levels - 1, categories.Count + 1).ToString();
                nextColumn += levels;
            }

            Write(book, values);

            // A bubble chart's sizes are a third set of numbers, in a column of their own after the values.
            if (s.Data().Skip(2).FirstOrDefault() is { } sizes)
            {
                if (sizes.Reference is null && sizes.Count > 0)
                {
                    sizes.Reference = OwnColumn(sizes.Count);
                }

                Write(book, sizes);
            }

            // Series that share their categories' cells share them in the chart too: the first series' (whose categories
            // the axis shows) are written, and the others take the cells and labels they now hold.
            if (categories.Reference is { } categoryCells && writtenCategories.TryGetValue(categoryCells, out ChartData? written))
            {
                categories.Reference = written.Reference;
                if (written.TextLevels.Count <= 1 && !written.IsNumeric)
                {
                    categories.SetText(written.Text);
                }
                else if (written.IsNumeric)
                {
                    categories.SetNumbers(written.Numbers, written.FormatCode);
                }
            }
            else if (categories.Reference is { } cells)
            {
                Write(book, categories);
                writtenCategories[cells] = categories;
            }

            if (Range.Parse(s.NameReference) is { } nameCell && book.Sheet(nameCell.Sheet) is { } sheet)
            {
                sheet.Set(nameCell.Left, nameCell.Top, s.Name);
                sheet.Covered(nameCell with { Right = nameCell.Left, Bottom = nameCell.Top });
            }
        }

        string OwnColumn(int count)
        {
            Range made = new(first.Name, nextColumn, 2, nextColumn, count + 1);
            nextColumn++;
            return made.ToString();
        }
    }

    /// <summary>Whether two sets of categories or X values hold the same, so that they can read the same cells.</summary>
    private static bool SameData(ChartData one, ChartData other)
    {
        if (one.IsNumeric != other.IsNumeric || one.Count != other.Count)
        {
            return false;
        }

        if (one.IsNumeric)
        {
            return one.Numbers.SequenceEqual(other.Numbers);
        }

        IReadOnlyList<IReadOnlyList<string?>> levels = one.TextLevels, others = other.TextLevels;
        return levels.Count == others.Count && levels.Zip(others).All(pair => pair.First.SequenceEqual(pair.Second));
    }

    /// <summary>Writes one set of a chart's values into the cells it reads, cutting or growing the reference to their number.</summary>
    private static void Write(Book book, ChartData data)
    {
        if (Range.Parse(data.Reference) is not { } range || book.Sheet(range.Sheet) is not { } sheet)
        {
            return;
        }

        int count = data.Count;
        IReadOnlyList<IReadOnlyList<string?>> levels = data.TextLevels;
        // Labels in levels fill a block: the side as long as there are levels holds them, so the data runs along the other.
        bool across = levels.Count > 1
            ? range.Left != range.Right && range.Bottom - range.Top + 1 == levels.Count && range.Right - range.Left + 1 != levels.Count
            : range.Top == range.Bottom && range.Left != range.Right;
        int length = across ? range.Right - range.Left + 1 : range.Bottom - range.Top + 1;
        if (count > 0 && count != length)
        {
            // Cleared first where the old reference reached further.
            sheet.Clear(range);
            range = across ? range with { Right = range.Left + count - 1 } : range with { Bottom = range.Top + count - 1 };
            data.Reference = range.ToString();
        }

        IReadOnlyList<double?> numbers = data.IsNumeric ? data.Numbers : [];
        for (int i = 0; i < count; i++)
        {
            if (data.IsNumeric)
            {
                (int column, int row) = across ? (range.Left + i, range.Top) : (range.Left, range.Top + i);
                sheet.Set(column, row, numbers[i]);
                continue;
            }

            // Labels in levels fill the columns from the right, or the rows from the bottom, innermost first.
            for (int level = 0; level < Math.Max(1, levels.Count); level++)
            {
                string? text = level < levels.Count && i < levels[level].Count ? levels[level][i] : null;
                (int column, int row) = across ? (range.Left + i, range.Bottom - level) : (range.Right - level, range.Top + i);
                if (column >= range.Left && row >= range.Top)
                {
                    sheet.Set(column, row, text);
                }
            }
        }

        sheet.Covered(range);
    }

    /// <summary>A workbook as PowerPoint makes one for a new chart: empty sheets of the names given.</summary>
    private static PptxPackage NewWorkbook(List<string> names)
    {
        PptxPackage package = PptxPackage.Create();
        XDocument workbook = new(new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", PptxNames.R.NamespaceName),
            new XElement(S + "sheets", names.Select((name, i) => new XElement(S + "sheet", new XAttribute("name", name),
                new XAttribute("sheetId", PptxNames.Text(i + 1)), new XAttribute(PptxNames.R + "id", "rId" + PptxNames.Text(i + 1)))))));
        package.AddXmlPart("/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml", workbook);
        package.AddRelationship("/", OfficeDocument, "/xl/workbook.xml", "rId1", external: false);
        for (int i = 1; i <= names.Count; i++)
        {
            string part = "/xl/worksheets/sheet" + PptxNames.Text(i) + ".xml";
            package.AddXmlPart(part, SheetContentType, new XDocument(new XElement(S + "worksheet", new XElement(S + "sheetData"))));
            package.AddRelationship("/xl/workbook.xml", WorksheetRelationship, part, "rId" + PptxNames.Text(i), external: false);
        }

        XDocument styles = new(new XElement(S + "styleSheet",
            new XElement(S + "fonts", new XAttribute("count", "1"), new XElement(S + "font", new XElement(S + "sz", new XAttribute("val", "11")), new XElement(S + "name", new XAttribute("val", "Calibri")))),
            new XElement(S + "fills", new XAttribute("count", "2"), new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "gray125")))),
            new XElement(S + "borders", new XAttribute("count", "1"), new XElement(S + "border", new XElement(S + "left"), new XElement(S + "right"), new XElement(S + "top"), new XElement(S + "bottom"), new XElement(S + "diagonal"))),
            new XElement(S + "cellStyleXfs", new XAttribute("count", "1"), new XElement(S + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"))),
            new XElement(S + "cellXfs", new XAttribute("count", "1"), new XElement(S + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0")))));
        package.AddXmlPart("/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml", styles);
        package.AddRelationship("/xl/workbook.xml", PptxNames.Office + "styles", "/xl/styles.xml", "rId" + PptxNames.Text(names.Count + 1), external: false);
        return package;
    }

    /// <summary>A block of cells on a sheet, from 1, as a chart's formula names it.</summary>
    internal readonly record struct Range(string Sheet, int Left, int Top, int Right, int Bottom)
    {
        /// <summary>The range a formula such as <c>Sheet1!$B$2:$B$5</c> or <c>'My data'!A1</c> names, or null.</summary>
        public static Range? Parse(string? formula)
        {
            if (string.IsNullOrEmpty(formula))
            {
                return null;
            }

            string text = formula.Trim();
            if (text.StartsWith('(') && text.EndsWith(')'))
            {
                return null;
            }

            int bang = text.LastIndexOf('!');
            if (bang <= 0)
            {
                return null;
            }

            string sheet = text[..bang];
            if (sheet.Length >= 2 && sheet[0] == '\'' && sheet[^1] == '\'')
            {
                sheet = sheet[1..^1].Replace("''", "'", StringComparison.Ordinal);
            }

            string[] corners = text[(bang + 1)..].Split(':');
            if (corners.Length is < 1 or > 2 || Cell(corners[0]) is not (int left, int top) || Cell(corners[^1]) is not (int right, int bottom))
            {
                return null;
            }

            return new Range(sheet, Math.Min(left, right), Math.Min(top, bottom), Math.Max(left, right), Math.Max(top, bottom));
        }

        /// <summary>A cell's column and row from its A1 name, <c>$</c> signs allowed.</summary>
        public static (int Column, int Row)? Cell(string name)
        {
            int column = 0, row = 0, i = 0;
            name = name.Replace("$", "", StringComparison.Ordinal);
            for (; i < name.Length && char.IsAsciiLetter(name[i]); i++)
            {
                column = (column * 26) + (char.ToUpperInvariant(name[i]) - 'A' + 1);
                if (column > 16_384)
                {
                    return null;
                }
            }

            if (i == 0 || i == name.Length)
            {
                return null;
            }

            for (; i < name.Length; i++)
            {
                if (!char.IsAsciiDigit(name[i]))
                {
                    return null;
                }

                row = (row * 10) + (name[i] - '0');
                if (row > 1_048_576)
                {
                    return null;
                }
            }

            return row == 0 ? null : (column, row);
        }

        public static string Column(int column)
        {
            StringBuilder name = new();
            for (; column > 0; column = (column - 1) / 26)
            {
                name.Insert(0, (char)('A' + ((column - 1) % 26)));
            }

            return name.ToString();
        }

        public override string ToString()
        {
            bool plain = Sheet.Length > 0 && Sheet.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && !char.IsAsciiDigit(Sheet[0]);
            string sheet = plain ? Sheet : "'" + Sheet.Replace("'", "''", StringComparison.Ordinal) + "'";
            string start = "$" + Column(Left) + "$" + Top.ToString(CultureInfo.InvariantCulture);
            return Left == Right && Top == Bottom
                ? sheet + "!" + start
                : sheet + "!" + start + ":$" + Column(Right) + "$" + Bottom.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>A workbook's sheets, by name.</summary>
    private sealed class Book
    {
        private readonly PptxPackage package;
        private List<string>? shared;

        public Book(PptxPackage package)
        {
            this.package = package;
            WorkbookPart = package.Related("/", OfficeDocument);
            if (WorkbookPart is null)
            {
                return;
            }

            XmlPart workbook = package.Xml(WorkbookPart);
            foreach (XElement sheet in workbook.Root.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
            {
                if ((string?)sheet.Attribute("name") is { } name && (string?)sheet.Attribute(PptxNames.R + "id") is { } id
                    && package.Target(WorkbookPart.Name, id) is { } part && part.ContentType == SheetContentType)
                {
                    Sheets.Add(new Sheet(package, name, package.Xml(part), this));
                }
            }
        }

        public PackagePart? WorkbookPart { get; }

        /// <summary>The workbook's shared strings, read when a header cell needs one.</summary>
        public string? SharedString(int index)
        {
            if (shared is null)
            {
                shared = [];
                if (WorkbookPart is not null && package.Related(WorkbookPart.Name, PptxNames.Office + "sharedStrings") is { } part)
                {
                    foreach (XElement item in package.Xml(part).Root.Elements(S + "si"))
                    {
                        // A rich string's runs, its phonetic reading left out.
                        shared.Add(string.Concat(item.Element(S + "t") is { } t ? [t.Value] : item.Elements(S + "r").Select(r => (string?)r.Element(S + "t") ?? "")));
                    }
                }
            }

            return index >= 0 && index < shared.Count ? shared[index] : null;
        }

        public List<Sheet> Sheets { get; } = [];

        public Sheet? Sheet(string name) => Sheets.Find(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Grows tables over the data, and drops the calculation chain, which Excel makes again, as cells lost their formulas.</summary>
        public void Finish()
        {
            foreach (Sheet sheet in Sheets)
            {
                sheet.Finish();
            }

            if (WorkbookPart is not null)
            {
                foreach (OpcRelationship chain in package.Relationships(WorkbookPart.Name).Where(r => OpcRelationshipTypes.Same(r.Type, CalcChainRelationship)).ToList())
                {
                    package.RemoveRelationship(WorkbookPart.Name, chain.Id);
                    package.RemovePart(chain.TargetName);
                }
            }
        }
    }

    /// <summary>A worksheet's cells, set one by one.</summary>
    private sealed class Sheet(PptxPackage package, string name, XmlPart xml, Book book)
    {
        private readonly Dictionary<XElement, Numbered> cellsOf = [];
        private readonly List<Range> read = [];
        private (int Left, int Top, int Right, int Bottom)? covered;
        private Numbered? rows;

        public string Name { get; } = name;

        /// <summary>Notes the cells the chart reads, for a table over them to cover.</summary>
        public void Covered(Range range)
        {
            read.Add(range);
            covered = covered is { } c
                ? (Math.Min(c.Left, range.Left), Math.Min(c.Top, range.Top), Math.Max(c.Right, range.Right), Math.Max(c.Bottom, range.Bottom))
                : (range.Left, range.Top, range.Right, range.Bottom);
        }

        public void Set(int column, int row, double? value) =>
            Set(column, row, value is { } number && double.IsFinite(number) ? cell => cell.Add(new XElement(S + "v", number.ToString("R", CultureInfo.InvariantCulture))) : null);

        public void Set(int column, int row, string? text)
        {
            Set(column, row, text is null ? null : cell =>
            {
                cell.SetAttributeValue("t", "inlineStr");
                cell.Add(new XElement(S + "is", new XElement(S + "t", OpcPackageWriter.XmlSafe(text), text.Trim().Length != text.Length ? new XAttribute(XNamespace.Xml + "space", "preserve") : null)));
            });
        }

        /// <summary>
        /// Empties the cells of a range: only the ones the sheet has, so that a range far larger than its data costs nothing more.
        /// A cell that is styled stays, without its value.
        /// </summary>
        public void Clear(Range range)
        {
            foreach (XElement line in xml.Root.Element(S + "sheetData")?.Elements(S + "row") ?? [])
            {
                if (PptxNames.Long(line, "r") is not long row || row < range.Top || row > range.Bottom)
                {
                    continue;
                }

                bool emptied = false;
                List<XNode> kept = [];
                foreach (XNode node in line.Nodes())
                {
                    if (node is XElement cell && cell.Name == S + "c" && ColumnOf(cell) is int column && column >= range.Left && column <= range.Right)
                    {
                        emptied = true;
                        cell.Attribute("t")?.Remove();
                        cell.RemoveNodes();
                        if (cell.Attribute("s") is null)
                        {
                            continue;
                        }
                    }

                    kept.Add(node);
                }

                if (emptied)
                {
                    line.ReplaceNodes(kept);
                    cellsOf.Remove(line);
                    xml.MarkChanged();
                }
            }
        }

        private static int? ColumnOf(XElement cell) => Range.Cell((string?)cell.Attribute("r") ?? "") is (int column, _) ? column : null;

        private Numbered Rows(XElement data) => rows ??= new Numbered(data, S + "row", e => (int?)PptxNames.Long(e, "r"));

        private Numbered Cells(XElement line)
        {
            if (!cellsOf.TryGetValue(line, out Numbered? cells))
            {
                cellsOf[line] = cells = new Numbered(line, S + "c", ColumnOf);
            }

            return cells;
        }

        /// <summary>Sets a cell: its value and type taken away, then <paramref name="fill"/> given it; a cell with nothing to fill goes, unless it is styled.</summary>
        private void Set(int column, int row, Action<XElement>? fill)
        {
            XElement data = xml.Root.Element(S + "sheetData") ?? AddSheetData();
            Numbered lines = Rows(data);
            XElement? line = lines.Find(row);
            if (line is null && fill is not null)
            {
                line = lines.Add(row, new XElement(S + "row", new XAttribute("r", row)));
            }

            if (line is null)
            {
                return;
            }

            string reference = Range.Column(column) + row.ToString(CultureInfo.InvariantCulture);
            Numbered cells = Cells(line);
            XElement? cell = cells.Find(column);
            if (cell is null && fill is not null)
            {
                cell = cells.Add(column, new XElement(S + "c", new XAttribute("r", reference)));
            }

            if (cell is null)
            {
                return;
            }

            cell.Attribute("t")?.Remove();
            cell.RemoveNodes();
            if (fill is null)
            {
                if (cell.Attribute("s") is null)
                {
                    cell.Remove();
                    cells.Remove(column);
                }
            }
            else
            {
                fill(cell);
            }

            xml.MarkChanged();

            XElement AddSheetData()
            {
                XElement made = new(S + "sheetData");
                xml.Root.Add(made);
                return made;
            }
        }

        /// <summary>
        /// A table that holds the chart's data grows or shrinks to cover it, its columns named from its header row. A table
        /// the chart reads nothing of stays as it is, as do columns it does not read, and no table grows into another.
        /// </summary>
        public void Finish()
        {
            if (covered is not { } area)
            {
                return;
            }

            XElement? dimension = xml.Root.Element(S + "dimension");
            dimension?.SetAttributeValue("ref", "A1:" + Range.Column(Math.Max(area.Right, 1)) + area.Bottom.ToString(CultureInfo.InvariantCulture));
            List<(XmlPart Part, Range Cells)> tables = [];
            foreach (OpcRelationship link in package.Relationships(xml.Part.Name).Where(r => !r.External && OpcRelationshipTypes.Same(r.Type, TableRelationship)))
            {
                if (package.GetPart(link.TargetName) is { } part && package.Xml(part) is var found
                    && Range.Parse("x!" + ((string?)found.Root.Attribute("ref") ?? "")) is { } cells)
                {
                    tables.Add((found, cells));
                }
            }

            for (int t = 0; t < tables.Count; t++)
            {
                (XmlPart table, Range old) = tables[t];
                HashSet<int> columnsRead = [];
                foreach (Range range in read.Where(r => Meet(r, old)))
                {
                    for (int column = Math.Max(range.Left, old.Left); column <= Math.Min(range.Right, old.Right); column++)
                    {
                        columnsRead.Add(column);
                    }
                }

                if (columnsRead.Count == 0)
                {
                    continue;
                }

                // The table keeps its top left corner and its header row; it reaches to the data's far corner, but loses no
                // column, and no row while it holds a column that is not the chart's.
                int bottom = Math.Max(old.Top + 1, area.Bottom);
                Range grown = old with
                {
                    Right = Math.Max(old.Right, area.Right),
                    Bottom = columnsRead.Count == old.Right - old.Left + 1 ? bottom : Math.Max(old.Bottom, bottom),
                };
                if (Crowds(grown, t))
                {
                    grown = grown with { Right = old.Right };
                    if (Crowds(grown, t))
                    {
                        grown = grown with { Bottom = Math.Min(grown.Bottom, old.Bottom) };
                    }
                }

                tables[t] = (table, grown);
                string reference = Range.Column(grown.Left) + grown.Top.ToString(CultureInfo.InvariantCulture) + ":" + Range.Column(grown.Right) + grown.Bottom.ToString(CultureInfo.InvariantCulture);
                table.Root.SetAttributeValue("ref", reference);
                table.Root.Element(S + "autoFilter")?.SetAttributeValue("ref", reference);
                XElement columns = table.Root.Element(S + "tableColumns") ?? new XElement(S + "tableColumns");
                List<XElement> kept = [.. columns.Elements(S + "tableColumn")];
                int count = grown.Right - grown.Left + 1;
                HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
                List<XElement> made = [];
                for (int i = 0; i < count; i++)
                {
                    string header = Text(grown.Left + i, grown.Top) ?? "";
                    if (header.Length == 0 || !names.Add(header))
                    {
                        string fallback = (i < kept.Count ? (string?)kept[i].Attribute("name") : null) ?? "";
                        header = fallback.Length > 0 && names.Add(fallback) ? fallback : Unique(names, "Column" + (i + 1).ToString(CultureInfo.InvariantCulture));
                    }

                    // Excel wants the header cells to say what the columns are called.
                    Set(grown.Left + i, grown.Top, header);
                    XElement column = i < kept.Count ? new XElement(kept[i]) : new XElement(S + "tableColumn");
                    column.SetAttributeValue("id", (i + 1).ToString(CultureInfo.InvariantCulture));
                    column.SetAttributeValue("name", header);
                    made.Add(column);
                }

                columns.RemoveNodes();
                columns.Add(made);
                columns.SetAttributeValue("count", count.ToString(CultureInfo.InvariantCulture));
                table.MarkChanged();
            }

            bool Crowds(Range cells, int self) => tables.Where((other, i) => i != self && Meet(cells, other.Cells) && !Meet(tables[self].Cells, other.Cells)).Any();
        }

        private static bool Meet(Range one, Range other) =>
            one.Left <= other.Right && other.Left <= one.Right && one.Top <= other.Bottom && other.Top <= one.Bottom;

        private static string Unique(HashSet<string> names, string name)
        {
            string candidate = name;
            for (int n = 2; !names.Add(candidate); n++)
            {
                candidate = name + n.ToString(CultureInfo.InvariantCulture);
            }

            return candidate;
        }

        /// <summary>The text of a cell written inline or as a number, or null.</summary>
        private string? Text(int column, int row)
        {
            XElement? data = xml.Root.Element(S + "sheetData");
            XElement? cell = data is not null && Rows(data).Find(row) is { } line ? Cells(line).Find(column) : null;
            if (cell is null)
            {
                return null;
            }

            return (string?)cell.Attribute("t") switch
            {
                "inlineStr" => string.Concat(cell.Element(S + "is")?.Descendants(S + "t").Select(t => t.Value) ?? []),
                "s" => int.TryParse((string?)cell.Element(S + "v"), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? book.SharedString(index) : null,
                _ => (string?)cell.Element(S + "v"),
            };
        }
    }
    /// <summary>
    /// The rows of a sheet, or the cells of a row, by their numbers, read once: each is then found, or its place for a new one,
    /// at once however many there are.
    /// </summary>
    private sealed class Numbered
    {
        private readonly XElement parent;
        private readonly List<int> numbers = [];
        private readonly List<XElement> elements = [];

        public Numbered(XElement parent, XName name, Func<XElement, int?> numberOf)
        {
            this.parent = parent;
            foreach ((int number, XElement element) in parent.Elements(name).Select(e => (Number: numberOf(e), Element: e))
                .Where(p => p.Number is not null).Select(p => (p.Number!.Value, p.Element)).OrderBy(p => p.Value))
            {
                if (numbers.Count == 0 || numbers[^1] != number)
                {
                    numbers.Add(number);
                    elements.Add(element);
                }
            }
        }

        public XElement? Find(int number) => numbers.BinarySearch(number) is var at && at >= 0 ? elements[at] : null;

        /// <summary>Puts a child with a number none has after the one before it.</summary>
        public XElement Add(int number, XElement element)
        {
            int at = ~numbers.BinarySearch(number);
            if (at > 0)
            {
                elements[at - 1].AddAfterSelf(element);
            }
            else
            {
                parent.AddFirst(element);
            }

            numbers.Insert(at, number);
            elements.Insert(at, element);
            return element;
        }

        public void Remove(int number)
        {
            if (numbers.BinarySearch(number) is var at && at >= 0)
            {
                numbers.RemoveAt(at);
                elements.RemoveAt(at);
            }
        }
    }
}
