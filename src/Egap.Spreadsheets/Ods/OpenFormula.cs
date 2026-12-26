using System.Text;

using Egap.Spreadsheets.Formulas;

namespace Egap.Spreadsheets.Ods;

/// <summary>
/// Translates OpenFormula (ODF 1.3 Part 4), as ODS files store formulas, into Excel's formula text: bracketed references
/// such as <c>[.A1:.B2]</c> and <c>[$'My sheet'.A1]</c> become <c>A1:B2</c> and <c>'My sheet'!A1</c>, semicolons
/// between arguments become commas, inline arrays take Excel's separators, the union and intersection operators become
/// Excel's, <c>TRUE()</c> and <c>FALSE()</c> become constants, and function names lose the namespaces ODF gives
/// Excel's newer and legacy functions.
/// </summary>
internal static class OpenFormula
{
    /// <summary>ODF names of functions whose Excel names differ, beyond the prefixes <see cref="FunctionName"/> drops.</summary>
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FORMULA"] = "FORMULATEXT",
        ["ORG.OPENOFFICE.ERRORTYPE"] = "ERROR.TYPE",
        ["ERRORTYPE"] = "ERROR.TYPE",
        ["FDIST"] = "F.DIST",
        ["FINV"] = "F.INV",
        ["SKEWP"] = "SKEW.P",
        ["CHISQDIST"] = "CHISQ.DIST",
        ["CHISQINV"] = "CHISQ.INV",
    };

    /// <summary>
    /// The functions whose last argument, cumulative, ODF lets a formula leave out and Excel does not, by the arguments they
    /// have without it.
    /// </summary>
    private static readonly Dictionary<string, int> CumulativeLeftOut = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CHISQDIST"] = 2,
        ["FDIST"] = 3,
    };

    /// <summary>An open parenthesis: the ODF function it is the argument list of, and where the current argument starts.</summary>
    private record struct Frame(bool Function, string? Name, int ArgumentStart, int Arguments, bool Union);

    /// <summary>
    /// Excel's text for a formula an ODS cell or name holds: with the <c>of:</c> namespace, no namespace, or Excel's own
    /// <c>msoxl:</c>, with or without the leading <c>=</c>. Null for a formula of another syntax.
    /// </summary>
    /// <param name="formula">The formula as the file holds it.</param>
    /// <param name="exact">False when a part had no Excel form and became <c>#REF!</c> or <c>#NAME?</c>: a reference to
    /// another file, or one Excel cannot write.</param>
    /// <param name="sheets">The workbook's sheet names, to tell a name local to a sheet, written <c>Sheet.Name</c>, from a
    /// name with a dot in it.</param>
    /// <param name="books">The number of the linked book for another file and one of its sheets, as Excel's <c>[1]Sheet!A1</c>
    /// numbers it; without it, such a reference becomes <c>#REF!</c>.</param>
    /// <param name="renamed">The names in Excel's text of the sheets that are not called what the formula calls them.</param>
    public static string? ToExcel(string formula, out bool exact, IReadOnlySet<string>? sheets = null, Func<string, string, int>? books = null,
        IReadOnlyDictionary<string, string>? renamed = null)
    {
        exact = true;
        ReadOnlySpan<char> text = formula;
        int colon = text.IndexOf(':');
        bool excel = false;
        if (colon > 0 && colon < 12 && text[..colon].IndexOfAny("=[('\"") < 0)
        {
            string ns = formula[..colon];
            if (ns.Equals("msoxl", StringComparison.OrdinalIgnoreCase))
            {
                excel = true;
            }
            else if (!(ns.Equals("of", StringComparison.OrdinalIgnoreCase) || ns.Equals("oooc", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            text = text[(colon + 1)..];
        }

        text = text.TrimStart();
        if (text.StartsWith("="))
        {
            text = text[1..];
        }

        return excel ? text.ToString() : Translate(text, ref exact, sheets, books, renamed);
    }

    private static string Translate(ReadOnlySpan<char> text, ref bool exact, IReadOnlySet<string>? sheets, Func<string, string, int>? books,
        IReadOnlyDictionary<string, string>? renamed)
    {
        StringBuilder output = new(text.Length);
        int arrayDepth = 0;
        int i = 0;

        // The parentheses are followed only for a formula that may need it: with a union, or a function above.
        Stack<Frame>? parens = text.Contains('~') || text.Contains("DIST", StringComparison.OrdinalIgnoreCase) ? new() : null;
        List<(int At, char Parenthesis)>? wraps = null;
        string? function = null;

        // A union that is one argument of a function takes parentheses, as its commas would else part arguments.
        void EndArgument(Frame frame)
        {
            if (frame.Union)
            {
                (wraps ??= []).Add((frame.ArgumentStart, '('));
                wraps.Add((output.Length, ')'));
            }
        }

        while (i < text.Length)
        {
            char c = text[i];
            switch (c)
            {
                case '"':
                    {
                        int end = i + 1;
                        while (end < text.Length && !(text[end] == '"' && (end + 1 >= text.Length || text[end + 1] != '"')))
                        {
                            end += text[end] == '"' ? 2 : 1;
                        }

                        end = Math.Min(end + 1, text.Length);
                        output.Append(text[i..end]);
                        i = end;
                        continue;
                    }

                case '[':
                    {
                        int end = ReferenceEnd(text, i);
                        if (end > i + 1 && end + 1 < text.Length && text[end + 1] == '!' && text[(i + 1)..end].IndexOfAnyExceptInRange('0', '9') < 0)
                        {
                            // A name in a linked book, [1]!Rate, which office suites keep as Excel wrote it.
                            int open = i;
                            i = end + 2;
                            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.' or '\\'))
                            {
                                i++;
                            }

                            output.Append(text[open..i]);
                            continue;
                        }

                        output.Append(Reference(text[(i + 1)..Math.Max(i + 1, end)], ref exact, books, renamed));
                        i = end + 1;
                        continue;
                    }

                case '{':
                    arrayDepth++;
                    output.Append(c);
                    break;
                case '}':
                    arrayDepth = Math.Max(0, arrayDepth - 1);
                    output.Append(c);
                    break;
                case '(' when parens is not null:
                    int before = output.Length - 1;
                    while (before >= 0 && output[before] == ' ')
                    {
                        before--;
                    }

                    bool call = before >= 0 && (char.IsLetterOrDigit(output[before]) || output[before] is '_' or '.' or ')' or ']');
                    output.Append(c);
                    parens.Push(new Frame(call, function, output.Length, 1, false));
                    function = null;
                    break;
                case ')' when parens is not null:
                    if (parens.TryPop(out Frame closed) && closed.Function)
                    {
                        EndArgument(closed);
                        if (closed.Name is not null && CumulativeLeftOut.TryGetValue(closed.Name, out int without) && closed.Arguments == without)
                        {
                            output.Append(",TRUE");
                        }
                    }

                    output.Append(c);
                    break;
                case ';':
                    if (arrayDepth == 0 && parens is not null && parens.TryPeek(out Frame argument) && argument.Function)
                    {
                        EndArgument(argument);
                        parens.Pop();
                        parens.Push(argument with { ArgumentStart = output.Length + 1, Arguments = argument.Arguments + 1, Union = false });
                    }

                    output.Append(',');
                    break;
                case '|':
                    output.Append(arrayDepth > 0 ? ';' : '|');
                    break;
                case '~':
                    if (parens is not null && parens.TryPeek(out Frame united) && united.Function)
                    {
                        parens.Pop();
                        parens.Push(united with { Union = true });
                    }

                    output.Append(',');
                    break;
                case '!':
                    output.Append(' ');
                    break;
                case '#':
                    {
                        // An error constant: #N/A, #DIV/0!, #REF! and the rest, in capitals as Excel writes them (LibreOffice
                        // can write #ref!).
                        int end = i + 1;
                        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '/' or '_'))
                        {
                            end++;
                        }

                        if (end < text.Length && text[end] is '!' or '?')
                        {
                            end++;
                        }

                        for (; i < end; i++)
                        {
                            output.Append(char.ToUpperInvariant(text[i]));
                        }

                        continue;
                    }

                default:
                    if (c == '$' && i + 1 < text.Length && text[i + 1] == '$')
                    {
                        // $$ marks a named expression (ODF 1.3 Part 4, 5.11), which Excel writes as the name alone.
                        i = NamedExpression(text, i, output, ref exact);
                        continue;
                    }

                    // The $ before a sheet's name, as in $'My sheet'.Rate, has no place in Excel's.
                    if (c == '$' && sheets is not null && i + 1 < text.Length && text[i + 1] == '\'' && QuotedSheetName(text, i + 1, sheets) is not null)
                    {
                        i++;
                        continue;
                    }

                    if (char.IsLetter(c) || c == '_' || c == '$')
                    {
                        int end = i;
                        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '.' or '$'))
                        {
                            end++;
                        }

                        int next = end;
                        while (next < text.Length && text[next] == ' ')
                        {
                            next++;
                        }

                        string word = text[i..end].ToString();
                        if (next < text.Length && text[next] == '(')
                        {
                            string name = FunctionName(word);
                            if (name is "TRUE" or "FALSE" && CloseFollows(text, next + 1, out int close))
                            {
                                output.Append(name);
                                i = close + 1;
                                continue;
                            }

                            function = parens is null ? null : word;
                            output.Append(FutureFunctions.StoredName(name));
                            i = end;
                            continue;
                        }

                        // A name local to a sheet: Sheet.Name in OpenFormula, Sheet!Name in Excel.
                        int dot = word.IndexOf('.');
                        int start = word is ['$', ..] ? 1 : 0;
                        if (dot > start && dot < word.Length - 1 && sheets is not null && sheets.Contains(word[start..dot]))
                        {
                            output.Append(SheetNames.Quoted(Named(word[start..dot], renamed))).Append('!');
                            if (word.AsSpan(dot + 1).StartsWith("$$"))
                            {
                                i = NamedExpression(text, i + dot + 1, output, ref exact);
                                continue;
                            }

                            output.Append(word, dot + 1, word.Length - dot - 1);
                        }
                        else
                        {
                            output.Append(word);
                        }

                        i = end;
                        continue;
                    }

                    if (c == '\'' && books is not null && ExternalName(text, i) is (string nameFile, string externalName, int externalEnd))
                    {
                        // A name in another file as LibreOffice writes it outside brackets, 'file:///c:/rates.ods'#Rate: [1]!Rate.
                        output.Append('[').Append(books(nameFile, "").ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("]!").Append(externalName);
                        i = externalEnd;
                        continue;
                    }

                    if (c == '\'' && i + 1 < text.Length && text[i + 1] == '[' && LinkedSheetName(text, i) is int after)
                    {
                        // A name of a linked book's sheet, '[1]My sheet'!Rate, kept as Excel wrote it.
                        output.Append(text[i..after]);
                        i = after;
                        continue;
                    }

                    if (c == '\'' && sheets is not null && QuotedSheetName(text, i, sheets) is ({ } sheet, int nameStart, int nameEnd))
                    {
                        output.Append(SheetNames.Quoted(Named(sheet, renamed))).Append('!');
                        if (text[nameStart..].StartsWith("$$"))
                        {
                            i = NamedExpression(text, nameStart, output, ref exact);
                            continue;
                        }

                        output.Append(text[nameStart..nameEnd]);
                        i = nameEnd;
                        continue;
                    }

                    if (c == '\'')
                    {
                        // A quoted name that is none of these is copied whole, so that no quote inside it is looked into again.
                        int end = Math.Min(QuoteEnd(text, i) + 1, text.Length);
                        output.Append(text[i..end]);
                        i = end;
                        continue;
                    }

                    if (char.IsAsciiDigit(c) || c == '.')
                    {
                        // A number, its exponent's sign included, so that 1E-3 is not read as 1E minus 3.
                        int end = i;
                        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '.'
                            || ((text[end] is 'e' or 'E') && end + 1 < text.Length && (char.IsAsciiDigit(text[end + 1]) || text[end + 1] is '+' or '-'))
                            || (text[end] is '+' or '-' && end > i && text[end - 1] is 'e' or 'E')))
                        {
                            end++;
                        }

                        output.Append(text[i..Math.Max(end, i + 1)]);
                        i = Math.Max(end, i + 1);
                        continue;
                    }

                    output.Append(c);
                    break;
            }

            i++;
        }

        if (wraps is null)
        {
            return output.ToString();
        }

        wraps.Sort((a, b) => a.At.CompareTo(b.At));
        StringBuilder wrapped = new(output.Length + wraps.Count);
        int copied = 0;
        foreach ((int at, char parenthesis) in wraps)
        {
            wrapped.Append(output, copied, at - copied).Append(parenthesis);
            copied = at;
        }

        return wrapped.Append(output, copied, output.Length - copied).ToString();
    }

    /// <summary>
    /// The named expression whose <c>$$</c> is at <paramref name="at"/>, written as Excel writes it, and the index after it.
    /// A quoted name that Excel could not hold becomes <c>#NAME?</c>.
    /// </summary>
    private static int NamedExpression(ReadOnlySpan<char> text, int at, StringBuilder output, ref bool exact)
    {
        int start = at + 2;
        if (start >= text.Length || text[start] != '\'')
        {
            int end = start;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '.'))
            {
                end++;
            }

            output.Append(text[start..end]);
            return end;
        }

        int close = QuoteEnd(text, start);
        ReadOnlySpan<char> name = text[(start + 1)..Math.Min(close, text.Length)];
        bool valid = name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_');
        foreach (char ch in name)
        {
            valid &= char.IsLetterOrDigit(ch) || ch is '_' or '.' or '\\';
        }

        if (valid)
        {
            output.Append(name);
        }
        else
        {
            output.Append("#NAME?");
            exact = false;
        }

        return Math.Min(close + 1, text.Length);
    }

    /// <summary>
    /// Where a quoted linked sheet and its name end, as in <c>'[1]My sheet'!Rate</c>: a book number, the sheet, a quote, an
    /// exclamation mark and a name; null for anything else.
    /// </summary>
    private static int? LinkedSheetName(ReadOnlySpan<char> text, int at)
    {
        int i = at + 2;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
        }

        if (i == at + 2 || i >= text.Length || text[i] != ']')
        {
            return null;
        }

        while (++i < text.Length)
        {
            if (text[i] == '\'')
            {
                if (i + 1 < text.Length && text[i + 1] == '\'')
                {
                    i++;
                    continue;
                }

                break;
            }
        }

        int start = i + 2;
        if (start >= text.Length || text[i + 1] != '!' || !(char.IsLetter(text[start]) || text[start] == '_'))
        {
            return null;
        }

        int end = start;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '.'))
        {
            end++;
        }

        return end;
    }

    /// <summary>A quoted sheet name followed by a dot and a name, as in <c>'My sheet'.Rate</c>: the sheet and where the name lies.</summary>
    private static (string Sheet, int NameStart, int NameEnd)? QuotedSheetName(ReadOnlySpan<char> text, int at, IReadOnlySet<string> sheets)
    {
        StringBuilder sheet = new();
        int i = at + 1;
        while (i < text.Length)
        {
            if (text[i] == '\'')
            {
                if (i + 1 < text.Length && text[i + 1] == '\'')
                {
                    sheet.Append('\'');
                    i += 2;
                    continue;
                }

                break;
            }

            sheet.Append(text[i++]);
        }

        int start = i + 2;
        if (i + 1 >= text.Length || text[i + 1] != '.' || start >= text.Length
            || !(char.IsLetter(text[start]) || text[start] == '_' || text[start..].StartsWith("$$")))
        {
            return null;
        }

        int end = text[start..].StartsWith("$$") ? start + 2 : start;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '.'))
        {
            end++;
        }

        return sheets.Contains(sheet.ToString()) ? (sheet.ToString(), start, end) : null;
    }

    /// <summary>Excel's name for an ODF function name: without the <c>COM.MICROSOFT.</c> and <c>LEGACY.</c> prefixes, upper case.</summary>
    public static string FunctionName(string name)
    {
        string upper = name.ToUpperInvariant();
        if (Renamed.TryGetValue(upper, out string? renamed))
        {
            return renamed;
        }

        foreach (string prefix in (string[])["COM.MICROSOFT.", "LEGACY.", "_XLFN._XLWS.", "_XLFN."])
        {
            if (upper.StartsWith(prefix, StringComparison.Ordinal))
            {
                return upper[prefix.Length..];
            }
        }

        return upper;
    }

    private static bool CloseFollows(ReadOnlySpan<char> text, int at, out int close)
    {
        close = at;
        while (close < text.Length && text[close] == ' ')
        {
            close++;
        }

        return close < text.Length && text[close] == ')';
    }

    /// <summary>The index of the bracket that closes the reference opened at <paramref name="open"/>, past quoted names.</summary>
    private static int ReferenceEnd(ReadOnlySpan<char> text, int open)
    {
        int i = open + 1;
        while (i < text.Length && text[i] != ']')
        {
            if (text[i] == '\'')
            {
                i++;
                while (i < text.Length && !(text[i] == '\'' && (i + 1 >= text.Length || text[i + 1] != '\'')))
                {
                    i += text[i] == '\'' ? 2 : 1;
                }
            }

            i++;
        }

        return Math.Min(i, text.Length);
    }

    /// <summary>
    /// A quoted file and a name after <c>#</c> at <paramref name="at"/>, <c>'file'#Name</c>, with the index after the name; null
    /// when the text there is not one.
    /// </summary>
    private static (string File, string Name, int End)? ExternalName(ReadOnlySpan<char> text, int at)
    {
        int i = QuoteEnd(text, at);
        if (i + 2 >= text.Length || text[i + 1] != '#' || !(char.IsLetter(text[i + 2]) || text[i + 2] == '_'))
        {
            return null;
        }

        int end = i + 2;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '.' or '\\'))
        {
            end++;
        }

        if (end < text.Length && text[end] is '(' or '!' or '.')
        {
            return null;
        }

        return (text[(at + 1)..i].ToString().Replace("''", "'", StringComparison.Ordinal), text[(i + 2)..end].ToString(), end);
    }

    /// <summary>Where the quote opened at <paramref name="at"/> closes, past doubled quotes; the text's end or beyond when it does not.</summary>
    private static int QuoteEnd(ReadOnlySpan<char> text, int at)
    {
        int i = at + 1;
        while (i < text.Length && !(text[i] == '\'' && (i + 1 >= text.Length || text[i + 1] != '\'')))
        {
            i += text[i] == '\'' ? 2 : 1;
        }

        return i;
    }

    private static string Named(string sheet, IReadOnlyDictionary<string, string>? renamed) =>
        renamed is not null && renamed.TryGetValue(sheet, out string? name) ? name : sheet;

    /// <summary>
    /// A bracketed reference's inside, such as <c>$Sheet1.A1:.B$2</c>, as Excel writes it. <paramref name="nested"/> marks what
    /// follows another file's name, which names no further file.
    /// </summary>
    private static string Reference(ReadOnlySpan<char> inside, ref bool exact, Func<string, string, int>? books = null,
        IReadOnlyDictionary<string, string>? renamed = null, bool nested = false)
    {
        inside = inside.Trim();
        if (!nested && inside.Length > 0 && inside[0] == '\'' && LooksExternal(inside, out int close))
        {
            // Another file's sheet: 'file:///c:/other.ods'#$Sheet1.A1, which Excel writes [1]Sheet1!A1 for its first linked book.
            string file = inside[1..close].ToString().Replace("''", "'", StringComparison.Ordinal);
            ReadOnlySpan<char> rest = inside[(close + 2)..];

            // A name defined in the other file: 'file:///c:/other.ods'#$$'Rates', Excel's [1]!Rates.
            if (rest is ['$', '$', _, ..] && books is not null)
            {
                string name = rest[2..].Trim().ToString();
                if (name is ['\'', .., '\''])
                {
                    name = name[1..^1].Replace("''", "'", StringComparison.Ordinal);
                }

                if (name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '\\'))
                {
                    return "[" + books(file, "").ToString(System.Globalization.CultureInfo.InvariantCulture) + "]!" + name;
                }
            }

            bool inner = true;
            string local = Reference(rest, ref inner, nested: true);
            int bang = local.LastIndexOf('!');
            if (books is null || !inner || bang <= 0 || local.IndexOf(':') is int colon && colon >= 0 && colon < bang)
            {
                exact = false;
                return "#REF!";
            }

            string sheet = local[0] == '\'' ? local[1..(bang - 1)].Replace("''", "'", StringComparison.Ordinal) : local[..bang];
            string number = "[" + books(file, sheet).ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";

            // After the book's number a sheet named like a cell, such as Q1, needs no quotes; other names quote as they do.
            bool word = sheet.Length > 0 && (char.IsLetter(sheet[0]) || sheet[0] == '_') && sheet.All(c => char.IsLetterOrDigit(c) || c is '_' or '.');
            return local[0] != '\'' ? number + local : word ? number + sheet + local[bang..] : "'" + number + local[1..];
        }

        if (inside.IndexOf("#REF!") >= 0)
        {
            return "#REF!";
        }

        int split = TopColon(inside);
        ReadOnlySpan<char> first = split < 0 ? inside : inside[..split];
        ReadOnlySpan<char> second = split < 0 ? [] : inside[(split + 1)..];
        if (!Part(first, out string? sheet1, out string cell1) || (split >= 0 && !Part(second, out _, out _)))
        {
            exact = false;
            return "#REF!";
        }

        string? sheet2 = null;
        string cell2 = "";
        if (split >= 0)
        {
            Part(second, out sheet2, out cell2);
        }

        if (renamed is not null)
        {
            sheet1 = sheet1 is null ? null : Named(sheet1, renamed);
            sheet2 = sheet2 is null ? null : Named(sheet2, renamed);
        }

        string prefix = "";
        if (sheet1 is not null)
        {
            prefix = sheet2 is not null && sheet2 != sheet1
                ? (SheetNames.IsPlain(sheet1) && SheetNames.IsPlain(sheet2) ? sheet1 + ":" + sheet2 : "'" + (sheet1 + ":" + sheet2).Replace("'", "''", StringComparison.Ordinal) + "'") + "!"
                : SheetNames.Quoted(sheet1) + "!";
        }

        return split < 0 ? prefix + cell1 : prefix + cell1 + ":" + cell2;
    }

    /// <summary>Whether a reference that starts with a quote names another file: the quote is followed by <c>#</c>.</summary>
    private static bool LooksExternal(ReadOnlySpan<char> inside, out int close)
    {
        close = QuoteEnd(inside, 0);
        return close + 1 < inside.Length && inside[close + 1] == '#';
    }

    /// <summary>The colon that joins the two ends of a range, outside quoted sheet names; -1 for none.</summary>
    private static int TopColon(ReadOnlySpan<char> inside)
    {
        bool quoted = false;
        for (int i = 0; i < inside.Length; i++)
        {
            if (inside[i] == '\'')
            {
                quoted = !quoted;
            }
            else if (inside[i] == ':' && !quoted)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>One end of a reference: an optional sheet (with <c>$</c>, perhaps quoted), a dot, and a cell, column or row.</summary>
    private static bool Part(ReadOnlySpan<char> part, out string? sheet, out string cell)
    {
        sheet = null;
        cell = "";
        part = part.Trim();
        int dot;
        if (part.Length > 0 && part[0] == '$')
        {
            part = part[1..];
        }

        if (part.Length > 0 && part[0] == '\'')
        {
            StringBuilder name = new();
            int i = 1;
            while (i < part.Length)
            {
                if (part[i] == '\'')
                {
                    if (i + 1 < part.Length && part[i + 1] == '\'')
                    {
                        name.Append('\'');
                        i += 2;
                        continue;
                    }

                    break;
                }

                name.Append(part[i]);
                i++;
            }

            sheet = name.ToString();
            dot = i + 1;
            if (dot >= part.Length || part[dot] != '.')
            {
                return false;
            }
        }
        else
        {
            dot = part.LastIndexOf('.');
            if (dot < 0)
            {
                return false;
            }

            if (dot > 0)
            {
                sheet = part[..dot].ToString();
            }
        }

        ReadOnlySpan<char> address = part[(dot + 1)..];
        if (address.Length == 0)
        {
            return false;
        }

        foreach (char ch in address)
        {
            if (!(char.IsAsciiLetter(ch) || char.IsAsciiDigit(ch) || ch == '$'))
            {
                return false;
            }
        }

        cell = address.ToString().ToUpperInvariant();
        return true;
    }
}
