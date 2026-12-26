using System.Buffers.Binary;
using System.Xml.Linq;

using Egap.Spreadsheets.Xlsb;
using Egap.Spreadsheets.Xlsx;

namespace Egap.Spreadsheets.Xls;

/// <summary>
/// A sheet's print settings, first window and AutoFilter ([MS-XLS] 2.4), read record by record into what the model holds.
/// </summary>
internal sealed class XlsSheetSettings(Worksheet sheet)
{
    private const int Header = 0x0014, Footer = 0x0015, VerticalPageBreaks = 0x001A, HorizontalPageBreaks = 0x001B,
        LeftMargin = 0x0026, RightMargin = 0x0027, TopMargin = 0x0028, BottomMargin = 0x0029, PrintRowCol = 0x002A, PrintGrid = 0x002B,
        Pane = 0x0041, WsBool = 0x0081, HCenter = 0x0083, VCenter = 0x0084, AutoFilterInfo = 0x009D, AutoFilter = 0x009E,
        Scl = 0x00A0, Setup = 0x00A1, UserViewBegin = 0x01AA, UserViewEnd = 0x01AB, Window2 = 0x023E, AutoFilter12 = 0x087E,
        ContinueFrt12 = 0x087F, HeaderFooter = 0x089C;

    private static readonly XNamespace Ns = XlsxNames.Main;

    private static readonly string[] CustomOperators = ["", "lessThan", "equal", "lessThanOrEqual", "greaterThan", "notEqual", "greaterThanOrEqual"];

    // The filtered columns, by their place on the sheet.
    private readonly SortedDictionary<int, XElement> columns = [];

    private bool customView;
    private bool windowRead;
    private bool frozen;
    private bool pageBreakPreview;
    private int normalZoom;
    private int currentZoom;
    private bool filtered;
    private int extraFlags;
    private string[]? extraTexts;

    /// <summary>Reads a record of a sheet's settings; any other record is left alone.</summary>
    public void Read(BiffStream biff)
    {
        ReadOnlySpan<byte> body = biff.Body;
        switch (biff.Type)
        {
            case UserViewBegin:
                // A custom view has print settings and filters of its own, which are not the sheet's.
                customView = true;
                break;
            case UserViewEnd:
                customView = false;
                break;
            case Header or Footer or VerticalPageBreaks or HorizontalPageBreaks or LeftMargin or RightMargin or TopMargin or BottomMargin
                or PrintRowCol or PrintGrid or Pane or WsBool or HCenter or VCenter or AutoFilterInfo or AutoFilter or Scl or Setup
                or Window2 or AutoFilter12 or HeaderFooter:
                if (!customView)
                {
                    Setting(biff, body);
                }

                break;
        }
    }

    private void Setting(BiffStream biff, ReadOnlySpan<byte> body)
    {
        PageSetup page = sheet.PageSetup;
        switch (biff.Type)
        {
            case Header when body.Length >= 3:
                page.Header = Text(biff.Reader());
                break;
            case Footer when body.Length >= 3:
                page.Footer = Text(biff.Reader());
                break;
            case LeftMargin:
                page.LeftMargin = Margin(body, page.LeftMargin);
                break;
            case RightMargin:
                page.RightMargin = Margin(body, page.RightMargin);
                break;
            case TopMargin:
                page.TopMargin = Margin(body, page.TopMargin);
                break;
            case BottomMargin:
                page.BottomMargin = Margin(body, page.BottomMargin);
                break;
            case HCenter when body.Length >= 2:
                page.CenterHorizontally = body[0] != 0;
                break;
            case VCenter when body.Length >= 2:
                page.CenterVertically = body[0] != 0;
                break;
            case PrintRowCol when body.Length >= 2:
                page.PrintHeadings = body[0] != 0;
                break;
            case PrintGrid when body.Length >= 2:
                page.PrintGridLines = body[0] != 0;
                break;
            case WsBool when body.Length >= 2:
                page.FitToPage = (UInt16(body, 0) & 0x0100) != 0;
                break;
            case Setup when body.Length >= 32:
                ReadSetup(body);
                break;
            case HorizontalPageBreaks:
                Breaks(biff.Continued(), page.RowBreaks, CellAddress.MaxRows);
                break;
            case VerticalPageBreaks:
                Breaks(biff.Continued(), page.ColumnBreaks, CellAddress.MaxColumns);
                break;
            case HeaderFooter when body.Length >= 38:
                ReadHeaderFooter(biff.Continued());
                break;
            case Window2 when body.Length >= 14 && !windowRead:
                windowRead = true;
                ReadWindow(body);
                break;
            case Scl when body.Length >= 4:
                {
                    int numerator = UInt16(body, 0), denominator = UInt16(body, 2);
                    currentZoom = denominator > 0 ? (int)Math.Round(100.0 * numerator / denominator) : 0;
                    break;
                }

            case Pane when body.Length >= 8 && frozen:
                sheet.View.FrozenColumns = Math.Min((int)UInt16(body, 0), CellAddress.MaxColumns - 1);
                sheet.View.FrozenRows = UInt16(body, 2);
                sheet.View.SourceFrozen = (sheet.View.FrozenRows, sheet.View.FrozenColumns);
                frozen = false;
                break;
            case AutoFilterInfo:
                filtered = true;
                break;
            case AutoFilter when body.Length >= 24:
                ReadFilter(biff.Continued());
                break;
            case AutoFilter12 when body.Length >= 60:
                ReadNewerFilter(biff);
                break;
        }
    }

    /// <summary>What needs the whole sheet: the zoom of the view it saves, the first and even pages, and the filter's range.</summary>
    public void Finish()
    {
        // Page break preview keeps a zoom of its own; the model's is the normal view's.
        int zoom = pageBreakPreview || currentZoom == 0 ? normalZoom : currentZoom;
        sheet.View.ZoomScale = zoom is >= 10 and <= 400 ? zoom : 100;

        if (extraTexts is { } texts)
        {
            XElement element = new(Ns + "headerFooter",
                (extraFlags & 0x01) != 0 ? new XAttribute("differentOddEven", "1") : null,
                (extraFlags & 0x02) != 0 ? new XAttribute("differentFirst", "1") : null,
                (extraFlags & 0x04) == 0 ? new XAttribute("scaleWithDoc", "0") : null,
                (extraFlags & 0x08) == 0 ? new XAttribute("alignWithMargins", "0") : null);
            string?[] all = [sheet.PageSetup.Header, sheet.PageSetup.Footer, .. texts];
            string[] names = ["oddHeader", "oddFooter", "evenHeader", "evenFooter", "firstHeader", "firstFooter"];
            for (int i = 0; i < names.Length; i++)
            {
                if (!string.IsNullOrEmpty(all[i]))
                {
                    element.Add(new XElement(Ns + names[i], XmlChars.CleanOrNull(all[i])));
                }
            }

            sheet.PageSetup.SourceHeaderFooter = element;
        }

        // The filter's range is the sheet's hidden _FilterDatabase name.
        if (filtered && sheet.Workbook.Names.TryGet("_xlnm._FilterDatabase", sheet, out DefinedName? name)
            && RangeAddress.TryParse(name.Formula[(name.Formula.LastIndexOf('!') + 1)..].Replace("$", "", StringComparison.Ordinal), out RangeAddress range))
        {
            XElement element = new(Ns + "autoFilter", new XAttribute("ref", range.ToString()));
            foreach ((int column, XElement criteria) in columns)
            {
                if (column >= range.First.Column && column <= range.Last.Column)
                {
                    criteria.SetAttributeValue("colId", XlsxNames.Integer(column - range.First.Column));
                    element.Add(criteria);
                }
            }

            sheet.Kept.Add((WorksheetOrder.Rank("autoFilter"), element));
            sheet.HasFilterCriteria = element.HasElements;
            if (element.HasElements)
            {
                sheet.ConvertedProperties = new XElement(Ns + "sheetPr", new XAttribute("filterMode", "1"));
            }
        }
    }

    private void ReadSetup(ReadOnlySpan<byte> body)
    {
        PageSetup page = sheet.PageSetup;
        int flags = UInt16(body, 10);
        page.FitToWidth = Math.Min((int)UInt16(body, 6), 32767);
        page.FitToHeight = Math.Min((int)UInt16(body, 8), 32767);
        page.PageOrder = (flags & 0x01) != 0 ? PrintPageOrder.OverThenDown : PrintPageOrder.DownThenOver;
        page.FirstPageNumber = (flags & 0x80) != 0 ? BinaryPrimitives.ReadInt16LittleEndian(body[4..]) : null;

        // fNoPls: the paper, the scale and the orientation are not set.
        if ((flags & 0x04) == 0)
        {
            int paper = UInt16(body, 0), scale = UInt16(body, 2);
            page.PaperSize = paper is > 0 and < 256 ? paper : null;
            page.Scale = scale is >= 10 and <= 400 && scale != 100 ? scale : null;
            page.Orientation = (flags & 0x40) != 0 ? PrintOrientation.Default : (flags & 0x02) != 0 ? PrintOrientation.Portrait : PrintOrientation.Landscape;
        }

        page.HeaderMargin = Margin(body[16..], page.HeaderMargin);
        page.FooterMargin = Margin(body[24..], page.FooterMargin);
    }

    private static void Breaks(RecordReader record, PageBreakCollection breaks, int limit)
    {
        int count = record.UInt16();
        for (int i = 0; i < count && record.Remaining >= 6; i++)
        {
            int at = record.UInt16();
            record.Skip(4);
            if (at > 0 && at < limit)
            {
                breaks.Add(at);
            }
        }
    }

    // HeaderFooter: the even and first pages' texts of the sheet itself; one with a view's id is that custom view's.
    private void ReadHeaderFooter(RecordReader record)
    {
        record.Skip(12);
        for (int i = 0; i < 16; i++)
        {
            if (record.Byte() != 0)
            {
                return;
            }
        }

        extraFlags = record.UInt16();
        int[] lengths = [record.UInt16(), record.UInt16(), record.UInt16(), record.UInt16()];
        extraTexts = new string[4];
        for (int i = 0; i < 4; i++)
        {
            extraTexts[i] = lengths[i] > 0 && record.Remaining >= 3 ? record.UnicodeString() : "";
        }
    }

    private void ReadWindow(ReadOnlySpan<byte> body)
    {
        int flags = UInt16(body, 0);
        SheetView view = sheet.View;
        view.ShowFormulas = (flags & 0x01) != 0;
        view.ShowGridLines = (flags & 0x02) != 0;
        view.ShowHeadings = (flags & 0x04) != 0;
        view.ShowZeros = (flags & 0x10) != 0;
        view.RightToLeft = (flags & 0x40) != 0;
        view.Selected = (flags & 0x200) != 0;
        frozen = (flags & 0x08) != 0;
        pageBreakPreview = (flags & 0x800) != 0;
        normalZoom = UInt16(body, 12);
    }

    // AutoFilter: a column's one or two conditions, or its top or bottom items.
    private void ReadFilter(RecordReader record)
    {
        int entry = record.UInt16();
        int flags = record.UInt16();
        if (!sheet.Workbook.Names.TryGet("_xlnm._FilterDatabase", sheet, out DefinedName? name)
            || !RangeAddress.TryParse(name.Formula[(name.Formula.LastIndexOf('!') + 1)..].Replace("$", "", StringComparison.Ordinal), out RangeAddress range)
            || entry > 255)
        {
            return;
        }

        int column = range.First.Column + entry;
        Condition first = Operand(record), second = Operand(record);
        first.Text ??= Following(record, first);
        second.Text ??= Following(record, second);
        XElement criteria = new(Ns + "filterColumn");
        if ((flags & 0x10) != 0)
        {
            criteria.Add(new XElement(Ns + "top10",
                (flags & 0x20) == 0 ? new XAttribute("top", "0") : null,
                (flags & 0x40) != 0 ? new XAttribute("percent", "1") : null,
                new XAttribute("val", XlsxNames.Integer(flags >> 7)),
                first.Type is 2 or 4 ? new XAttribute("filterVal", XlsxNames.Number(first.Number)) : null));
        }
        else
        {
            bool or = (flags & 0x03) == 1;
            bool Listed(Condition c, int simple) => c.Sign == 2 && (c.Type == 0x0C || (c.Type == 6 && c.Text is not null && (flags & simple) != 0));
            if (Listed(first, 0x04) && (second.Type == 0 || (or && Listed(second, 0x08))))
            {
                XElement filters = new(Ns + "filters", first.Type == 0x0C || second.Type == 0x0C ? new XAttribute("blank", "1") : null);
                filters.Add(new[] { first, second }.Where(c => c.Type == 6).Select(c => new XElement(Ns + "filter", new XAttribute("val", c.Text!))));
                criteria.Add(filters);
            }
            else
            {
                XElement custom = new(Ns + "customFilters", (flags & 0x03) == 0 ? new XAttribute("and", "1") : null);
                custom.Add(Custom(first), Custom(second));
                if (!custom.HasElements)
                {
                    return;
                }

                criteria.Add(custom);
            }
        }

        columns[column] = criteria;
    }

    /// <summary>
    /// AutoFilter12: a column's list of values and date groups, its dynamic filter or its icon, whose conditions follow in
    /// ContinueFrt12 records. It stands instead of the AutoFilter record of the same column.
    /// </summary>
    private void ReadNewerFilter(BiffStream biff)
    {
        RecordReader record = biff.Reader();
        record.Skip(4);
        record.Skip(4);
        int firstColumn = record.UInt16();
        record.Skip(2);
        int column = firstColumn + record.UInt16();
        record.Skip(4);
        uint type = record.UInt32(), dynamic = record.UInt32();
        int criteria = (int)Math.Min(record.UInt32(), 10_000), dates = (int)Math.Min(record.UInt32(), 10_000);
        record.Skip(2 + 4);
        bool sheetFilter = record.UInt32() == uint.MaxValue;
        record.Skip(16);
        (uint set, uint icon) = type == 3 && record.Remaining >= 8 ? (record.UInt32(), record.UInt32()) : (uint.MaxValue, 0);

        List<Condition> conditions = [];
        for (int i = 0; i < criteria && biff.PeekType() == ContinueFrt12 && biff.Read(); i++)
        {
            RecordReader continued = biff.Reader();
            continued.Skip(12);
            Condition condition = Operand(continued, newer: true);
            condition.Text ??= Following(continued, condition);
            conditions.Add(condition);
        }

        List<XElement> groups = [];
        for (int i = 0; i < dates && biff.PeekType() == ContinueFrt12 && biff.Read(); i++)
        {
            RecordReader continued = biff.Reader();
            continued.Skip(12);
            if (DateGroup(continued) is { } group)
            {
                groups.Add(group);
            }
        }

        if (!sheetFilter || column >= CellAddress.MaxColumns)
        {
            return;
        }

        XElement element = new(Ns + "filterColumn");
        if (type == 3)
        {
            if (XlsbSheet.IconSetName((int)Math.Min(set, int.MaxValue)) is { } name && icon <= int.MaxValue)
            {
                element.Add(new XElement(Ns + "iconFilter", new XAttribute("iconSet", name), new XAttribute("iconId", XlsxNames.Integer((int)icon))));
            }
        }
        else if (type == 0 && dynamic != 0)
        {
            if (dynamic < (uint)XlsbFilter.DynamicTypes.Length && XlsbFilter.DynamicTypes[dynamic].Length > 0)
            {
                element.Add(new XElement(Ns + "dynamicFilter", new XAttribute("type", XlsbFilter.DynamicTypes[dynamic]),
                    conditions.Count > 0 ? new XAttribute("val", XlsxNames.Number(conditions[0].Number)) : null,
                    conditions.Count > 1 ? new XAttribute("maxVal", XlsxNames.Number(conditions[1].Number)) : null));
            }
        }
        else if (type == 0 && (conditions.Count > 0 || groups.Count > 0))
        {
            XElement filters = new(Ns + "filters", conditions.Any(c => c.Type == 0x0C) ? new XAttribute("blank", "1") : null);
            // A text whose characters the file does not hold is left out.
            filters.Add(conditions.Where(c => c.Type is 4 or 6 && c.Text is not null).Select(c => new XElement(Ns + "filter", new XAttribute("val", c.Text!))));
            filters.Add(groups);
            if (filters.HasElements || filters.HasAttributes)
            {
                element.Add(filters);
            }
        }

        // A filter by colour names a differential format, which is not read from an XLS file.
        if (element.HasElements)
        {
            columns[column] = element;
        }
        else
        {
            columns.Remove(column);
        }
    }

    private struct Condition
    {
        public int Type;
        public int Sign;
        public double Number;
        public int Length;
        public string? Text;
    }

    // AFDOper: 10 bytes. A text's characters follow the conditions; its count is at a place of its own in each record.
    private static Condition Operand(RecordReader record, bool newer = false)
    {
        Condition condition = new() { Type = record.Byte(), Sign = record.Byte() };
        ReadOnlySpan<byte> value = record.Bytes(8);
        if (value.Length < 8)
        {
            return default;
        }

        switch (condition.Type)
        {
            case 2:
                condition.Number = XlsReader.Rk(BinaryPrimitives.ReadUInt32LittleEndian(value));
                condition.Text = XlsxNames.Number(condition.Number);
                break;
            case 4:
                condition.Number = BinaryPrimitives.ReadDoubleLittleEndian(value);
                condition.Text = XlsxNames.Number(condition.Number);
                break;
            case 6:
                condition.Length = value[newer ? 0 : 4];
                break;
            case 8:
                condition.Text = value[1] == 0 ? (value[0] != 0 ? "1" : "0") : XlsFormula.Error(value[0]);
                break;
            case 0x0C:
                condition.Text = "";
                break;
            case 0x0E:
                condition.Text = " ";
                break;
        }

        return condition;
    }

    private static string? Following(RecordReader record, Condition condition) =>
        condition.Type == 6 && record.Remaining > 0 ? XmlChars.CleanOrNull(record.Characters(condition.Length)) : null;

    // Blanks are compared with nothing and non-blanks with a space, as Excel writes them.
    private static XElement? Custom(Condition condition) =>
        condition.Type == 0 || condition.Text is null || (uint)condition.Sign >= (uint)CustomOperators.Length || condition.Sign == 0
            ? null
            : new XElement(Ns + "customFilter",
                condition.Type == 0x0E ? new XAttribute("operator", "notEqual") : condition.Sign == 2 ? null : new XAttribute("operator", CustomOperators[condition.Sign]),
                new XAttribute("val", condition.Text));

    // AF12DateInfo.
    private static XElement? DateGroup(RecordReader record)
    {
        int year = record.UInt16(), month = record.UInt16();
        uint day = record.UInt32();
        int hour = record.UInt16(), minute = record.UInt16(), second = record.UInt16();
        record.Skip(6);
        uint grouping = record.UInt32();
        if (grouping >= (uint)XlsbFilter.Groupings.Length)
        {
            return null;
        }

        long[] parts = [year, month, day, hour, minute, second];
        XElement item = new(Ns + "dateGroupItem", new XAttribute("year", XlsxNames.Integer(year)));
        for (int i = 1; i <= grouping; i++)
        {
            item.Add(new XAttribute(XlsbFilter.Groupings[i], XlsxNames.Integer((int)Math.Min(parts[i], int.MaxValue))));
        }

        item.Add(new XAttribute("dateTimeGrouping", XlsbFilter.Groupings[grouping]));
        return item;
    }

    private static string? Text(RecordReader record) => record.UnicodeString() is { Length: > 0 } text ? text : null;

    private static double Margin(ReadOnlySpan<byte> body, double fallback)
    {
        double value = body.Length >= 8 ? BinaryPrimitives.ReadDoubleLittleEndian(body) : double.NaN;
        return double.IsFinite(value) && value >= 0 ? value : fallback;
    }

    private static ushort UInt16(ReadOnlySpan<byte> body, int at) => BinaryPrimitives.ReadUInt16LittleEndian(body[at..]);
}
