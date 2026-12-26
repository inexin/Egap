using System.Xml.Linq;

using Egap.Documents.Docx;
using Egap.Spreadsheets.Pivots;
using Egap.Spreadsheets.Xlsx;

namespace Egap.Spreadsheets;

/// <summary>
/// A pivot table of a worksheet, as an .xlsx file holds it: its definition, its cache of the source's values and the cells
/// it fills. <see cref="Refresh"/> reads the source again and lays the table out as Excel's Refresh does.
/// </summary>
/// <remarks>
/// Egap reads pivot tables from .xlsx, .xlsb and .xls files and keeps them when it saves, and makes new ones with
/// <see cref="PivotTableCollection.Add(CellAddress, string, PivotTableOptions, string?)"/>. A refresh works out
/// sums, counts, averages, maxima, minima, products, counts of numbers, standard deviations and variances with subtotals and
/// grand totals in the compact, outline, tabular and classic layouts, with page fields, hidden items and fields sorted by
/// their labels or by a value (equal values keep the field's order). A table that shows values as a share, difference, rank
/// or running total, has calculated fields or items, label, value or Top 10 filters, groups items, sorts by a value in a
/// particular row or column, has a field on its rows or columns twice or more than 256 fields on one of them, or reads
/// another workbook or a cube cannot be refreshed: see <see cref="CanRefresh"/>.
/// </remarks>
public sealed class PivotTable
{
    internal PivotTable(Worksheet worksheet, OpcPart part, PivotDefinition definition, PivotCache? cache)
    {
        Worksheet = worksheet;
        Part = part;
        Definition = definition;
        Cache = cache;
    }

    /// <summary>The pivot table's name, such as <c>PivotTable1</c>.</summary>
    public string Name => Definition.Name;

    /// <summary>The sheet the pivot table is on.</summary>
    public Worksheet Worksheet { get; }

    /// <summary>The cells the pivot table takes, without its page fields above it.</summary>
    public RangeAddress Range => Definition.Range;

    /// <summary>
    /// The range the pivot table's cache reads, such as <c>Data!A1:G61</c>, or the name of the table or defined name it
    /// reads; null when the source is not a range of the workbook.
    /// </summary>
    public string? Source => Cache?.SourceText;

    /// <summary>
    /// Whether <see cref="Refresh"/> can work the pivot table out again: its source is a range of the workbook and Egap knows
    /// everything it shows, as do the other pivot tables of its cache.
    /// </summary>
    public bool CanRefresh => Problem is null;

    internal OpcPart Part { get; }

    internal PivotDefinition Definition { get; set; }

    internal PivotCache? Cache { get; }

    /// <summary>Whether the pivot table was made in memory, so a save writes it, and its cache, as new parts.</summary>
    internal bool Made { get; init; }

    /// <summary>Whether a refresh changed the definition, so a save writes it again.</summary>
    internal bool Changed { get; set; }

    /// <summary>What the file holds about the table that its definition part does not, and that stops a refresh, or null.</summary>
    internal string? Unsupported { get; init; }

    /// <summary>Why the pivot table cannot be refreshed, or null.</summary>
    internal string? Problem => Cache is null
        ? "The pivot table's cache could not be read."
        : Cache.Problem ?? Cache.Tables.Select(t => t.Unsupported ?? t.Definition.Problem).FirstOrDefault(p => p is not null);

    /// <summary>
    /// Reads the pivot table's source again and lays out every pivot table that shares its cache, as Excel's Refresh does:
    /// new values become new items, the values the source no longer has stay as missing items, and the tables' cells are
    /// written again from their top left cells. Formulas in the source give the values they last calculated.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The pivot table cannot be refreshed (see <see cref="CanRefresh"/>), its source cannot be found or no longer has the
    /// cache's fields as its header row, a table would grow over another pivot table or off the sheet, a value sorted by is
    /// an error, or the source or the layout is far larger than a real table's (a source of over 4 million cells with less
    /// than one in 16 filled, over 8 million items with no data, over 268 million value cells or 16 million written cells).
    /// Nothing changes.
    /// </exception>
    public void Refresh()
    {
        if (Problem is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        Worksheet.Workbook.Pivots.Refresh(Cache!);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Name} ({Worksheet.Name}!{Range})";
}

/// <summary>The pivot tables and caches of a workbook read from an .xlsx file, read when first needed.</summary>
internal sealed class PivotModel
{
    private const string PivotTableType = "/pivotTable";
    private const string CacheDefinitionType = "/pivotCacheDefinition";

    private readonly Workbook book;
    private readonly Dictionary<Worksheet, List<PivotTable>> tables = [];

    private PivotModel(Workbook book) => this.book = book;

    public List<PivotCache> Caches { get; } = [];

    public static PivotModel Load(Workbook book)
    {
        PivotModel model = new(book);
        Dictionary<string, PivotCache?> caches = new(StringComparer.OrdinalIgnoreCase);
        if (book.Source is { } source)
        {
            foreach (Worksheet sheet in book.Worksheets)
            {
                if (sheet.Source is not { } sheetSource)
                {
                    continue;
                }

                foreach (OpcRelationship relationship in sheetSource.Part.Relationships)
                {
                    if (!relationship.External && relationship.Type.EndsWith(PivotTableType, StringComparison.Ordinal)
                        && source.Package.GetPart(relationship.TargetName) is { } part)
                    {
                        model.Add(sheet, source.Package, part, caches);
                    }
                }
            }
        }
        else if (book.MadePivots?.Invoke() is { } made)
        {
            // An XLS file's pivot tables, made into the parts an .xlsx file holds them in.
            foreach ((Worksheet sheet, OpcPart part, string? problem) in made.Tables)
            {
                model.Add(sheet, made.Package, part, caches, unsupported: problem);
            }
        }

        return model;
    }

    private PivotTable? Add(Worksheet sheet, OpcPackage package, OpcPart part, Dictionary<string, PivotCache?> caches, bool made = false, string? unsupported = null)
    {
        if (Xlsx.SafeXml.TryLoad(part) is not { Root: not null } document)
        {
            return null;
        }

        PivotDefinition definition = new(document);
        if (definition.Location is null)
        {
            return null;
        }

        PivotCache? cache = null;
        OpcRelationship? cacheRelationship = part.Relationships.FirstOrDefault(r => !r.External && r.Type.EndsWith(CacheDefinitionType, StringComparison.Ordinal));
        if (cacheRelationship is not null && !caches.TryGetValue(cacheRelationship.TargetName, out cache))
        {
            if (package.GetPart(cacheRelationship.TargetName) is { } cachePart && Xlsx.SafeXml.TryLoad(cachePart) is { Root: not null } cacheDocument)
            {
                cache = new PivotCache(package, cachePart, cacheDocument, book.Date1904) { Made = made };
                Caches.Add(cache);
            }

            caches[cacheRelationship.TargetName] = cache;
        }

        PivotTable table = new(sheet, part, definition, cache) { Made = made, Unsupported = unsupported };
        cache?.Tables.Add(table);
        if (!tables.TryGetValue(sheet, out List<PivotTable>? list))
        {
            tables[sheet] = list = [];
        }

        list.Add(table);
        return table;
    }

    /// <summary>
    /// Makes a new pivot table and its cache, and lays it out with a refresh. Nothing stays when a part of it fails.
    /// </summary>
    /// <exception cref="ArgumentException">The options or the name are not ones Excel takes.</exception>
    /// <exception cref="InvalidOperationException">The table would overlap another pivot table or go off the sheet.</exception>
    public PivotTable Create(Worksheet sheet, CellAddress location, XElement worksheetSource, Worksheet sourceSheet, RangeAddress sourceRange, PivotTableOptions options, string? name)
    {
        ArgumentNullException.ThrowIfNull(options);
        name ??= NextName();
        if (name.Trim().Length == 0 || name.Length > 255)
        {
            throw new ArgumentException("A pivot table's name is from 1 to 255 characters.", nameof(name));
        }

        if (Tables(sheet).Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException($"The sheet already has a pivot table named {name}.", nameof(name));
        }

        string[] names = PivotBuilder.FieldNames(sourceSheet, sourceRange);

        // Filters take a row each above the table, with a row between, as Excel puts them.
        int pageRows = options.Filters.Count > 0 ? options.Filters.Count + 1 : 0;
        if (location.Row + pageRows >= CellAddress.MaxRows)
        {
            throw new InvalidOperationException("The pivot table would go off the sheet.");
        }

        CellAddress anchor = new(location.Row + pageRows, location.Column);
        int cacheId = NextCacheId();
        XDocument tableDocument = PivotBuilder.TableDefinition(name, cacheId, names, options, anchor, book);
        XDocument cacheDocument = PivotBuilder.CacheDefinition(worksheetSource, names, sourceSheet, sourceRange, book);
        (OpcPackage package, OpcPart part) = PivotBuilder.Package(cacheDocument, PivotBuilder.EmptyRecords(), tableDocument, new Egap.Documents.DocumentLimits());
        PivotTable table = Add(sheet, package, part, [], made: true) ?? throw new InvalidOperationException("The pivot table could not be made.");
        try
        {
            Refresh(table.Cache!);
        }
        catch
        {
            tables[sheet].Remove(table);
            Caches.Remove(table.Cache!);
            throw;
        }

        return table;
    }

    private string NextName()
    {
        HashSet<string> taken = new(tables.Values.SelectMany(t => t).Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
        for (int n = 1; ; n++)
        {
            string name = "PivotTable" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!taken.Contains(name))
            {
                return name;
            }
        }
    }

    /// <summary>A cache id no cache of the workbook has.</summary>
    private int NextCacheId()
    {
        int max = tables.Values.SelectMany(t => t).Select(t => t.Definition.CacheId).DefaultIfEmpty(0).Max();
        if (book.Source?.WorkbookXml.Root is { } workbook)
        {
            XNamespace ns = workbook.Name.Namespace;
            foreach (XElement cache in workbook.Element(ns + "pivotCaches")?.Elements(ns + "pivotCache") ?? [])
            {
                max = Math.Max(max, Xlsx.XlsxNames.Int((string?)cache.Attribute("cacheId"), 0));
            }
        }

        return max + 1;
    }

    public IReadOnlyList<PivotTable> Tables(Worksheet sheet) => tables.TryGetValue(sheet, out List<PivotTable>? list) ? list : [];

    /// <summary>
    /// Refreshes a cache and lays out its tables: everything is worked out first, so a failure changes nothing.
    /// </summary>
    public void Refresh(PivotCache cache)
    {
        List<PivotTable> members = [.. cache.Tables.Where(t => book.Worksheets.Any(s => s == t.Worksheet))];
        if (members.Select(t => t.Unsupported ?? t.Definition.Problem).FirstOrDefault(p => p is not null) is { } invalid)
        {
            throw new InvalidOperationException(invalid);
        }

        HashSet<int> axisFields = [];
        foreach (PivotTable table in members)
        {
            axisFields.UnionWith(table.Definition.RowFields.Concat(table.Definition.ColumnFields).Where(f => f >= 0));
            axisFields.UnionWith(table.Definition.PageFields.Select(p => p.Field));
            axisFields.UnionWith(table.Definition.Fields.Select((f, i) => (f, i)).Where(p => p.f.ItemsElement is not null).Select(p => p.i));
        }

        PivotCacheData data = cache.Read(book, axisFields);
        List<(PivotTable Table, PivotDefinition Definition, PivotLayout Layout)> plans = [];
        foreach (PivotTable table in members)
        {
            XDocument document = new(table.Definition.Document);
            if (data.OldFields is { } oldFields)
            {
                PivotDefinition.RemapFields(document, oldFields);
            }

            PivotDefinition copy = new(document);
            if (copy.Problem is { } problem)
            {
                throw new InvalidOperationException(problem);
            }

            plans.Add((table, copy, PivotLayout.Build(copy, data, cache.Fields, book)));
        }

        // A table may not grow over another; Excel refuses such a refresh too.
        foreach ((PivotTable table, _, PivotLayout layout) in plans)
        {
            foreach (PivotTable other in Tables(table.Worksheet))
            {
                if (other == table)
                {
                    continue;
                }

                List<RangeAddress> taken = plans.FirstOrDefault(p => p.Table == other).Layout is { } planned
                    ? Areas(planned.Range, planned.PageAreas)
                    : Areas(other.Range, PageAreas(other.Definition));
                if (Areas(layout.Range, layout.PageAreas).Any(a => taken.Any(a.Intersects)))
                {
                    throw new InvalidOperationException($"The pivot table {table.Name} would overlap the pivot table {other.Name}.");
                }
            }
        }

        SlicerModel? slicers = SlicerModel.ForRefresh(book);
        cache.Apply(data, book);

        // Every old area is cleared before any table is written, as one table may grow into cells another no longer takes.
        foreach ((PivotTable table, _, _) in plans)
        {
            foreach (RangeAddress old in Areas(table.Range, PageAreas(table.Definition)))
            {
                table.Worksheet.Range(old).ClearContents();
            }
        }

        foreach ((PivotTable table, PivotDefinition definition, PivotLayout layout) in plans)
        {
            Worksheet sheet = table.Worksheet;
            CellAddress anchor = table.Range.First;
            foreach ((int row, int column, CellValue value, string? format) in layout.Cells)
            {
                Cell cell = sheet[anchor.Row + row, anchor.Column + column];
                cell.Value = value;
                if (format is not null && cell.NumberFormat != format)
                {
                    cell.NumberFormat = format;
                }
            }

            foreach ((int row, int column, int indent) in layout.LeftLabels)
            {
                Cell cell = sheet[anchor.Row + row, anchor.Column + column];
                CellAlignment alignment = cell.Style.Alignment;
                if (alignment.Horizontal != CellHorizontalAlignment.Left || alignment.Indent != indent)
                {
                    cell.Style = cell.Style with { Alignment = alignment with { Horizontal = CellHorizontalAlignment.Left, Indent = indent } };
                }
            }

            definition.Range = layout.Range;
            table.Definition = definition;
            table.Changed = true;
        }

        // Slicer caches number their items as the pivot cache does, so they follow its new numbers.
        slicers?.Renumber(cache, data);

        // "Autofit column widths on update": Excel fits each of the table's columns to the table's own cells, as its style
        // shows them, with room for the buttons beside the fields' captions.
        Printing.TextMeter? meter = null;
        foreach ((PivotTable table, PivotDefinition definition, PivotLayout layout) in plans)
        {
            if (!XlsxNames.Bool((string?)definition.Root.Attribute("useAutoFormatting"), false))
            {
                continue;
            }

            meter ??= new Printing.TextMeter(book);
            Worksheet sheet = table.Worksheet;
            Printing.PivotFormats? formats = Printing.PivotFormats.For(sheet);
            CellAddress anchor = layout.Range.First;
            HashSet<CellAddress> buttons = [.. layout.Buttons.Select(b => new CellAddress(anchor.Row + b.Row, anchor.Column + b.Column))];
            HashSet<CellAddress> expanders = [.. layout.ExpandButtons.Select(b => new CellAddress(anchor.Row + b.Row, anchor.Column + b.Column))];
            RangeAddress area = layout.Range;
            int first = layout.PageAreas.Count > 0 ? Math.Min(layout.PageAreas.Min(p => p.First.Row), area.First.Row) : area.First.Row;
            for (int column = area.First.Column; column <= area.Last.Column; column++)
            {
                sheet.AutoFitColumn(column, first, area.Last.Row, meter, formats is null ? null : formats.Style,
                    (row, c) => buttons.Contains(new CellAddress(row, c)) ? Worksheet.FilterButton
                        : expanders.Contains(new CellAddress(row, c)) ? Printing.PivotFormats.ExpandButton : 0);
            }

            // Column fields in outline or tabular form give all their items' columns the widest one's width.
            List<int> columnFields = [.. definition.ColumnFields.Where(f => f >= 0)];
            if (columnFields.Count > 0 && columnFields.All(f => !definition.Fields[f].Compact))
            {
                int firstData = area.First.Column + XlsxNames.Int((string?)definition.Location?.Attribute("firstDataCol"), 1);
                int lastData = area.Last.Column - (definition.ColumnGrandTotals ? 1 : 0);
                double widest = 0;
                for (int column = firstData; column <= lastData; column++)
                {
                    widest = Math.Max(widest, sheet.Columns[column].Width ?? 0);
                }

                for (int column = firstData; column <= lastData && widest > 0; column++)
                {
                    sheet.ColumnSpans.Change(column, span => span.Width = widest);
                }
            }
        }
    }

    /// <summary>The parts a save writes again, with their new XML.</summary>
    public IEnumerable<(OpcPart Part, XDocument Document)> ChangedParts()
    {
        foreach (PivotCache cache in Caches.Where(c => !c.Made))
        {
            if (cache.Changed)
            {
                yield return (cache.DefinitionPart, cache.Definition);
            }

            if (cache.NewRecords is { } records && cache.RecordsPart is { } part)
            {
                yield return (part, records);
            }
        }

        foreach (PivotTable table in tables.Values.SelectMany(t => t).Where(t => !t.Made))
        {
            if (table.Changed)
            {
                yield return (table.Part, table.Definition.Document);
            }
        }
    }

    private static List<RangeAddress> Areas(RangeAddress range, IReadOnlyList<RangeAddress> pages) => [range, .. pages];

    /// <summary>Where a table's page fields are: each one's caption and item above it.</summary>
    private static List<RangeAddress> PageAreas(PivotDefinition definition)
    {
        CellAddress anchor = definition.Range.First;
        return [.. definition.PageCells()
            .Where(c => anchor.Row + c.Row >= 0 && anchor.Column + c.Column < CellAddress.MaxColumns)
            .Select(c => new RangeAddress(anchor.Row + c.Row, anchor.Column + c.Column, anchor.Row + c.Row, Math.Min(anchor.Column + c.Column + 1, CellAddress.MaxColumns - 1)))];
    }
}
