using System.Globalization;
using System.Text.RegularExpressions;

using Egap.Spreadsheets.Csv;

namespace Egap.Spreadsheets;

/// <summary>
/// Reads the text of a PDF's cells as values: what CSV reading makes of it (numbers, percentages, dates, times, TRUE and
/// FALSE), and beyond that amounts of money with their symbol and negatives in brackets or with a minus after them, each with
/// a number format that shows it as written. The separators and the order of day and month are guessed from the document
/// when no culture says.
/// </summary>
internal sealed partial class PdfValues
{
    /// <summary>Currency signs and codes that may stand before or after an amount, longest first.</summary>
    private static readonly string[] Currencies = ["CHF", "DKK", "EUR", "GBP", "JPY", "NOK", "SEK", "USD", "kr.", "Kr.", "kr", "Kr", "$", "€", "£", "¥", "₹"];

    private readonly TypeDetector detector;
    private readonly Workbook book;
    private readonly string? datePattern;
    private readonly NumberFormatInfo format;

    private PdfValues(CultureInfo culture, string? datePattern, Workbook book)
    {
        this.book = book;
        this.datePattern = datePattern;
        Culture = culture;
        format = culture.NumberFormat;
        detector = new TypeDetector(culture, book, datePattern);
    }

    /// <summary>The culture numbers are read in, after guessing and the options' overrides.</summary>
    public CultureInfo Culture { get; }

    /// <summary>
    /// A reader for <paramref name="texts"/>' document: <paramref name="culture"/> when given, else separators and date order
    /// guessed from the texts; <paramref name="decimalSeparator"/> and <paramref name="thousandsSeparator"/> override either.
    /// </summary>
    public static PdfValues For(IEnumerable<string> texts, CultureInfo? culture, string? decimalSeparator, string? thousandsSeparator, Workbook book)
    {
        CultureInfo chosen = (CultureInfo)(culture ?? CultureInfo.InvariantCulture).Clone();
        string? datePattern = null;
        if (culture is null)
        {
            Guess guess = Guess.From(texts);
            chosen.NumberFormat.NumberDecimalSeparator = guess.Decimal;
            chosen.NumberFormat.NumberGroupSeparator = guess.Group;
            chosen.NumberFormat.PercentDecimalSeparator = guess.Decimal;
            chosen.NumberFormat.PercentGroupSeparator = guess.Group;
            datePattern = guess.DatePattern;
        }

        if (decimalSeparator is not null)
        {
            chosen.NumberFormat.NumberDecimalSeparator = decimalSeparator;
            chosen.NumberFormat.PercentDecimalSeparator = decimalSeparator;
        }

        if (thousandsSeparator is not null)
        {
            chosen.NumberFormat.NumberGroupSeparator = thousandsSeparator;
            chosen.NumberFormat.PercentGroupSeparator = thousandsSeparator;
        }

        if (chosen.NumberFormat.NumberGroupSeparator == chosen.NumberFormat.NumberDecimalSeparator)
        {
            // One mark cannot be both; the one not asked for gives way.
            string other = chosen.NumberFormat.NumberDecimalSeparator == "," ? "." : ",";
            if (thousandsSeparator is not null && decimalSeparator is null)
            {
                chosen.NumberFormat.NumberDecimalSeparator = other;
                chosen.NumberFormat.PercentDecimalSeparator = other;
            }
            else
            {
                chosen.NumberFormat.NumberGroupSeparator = other;
                chosen.NumberFormat.PercentGroupSeparator = other;
            }
        }

        // Text is read with its no-break spaces made plain (Spaces), so a culture grouping with one, as Norwegian and French
        // do, groups with a plain space here.
        if (chosen.NumberFormat.NumberGroupSeparator is "\u00A0" or "\u202F" or "\u2009")
        {
            chosen.NumberFormat.NumberGroupSeparator = " ";
            chosen.NumberFormat.PercentGroupSeparator = " ";
        }

        return new PdfValues(chosen, datePattern, book);
    }

    /// <summary>A reader with the same separators and date order, for the cells of another workbook.</summary>
    public PdfValues For(Workbook other) => new(Culture, datePattern, other);

    /// <summary>The value of <paramref name="text"/> with the number format that shows it as written (null for General), or null to keep it as text.</summary>
    public (CellValue Value, string? Format)? Read(string text)
    {
        text = Spaces(text.Trim());
        if (text.Length == 0 || text.Length > 64 || IsPhoneNumber(text))
        {
            return null;
        }

        if (detector.Detect(text) is (CellValue plain, int style))
        {
            if (plain.Kind != CellValueKind.Number)
            {
                return (plain, style != 0 ? book.Styles[style].NumberFormat : null);
            }

            string? code = style != 0 ? book.Styles[style].NumberFormat : null;
            if (code is not null && NumberFormatCode.Get(code).IsDateTime)
            {
                return (plain, code);
            }

            if (TooLong(text))
            {
                return null;
            }

            // The formats type detection gives a percentage have no or two decimals, whatever was written.
            if (code is "0%" or "0.00%")
            {
                code = (AsWritten(text) ?? (code == "0%" ? "0" : "0.00")) + "%";
            }

            code ??= AsWritten(text) ?? Whole(text, plain.Number);
            return (plain, text[0] == '+' ? Plus(code ?? "0", plain.Number) : code);
        }

        return Amount(text) ?? Padded(text) ?? Named(text) ?? Stamped(text);
    }

    /// <summary>Whether the text is a plus and seven or more digits and nothing else, as a phone number is written.</summary>
    public static bool IsPhoneNumber(ReadOnlySpan<char> text)
    {
        text = text.Trim();
        return text.Length >= 8 && text[0] == '+' && !text[1..].ContainsAnyExceptInRange('0', '9');
    }

    /// <summary>
    /// Whether a number is written with more significant digits than a cell's number holds, so that it stays text: a card,
    /// account or tracking number, or a very precise figure.
    /// </summary>
    private static bool TooLong(string text)
    {
        // Only the number's own digits: an exponent's do not count, and zeros at either end are not lost.
        int exponent = text.IndexOf('E', StringComparison.OrdinalIgnoreCase);
        int digits = 0, zeros = 0;
        foreach (char c in text.AsSpan(0, exponent < 0 ? text.Length : exponent))
        {
            if (c == '0')
            {
                zeros += digits > 0 ? 1 : 0;
            }
            else if (char.IsAsciiDigit(c))
            {
                digits += zeros + 1;
                zeros = 0;
            }
        }

        return digits > 15;
    }

    /// <summary>The format <c>0</c> for a whole number that General would show with an exponent: 12 digits or more.</summary>
    private static string? Whole(string text, double number) =>
        Math.Abs(number) >= 1e11 && !text.AsSpan().ContainsAny('E', 'e') && number == Math.Floor(number) ? "0" : null;

    /// <summary>A format that shows the plus a number is written with, which General and the plain formats leave out.</summary>
    private static string Plus(string code, double number) => $"+{code};-{code};{(number == 0 ? "+" : "")}{code}";

    /// <summary>A whole number written with leading zeros, such as <c>007</c>, kept as written with a format of as many zeros.</summary>
    private static (CellValue, string?)? Padded(string text)
    {
        if (text.Length is < 2 or > 6 || text[0] != '0' || text.AsSpan().ContainsAnyExceptInRange('0', '9'))
        {
            return null;
        }

        return (CellValue.FromNumber(int.Parse(text, CultureInfo.InvariantCulture)), new string('0', text.Length));
    }

    /// <summary>
    /// A date with its month's name, as <c>05-mar-08</c>, <c>5. mars 2008</c>, <c>mar-08</c> or <c>March 5, 2008</c> are
    /// written: the culture's names or English ones, full or cut short, with or without the dot after them.
    /// </summary>
    private (CellValue, string?)? Named(string text)
    {
        if (DayMonthYear().Match(text) is { Success: true } dmy && Month(dmy.Groups[3].Value) is (int month, bool full)
            && Year(dmy.Groups[5].Value) is int year && Day(year, month, dmy.Groups[1].Value) is DateTime date)
        {
            string code = (dmy.Groups[1].Value.Length == 2 ? "dd" : "d") + Quote(dmy.Groups[2].Value) + (full ? "mmmm" : "mmm")
                + Quote(dmy.Groups[4].Value) + (dmy.Groups[5].Value.Length == 4 ? "yyyy" : "yy");
            return Serial(date, code);
        }

        if (MonthDayYear().Match(text) is { Success: true } mdy && Month(mdy.Groups[1].Value) is (int m, bool whole)
            && Year(mdy.Groups[3].Value) is int y4 && Day(y4, m, mdy.Groups[2].Value) is DateTime day)
        {
            return Serial(day, (whole ? "mmmm" : "mmm") + " " + (mdy.Groups[2].Value.Length == 2 ? "dd" : "d") + ", yyyy");
        }

        if (MonthYear().Match(text) is { Success: true } my && Month(my.Groups[1].Value) is (int mm, bool all) && Year(my.Groups[3].Value) is int y)
        {
            return Serial(new DateTime(y, mm, 1), (all ? "mmmm" : "mmm") + Quote(my.Groups[2].Value) + (my.Groups[3].Value.Length == 4 ? "yyyy" : "yy"));
        }

        return null;

        static string Quote(string gap) => gap is "" or "-" or "/" or " " or "." or ". " or ", " ? gap : "\"" + gap + "\"";
    }

    /// <summary>A date and a time, as <c>20.12.2001 10:06</c>: the date as this reader reads one, then hours and minutes (and seconds).</summary>
    private (CellValue, string?)? Stamped(string text)
    {
        int space = text.LastIndexOf(' ');
        if (space < 1 || !TimeOfDay().IsMatch(text.AsSpan(space + 1)) || Read(text[..space]) is not (CellValue date, string dateCode)
            || !NumberFormatCode.Get(dateCode).IsDateTime || !dateCode.Contains('y', StringComparison.OrdinalIgnoreCase) || date.Number != Math.Floor(date.Number)
            || !TimeSpan.TryParseExact(text[(space + 1)..], [@"h\:mm", @"h\:mm\:ss"], CultureInfo.InvariantCulture, out TimeSpan time))
        {
            return null;
        }

        return (CellValue.FromNumber(date.Number + time.TotalDays), dateCode + " " + (time.Seconds > 0 || text.Count(c => c == ':') == 2 ? "hh:mm:ss" : "hh:mm"));
    }

    private static (CellValue, string?)? Serial(DateTime date, string code)
    {
        return DateSerial.From(date) is double serial ? (CellValue.FromNumber(serial), code) : null;
    }

    /// <summary>The month a name stands for, and whether it is the full name; the culture's names first, then English ones.</summary>
    private (int Month, bool Full)? Month(string name)
    {
        string key = name.TrimEnd('.');
        foreach (DateTimeFormatInfo names in (DateTimeFormatInfo[])[Culture.DateTimeFormat, CultureInfo.InvariantCulture.DateTimeFormat])
        {
            for (int i = 0; i < 12; i++)
            {
                if (string.Equals(names.MonthNames[i], key, StringComparison.OrdinalIgnoreCase) || string.Equals(names.MonthGenitiveNames[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return (i + 1, true);
                }

                if (key.Length >= 3 && string.Equals(names.AbbreviatedMonthNames[i].TrimEnd('.'), key, StringComparison.OrdinalIgnoreCase))
                {
                    return (i + 1, false);
                }
            }
        }

        return null;
    }

    /// <summary>A year of two or four digits, two read as Excel does: 00-29 in this century, 30-99 in the last.</summary>
    private static int? Year(string digits)
    {
        int year = int.Parse(digits, CultureInfo.InvariantCulture);
        return digits.Length == 4 ? (year is >= 1900 and <= 9999 ? year : null) : year < 30 ? 2000 + year : 1900 + year;
    }

    private static DateTime? Day(int year, int month, string digits)
    {
        int day = int.Parse(digits, CultureInfo.InvariantCulture);
        return day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateTime(year, month, day) : null;
    }

    /// <summary>An amount with a currency, brackets or a minus after it; null when the text is no such amount.</summary>
    private (CellValue, string?)? Amount(string text)
    {
        ReadOnlySpan<char> core = text;
        bool brackets = false, trailing = false, minus = false;
        if (core.Length > 2 && core[0] == '(' && core[^1] == ')')
        {
            brackets = true;
            core = core[1..^1].Trim(' ');
        }

        // A minus before the currency sign, as -$5.00 is written; before the digits it is read with the number.
        if (core.Length > 1 && core[0] is '-' or '\u2212' && !brackets && !char.IsAsciiDigit(core[1]))
        {
            minus = true;
            core = core[1..].TrimStart(' ');
        }

        string? currency = null;
        bool before = false, spaced = false;
        foreach (string sign in Currencies)
        {
            if (core.StartsWith(sign, StringComparison.Ordinal) && core.Length > sign.Length && !char.IsLetter(core[sign.Length]))
            {
                currency = sign;
                before = true;
                spaced = core[sign.Length] == ' ';
                core = core[sign.Length..].TrimStart(' ');
                break;
            }

            if (core.EndsWith(sign, StringComparison.Ordinal) && core.Length > sign.Length && !char.IsLetter(core[^(sign.Length + 1)]))
            {
                currency = sign;
                spaced = core[^(sign.Length + 1)] == ' ';
                core = core[..^sign.Length].TrimEnd(' ');
                break;
            }
        }

        if (!brackets && core.Length > 1 && core[^1] == '-' && char.IsAsciiDigit(core[^2]))
        {
            trailing = true;
            core = core[..^1];
        }

        if (currency is null && !brackets && !trailing)
        {
            return null;
        }

        if (minus && (currency is null || !before))
        {
            return null;
        }

        if ((brackets || minus) && core.Length > 0 && core[0] is '-' or '+')
        {
            return null;
        }

        string number = core.ToString();
        if (detector.Detect(number) is not (CellValue value, int style) || value.Kind != CellValueKind.Number || TooLong(number))
        {
            return null;
        }

        // Only plain and grouped numbers carry a currency or a sign this way, not percentages, dates or times.
        string code = style == 0 ? "General" : book.Styles[style].NumberFormat;
        if (code != "General" && !code.StartsWith("#,##0", StringComparison.Ordinal))
        {
            return null;
        }

        double amount = value.Number;
        if (brackets || trailing || minus)
        {
            amount = -Math.Abs(amount);
        }

        int point = number.IndexOf(format.NumberDecimalSeparator, StringComparison.Ordinal);
        int decimals = point < 0 ? 0 : number.Length - point - format.NumberDecimalSeparator.Length;
        bool grouped = number.Contains(format.NumberGroupSeparator, StringComparison.Ordinal);
        string shown = (grouped ? "#,##0" : "0") + (decimals > 0 ? "." + new string('0', Math.Min(decimals, 30)) : "");
        if (before && number.StartsWith('+'))
        {
            // The plus stands after the currency sign, as in $+5.00.
            string prefix = "\"" + currency + "\"" + (spaced ? " " : "");
            return (CellValue.FromNumber(amount), $"{prefix}+{shown};{prefix}-{shown};{prefix}{(amount == 0 ? "+" : "")}{shown}");
        }

        if (currency is not null)
        {
            string sign = "\"" + currency + "\"";
            string gap = spaced ? " " : "";
            shown = before ? sign + gap + shown : shown + gap + sign;
        }

        string formatCode = brackets ? $"{shown};({shown})" : trailing ? $"{shown};{shown}-" : minus ? $"{shown};-{shown}"
            : number.StartsWith('+') ? Plus(shown, amount) : shown;
        return (CellValue.FromNumber(amount), formatCode);
    }

    /// <summary>
    /// The format that shows a plain number with its digits after the decimal mark and its grouping as written, such as
    /// <c>0.00</c> for <c>2,50</c> in a culture with a decimal comma; null for General, which shows it as written already.
    /// </summary>
    private string? AsWritten(string text)
    {
        if (text.Contains('E', StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int point = text.IndexOf(format.NumberDecimalSeparator, StringComparison.Ordinal);
        int decimals = 0;
        for (int i = point + format.NumberDecimalSeparator.Length; point >= 0 && i < text.Length && char.IsAsciiDigit(text[i]); i++)
        {
            decimals++;
        }

        bool grouped = text.Contains(format.NumberGroupSeparator, StringComparison.Ordinal);
        if (decimals == 0 && !grouped)
        {
            return null;
        }

        return (grouped ? "#,##0" : "0") + (decimals > 0 ? "." + new string('0', Math.Min(decimals, 30)) : "");
    }

    /// <summary>No-break and narrow no-break spaces, which PDFs use to group digits, as plain spaces.</summary>
    private static string Spaces(string text)
    {
        return text.Contains(' ', StringComparison.Ordinal) || text.Contains(' ', StringComparison.Ordinal) || text.Contains(' ', StringComparison.Ordinal)
            ? text.Replace(' ', ' ').Replace(' ', ' ').Replace(' ', ' ')
            : text;
    }

    /// <summary>The separators and date order the numbers and dates of a document are written with.</summary>
    internal readonly record struct Guess(string Decimal, string Group, string? DatePattern)
    {
        public static Guess From(IEnumerable<string> texts)
        {
            int dot = 0, comma = 0;
            Dictionary<char, int> groups = [];
            int dayFirst = 0, monthFirst = 0;
            Dictionary<char, int> dateMarks = [];
            foreach (string raw in texts)
            {
                string text = Spaces(raw.Trim().Trim('(', ')', '+', '-', '%', '$', '€', '£', '¥', ' '));
                if (text.Length is 0 or > 40 || !char.IsAsciiDigit(text[0]))
                {
                    continue;
                }

                Match date = DateLike().Match(text);
                if (date.Success)
                {
                    int first = int.Parse(date.Groups[1].ValueSpan, CultureInfo.InvariantCulture), second = int.Parse(date.Groups[3].ValueSpan, CultureInfo.InvariantCulture);
                    dayFirst += first > 12 && second <= 12 ? 1 : 0;
                    monthFirst += second > 12 && first <= 12 ? 1 : 0;
                    char mark = date.Groups[2].ValueSpan[0];
                    dateMarks[mark] = dateMarks.GetValueOrDefault(mark) + 1;
                    continue;
                }

                Match grouped = GroupedLike().Match(text);
                if (grouped.Success)
                {
                    char group = grouped.Groups[1].ValueSpan[0];
                    string tail = grouped.Groups[2].Value;
                    if (tail.Length > 0)
                    {
                        // Both marks: the last one is the decimal separator, when it differs from the group mark.
                        if (tail[0] == group)
                        {
                            continue;
                        }

                        groups[group] = groups.GetValueOrDefault(group) + 2;
                        dot += tail[0] == '.' ? 2 : 0;
                        comma += tail[0] == ',' ? 2 : 0;
                    }
                    else if (group == ' ')
                    {
                        groups[' '] = groups.GetValueOrDefault(' ') + 1;
                    }
                    else
                    {
                        // 1,234 or 1.234 alone is a group or three decimals; it counts for the group a little.
                        groups[group] = groups.GetValueOrDefault(group) + 1;
                    }

                    continue;
                }

                Match plain = DecimalLike().Match(text);
                if (plain.Success)
                {
                    dot += plain.Groups[1].ValueSpan[0] == '.' ? 1 : 0;
                    comma += plain.Groups[1].ValueSpan[0] == ',' ? 1 : 0;
                }
            }

            int groupDots = groups.GetValueOrDefault('.'), groupCommas = groups.GetValueOrDefault(',');
            bool commaDecimal = comma > dot || (comma == dot && groupDots > groupCommas);
            string decimalMark = commaDecimal ? "," : ".";
            char groupMark = groups.Where(g => g.Key.ToString() != decimalMark).OrderByDescending(g => g.Value).Select(g => g.Key).FirstOrDefault();
            string groupText = groupMark == default ? (commaDecimal ? "." : ",") : groupMark.ToString();

            string? pattern = null;
            if (dateMarks.Count > 0)
            {
                char mark = dateMarks.MaxBy(m => m.Value).Key;
                bool day = dayFirst > monthFirst || (dayFirst == monthFirst && (commaDecimal || mark == '.'));
                pattern = day ? $"d{mark}M{mark}yyyy" : $"M{mark}d{mark}yyyy";
            }

            return new Guess(decimalMark, groupText, pattern);
        }
    }

    [GeneratedRegex(@"^([0-9]{1,2})(-|/| |\. ?)(\p{L}{3,}\.?)(-|/| |, )([0-9]{2}|[0-9]{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex DayMonthYear();

    [GeneratedRegex(@"^(\p{L}{3,}\.?) ([0-9]{1,2}), ([0-9]{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex MonthDayYear();

    [GeneratedRegex(@"^(\p{L}{3,}\.?)(-| |/)([0-9]{2}|[0-9]{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex MonthYear();

    [GeneratedRegex(@"^[0-9]{1,2}:[0-9]{2}(:[0-9]{2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex TimeOfDay();

    [GeneratedRegex(@"^([0-9]{1,2})([./-])([0-9]{1,2})\2[0-9]{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex DateLike();

    [GeneratedRegex(@"^[1-9][0-9]{0,2}(?:([,. '])[0-9]{3})(?:\1[0-9]{3})*([.,][0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex GroupedLike();

    [GeneratedRegex(@"^(?:[0-9]+(?=[.,](?:[0-9]{1,2}|[0-9]{4,})$)|0(?=[.,][0-9]+$))([.,])[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex DecimalLike();
}
