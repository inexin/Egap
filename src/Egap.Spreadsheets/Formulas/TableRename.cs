using System.Text;

namespace Egap.Spreadsheets.Formulas;

/// <summary>Writes a table's new name, or its columns' new names, into the text of a formula, as Excel does on a rename.</summary>
internal static class TableRename
{
    /// <summary>The formula with every use of the table named <paramref name="from"/> naming <paramref name="to"/>.</summary>
    public static string Apply(string formula, string from, string to) =>
        formula.Contains(from, StringComparison.OrdinalIgnoreCase) ? Rewrite(formula, from, to, null, false) : formula;

    /// <summary>
    /// The formula with the structured references to columns of a table naming the columns' new names.
    /// </summary>
    /// <param name="formula">The formula's text.</param>
    /// <param name="table">The table's name.</param>
    /// <param name="columns">The new names by the old.</param>
    /// <param name="inside">Whether the formula is in the table, where a reference may leave the table's name out.</param>
    public static string Columns(string formula, string table, IReadOnlyDictionary<string, string> columns, bool inside) =>
        formula.Contains('[', StringComparison.Ordinal) ? Rewrite(formula, table, null, columns, inside) : formula;

    private static string Rewrite(string formula, string table, string? newName, IReadOnlyDictionary<string, string>? columns, bool inside)
    {
        StringBuilder? changed = null;
        int copied = 0;
        bool external = false;

        void Replace(int start, int end, string text)
        {
            (changed ??= new StringBuilder(formula.Length + 16)).Append(formula, copied, start - copied).Append(text);
            copied = end;
        }

        int i = 0;
        while (i < formula.Length)
        {
            char c = formula[i];
            if (c is '"' or '\'')
            {
                int end = AfterQuoted(formula, i, c);

                // A quoted sheet of another book: what follows belongs to that book.
                external |= c == '\'' && formula.AsSpan(i, end - i).Contains('[');
                i = end;
            }
            else if (c == '#')
            {
                i += ErrorLength(formula, i);
            }
            else if (c == '[')
            {
                int end = AfterBracket(formula, i);
                int next = AfterWord(formula, end);
                if (next < formula.Length && formula[next] == '!')
                {
                    // A book's number before a sheet or a name.
                    external = true;
                    i = next + 1;
                    continue;
                }

                if (inside && columns is not null)
                {
                    Specifiers(formula, i, end, columns, Replace);
                }

                i = end;
            }
            else if (FormulaParser.IsWordChar(c))
            {
                int end = AfterWord(formula, i);
                char after = end < formula.Length ? formula[end] : '\0';
                bool named = !external && after is not ('!' or '(') && formula.AsSpan(i, end - i).Equals(table, StringComparison.OrdinalIgnoreCase);
                if (after != '!')
                {
                    external = false;
                }

                if (named && newName is not null)
                {
                    Replace(i, end, newName);
                }

                if (after == '[')
                {
                    int close = AfterBracket(formula, end);
                    if (named && columns is not null)
                    {
                        Specifiers(formula, end, close, columns, Replace);
                    }

                    end = close;
                }

                i = end;
            }
            else
            {
                i++;
            }
        }

        return changed is null ? formula : changed.Append(formula, copied, formula.Length - copied).ToString();
    }

    /// <summary>
    /// Renames the columns a structured reference's brackets name: <c>[Qty]</c>, <c>[@Qty]</c>, or each inner pair of
    /// <c>[[#This Row],[Qty]:[Price]]</c>.
    /// </summary>
    private static void Specifiers(string formula, int open, int close, IReadOnlyDictionary<string, string> columns, Action<int, int, string> replace)
    {
        int first = open + 1, last = close - 1;
        if (last <= first)
        {
            return;
        }

        bool nested = false;
        for (int i = first; i < last; i++)
        {
            if (formula[i] == '\'')
            {
                i++;
            }
            else if (formula[i] == '[')
            {
                nested = true;
                int end = AfterBracket(formula, i);
                Column(formula, i + 1, end - 1, columns, replace);
                i = end - 1;
            }
        }

        if (!nested)
        {
            Column(formula, formula[first] == '@' ? first + 1 : first, last, columns, replace);
        }
    }

    private static void Column(string formula, int start, int end, IReadOnlyDictionary<string, string> columns, Action<int, int, string> replace)
    {
        if (end <= start || formula[start] == '#')
        {
            return;
        }

        StringBuilder name = new(end - start);
        for (int i = start; i < end; i++)
        {
            if (formula[i] == '\'' && i + 1 < end)
            {
                i++;
            }

            name.Append(formula[i]);
        }

        if (!columns.TryGetValue(name.ToString(), out string? to))
        {
            return;
        }

        StringBuilder escaped = new(to.Length);
        foreach (char c in to)
        {
            if (c is '[' or ']' or '#' or '\'')
            {
                escaped.Append('\'');
            }

            escaped.Append(c);
        }

        replace(start, end, escaped.ToString());
    }

    /// <summary>The length of the error value written at a <c>#</c>, or 1 for a <c>#</c> that starts none.</summary>
    private static int ErrorLength(string formula, int at)
    {
        for (CellError error = CellError.Null; error <= CellError.Calc; error++)
        {
            string name = CellValue.ErrorText(error);
            if (formula.AsSpan(at).StartsWith(name, StringComparison.OrdinalIgnoreCase))
            {
                return name.Length;
            }
        }

        return 1;
    }

    private static int AfterWord(string text, int i)
    {
        while (i < text.Length && FormulaParser.IsWordChar(text[i]))
        {
            i++;
        }

        return i;
    }

    private static int AfterQuoted(string text, int i, char quote)
    {
        i++;
        while (i < text.Length)
        {
            if (text[i] != quote)
            {
                i++;
            }
            else if (i + 1 < text.Length && text[i + 1] == quote)
            {
                i += 2;
            }
            else
            {
                return i + 1;
            }
        }

        return i;
    }

    private static int AfterBracket(string text, int i)
    {
        int depth = 0;
        while (i < text.Length)
        {
            char c = text[i++];
            if (c == '\'' && i < text.Length)
            {
                // A table column's escape character.
                i++;
            }
            else if (c == '[')
            {
                depth++;
            }
            else if (c == ']' && --depth == 0)
            {
                return i;
            }
        }

        return i;
    }
}
