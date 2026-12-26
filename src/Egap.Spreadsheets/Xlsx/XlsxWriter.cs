using System.Text;
using System.Xml;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Docx;
using Egap.Spreadsheets.Formulas;
using Egap.Spreadsheets.Storage;

namespace Egap.Spreadsheets.Xlsx;

/// <summary>
/// Writes a <see cref="Workbook"/> as an XLSX, XLSM, XLTX or XLTM package. The workbook, worksheet, style and shared string
/// parts are written from the model; a loaded workbook's other parts are copied as they were, with their relationships, and
/// parts nothing points at any more (a removed sheet's, the calculation chain, macros in a file without them) are left out.
/// </summary>
internal static class XlsxWriter
{
    private const string OfficeDocument = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
    private const string VbaProject = "http://schemas.microsoft.com/office/2006/relationships/vbaProject";
    private const string ThemeType = "application/vnd.openxmlformats-officedocument.theme+xml";

    public static void Write(Workbook book, Stream stream, WorkbookFormat format)
    {
        WorkbookSource? source = book.Source;
        if (book.Worksheets.Count == 0 && (source is null || source.KeptSheets.Count == 0))
        {
            throw new InvalidOperationException("A workbook file needs at least one sheet; add one before saving.");
        }

        Dictionary<string, OutPart> parts = new(StringComparer.OrdinalIgnoreCase);
        List<string> order = [];
        void Add(OutPart part)
        {
            if (!parts.ContainsKey(part.Name))
            {
                order.Add(part.Name);
            }

            parts[part.Name] = part;
        }

        List<OpcRelationship> packageRels;
        string workbookName;
        List<OpcRelationship> workbookRels;
        if (source is not null)
        {
            foreach (OpcPart part in source.Package.Parts)
            {
                if (!part.IsRelationships && !part.Name.Equals("/[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                {
                    Add(new OutPart(part.Name, part.ContentType, part.Data, [.. part.Relationships]));
                }
            }

            // Pivot tables and caches a refresh or an edit changed.
            foreach ((OpcPart part, XDocument document) in book.Pivots.ChangedParts())
            {
                Add(new OutPart(part.Name, part.ContentType, XmlBytes(document), [.. part.Relationships]));
            }

            packageRels = [.. source.Package.Relationships];
            workbookName = source.WorkbookPart.Name;
            bool macros = format is WorkbookFormat.Xlsm or WorkbookFormat.Xltm;
            workbookRels = [.. source.WorkbookPart.Relationships.Where(r =>
                !XlsxNames.SameType(r.Type, XlsxNames.WorksheetRelationship)
                && !XlsxNames.SameType(r.Type, XlsxNames.SharedStringsRelationship)
                && !XlsxNames.SameType(r.Type, XlsxNames.CalcChainRelationship)
                && !XlsxNames.SameType(r.Type, XlsxNames.StylesRelationship)
                && (macros || !XlsxNames.SameType(r.Type, VbaProject)))];
        }
        else
        {
            workbookName = "/xl/workbook.xml";
            packageRels = [new OpcRelationship("rId1", OfficeDocument, "xl/workbook.xml", false, workbookName)];
            workbookRels = [];
        }

        // The styles and shared strings parts keep their names; new ones go where Excel puts them.
        string stylesName = RelatedName(source, XlsxNames.StylesRelationship) ?? FreeName(parts, "/xl/styles.xml");
        string stringsName = RelatedName(source, XlsxNames.SharedStringsRelationship) ?? FreeName(parts, "/xl/sharedStrings.xml");
        HashSet<string> usedIds = [.. workbookRels.Select(r => r.Id)];
        foreach (Worksheet sheet in book.Worksheets)
        {
            if (sheet.Source is { } kept)
            {
                usedIds.Add(kept.RelationshipId);
            }
        }

        int nextId = 1;
        string NextId()
        {
            for (int i = nextId; ; i++)
            {
                nextId = i;
                string id = "rId" + XlsxNames.Integer(i);
                if (usedIds.Add(id))
                {
                    return id;
                }
            }
        }

        // The theme of a file whose parts were not kept: the colours the styles name are its own.
        if (source is null && book.KeptTheme is { } theme && IsXml(theme.Data))
        {
            const string themeName = "/xl/theme/theme1.xml";
            List<OpcRelationship> pictures = [];
            foreach ((string id, string type, string name, string contentType, byte[] data) in theme.Pictures)
            {
                Add(new OutPart(name, contentType, data, []));
                pictures.Add(new OpcRelationship(id, type, RelativeTarget(themeName, name), false, name));
            }

            Add(new OutPart(themeName, ThemeType, theme.Data, pictures));
            workbookRels.Add(new OpcRelationship(NextId(), OpcRelationshipTypes.Theme, RelativeTarget(workbookName, themeName), false, themeName));
        }

        // A dynamic array formula set through the API is marked with cell metadata that says so.
        int spillMark = 0;
        if (book.Worksheets.Any(s => s.HasTypedSpill))
        {
            string metadataName = RelatedName(source, XlsxNames.SheetMetadataRelationship) ?? FreeName(parts, "/xl/metadata.xml");
            bool known = parts.TryGetValue(metadataName, out OutPart? oldMetadata);
            (byte[] metadata, spillMark) = SpillMetadata.Mark(oldMetadata?.Data);
            Add(new OutPart(metadataName, XlsxNames.SheetMetadataType, metadata, oldMetadata?.Relationships ?? []));
            if (!known)
            {
                workbookRels.Add(new OpcRelationship(NextId(), XlsxNames.SheetMetadataRelationship, RelativeTarget(workbookName, metadataName), false, metadataName));
            }
        }

        // Where the tabs the file opened on are now, when the sheets have been moved about.
        OpenTabs? openTabs = source is null ? null : FindOpenTabs(book, source);

        // Worksheets.
        StringMap strings = new(book.SharedStrings);
        Dictionary<Worksheet, string> sheetIds = [];
        SheetObjectState objectState = new(book);
        SheetObjectParts objectParts = new(parts.ContainsKey, (name, type, data, rels) => Add(new OutPart(name, type, data, rels)));
        foreach (ChartSheet page in book.ChartSheets)
        {
            if (page.LoadedChart is { IsChanged: true } edited && page.ChartPart is { } chartPart)
            {
                ChartCells.Fill(edited, book);
                Add(new OutPart(chartPart.Name, chartPart.ContentType, edited.ToBytes(), [.. chartPart.Relationships]));
            }
        }

        // Chart sheets made in memory, such as an XLS file's: a chartsheet part, its drawing and its chart.
        Dictionary<ChartSheet, string> newChartSheets = [];
        foreach (ChartSheet page in book.ChartSheets)
        {
            if (!page.IsNew || page.LoadedChart is not { } made)
            {
                continue;
            }

            ChartCells.Fill(made, book);
            string chartName = FreeSheetName(parts, "/xl/charts/chart");
            Add(new OutPart(chartName, Documents.Charts.Chart.ContentType, made.ToBytes(), []));
            string drawingName = FreeSheetName(parts, "/xl/drawings/drawing");
            Add(new OutPart(drawingName, ChartSheetDrawingType, OpcPackageWriter.Serialize(ChartSheetDrawing()), [new OpcRelationship("rId1", Documents.Charts.Chart.Relationship, RelativeTarget(drawingName, chartName), false, chartName)]));
            string pageName = FreeSheetName(parts, "/xl/chartsheets/sheet");
            Add(new OutPart(pageName, ChartsheetType, OpcPackageWriter.Serialize(ChartSheetPart()), [new OpcRelationship("rId1", SheetObjectReader.DrawingRelationship, RelativeTarget(pageName, drawingName), false, drawingName)]));
            string pageId = NextId();
            newChartSheets[page] = pageId;
            workbookRels.Add(new OpcRelationship(pageId, XlsxNames.ChartsheetRelationship, RelativeTarget(workbookName, pageName), false, pageName));
        }

        // Pivot tables made in memory, such as an XLS file's or those made in code: each cache's definition and records once,
        // then the tables.
        Dictionary<Pivots.PivotCache, (string Name, int Id)> newCaches = [];
        List<(int CacheId, string RelationshipId)> pivotCaches = [];
        int sheetNumber = 0;
        foreach (Worksheet sheet in book.Worksheets)
        {
            string name;
            string id;
            List<OpcRelationship> rels;
            if (sheet.Source is { } kept)
            {
                name = kept.Part.Name;
                id = kept.RelationshipId;
                rels = [.. kept.Part.Relationships];
            }
            else
            {
                name = FreeSheetName(parts);
                id = NextId();
                rels = [];
            }

            sheetIds[sheet] = id;
            List<(string Name, XElement Element)> objects = SheetObjectWriter.Write(sheet, ++sheetNumber, name, rels, objectParts, objectState);
            foreach (PivotTable table in sheet.PivotTables)
            {
                if (source is null || table.Made)
                {
                    if (table.Cache is not { } cache)
                    {
                        continue;
                    }

                    if (!newCaches.TryGetValue(cache, out (string Name, int Id) made))
                    {
                        made = (WritePivotCache(cache, parts, Add), table.Definition.CacheId);
                        newCaches[cache] = made;
                        string cacheRelationship = NextId();
                        pivotCaches.Add((made.Id, cacheRelationship));
                        workbookRels.Add(new OpcRelationship(cacheRelationship, PivotCacheRelationship, RelativeTarget(workbookName, made.Name), false, made.Name));
                    }

                    string tableName = FreeSheetName(parts, "/xl/pivotTables/pivotTable");
                    Add(new OutPart(tableName, table.Part.ContentType, XmlBytes(table.Definition.Document),
                        [new OpcRelationship("rId1", PivotCacheRelationship, "../pivotCache/" + made.Name[(made.Name.LastIndexOf('/') + 1)..], false, made.Name)]));
                    string tableId = "rId" + XlsxNames.Integer(rels.Count + 1);
                    for (int n = rels.Count + 2; rels.Any(r => r.Id == tableId); n++)
                    {
                        tableId = "rId" + XlsxNames.Integer(n);
                    }

                    rels.Add(new OpcRelationship(tableId, PivotTableRelationship, "../pivotTables/" + tableName[(tableName.LastIndexOf('/') + 1)..], false, tableName));
                }
            }

            Add(new OutPart(name, XlsxNames.WorksheetType, WorksheetPartWriter.Write(sheet, strings, objects, spillMark, selected: sheet == openTabs?.Select), rels));
            workbookRels.Add(new OpcRelationship(id, XlsxNames.WorksheetRelationship, RelativeTarget(workbookName, name), false, name));
        }

        Add(new OutPart(stylesName, XlsxNames.StylesType, OpcPackageWriter.Serialize(XlsxStyles.Write(book.Styles, objectState.NewDifferentials)), []));
        workbookRels.Add(new OpcRelationship(NextId(), XlsxNames.StylesRelationship, RelativeTarget(workbookName, stylesName), false, stylesName));
        if (strings.Count > 0)
        {
            List<OpcRelationship> stringRels = parts.TryGetValue(stringsName, out OutPart? oldStrings) ? oldStrings.Relationships : [];
            Add(new OutPart(stringsName, XlsxNames.SharedStringsType, strings.Write(), stringRels));
            workbookRels.Add(new OpcRelationship(NextId(), XlsxNames.SharedStringsRelationship, RelativeTarget(workbookName, stringsName), false, stringsName));
        }

        // Linked books made in memory, such as an ODS file's, get parts of their own; a package's own links save as they were.
        List<string> linkIds = [];
        if (source is null)
        {
            foreach (ExternalBook external in book.ExternalBooks)
            {
                string linkName = FreeSheetName(parts, "/xl/externalLinks/externalLink");
                string linkId = NextId();
                linkIds.Add(linkId);
                List<OpcRelationship> linkRels = external.DataLink is null
                    ? [new OpcRelationship("rId1", XlsxNames.ExternalLinkPathRelationship, external.Target ?? "", true, external.Target ?? "")]
                    : external.OleSource is { } oleFile ? [new OpcRelationship("rId1", XlsxNames.OleObjectRelationship, oleFile, true, oleFile)] : [];
                Add(new OutPart(linkName, XlsxNames.ExternalLinkType, OpcPackageWriter.Serialize(ExternalLinkPart(external)), linkRels));
                workbookRels.Add(new OpcRelationship(linkId, XlsxNames.ExternalLinkRelationship, RelativeTarget(workbookName, linkName), false, linkName));
            }
        }

        XDocument workbookXml = WorkbookPart(book, sheetIds, linkIds, newChartSheets, pivotCaches, openTabs);
        if (book.SlicersIfLoaded is { } slicers)
        {
            // Slicer caches name their pivot tables by the sheets' tab ids, which the workbook part has just given out.
            XElement workbookRoot = workbookXml.Root!;
            XNamespace ns = workbookRoot.Name.Namespace;
            Dictionary<string, int> tabIds = [];
            foreach (XElement tab in workbookRoot.Element(ns + "sheets")?.Elements(ns + "sheet") ?? [])
            {
                if ((string?)tab.Attribute(XlsxNames.R + "id") is { } relationshipId)
                {
                    tabIds[relationshipId] = XlsxNames.Int((string?)tab.Attribute("sheetId"), 0);
                }
            }

            Dictionary<Worksheet, int> tabs = sheetIds.Where(s => tabIds.ContainsKey(s.Value)).ToDictionary(s => s.Key, s => tabIds[s.Value]);
            slicers.WriteWorkbook(workbookRoot, workbookRels, NextId, workbookName, stem => FreeSheetName(parts, stem), (name, type, data, rels) => Add(new OutPart(name, type, data, rels)), tabs);
        }

        Add(new OutPart(workbookName, XlsxNames.WorkbookType(format), OpcPackageWriter.Serialize(workbookXml), workbookRels));

        // Everything the package's relationships still reach, in the order the parts came.
        HashSet<string> reached = new(StringComparer.OrdinalIgnoreCase);
        Queue<string> next = new();
        foreach (OpcRelationship relationship in packageRels)
        {
            Reach(relationship, "/");
        }

        while (next.TryDequeue(out string? name))
        {
            foreach (OpcRelationship relationship in parts[name].Relationships)
            {
                Reach(relationship, name);
            }
        }

        void Reach(OpcRelationship relationship, string from)
        {
            if (relationship.External)
            {
                return;
            }

            string target = OpcPackage.ResolveTarget(from, relationship.Target);
            if (parts.ContainsKey(target) && reached.Add(target))
            {
                next.Enqueue(target);
            }
        }

        OpcPackageWriter writer = new();
        foreach (OpcRelationship relationship in packageRels)
        {
            writer.AddRelationship("/", relationship.Id, relationship.Type, relationship.Target, relationship.External);
        }

        foreach (string name in order)
        {
            if (!reached.Contains(name))
            {
                continue;
            }

            OutPart part = parts[name];
            writer.AddPart(part.Name, part.ContentType, part.Data);
            foreach (OpcRelationship relationship in part.Relationships)
            {
                if (relationship.External || reached.Contains(OpcPackage.ResolveTarget(part.Name, relationship.Target)))
                {
                    writer.AddRelationship(part.Name, relationship.Id, relationship.Type, relationship.Target, relationship.External);
                }
            }
        }

        writer.Save(stream);
    }

    /// <summary>Whether a theme kept as its bytes is XML, so that the saved workbook opens.</summary>
    private static bool IsXml(byte[] data)
    {
        try
        {
            SafeXml.Load(data, new DocumentLimits());
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static string? RelatedName(WorkbookSource? source, string type) =>
        source?.WorkbookPart.Relationships.FirstOrDefault(r => !r.External && XlsxNames.SameType(r.Type, type))?.TargetName;

    private static string FreeName(Dictionary<string, OutPart> parts, string name) => parts.ContainsKey(name) ? FreeSheetName(parts, name[..^4]) : name;

    private static string FreeSheetName(Dictionary<string, OutPart> parts, string stem = "/xl/worksheets/sheet")
    {
        for (int i = 1; ; i++)
        {
            string name = stem + XlsxNames.Integer(i) + ".xml";
            if (!parts.ContainsKey(name))
            {
                return name;
            }
        }
    }

    /// <summary>A part name relative to the folder of <paramref name="from"/>, as relationships give targets.</summary>
    private static string RelativeTarget(string from, string to)
    {
        string folder = from[..(from.LastIndexOf('/') + 1)];
        return to.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? to[folder.Length..] : to;
    }

    private const string PivotTableRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/pivotTable";
    private const string PivotCacheRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/pivotCacheDefinition";

    /// <summary>A pivot cache made in memory as new parts: its definition, and its records with the definition's other links.</summary>
    private static string WritePivotCache(Pivots.PivotCache cache, Dictionary<string, OutPart> parts, Action<OutPart> add)
    {
        string name = FreeSheetName(parts, "/xl/pivotCache/pivotCacheDefinition");
        List<OpcRelationship> rels = [];
        foreach (OpcRelationship relationship in cache.DefinitionPart.Relationships)
        {
            if (relationship.External)
            {
                rels.Add(relationship);
            }
            else if (cache.RecordsPart is { } records && relationship.TargetName.Equals(records.Name, StringComparison.OrdinalIgnoreCase))
            {
                string recordsName = FreeSheetName(parts, "/xl/pivotCache/pivotCacheRecords");
                add(new OutPart(recordsName, records.ContentType, cache.NewRecords is { } changed ? XmlBytes(changed) : records.Data, []));
                rels.Add(new OpcRelationship(relationship.Id, relationship.Type, RelativeTarget(name, recordsName), false, recordsName));
            }
        }

        add(new OutPart(name, cache.DefinitionPart.ContentType, XmlBytes(cache.Definition), rels));
        return name;
    }

    private const string ChartsheetType = "application/vnd.openxmlformats-officedocument.spreadsheetml.chartsheet+xml";
    private const string ChartSheetDrawingType = "application/vnd.openxmlformats-officedocument.drawing+xml";

    /// <summary>A new chart sheet's part: zoomed to fit the window, with Excel's default margins, and its drawing.</summary>
    private static XDocument ChartSheetPart()
    {
        XNamespace ns = XlsxNames.Main;
        return new XDocument(new XElement(ns + "chartsheet", new XAttribute(XNamespace.Xmlns + "r", XlsxNames.RUri),
            new XElement(ns + "sheetPr"),
            new XElement(ns + "sheetViews", new XElement(ns + "sheetView", new XAttribute("zoomScale", "100"), new XAttribute("workbookViewId", "0"), new XAttribute("zoomToFit", "1"))),
            new XElement(ns + "pageMargins", new XAttribute("left", "0.7"), new XAttribute("right", "0.7"), new XAttribute("top", "0.75"), new XAttribute("bottom", "0.75"), new XAttribute("header", "0.3"), new XAttribute("footer", "0.3")),
            new XElement(ns + "drawing", new XAttribute(XlsxNames.R + "id", "rId1"))));
    }

    /// <summary>A new chart sheet's drawing: the chart's frame over the whole sheet.</summary>
    private static XDocument ChartSheetDrawing()
    {
        XNamespace xdr = SheetObjectReader.Xdr, a = SheetObjectReader.A, c = SheetObjectReader.C;
        return new XDocument(new XElement(xdr + "wsDr", new XAttribute(XNamespace.Xmlns + "xdr", xdr.NamespaceName), new XAttribute(XNamespace.Xmlns + "a", a.NamespaceName),
            new XElement(xdr + "absoluteAnchor",
                new XElement(xdr + "pos", new XAttribute("x", "0"), new XAttribute("y", "0")),
                new XElement(xdr + "ext", new XAttribute("cx", "8667750"), new XAttribute("cy", "6286500")),
                new XElement(xdr + "graphicFrame", new XAttribute("macro", ""),
                    new XElement(xdr + "nvGraphicFramePr",
                        new XElement(xdr + "cNvPr", new XAttribute("id", "2"), new XAttribute("name", "Chart 1")),
                        new XElement(xdr + "cNvGraphicFramePr", new XElement(a + "graphicFrameLocks", new XAttribute("noGrp", "1")))),
                    new XElement(xdr + "xfrm", new XElement(a + "off", new XAttribute("x", "0"), new XAttribute("y", "0")), new XElement(a + "ext", new XAttribute("cx", "0"), new XAttribute("cy", "0"))),
                    new XElement(a + "graphic", new XElement(a + "graphicData", new XAttribute("uri", c.NamespaceName),
                        new XElement(c + "chart", new XAttribute(XNamespace.Xmlns + "c", c.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", XlsxNames.RUri), new XAttribute(XlsxNames.R + "id", "rId1"))))),
                new XElement(xdr + "clientData"))));
    }

    private static XDocument WorkbookPart(Workbook book, Dictionary<Worksheet, string> sheetIds, List<string> linkIds, Dictionary<ChartSheet, string> newChartSheets, List<(int CacheId, string RelationshipId)> pivotCaches, OpenTabs? tabs)
    {
        XNamespace ns = XlsxNames.Main;
        WorkbookSource? source = book.Source;
        XElement root = source is not null
            ? new XElement(source.WorkbookXml.Root!)
            : new XElement(ns + "workbook", new XAttribute(XNamespace.Xmlns + "r", XlsxNames.RUri),
                new XElement(ns + "bookViews", new XElement(ns + "workbookView")),
                new XElement(ns + "calcPr", new XAttribute("calcId", "191029")));

        XlsxProtection.WriteWorkbook(book.Protection, root);

        // The date system.
        XElement? workbookPr = root.Element(ns + "workbookPr");
        if (book.Date1904 || workbookPr?.Attribute("date1904") is not null)
        {
            if (workbookPr is null)
            {
                workbookPr = new XElement(ns + "workbookPr");
                WorkbookOrder.Place(root, workbookPr);
            }

            workbookPr.SetAttributeValue("date1904", book.Date1904 ? "1" : null);
        }

        // The sheets in tab order, kept sheets after the worksheet they came after.
        List<KeptSheet> keptSheets = source?.KeptSheets ?? [];
        Dictionary<Worksheet, int> positions = [];
        Dictionary<KeptSheet, int> keptPositions = [];
        XElement sheets = new(ns + "sheets");
        int sheetId = Math.Max(
            book.Worksheets.Select(s => s.Source?.SheetId ?? 0).DefaultIfEmpty(0).Max(),
            keptSheets.Select(k => XlsxNames.Int((string?)k.Element.Attribute("sheetId"), 0)).DefaultIfEmpty(0).Max());
        HashSet<int> usedSheetIds = [];
        void AddKept(Func<KeptSheet, bool> match)
        {
            foreach (KeptSheet kept in keptSheets)
            {
                if (!keptPositions.ContainsKey(kept) && match(kept))
                {
                    keptPositions[kept] = sheets.Elements().Count();
                    sheets.Add(new XElement(kept.Element));
                }
            }
        }

        void AddNew(Func<ChartSheet, bool> match)
        {
            foreach ((ChartSheet page, string pageId) in newChartSheets)
            {
                if (match(page) && !sheets.Elements().Any(e => (string?)e.Attribute(XlsxNames.R + "id") == pageId))
                {
                    int id = ++sheetId;
                    usedSheetIds.Add(id);
                    sheets.Add(new XElement(ns + "sheet", new XAttribute("name", page.Name), new XAttribute("sheetId", XlsxNames.Integer(id)),
                        page.Visibility == SheetVisibility.Visible ? null : new XAttribute("state", page.Visibility == SheetVisibility.Hidden ? "hidden" : "veryHidden"),
                        new XAttribute(XlsxNames.R + "id", pageId)));
                }
            }
        }

        AddKept(k => k.After is null);
        AddNew(page => page.After is null);
        foreach (Worksheet sheet in book.Worksheets)
        {
            int id = sheet.Source?.SheetId ?? 0;
            if (id <= 0 || !usedSheetIds.Add(id))
            {
                id = ++sheetId;
                usedSheetIds.Add(id);
            }

            positions[sheet] = sheets.Elements().Count();
            XElement element = new(ns + "sheet", new XAttribute("name", sheet.Name), new XAttribute("sheetId", XlsxNames.Integer(id)));
            if (sheet.Visibility != SheetVisibility.Visible)
            {
                element.Add(new XAttribute("state", sheet.Visibility == SheetVisibility.Hidden ? "hidden" : "veryHidden"));
            }

            element.Add(new XAttribute(XlsxNames.R + "id", sheetIds[sheet]));
            sheets.Add(element);
            AddKept(k => k.After == sheet);
            AddNew(page => page.After == sheet);
        }

        AddKept(_ => true);
        AddNew(_ => true);
        WorkbookOrder.Place(root, sheets);

        if (pivotCaches.Count > 0)
        {
            // The file's own caches stay, and the new ones follow them.
            IEnumerable<XElement> kept = root.Element(ns + "pivotCaches")?.Elements(ns + "pivotCache").Select(e => new XElement(e)).ToList() ?? [];
            WorkbookOrder.Place(root, new XElement(ns + "pivotCaches", kept, pivotCaches.Select(p =>
                new XElement(ns + "pivotCache", new XAttribute("cacheId", XlsxNames.Integer(p.CacheId)), new XAttribute(XlsxNames.R + "id", p.RelationshipId)))));
        }

        if (linkIds.Count > 0)
        {
            WorkbookOrder.Place(root, new XElement(ns + "externalReferences",
                linkIds.Select(id => new XElement(ns + "externalReference", new XAttribute(XlsxNames.R + "id", id)))));
        }

        // The defined names, local ones pointing at the sheets' new positions.
        XElement names = new(ns + "definedNames");
        foreach (DefinedName name in book.Names)
        {
            XElement element = new(ns + "definedName", new XAttribute("name", name.Name));
            if (name.Sheet is { } sheet && positions.TryGetValue(sheet, out int position))
            {
                element.Add(new XAttribute("localSheetId", XlsxNames.Integer(position)));
            }
            else if (name.KeptScope >= 0 && name.KeptScope < keptSheets.Count)
            {
                element.Add(new XAttribute("localSheetId", XlsxNames.Integer(keptPositions[keptSheets[name.KeptScope]])));
            }
            else if (name.Sheet is not null)
            {
                continue;
            }

            if (name.Hidden)
            {
                element.Add(new XAttribute("hidden", "1"));
            }

            if (name.Comment is not null)
            {
                element.Add(new XAttribute("comment", XlsxNames.Encode(name.Comment)));
            }

            if (name.Extra is not null)
            {
                element.Add(name.Extra);
            }

            element.Add(new XText(XlsxNames.Encode(name.Typed ? FormulaPrinter.StoredForm(name.Formula, default, dynamic: true, book) : name.Formula)));
            names.Add(element);
        }

        if (names.HasElements)
        {
            WorkbookOrder.Place(root, names);
        }
        else
        {
            root.Element(ns + "definedNames")?.Remove();
        }

        // The tab Excel opens on must be a sheet that is there.
        int count = sheets.Elements().Count();
        foreach (XElement view in root.Element(ns + "bookViews")?.Elements(ns + "workbookView") ?? [])
        {
            foreach (string attribute in (ReadOnlySpan<string>)["activeTab", "firstSheet"])
            {
                if (view.Attribute(attribute) is { } tab && XlsxNames.Int(tab.Value, 0) >= count)
                {
                    tab.Value = XlsxNames.Integer(count - 1);
                }
            }
        }

        if (tabs is { } open)
        {
            // By the sheet's identity, so that a sheet inserted, moved or removed does not change which tab is open.
            int PlaceOfId(int id) => sheets.Elements().ToList().FindIndex(e => XlsxNames.Int((string?)e.Attribute("sheetId"), 0) == id);
            int active = open.Active is { } shown ? positions[shown] : open.ActiveId > 0 ? PlaceOfId(open.ActiveId) : -1;
            int first = open.FirstId > 0 ? PlaceOfId(open.FirstId) : -1;
            XElement? view = root.Element(ns + "bookViews")?.Element(ns + "workbookView");
            if (view is null && active > 0)
            {
                view = new XElement(ns + "workbookView");
                WorkbookOrder.Place(root, new XElement(ns + "bookViews", view));
            }

            if (view is not null && active >= 0 && (active > 0 || view.Attribute("activeTab") is not null))
            {
                view.SetAttributeValue("activeTab", XlsxNames.Integer(active));
            }

            if (view is not null && first >= 0)
            {
                view.SetAttributeValue("firstSheet", XlsxNames.Integer(first));
            }
        }
        else if (book.Worksheets.FirstOrDefault(s => s.Visibility == SheetVisibility.Visible && s.View.Selected) is { } selected && positions[selected] > 0)
        {
            // A workbook that is not from an XLSX file opens on its first selected sheet.
            root.Element(ns + "bookViews")!.Element(ns + "workbookView")!.SetAttributeValue("activeTab", XlsxNames.Integer(positions[selected]));
        }

        WriteCalculation(book, root);

        return new XDocument(root);
    }

    /// <summary>
    /// The tab a file opened on: the worksheet, or the sheet id of another kind of sheet; the sheet id of the first tab it
    /// showed, or 0; and the worksheet to mark selected because it takes the place of one that is gone or hidden.
    /// </summary>
    private readonly record struct OpenTabs(Worksheet? Active, int ActiveId, int FirstId, Worksheet? Select);

    private static OpenTabs FindOpenTabs(Workbook book, WorkbookSource source)
    {
        XElement root = source.WorkbookXml.Root!;
        XNamespace ns = root.Name.Namespace;
        List<XElement> file = [.. root.Element(ns + "sheets")?.Elements(ns + "sheet") ?? []];
        XElement? view = root.Element(ns + "bookViews")?.Element(ns + "workbookView");
        int IdAt(int place) => (uint)place < (uint)file.Count ? XlsxNames.Int((string?)file[place].Attribute("sheetId"), 0) : 0;
        int active = Math.Max(0, XlsxNames.Int((string?)view?.Attribute("activeTab"), 0));
        int activeId = IdAt(active);
        int first = XlsxNames.Int((string?)view?.Attribute("firstSheet"), 0);
        int firstId = first > 0 ? IdAt(first) : 0;

        List<Worksheet> sheets = [.. book.Worksheets];
        static bool Shown(Worksheet sheet) => sheet.Visibility == SheetVisibility.Visible;
        Worksheet? held = activeId > 0 ? sheets.Find(s => s.Source?.SheetId == activeId) : null;
        if (held is not null && Shown(held))
        {
            // Kept, unless code has unselected it and selected another.
            Worksheet? other = held.View.Selected ? null : sheets.Find(s => Shown(s) && s.View.Selected);
            return new(other ?? held, 0, firstId, null);
        }

        if (held is null && source.KeptSheets.Any(k => XlsxNames.Int((string?)k.Element.Attribute("sheetId"), 0) == activeId && k.Element.Attribute("state") is null))
        {
            return new(null, activeId, firstId, null);
        }

        // Gone or hidden: the first selected sheet, else the one nearest its place.
        Worksheet? next = sheets.Find(s => Shown(s) && s.View.Selected)
            ?? sheets.Skip(Math.Min(active, sheets.Count - 1)).FirstOrDefault(Shown) ?? sheets.FindLast(Shown);
        return new(next, 0, firstId, next);
    }

    /// <summary>
    /// The calculation settings into <c>calcPr</c>: an attribute is written when its value differs from the default or the
    /// file had it. Changed formulas or values make the results Excel saved stale, so it is told to calculate again on open.
    /// </summary>
    private static void WriteCalculation(Workbook book, XElement root)
    {
        XNamespace ns = XlsxNames.Main;
        CalculationSettings settings = book.Calculation;
        XElement? calcPr = root.Element(ns + "calcPr");
        bool stale = book.ChangeCount > 0 && book.Worksheets.Any(s => s.Formulas.Count > 0);
        bool custom = settings.Mode != CalculationMode.Automatic || settings.Iterate || settings.MaxIterations != 100
            || settings.MaxChange != 0.001 || !settings.FullPrecision || !settings.Concurrent;
        if (calcPr is null)
        {
            if (!stale && !custom)
            {
                return;
            }

            calcPr = new XElement(ns + "calcPr");
            WorkbookOrder.Place(root, calcPr);
        }

        void Set(string name, string? value, bool isDefault)
        {
            if (!isDefault || calcPr.Attribute(name) is not null)
            {
                calcPr.SetAttributeValue(name, value);
            }
        }

        Set("calcMode", settings.Mode switch
        {
            CalculationMode.Manual => "manual",
            CalculationMode.AutomaticExceptTables => "autoNoTable",
            _ => "auto",
        }, settings.Mode == CalculationMode.Automatic);
        Set("iterate", settings.Iterate ? "1" : "0", !settings.Iterate);
        Set("iterateCount", XlsxNames.Integer(settings.MaxIterations), settings.MaxIterations == 100);
        Set("iterateDelta", XlsxNames.Number(settings.MaxChange), settings.MaxChange == 0.001);
        Set("fullPrecision", settings.FullPrecision ? "1" : "0", settings.FullPrecision);
        Set("concurrentCalc", settings.Concurrent ? "1" : "0", settings.Concurrent);
        if (stale)
        {
            calcPr.SetAttributeValue("fullCalcOnLoad", "1");
        }
    }

    /// <summary>A part to write: its name, content type, bytes and relationships (targets as written).</summary>
    /// <summary>A linked book's part (ECMA-376 Part 1, 18.14): its sheets' names and the values kept for them.</summary>
    private static XDocument ExternalLinkPart(ExternalBook external)
    {
        XNamespace ns = XlsxNames.Main;
        if (external.DataLink is { } link)
        {
            XElement made = new(link);
            if (external.OleSource is not null)
            {
                made.Add(new XAttribute(XlsxNames.R + "id", "rId1"));
            }

            return new XDocument(new XElement(ns + "externalLink", new XAttribute(XNamespace.Xmlns + "r", XlsxNames.RUri), made));
        }

        XElement names = new(ns + "sheetNames");
        XElement data = new(ns + "sheetDataSet");
        for (int index = 0; index < external.MadeSheets.Count; index++)
        {
            Worksheet sheet = external.MadeSheets[index];
            names.Add(new XElement(ns + "sheetName", new XAttribute("val", sheet.Name)));
            XElement sheetData = new(ns + "sheetData", new XAttribute("sheetId", XlsxNames.Integer(index)));
            XElement? row = null;
            if (sheet.Store.Bounds() is { } bounds)
            {
                foreach ((int r, int c) in sheet.Store.Occupied(bounds))
                {
                    CellValue value = sheet.GetValue(r, c);
                    (string? type, string text) = value.Kind switch
                    {
                        CellValueKind.Number => ((string?)null, value.Number.ToString("R", System.Globalization.CultureInfo.InvariantCulture)),
                        CellValueKind.Text => ("str", value.Text),
                        CellValueKind.Boolean => ("b", value.Boolean ? "1" : "0"),
                        CellValueKind.Error => ("e", value.ToString()),
                        _ => ("", ""),
                    };
                    if (type == "")
                    {
                        continue;
                    }

                    string number = XlsxNames.Integer(r + 1);
                    if (row is null || (string?)row.Attribute("r") != number)
                    {
                        row = new XElement(ns + "row", new XAttribute("r", number));
                        sheetData.Add(row);
                    }

                    XElement cell = new(ns + "cell", new XAttribute("r", new CellAddress(r, c).ToString()));
                    if (type is not null)
                    {
                        cell.Add(new XAttribute("t", type));
                    }

                    cell.Add(new XElement(ns + "v", text));
                    row.Add(cell);
                }
            }

            data.Add(sheetData);
        }

        return new XDocument(new XElement(ns + "externalLink", new XAttribute(XNamespace.Xmlns + "r", XlsxNames.RUri),
            new XElement(ns + "externalBook", new XAttribute(XlsxNames.R + "id", "rId1"), names, DefinedNames(external, ns), data)));
    }

    private static XElement? DefinedNames(ExternalBook external, XNamespace ns) => external.MadeNames.Count == 0 ? null : new XElement(ns + "definedNames",
        external.MadeNames.Select(n => new XElement(ns + "definedName", new XAttribute("name", XlsxNames.Encode(n.Name)),
            n.RefersTo is { } refersTo ? new XAttribute("refersTo", "=" + XlsxNames.Encode(refersTo)) : null,
            n.Sheet is { } sheet ? new XAttribute("sheetId", XlsxNames.Integer(sheet)) : null)));

    /// <summary>A part's XML as UTF-8 without a byte order mark, as Excel writes its parts.</summary>
    private static byte[] XmlBytes(XDocument document)
    {
        using MemoryStream stream = new();
        using (System.Xml.XmlWriter writer = System.Xml.XmlWriter.Create(stream, new System.Xml.XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false) }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    private sealed record OutPart(string Name, string ContentType, byte[] Data, List<OpcRelationship> Relationships);
}

/// <summary>
/// The shared strings a save writes: only those cells use, numbered in the order the sheets first use them (18.4.9).
/// </summary>
internal sealed class StringMap(SharedStringTable table)
{
    private int[] map = new int[table.Count];
    private readonly List<int> used = [];
    private int references;

    public int Count => used.Count;

    /// <summary>The index a cell's string has in the part written.</summary>
    public int Map(int index)
    {
        references++;
        if (index >= map.Length)
        {
            // A string added while saving, such as a table's header written from its column name.
            Array.Resize(ref map, Math.Max(index + 1, table.Count));
        }

        int mapped = map[index] - 1;
        if (mapped < 0)
        {
            mapped = used.Count;
            used.Add(index);
            map[index] = mapped + 1;
        }

        return mapped;
    }

    public byte[] Write()
    {
        using MemoryStream output = new();
        using (XmlWriter writer = XmlWriter.Create(output, WorksheetPartWriter.Settings))
        {
            writer.WriteStartDocument(standalone: true);
            writer.WriteStartElement("sst", XlsxNames.MainUri);
            writer.WriteAttributeString("count", XlsxNames.Integer(references));
            writer.WriteAttributeString("uniqueCount", XlsxNames.Integer(used.Count));
            foreach (int index in used)
            {
                if (table.Rich(index) is { } rich)
                {
                    rich.WriteTo(writer);
                    continue;
                }

                writer.WriteStartElement("si", XlsxNames.MainUri);
                WorksheetPartWriter.WriteText(writer, "t", table[index]);
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        return output.ToArray();
    }
}

/// <summary>
/// Writes a worksheet part (18.3.1.99): the elements the model holds, from the file's own where it had them, the file's other
/// elements in their places, and the cells streamed row by row.
/// </summary>
internal static class WorksheetPartWriter
{
    public static readonly XmlWriterSettings Settings = new() { Encoding = new UTF8Encoding(false), Indent = false, NewLineHandling = NewLineHandling.Entitize };

    private static readonly XNamespace Ns = XlsxNames.Main;

    public static byte[] Write(Worksheet sheet, StringMap strings, List<(string Name, XElement Element)>? objects = null, int spillMark = 0, bool selected = false)
    {
        SheetSource? source = sheet.Source;
        List<(double Rank, XElement? Element)> elements = [];
        void Add(string name, XElement? element)
        {
            if (element is not null)
            {
                elements.Add((WorksheetOrder.Rank(name), element));
            }
        }

        Add("sheetPr", SheetProperties(sheet));
        Add("dimension", new XElement(Ns + "dimension", new XAttribute("ref", sheet.UsedRange?.Address.ToString() ?? "A1")));
        Add("sheetViews", SheetViews(sheet, selected));
        Add("sheetFormatPr", SheetFormat(sheet));
        Add("cols", Columns(sheet));
        elements.Add((WorksheetOrder.Rank("sheetData"), null));
        Add("sheetProtection", XlsxProtection.WriteSheet(sheet.Protection, Ns));
        Add("protectedRanges", XlsxProtection.WriteRanges(sheet.Protection, Ns));
        if (sheet.MergedCells.Count > 0)
        {
            Add("mergeCells", new XElement(Ns + "mergeCells", new XAttribute("count", XlsxNames.Integer(sheet.MergedCells.Count)),
                sheet.MergedCells.Select(r => new XElement(Ns + "mergeCell", new XAttribute("ref", r.ToString())))));
        }

        PageSetupElements(sheet.PageSetup, Add);
        foreach ((string name, XElement element) in objects ?? [])
        {
            Add(name, element);
        }

        // A kept element the objects write again (a drawing the reader could not read, when a picture is added) gives way.
        HashSet<string> written = [.. (objects ?? []).Select(o => o.Name)];
        elements.AddRange(sheet.Kept.Where(k => !(XlsxNames.IsMain(k.Element.Name.NamespaceName) && written.Contains(k.Element.Name.LocalName)))
            .Select(k => (k.Rank, (XElement?)k.Element)));

        using MemoryStream output = new();
        using (XmlWriter writer = XmlWriter.Create(output, Settings))
        {
            writer.WriteStartDocument(standalone: true);
            writer.WriteStartElement("worksheet", XlsxNames.MainUri);
            if (source is null)
            {
                writer.WriteAttributeString("xmlns", "r", null, XlsxNames.RUri);
            }
            else
            {
                foreach (XAttribute attribute in source.RootAttributes)
                {
                    if (attribute.IsNamespaceDeclaration)
                    {
                        if (attribute.Name.Namespace == XNamespace.Xmlns)
                        {
                            writer.WriteAttributeString("xmlns", attribute.Name.LocalName, null, attribute.Value);
                        }
                    }
                    else
                    {
                        writer.WriteAttributeString(attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value);
                    }
                }
            }

            foreach ((double _, XElement? element) in elements.OrderBy(e => e.Rank))
            {
                if (element is null)
                {
                    WriteSheetData(writer, sheet, strings, spillMark);
                }
                else
                {
                    element.WriteTo(writer);
                }
            }

            writer.WriteEndElement();
        }

        return output.ToArray();
    }

    internal static void WriteText(XmlWriter writer, string name, string text)
    {
        writer.WriteStartElement(name, XlsxNames.MainUri);
        if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]) || text.Contains('\n', StringComparison.Ordinal)))
        {
            writer.WriteAttributeString("xml", "space", null, "preserve");
        }

        writer.WriteString(XlsxNames.Encode(text));
        writer.WriteEndElement();
    }

    private static XElement Patch(XElement? source, string name) => source is null ? new XElement(Ns + name) : new XElement(source);

    private static void Set(XElement element, string name, string? value) => element.SetAttributeValue(name, value);

    private static string? Flag(bool value, bool fallback) => value == fallback ? null : value ? "1" : "0";

    private static XElement? SheetProperties(Worksheet sheet)
    {
        XElement element = Patch(sheet.Source?.SheetProperties ?? sheet.ConvertedProperties, "sheetPr");
        element.Element(Ns + "tabColor")?.Remove();
        if (sheet.TabColor is { } color)
        {
            element.AddFirst(XlsxStyles.WriteColor("tabColor", color));
        }

        XElement? setup = element.Element(Ns + "pageSetUpPr");
        if (sheet.PageSetup.FitToPage || setup is not null)
        {
            if (setup is null)
            {
                setup = new XElement(Ns + "pageSetUpPr");
                element.Add(setup);
            }

            Set(setup, "fitToPage", sheet.PageSetup.FitToPage ? "1" : null);
            if (!setup.HasAttributes && !setup.HasElements)
            {
                setup.Remove();
            }
        }

        return element.HasAttributes || element.HasElements ? element : null;
    }

    private static XElement SheetViews(Worksheet sheet, bool selected)
    {
        SheetView model = sheet.View;
        XElement views = Patch(sheet.Source?.SheetViews, "sheetViews");
        XElement? view = views.Element(Ns + "sheetView");
        if (view is null)
        {
            view = new XElement(Ns + "sheetView", new XAttribute("workbookViewId", "0"));
            views.AddFirst(view);
        }

        Set(view, "showGridLines", Flag(model.ShowGridLines, true));
        Set(view, "showRowColHeaders", Flag(model.ShowHeadings, true));
        Set(view, "showZeros", Flag(model.ShowZeros, true));
        Set(view, "showFormulas", Flag(model.ShowFormulas, false));
        Set(view, "rightToLeft", Flag(model.RightToLeft, false));
        Set(view, "tabSelected", Flag(model.Selected || selected, false));
        Set(view, "zoomScale", model.ZoomScale == 100 ? null : XlsxNames.Integer(model.ZoomScale));
        if (sheet.Source?.SheetViews is null || (model.FrozenRows, model.FrozenColumns) != model.SourceFrozen)
        {
            view.Elements(Ns + "pane").Remove();
            view.Elements(Ns + "selection").Remove();
            if (model.FrozenRows > 0 || model.FrozenColumns > 0)
            {
                string pane = (model.FrozenRows > 0, model.FrozenColumns > 0) switch
                {
                    (true, true) => "bottomRight",
                    (true, false) => "bottomLeft",
                    _ => "topRight",
                };
                XElement element = new(Ns + "pane");
                if (model.FrozenColumns > 0)
                {
                    element.Add(new XAttribute("xSplit", XlsxNames.Integer(model.FrozenColumns)));
                }

                if (model.FrozenRows > 0)
                {
                    element.Add(new XAttribute("ySplit", XlsxNames.Integer(model.FrozenRows)));
                }

                // The view's own first cell is where the frozen part starts: a scrolled position would hide the rows above it.
                view.SetAttributeValue("topLeftCell", null);
                element.Add(
                    new XAttribute("topLeftCell", new CellAddress(model.FrozenRows, model.FrozenColumns).ToString()),
                    new XAttribute("activePane", pane),
                    new XAttribute("state", "frozen"));
                view.AddFirst(element, new XElement(Ns + "selection", new XAttribute("pane", pane)));
            }
        }

        return views;
    }

    private static XElement SheetFormat(Worksheet sheet)
    {
        XElement element = Patch(sheet.Source?.SheetFormat ?? sheet.ConvertedFormat, "sheetFormatPr");
        double height = sheet.DefaultRowHeight ?? XlsxNamesDefaults.RowHeight(element);
        Set(element, "defaultRowHeight", XlsxNames.Number(height));
        // Without customHeight Excel takes the default height from the normal font, whatever the file says.
        Set(element, "customHeight", sheet.DefaultRowHeight is not null && !sheet.DefaultRowFollowsFont ? "1" : null);

        Set(element, "defaultColWidth", sheet.DefaultColumnWidth is { } width ? XlsxNames.Number(width) : null);
        int rowOutline = sheet.RowRecords.Values.Select(r => r.OutlineLevel).DefaultIfEmpty(0).Max();
        int columnOutline = sheet.ColumnSpans.Spans.Select(s => s.OutlineLevel).DefaultIfEmpty(0).Max();
        Set(element, "outlineLevelRow", rowOutline > 0 ? XlsxNames.Integer(rowOutline) : null);
        Set(element, "outlineLevelCol", columnOutline > 0 ? XlsxNames.Integer(columnOutline) : null);
        return element;
    }

    private static XElement? Columns(Worksheet sheet)
    {
        if (sheet.ColumnSpans.Spans.Count == 0)
        {
            return null;
        }

        XElement cols = new(Ns + "cols");
        foreach (ColumnSpan span in sheet.ColumnSpans.Spans)
        {
            XElement col = new(Ns + "col", new XAttribute("min", XlsxNames.Integer(span.First + 1)), new XAttribute("max", XlsxNames.Integer(span.Last + 1)));
            bool custom = !double.IsNaN(span.Width);
            col.Add(new XAttribute("width", XlsxNames.Number(custom ? span.Width : sheet.DefaultColumnWidth ?? 9.140625)));
            if (span.Style >= 0)
            {
                col.Add(new XAttribute("style", XlsxNames.Integer(span.Style)));
            }

            if (span.Hidden)
            {
                col.Add(new XAttribute("hidden", "1"));
            }

            if (span.Extra is not null)
            {
                col.Add(span.Extra.Select(a => new XAttribute(a)));
            }

            if (custom && col.Attribute("customWidth") is null)
            {
                col.Add(new XAttribute("customWidth", "1"));
            }

            if (span.OutlineLevel > 0)
            {
                col.Add(new XAttribute("outlineLevel", XlsxNames.Integer(span.OutlineLevel)));
            }

            if (span.Collapsed)
            {
                col.Add(new XAttribute("collapsed", "1"));
            }

            cols.Add(col);
        }

        return cols;
    }

    private static void PageSetupElements(PageSetup page, Action<string, XElement?> add)
    {
        XElement options = Patch(page.SourcePrintOptions, "printOptions");
        Set(options, "horizontalCentered", Flag(page.CenterHorizontally, false));
        Set(options, "verticalCentered", Flag(page.CenterVertically, false));
        Set(options, "headings", Flag(page.PrintHeadings, false));
        Set(options, "gridLines", Flag(page.PrintGridLines, false));
        add("printOptions", options.HasAttributes ? options : null);

        XElement margins = Patch(page.SourceMargins, "pageMargins");
        Set(margins, "left", XlsxNames.Number(page.LeftMargin));
        Set(margins, "right", XlsxNames.Number(page.RightMargin));
        Set(margins, "top", XlsxNames.Number(page.TopMargin));
        Set(margins, "bottom", XlsxNames.Number(page.BottomMargin));
        Set(margins, "header", XlsxNames.Number(page.HeaderMargin));
        Set(margins, "footer", XlsxNames.Number(page.FooterMargin));
        add("pageMargins", margins);

        XElement setup = Patch(page.SourcePageSetup, "pageSetup");
        Set(setup, "paperSize", page.PaperSize is { } paper ? XlsxNames.Integer(paper) : null);
        Set(setup, "scale", page.Scale is { } scale ? XlsxNames.Integer(scale) : null);
        Set(setup, "firstPageNumber", page.FirstPageNumber is { } first ? XlsxNames.Integer(first) : null);
        Set(setup, "fitToWidth", page.FitToWidth == 1 ? null : XlsxNames.Integer(page.FitToWidth));
        Set(setup, "fitToHeight", page.FitToHeight == 1 ? null : XlsxNames.Integer(page.FitToHeight));
        Set(setup, "pageOrder", page.PageOrder == PrintPageOrder.OverThenDown ? "overThenDown" : null);
        Set(setup, "orientation", page.Orientation switch
        {
            PrintOrientation.Portrait => "portrait",
            PrintOrientation.Landscape => "landscape",
            _ => null,
        });
        Set(setup, "useFirstPageNumber", page.FirstPageNumber is null ? null : "1");
        add("pageSetup", setup.HasAttributes ? setup : null);

        XElement headerFooter = Patch(page.SourceHeaderFooter, "headerFooter");
        SetChild(headerFooter, "oddHeader", page.Header);
        SetChild(headerFooter, "oddFooter", page.Footer);
        add("headerFooter", headerFooter.HasAttributes || headerFooter.HasElements ? headerFooter : null);
        add("rowBreaks", Breaks("rowBreaks", page.RowBreaks, page.SourceRowBreaks, CellAddress.MaxColumns - 1));
        add("colBreaks", Breaks("colBreaks", page.ColumnBreaks, page.SourceColumnBreaks, CellAddress.MaxRows - 1));
    }

    /// <summary>
    /// rowBreaks or colBreaks for the manual breaks: the file's element as it was while its manual breaks are the same, else
    /// one brk per break reaching across the sheet (ECMA-376 Part 1, 18.3.1.73 and 18.3.1.14).
    /// </summary>
    private static XElement? Breaks(string name, PageBreakCollection breaks, XElement? source, int max)
    {
        if (source is not null)
        {
            IEnumerable<int> read = source.Elements(Ns + "brk")
                .Where(b => XlsxNames.Bool((string?)b.Attribute("man"), false))
                .Select(b => XlsxNames.Int((string?)b.Attribute("id"), 0))
                .Where(id => id > 0)
                .Distinct()
                .Order();
            if (read.SequenceEqual(breaks))
            {
                return source;
            }
        }

        if (breaks.Count == 0)
        {
            return null;
        }

        string count = XlsxNames.Integer(breaks.Count);
        return new XElement(Ns + name, new XAttribute("count", count), new XAttribute("manualBreakCount", count),
            breaks.Select(id => new XElement(Ns + "brk", new XAttribute("id", XlsxNames.Integer(id)), new XAttribute("max", XlsxNames.Integer(max)), new XAttribute("man", "1"))));
    }

    /// <summary>The children of headerFooter in CT_HeaderFooter's order (ECMA-376 Part 1, 18.3.1.46).</summary>
    private static readonly string[] HeaderFooterOrder = ["oddHeader", "oddFooter", "evenHeader", "evenFooter", "firstHeader", "firstFooter"];

    /// <summary>Sets, adds in its schema place, or removes a child of headerFooter.</summary>
    private static void SetChild(XElement parent, string name, string? value)
    {
        XElement? child = parent.Element(Ns + name);
        if (value is null)
        {
            child?.Remove();
        }
        else if (child is not null)
        {
            child.Value = value;
        }
        else
        {
            int rank = Array.IndexOf(HeaderFooterOrder, name);
            XElement added = new(Ns + name, value);
            XElement? next = parent.Elements().FirstOrDefault(e => e.Name.Namespace == Ns && Array.IndexOf(HeaderFooterOrder, e.Name.LocalName) > rank);
            if (next is null)
            {
                parent.Add(added);
            }
            else
            {
                next.AddBeforeSelf(added);
            }
        }
    }

    private static void WriteSheetData(XmlWriter writer, Worksheet sheet, StringMap strings, int spillMark)
    {
        writer.WriteStartElement("sheetData", XlsxNames.MainUri);
        HashSet<string> masters = SharedMasters(sheet);
        int[] recordRows = [.. sheet.RowRecords.Keys.Order()];
        int nextRecord = 0;
        int openRow = -1;
        char[] reference = new char[16];
        if (sheet.Store.Bounds() is { } bounds)
        {
            foreach ((int row, int column) in sheet.Store.Occupied(bounds))
            {
                if (row != openRow)
                {
                    if (openRow >= 0)
                    {
                        writer.WriteEndElement();
                    }

                    while (nextRecord < recordRows.Length && recordRows[nextRecord] < row)
                    {
                        WriteRowStart(writer, sheet, recordRows[nextRecord++]);
                        writer.WriteEndElement();
                    }

                    if (nextRecord < recordRows.Length && recordRows[nextRecord] == row)
                    {
                        nextRecord++;
                    }

                    WriteRowStart(writer, sheet, row);
                    openRow = row;
                }

                WriteCell(writer, sheet, row, column, strings, masters, reference, spillMark);
            }
        }

        if (openRow >= 0)
        {
            writer.WriteEndElement();
        }

        while (nextRecord < recordRows.Length)
        {
            WriteRowStart(writer, sheet, recordRows[nextRecord++]);
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    /// <summary>The shared indexes of the shared formulas whose first cell still holds them; cells sharing any other are written as values.</summary>
    private static HashSet<string> SharedMasters(Worksheet sheet)
    {
        HashSet<string> masters = [];
        foreach (FormulaEntry entry in sheet.Formulas.Entries)
        {
            if (entry.Text.Length > 0 && entry.Attributes is { } attributes && IsShared(attributes) && Attribute(attributes, "si") is { } si)
            {
                masters.Add(si);
            }
        }

        return masters;
    }

    private static bool IsShared(XAttribute[] attributes) => Attribute(attributes, "t") == "shared";

    private static string? Attribute(XAttribute[] attributes, string name)
    {
        foreach (XAttribute attribute in attributes)
        {
            if (attribute.Name.LocalName == name && attribute.Name.Namespace == XNamespace.None)
            {
                return attribute.Value;
            }
        }

        return null;
    }

    private static void WriteRowStart(XmlWriter writer, Worksheet sheet, int row)
    {
        writer.WriteStartElement("row", XlsxNames.MainUri);
        writer.WriteAttributeString("r", XlsxNames.Integer(row + 1));
        if (!sheet.RowRecords.TryGetValue(row, out RowRecord? record))
        {
            return;
        }

        bool height = !double.IsNaN(record.Height);
        if (record.Style >= 0)
        {
            writer.WriteAttributeString("s", XlsxNames.Integer(record.Style));
            writer.WriteAttributeString("customFormat", "1");
        }

        if (height)
        {
            writer.WriteAttributeString("ht", XlsxNames.Number(record.Height));
        }

        if (record.Hidden)
        {
            writer.WriteAttributeString("hidden", "1");
        }

        if (height)
        {
            writer.WriteAttributeString("customHeight", "1");
        }

        if (record.OutlineLevel > 0)
        {
            writer.WriteAttributeString("outlineLevel", XlsxNames.Integer(record.OutlineLevel));
        }

        if (record.Collapsed)
        {
            writer.WriteAttributeString("collapsed", "1");
        }

        foreach (XAttribute attribute in record.Extra ?? [])
        {
            if (height && attribute.Name.LocalName is "ht" or "customHeight" && attribute.Name.Namespace == XNamespace.None)
            {
                continue;
            }

            writer.WriteAttributeString(attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value);
        }
    }

    private static void WriteCell(XmlWriter writer, Worksheet sheet, int row, int column, StringMap strings, HashSet<string> masters, char[] reference, int spillMark)
    {
        ref readonly CellRecord record = ref sheet.Store.Get(row, column);
        writer.WriteStartElement("c", XlsxNames.MainUri);
        int length = CellAddress.WriteColumnName(column, reference);
        (row + 1).TryFormat(reference.AsSpan(length), out int digits, default, System.Globalization.CultureInfo.InvariantCulture);
        writer.WriteStartAttribute("r");
        writer.WriteChars(reference, 0, length + digits);
        writer.WriteEndAttribute();
        if (record.Style != 0)
        {
            writer.WriteAttributeString("s", XlsxNames.Integer(record.Style));
        }

        FormulaEntry? formula = record.Kind == CellKind.Formula ? sheet.Formulas[(int)record.Payload] : null;
        if (formula is { Text.Length: 0, Attributes: { } shared } && IsShared(shared) && (Attribute(shared, "si") is not { } si || !masters.Contains(si)))
        {
            // A cell that shares a formula whose first cell no longer holds it: its result is all that is left.
            formula = new FormulaEntry("", formula.Result) { Attributes = null };
            if (formula.Result.IsEmpty)
            {
                formula = null;
                WriteExtras(writer, sheet, row, column, attributes: true);
                WriteExtras(writer, sheet, row, column, attributes: false);
                writer.WriteEndElement();
                return;
            }
        }

        CellValue value = formula is not null ? formula.Result : default;
        string? type = record.Kind switch
        {
            CellKind.SharedString => "s",
            CellKind.Boolean => "b",
            CellKind.Error => "e",
            CellKind.Formula => value.Kind switch
            {
                CellValueKind.Text => "str",
                CellValueKind.Boolean => "b",
                CellValueKind.Error => "e",
                _ => null,
            },
            _ => null,
        };
        if (type is not null)
        {
            writer.WriteAttributeString("t", type);
        }

        WriteExtras(writer, sheet, row, column, attributes: true);
        bool typed = formula is not null && record.Kind == CellKind.Formula && !sheet.Formulas.IsRead((int)record.Payload);
        // A cell an XLSX file marked keeps its own mark; one typed, or read from a file that marks them otherwise, takes this one.
        if (spillMark > 0 && formula is not null && sheet.IsDynamic(formula)
            && (typed || !(sheet.CellExtras.TryGetValue(Worksheet.Key(row, column), out XElement? held) && held.Attribute("cm") is not null)))
        {
            writer.WriteAttributeString("cm", XlsxNames.Integer(spillMark));
        }

        if (formula is { Text.Length: > 0 } || formula?.Attributes is not null)
        {
            writer.WriteStartElement("f", XlsxNames.MainUri);
            foreach (XAttribute attribute in formula.Attributes ?? [])
            {
                writer.WriteAttributeString(attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value);
            }

            // A formula is an ST_Xstring: characters XML cannot hold go as _xHHHH_ escapes, as in cell text.
            writer.WriteString(XlsxNames.Encode(typed ? FormulaPrinter.StoredForm(formula.Text, new CellAddress(row, column), sheet.IsDynamic(formula) || formula.Attribute("t") == "array", sheet.Workbook, sheet) : formula.Text));
            writer.WriteEndElement();
        }

        switch (record.Kind)
        {
            case CellKind.Number:
                writer.WriteElementString("v", XlsxNames.MainUri, XlsxNames.Number(BitConverter.Int64BitsToDouble(record.Payload)));
                break;
            case CellKind.SharedString:
                writer.WriteElementString("v", XlsxNames.MainUri, XlsxNames.Integer(strings.Map((int)record.Payload)));
                break;
            case CellKind.Boolean:
                writer.WriteElementString("v", XlsxNames.MainUri, record.Payload != 0 ? "1" : "0");
                break;
            case CellKind.Error:
                writer.WriteElementString("v", XlsxNames.MainUri, XlsxNames.StoredError((CellError)record.Payload));
                break;
            case CellKind.Formula:
                switch (value.Kind)
                {
                    case CellValueKind.Number:
                        writer.WriteElementString("v", XlsxNames.MainUri, XlsxNames.Number(value.Number));
                        break;
                    case CellValueKind.Text:
                        writer.WriteElementString("v", XlsxNames.MainUri, XlsxNames.Encode(value.Text));
                        break;
                    case CellValueKind.Boolean:
                        writer.WriteElementString("v", XlsxNames.MainUri, value.Boolean ? "1" : "0");
                        break;
                    case CellValueKind.Error:
                        writer.WriteElementString("v", XlsxNames.MainUri, XlsxNames.StoredError(value.Error));
                        break;
                }

                break;
        }

        WriteExtras(writer, sheet, row, column, attributes: false);
        writer.WriteEndElement();
    }

    private static void WriteExtras(XmlWriter writer, Worksheet sheet, int row, int column, bool attributes)
    {
        if (sheet.CellExtras.Count == 0 || !sheet.CellExtras.TryGetValue(Worksheet.Key(row, column), out XElement? extra))
        {
            return;
        }

        if (attributes)
        {
            foreach (XAttribute attribute in extra.Attributes())
            {
                writer.WriteAttributeString(attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value);
            }
        }
        else
        {
            foreach (XNode node in extra.Nodes())
            {
                node.WriteTo(writer);
            }
        }
    }
}

/// <summary>Defaults Excel writes when a sheet gives none.</summary>
internal static class XlsxNamesDefaults
{
    /// <summary>The default row height a sheet format element gives, or 15 points, Calibri 11's row.</summary>
    public static double RowHeight(XElement sheetFormat) =>
        XlsxNames.TryNumber((string?)sheetFormat.Attribute("defaultRowHeight"), out double height) ? height : 15;
}
