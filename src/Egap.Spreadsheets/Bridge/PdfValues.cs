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
    private readonly NumberFormatInfo format;

    private PdfValues(CultureInfo culture, string? datePattern, Workbook book)
    {
        this.book = book;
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

        return new PdfValues(chosen, datePattern, book);
    }

    /// <summary>The value of <paramref name="text"/> with the number format that shows it as written (null for General), or null to keep it as text.</summary>
    public (CellValue Value, string? Format)? Read(string text)
    {
        text = Spaces(text.Trim());
        if (text.Length == 0 || text.Length > 64)
        {
            return null;
        }

        if (detector.Detect(text) is (CellValue plain, int style))
        {
            return (plain, style == 0 ? null : book.Styles[style].NumberFormat);
        }

        return Amount(text);
    }

    /// <summary>An amount with a currency, brackets or a minus after it; null when the text is no such amount.</summary>
    private (CellValue, string?)? Amount(string text)
    {
        ReadOnlySpan<char> core = text;
        bool brackets = false, trailing = false;
        if (core.Length > 2 && core[0] == '(' && core[^1] == ')')
        {
            brackets = true;
            core = core[1..^1].Trim(' ');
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

        if (brackets && core.Length > 0 && core[0] is '-' or '+')
        {
            return null;
        }

        string number = core.ToString();
        if (detector.Detect(number) is not (CellValue value, int style) || value.Kind != CellValueKind.Number)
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
        if (brackets || trailing)
        {
            amount = -Math.Abs(amount);
        }

        int point = number.IndexOf(format.NumberDecimalSeparator, StringComparison.Ordinal);
        int decimals = point < 0 ? 0 : number.Length - point - format.NumberDecimalSeparator.Length;
        bool grouped = number.Contains(format.NumberGroupSeparator, StringComparison.Ordinal);
        string shown = (grouped ? "#,##0" : "0") + (decimals > 0 ? "." + new string('0', Math.Min(decimals, 30)) : "");
        if (currency is not null)
        {
            string sign = "\"" + currency + "\"";
            string gap = spaced ? " " : "";
            shown = before ? sign + gap + shown : shown + gap + sign;
        }

        string formatCode = brackets ? $"{shown};({shown})" : trailing ? $"{shown};{shown}-" : shown;
        return (CellValue.FromNumber(amount), formatCode);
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

    [GeneratedRegex(@"^(\d{1,2})([./-])(\d{1,2})\2\d{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex DateLike();

    [GeneratedRegex(@"^\d{1,3}(?:([,. '])\d{3})(?:\1\d{3})*([.,]\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex GroupedLike();

    [GeneratedRegex(@"^\d+([.,])(?:\d{1,2}|\d{4,})$", RegexOptions.CultureInvariant)]
    private static partial Regex DecimalLike();
}
