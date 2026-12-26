using System.Xml.Linq;

using Egap.Spreadsheets.Xlsx;

namespace Egap.Spreadsheets.Xlsb;

/// <summary>
/// An AutoFilter of a sheet or a table (BrtBeginAFilter to BrtEndAFilter, [MS-XLSB] 2.4.8), read record by record into the
/// autoFilter element an XLSX file holds for it.
/// </summary>
internal sealed class XlsbFilter
{
    private static readonly XNamespace Ns = XlsxNames.Main;

    private static readonly string[] CustomOperators = ["", "lessThan", "equal", "lessThanOrEqual", "greaterThan", "notEqual", "greaterThanOrEqual"];

    internal static readonly string[] DynamicTypes =
    [
        "null", "aboveAverage", "belowAverage", "", "", "", "", "", "tomorrow", "today", "yesterday", "nextWeek", "thisWeek",
        "lastWeek", "nextMonth", "thisMonth", "lastMonth", "nextQuarter", "thisQuarter", "lastQuarter", "nextYear", "thisYear",
        "lastYear", "yearToDate", "Q1", "Q2", "Q3", "Q4", "M1", "M2", "M3", "M4", "M5", "M6", "M7", "M8", "M9", "M10", "M11", "M12",
    ];

    internal static readonly string[] Groupings = ["year", "month", "day", "hour", "minute", "second"];

    private readonly XElement element;
    private XElement? column;
    private XElement? criteria;

    // The date groups of the values being read, which go after the values.
    private readonly List<XElement> groups = [];

    private XlsbFilter(XElement element) => this.element = element;

    /// <summary>The autoFilter element.</summary>
    public XElement Element
    {
        get
        {
            AddGroups();
            return element;
        }
    }

    /// <summary>Whether any column has criteria, which hide rows.</summary>
    public bool HasCriteria => Element.Elements(Ns + "filterColumn").Any(c => c.HasElements);

    /// <summary>The filter a BrtBeginAFilter record starts; null for a range off the sheet.</summary>
    public static XlsbFilter? Begin(ref XlsbReader record)
    {
        (int r1, int r2, int c1, int c2) = record.Range();
        return r1 < 0 || c1 < 0 || r1 > r2 || c1 > c2 || r2 >= CellAddress.MaxRows || c2 >= CellAddress.MaxColumns
            ? null
            : new XlsbFilter(new XElement(Ns + "autoFilter", new XAttribute("ref", new RangeAddress(r1, c1, r2, c2).ToString())));
    }

    /// <summary>Reads one record between BrtBeginAFilter and BrtEndAFilter; a record of another kind is left out.</summary>
    public void Read(int type, ref XlsbReader record)
    {
        // Anything that starts or ends a list of criteria ends the list of values before it.
        if (type is >= 163 and <= 166 or 172)
        {
            AddGroups();
        }

        switch (type)
        {
            case 163: // BrtBeginFilterColumn
                {
                    uint id = record.UInt32();
                    int flags = record.UInt16();
                    column = id < CellAddress.MaxColumns ? new XElement(Ns + "filterColumn", new XAttribute("colId", Number(id))) : null;
                    if (column is not null)
                    {
                        if ((flags & 0x01) != 0)
                        {
                            column.Add(new XAttribute("hiddenButton", "1"));
                        }

                        element.Add(column);
                    }

                    criteria = null;
                    break;
                }

            case 164: // BrtEndFilterColumn
                column = null;
                criteria = null;
                break;
            case 165 when column is not null: // BrtBeginFilters
                column.Add(criteria = new XElement(Ns + "filters", record.UInt32() != 0 ? new XAttribute("blank", "1") : null));
                break;
            case 167 when criteria?.Name.LocalName == "filters": // BrtFilter
                criteria.Add(new XElement(Ns + "filter", new XAttribute("val", record.WideString())));
                break;

            case 175 when criteria?.Name.LocalName == "filters": // BrtAFilterDateGroupItem
                DateGroup(ref record);
                break;
            case 168 when column is not null: // BrtColorFilter
                {
                    uint dxf = record.UInt32();
                    column.Add(new XElement(Ns + "colorFilter", new XAttribute("dxfId", Number(dxf)), record.UInt32() == 0 ? new XAttribute("cellColor", "0") : null));
                    break;
                }

            case 169 when column is not null: // BrtIconFilter
                {
                    int set = record.Int32();
                    int icon = record.Int32();
                    if (XlsbSheet.IconSetName(set) is { } name && icon >= 0)
                    {
                        column.Add(new XElement(Ns + "iconFilter", new XAttribute("iconSet", name), new XAttribute("iconId", Number(icon))));
                    }

                    break;
                }

            case 170 when column is not null: // BrtTop10Filter
                {
                    int flags = record.Byte();
                    double value = record.Double();
                    double filter = record.Double();
                    column.Add(new XElement(Ns + "top10",
                        (flags & 0x01) == 0 ? new XAttribute("top", "0") : null,
                        (flags & 0x02) != 0 ? new XAttribute("percent", "1") : null,
                        new XAttribute("val", XlsxNames.Number(value)),
                        (flags & 0x04) != 0 ? new XAttribute("filterVal", XlsxNames.Number(filter)) : null));
                    break;
                }

            case 171 when column is not null: // BrtDynamicFilter
                {
                    uint kind = record.UInt32();
                    record.Byte();
                    double value = record.Double();
                    double maximum = record.Double();
                    if (kind < (uint)DynamicTypes.Length && DynamicTypes[kind].Length > 0)
                    {
                        column.Add(new XElement(Ns + "dynamicFilter", new XAttribute("type", DynamicTypes[kind]),
                            kind is 1 or 2 or (>= 8 and <= 23) ? new XAttribute("val", XlsxNames.Number(value)) : null,
                            kind is >= 8 and <= 23 ? new XAttribute("maxVal", XlsxNames.Number(maximum)) : null));
                    }

                    break;
                }

            case 172 when column is not null: // BrtBeginCustomFilters
                column.Add(criteria = new XElement(Ns + "customFilters", record.UInt32() == 0 ? new XAttribute("and", "1") : null));
                break;
            case 174 when criteria?.Name.LocalName == "customFilters": // BrtCustomFilter
                Custom(ref record);
                break;
        }
    }

    private void Custom(ref XlsbReader record)
    {
        int kind = record.Byte();
        int comparison = record.Byte();
        ReadOnlySpan<byte> union = record.Bytes(8);
        string? value = kind switch
        {
            0x04 => XlsxNames.Number(System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(union)),
            0x06 => record.WideString(),
            0x08 => union[0] != 0 ? "1" : "0",
            0x0C => "",
            0x0E => " ",
            _ => null,
        };
        if (value is null || (uint)comparison >= (uint)CustomOperators.Length || comparison == 0)
        {
            return;
        }

        // Blanks and non-blanks are compared with nothing and with a space, as Excel writes them.
        criteria!.Add(new XElement(Ns + "customFilter", comparison != 2 ? new XAttribute("operator", CustomOperators[comparison]) : null,
            new XAttribute("val", value)));
    }

    private void DateGroup(ref XlsbReader record)
    {
        int year = record.UInt16(), month = record.UInt16();
        uint day = record.UInt32();
        int hour = record.UInt16(), minute = record.UInt16(), second = record.UInt16();
        record.Skip(6);
        uint grouping = record.UInt32();
        if (grouping >= (uint)Groupings.Length)
        {
            return;
        }

        long[] parts = [year, month, day, hour, minute, second];
        XElement item = new(Ns + "dateGroupItem", new XAttribute("year", Number(year)));
        for (int i = 1; i <= grouping; i++)
        {
            item.Add(new XAttribute(Groupings[i], Number(parts[i])));
        }

        item.Add(new XAttribute("dateTimeGrouping", Groupings[grouping]));
        groups.Add(item);
    }

    private void AddGroups()
    {
        if (groups.Count > 0)
        {
            criteria!.Add(groups);
            groups.Clear();
        }
    }

    private static string Number(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
