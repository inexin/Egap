namespace Egap.Spreadsheets.Formulas;

/// <summary>Writes <c>#REF!</c> over a formula's references to a sheet that was deleted, as Excel does.</summary>
internal static class SheetRemove
{
    /// <summary>
    /// The formula with its references to the sheet named <paramref name="name"/> as <c>#REF!</c>, and its 3-D references
    /// that start or end at it narrowed to the next sheet inward; the text itself when it has none or does not parse.
    /// <paramref name="order"/> is the sheets' names in tab order, the removed one still among them. References to
    /// <paramref name="tables"/>, the sheet's tables, which go with it, become <c>#REF!</c> too.
    /// </summary>
    public static string Apply(string formula, CellAddress origin, string name, IReadOnlyList<string> order, IReadOnlySet<string> tables)
    {
        if (!formula.Contains('!', StringComparison.Ordinal) && !NamesOneOf(formula, tables))
        {
            return formula;
        }

        // A name's union, as print titles are, is read in parentheses and printed back without them.
        if (FormulaParser.TryParse(formula, r1c1: false, origin) is not { } parsed)
        {
            return formula.Contains(',', StringComparison.Ordinal) && !formula.StartsWith('(')
                && Apply("(" + formula + ")", origin, name, order, tables) is ['(', .. var inner, ')'] ? inner : formula;
        }

        bool changed = false;
        bool Removed(SheetPrefix? prefix) => prefix is { Book: null }
            && (name.Equals(prefix.FirstSheet, StringComparison.OrdinalIgnoreCase) || name.Equals(prefix.LastSheet, StringComparison.OrdinalIgnoreCase))
            && Narrowed(prefix, name, order) is null;

        string text = FormulaPrinter.Print(
            parsed,
            reference =>
            {
                if (!Removed(reference.Prefix))
                {
                    return null;
                }

                changed = true;
                return reference.Area with { Kind = AreaKind.Error };
            },
            reference =>
            {
                if (Removed(reference.Prefix))
                {
                    return "";
                }

                string? narrowed = reference.Prefix is { Book: null } prefix ? Narrowed(prefix, name, order) : null;
                changed |= narrowed is not null;
                return narrowed;
            },
            node =>
            {
                bool gone = node switch
                {
                    NameNode named => Removed(named.Prefix) || (named.Prefix is null && tables.Contains(named.Name)),
                    StructuredNode { Table: { } table } => tables.Contains(table),
                    _ => false,
                };
                changed |= gone;
                return gone;
            });
        return changed ? text : formula;
    }

    /// <summary>Whether the text could name one of the tables: a formula that does not is left as it is, unread.</summary>
    private static bool NamesOneOf(string formula, IReadOnlySet<string> tables)
    {
        foreach (string table in tables)
        {
            if (formula.Contains(table, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The new prefix of a 3-D reference one of whose two end sheets is removed: from the sheet next to it towards the other
    /// end. Null when the prefix is not one, or no sheet is left in it.
    /// </summary>
    private static string? Narrowed(SheetPrefix prefix, string removed, IReadOnlyList<string> order)
    {
        if (prefix is not { FirstSheet: { } first, LastSheet: { } last } || first.Equals(last, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        bool atFirst = removed.Equals(first, StringComparison.OrdinalIgnoreCase);
        if (!atFirst && !removed.Equals(last, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int from = IndexOf(order, removed), to = IndexOf(order, atFirst ? last : first);
        if (from < 0 || to < 0)
        {
            return null;
        }

        string next = order[from + Math.Sign(to - from)];
        (first, last) = atFirst ? (next, last) : (first, next);

        // One sheet left is written once; two are quoted together, as Excel does.
        if (first.Equals(last, StringComparison.OrdinalIgnoreCase))
        {
            return SheetNames.Quoted(first) + "!";
        }

        return SheetNames.IsPlain(first) && SheetNames.IsPlain(last)
            ? first + ":" + last + "!"
            : "'" + (first + ":" + last).Replace("'", "''", StringComparison.Ordinal) + "'!";
    }

    private static int IndexOf(IReadOnlyList<string> order, string name)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (order[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
