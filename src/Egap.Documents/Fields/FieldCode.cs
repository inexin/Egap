using System.Globalization;
using System.Text;

namespace Egap.Documents;

/// <summary>
/// A field code taken apart as Word reads it: the instruction, its arguments (quotes removed) and its switches with their
/// values, such as <c>DATE \@ "d MMMM yyyy" \* MERGEFORMAT</c>.
/// </summary>
internal sealed class FieldCode
{
    private FieldCode(string instruction, List<string> arguments, List<(string Name, string? Value)> switches)
    {
        Instruction = instruction;
        Arguments = arguments;
        Switches = switches;
    }

    public string Instruction { get; }

    public List<string> Arguments { get; }

    public List<(string Name, string? Value)> Switches { get; }

    /// <summary>
    /// Takes <paramref name="code"/> apart. The <paramref name="literal"/> spans, in order, are nested fields' results:
    /// their spaces, quotes and backslashes are text, and an empty one outside quotes is an empty argument.
    /// </summary>
    public static FieldCode Parse(string code, List<(int Start, int Length)>? literal = null)
    {
        HashSet<int>? values = literal is null ? null : [];
        List<string> tokens = Tokenize(code, literal, values);
        string instruction = tokens.Count > 0 ? tokens[0].ToUpperInvariant() : "";
        List<string> arguments = [];
        List<(string, string?)> switches = [];
        Func<string, bool> takesValue = instruction switch
        {
            "DISPLAYBARCODE" or "MERGEBARCODE" => BarcodeTakesValue,
            "INDEX" => IndexTakesValue,
            "XE" => EntryTakesValue,
            "INCLUDETEXT" => IncludeTakesValue,
            "TOC" => TocTakesValue,
            _ => TakesValue,
        };
        for (int i = 1; i < tokens.Count; i++)
        {
            string token = tokens[i];
            if (token.Length >= 2 && token[0] == '\\' && token[1] != '\\' && values?.Contains(i) != true)
            {
                string name = token[..2].ToUpperInvariant();
                string? value = token.Length > 2 ? token[2..] : null;
                if (value is null && takesValue(name) && i + 1 < tokens.Count && (!tokens[i + 1].StartsWith('\\') || values?.Contains(i + 1) == true))
                {
                    value = tokens[++i];
                }

                switches.Add((name, value));
            }
            else
            {
                arguments.Add(token);
            }
        }

        return new FieldCode(instruction, arguments, switches);
    }

    private static bool TakesValue(string name) => name is "\\@" or "\\#" or "\\*" or "\\R" or "\\S" or "\\O" or "\\T" or "\\L" or "\\B" or "\\F" or "\\C";

    /// <summary>TOC's <c>\n</c> (levels without page numbers) and <c>\p</c> (separator) take values too.</summary>
    private static bool TocTakesValue(string name) => name is "\\N" or "\\P" || TakesValue(name);

    /// <summary>INCLUDETEXT's switches that take a value: <c>\c</c> (converter), <c>\n</c> (namespaces), <c>\t</c> (XSL transform) and <c>\x</c> (XPath).</summary>
    private static bool IncludeTakesValue(string name) => name is "\\C" or "\\N" or "\\T" or "\\X" or "\\*";

    /// <summary>INDEX's switches that take a value; <c>\r</c> (run-in) and <c>\y</c> (yomi) take none.</summary>
    private static bool IndexTakesValue(string name) => name is @"\B" or @"\C" or @"\D" or @"\E" or @"\F" or @"\G" or @"\H" or @"\K" or @"\L" or @"\P" or @"\S" or @"\Z" or @"\*";

    /// <summary>XE's switches that take a value; <c>\b</c> (bold) and <c>\i</c> (italic) take none.</summary>
    private static bool EntryTakesValue(string name) => name is @"\F" or @"\R" or @"\T" or @"\Y" or @"\*";

    /// <summary>DISPLAYBARCODE's and MERGEBARCODE's switches that take a value; <c>\t</c>, <c>\x</c> and <c>\d</c> take none.</summary>
    private static bool BarcodeTakesValue(string name) => name is "\\H" or "\\S" or "\\Q" or "\\P" or "\\C" or "\\R" or "\\F" or "\\B" or "\\*";

    public string? Switch(string name)
    {
        foreach ((string n, string? v) in Switches)
        {
            if (n == name)
            {
                return v ?? "";
            }
        }

        return null;
    }

    public bool Has(string name)
    {
        return Switch(name) is not null;
    }

    /// <summary>Applies the \* text and number format switches (other than MERGEFORMAT and CHARFORMAT) to a result.</summary>
    public string ApplyGeneralFormat(string text)
    {
        // Numbers in words come first, so that a case switch before or after one works on the words.
        foreach ((string name, string? value) in Switches)
        {
            if (name == "\\*" && value is not null && NumberStyleOf(value) is { } style
                && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
            {
                text = Numbering.Format(number, style);

                // Word writes words in lower case; \* FirstCap or \* Caps raises them.
                if (style is NumberStyle.CardinalText or NumberStyle.OrdinalText)
                {
                    text = text.ToLowerInvariant();
                }
            }
        }

        foreach ((string name, string? value) in Switches)
        {
            if (name != "\\*" || value is null)
            {
                continue;
            }

            switch (value.ToUpperInvariant())
            {
                case "UPPER":
                    text = text.ToUpperInvariant();
                    break;
                case "LOWER":
                    text = text.ToLowerInvariant();
                    break;
                case "FIRSTCAP":
                    text = text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
                    break;
                case "CAPS":
                    text = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.ToLowerInvariant());
                    break;
            }
        }

        return text;
    }

    /// <summary>A number in Word's \# numeric picture, such as "0.00", "#,##0" or "$#,##0.00;($#,##0.00)".</summary>
    public static string FormatNumber(double value, string picture, char decimalSymbol = '.')
    {
        return NumberPicture.Format(value, picture, decimalSymbol);
    }

    /// <summary>A date in Word's \@ picture, turned into .NET's format: am/pm to tt, quoted text kept.</summary>
    public static string FormatDate(DateTimeOffset value, string picture)
    {
        StringBuilder format = new();
        for (int i = 0; i < picture.Length; i++)
        {
            char c = picture[i];
            if (c == '\'')
            {
                int end = picture.IndexOf('\'', i + 1);
                end = end < 0 ? picture.Length : end;
                format.Append('"').Append(picture, i + 1, end - i - 1).Append('"');
                i = end;
            }
            else if (picture.AsSpan(i).StartsWith("am/pm", StringComparison.OrdinalIgnoreCase))
            {
                format.Append("tt");
                i += 4;
            }
            else if (c is 'y' or 'Y' or 'd' or 'D' or 'h' or 'H' or 'm' or 's' or 'S' or 'M')
            {
                format.Append(c switch { 'Y' => 'y', 'D' => 'd', 'S' => 's', _ => c });
            }
            else if (char.IsLetter(c))
            {
                format.Append('\\').Append(c);
            }
            else
            {
                format.Append(c is '/' or ':' ? "\\" + c : c.ToString());
            }
        }

        // A lone letter would name one of .NET's standard formats instead: % makes it a custom one.
        if (format.Length == 1 && char.IsAsciiLetter(format[0]))
        {
            format.Insert(0, '%');
        }

        try
        {
            return value.ToString(format.ToString(), CultureInfo.GetCultureInfo("en-US"));
        }
        catch (FormatException)
        {
            return value.ToString("d", CultureInfo.GetCultureInfo("en-US"));
        }
    }

    private static NumberStyle? NumberStyleOf(string name)
    {
        return name switch
        {
            "ARABIC" or "Arabic" => NumberStyle.Decimal,
            "ROMAN" => NumberStyle.UpperRoman,
            "roman" => NumberStyle.LowerRoman,
            "ALPHABETIC" => NumberStyle.UpperLetter,
            "alphabetic" => NumberStyle.LowerLetter,
            "Ordinal" or "ORDINAL" => NumberStyle.Ordinal,
            "CardText" or "CARDTEXT" => NumberStyle.CardinalText,
            "OrdText" or "ORDTEXT" => NumberStyle.OrdinalText,
            _ => null,
        };
    }

    /// <summary>The code's words and quoted texts; <paramref name="values"/> gets those that start with a literal span.</summary>
    private static List<string> Tokenize(string code, List<(int Start, int Length)>? literal, HashSet<int>? values)
    {
        List<string> tokens = [];
        int i = 0, next = 0;
        bool AtLiteral() => literal is not null && next < literal.Count && literal[next].Start == i;
        while (i < code.Length || AtLiteral())
        {
            bool starts = AtLiteral();
            if (!starts && char.IsWhiteSpace(code[i]))
            {
                i++;
                continue;
            }

            StringBuilder token = new();
            if (starts)
            {
                values!.Add(tokens.Count);
            }

            if (!starts && code[i] == '"')
            {
                i++;
                while (i < code.Length)
                {
                    if (AtLiteral())
                    {
                        Take(token);
                        continue;
                    }

                    if (code[i] == '"')
                    {
                        break;
                    }

                    if (code[i] == '\\' && i + 1 < code.Length && code[i + 1] is '"' or '\\')
                    {
                        i++;
                    }

                    token.Append(code[i++]);
                }

                i++;
                tokens.Add(token.ToString());
                continue;
            }

            while (true)
            {
                if (AtLiteral())
                {
                    Take(token);
                }
                else if (i < code.Length && !char.IsWhiteSpace(code[i]) && code[i] != '"')
                {
                    token.Append(code[i++]);
                }
                else
                {
                    break;
                }
            }

            tokens.Add(token.ToString());
        }

        return tokens;

        void Take(StringBuilder token)
        {
            int length = literal![next++].Length;
            token.Append(code, i, length);
            i += length;
        }
    }
}
