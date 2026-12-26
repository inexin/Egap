using System.Globalization;
using System.Text;

namespace Egap.Spreadsheets.Csv;

/// <summary>Writes a sheet as RFC 4180 text, from A1 to the last used cell, every row with the same number of fields.</summary>
internal static class CsvWriter
{
    /// <summary>A sheet of up to this many fields is written however few of them hold a value.</summary>
    private const long AlwaysWritten = 1L << 26;

    /// <summary>A larger sheet is written when it has no more than this many fields for each cell with a value.</summary>
    private const long FieldsPerValue = 64;

    /// <summary>
    /// The last row and column to write, or null for none: those of the last used cell, or, when that makes a large file of
    /// little but separators, those of the last value.
    /// </summary>
    /// <exception cref="InvalidOperationException">The values lie so far apart that the file would be little but separators.</exception>
    public static CellAddress? Extent(Worksheet sheet)
    {
        if (sheet.Store.Bounds() is not { } bounds)
        {
            return null;
        }

        if (Fields(bounds.Last) <= AlwaysWritten)
        {
            return bounds.Last;
        }

        long values = 0;
        int row = 0, column = 0;
        foreach ((int r, int c) in sheet.Store.Occupied(bounds))
        {
            if (sheet.GetKind(r, c) != CellValueKind.Empty)
            {
                values++;
                row = r;
                column = Math.Max(column, c);
            }
        }

        long most = values * FieldsPerValue;
        if (Fields(bounds.Last) <= most)
        {
            return bounds.Last;
        }

        if (values == 0)
        {
            return null;
        }

        CellAddress last = new(row, column);
        return Fields(last) <= Math.Max(AlwaysWritten, most)
            ? last
            : throw new InvalidOperationException(
                $"Sheet {sheet.Name} holds {values:N0} values spread to {last}: as text it would be {Fields(last):N0} fields, nearly all empty.");

        static long Fields(CellAddress last) => (last.Row + 1L) * (last.Column + 1);
    }

    /// <summary>The separator the options and the path name.</summary>
    /// <exception cref="ArgumentException">It is one no field can be told apart by.</exception>
    public static char Separator(string? path, CsvOptions options)
    {
        char separator = options.SeparatorFor(path) ?? (options.Culture.TextInfo.ListSeparator is [char list] ? list : ',');
        return separator is '"' or '\r' or '\n'
            ? throw new ArgumentException("The separator cannot be a quote or a line break.", nameof(options))
            : separator;
    }

    public static void Write(Worksheet sheet, Stream stream, string? path, CsvOptions? options) =>
        Write(sheet, Extent(sheet), stream, path, options);

    public static void Write(Worksheet sheet, CellAddress? extent, Stream stream, string? path, CsvOptions? options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= new CsvOptions();
        CultureInfo culture = options.Culture;
        char separator = Separator(path, options);

        using StreamWriter writer = new(stream, options.Encoding ?? new UTF8Encoding(true), bufferSize: 65536, leaveOpen: true);
        writer.NewLine = options.NewLine;
        if (options.WriteSeparatorHint)
        {
            writer.Write("sep=");
            writer.Write(separator);
            writer.Write(options.NewLine);
        }

        if (extent is not { } end)
        {
            return;
        }

        int width = end.Column + 1;
        RangeAddress all = new(new CellAddress(0, 0), end);
        int row = 0;
        int column = 0;
        bool date1904 = sheet.Workbook.Date1904;
        NumberFormatCode? lastCode = null;
        int lastStyle = -1;
        foreach ((int r, int c) in sheet.Store.Occupied(all))
        {
            while (row < r)
            {
                EndRow(writer, separator, width, ref column);
                row++;
            }

            for (; column < c; column++)
            {
                writer.Write(separator);
            }

            CellValue value = sheet.GetValue(r, c);
            string text;
            if (options.WriteFormattedText)
            {
                int style = sheet.GetStyleIndex(r, c);
                if (style != lastStyle)
                {
                    lastCode = NumberFormatCode.Get(sheet.Workbook.Styles[style].NumberFormat);
                    lastStyle = style;
                }

                text = lastCode!.Format(value, culture, date1904);
            }
            else
            {
                text = value.Kind == CellValueKind.Number ? value.Number.ToString("R", culture) : NumberFormatCode.General.Format(value, culture);
            }

            WriteField(writer, text, separator);
        }

        while (row <= end.Row)
        {
            EndRow(writer, separator, width, ref column);
            row++;
        }
    }

    private static void EndRow(StreamWriter writer, char separator, int width, ref int column)
    {
        for (; column < width - 1; column++)
        {
            writer.Write(separator);
        }

        writer.Write(writer.NewLine);
        column = 0;
    }

    /// <summary>Writes a field, quoted when it holds the separator, a quote or a line break, or starts or ends with a space.</summary>
    internal static void WriteField(TextWriter writer, string text, char separator)
    {
        bool quote = text.Length > 0 && (text[0] == ' ' || text[^1] == ' ' || text.AsSpan().IndexOfAny(separator, '"', '\n') >= 0 || text.Contains('\r', StringComparison.Ordinal));
        if (!quote)
        {
            writer.Write(text);
            return;
        }

        writer.Write('"');
        writer.Write(text.Replace("\"", "\"\"", StringComparison.Ordinal));
        writer.Write('"');
    }
}
