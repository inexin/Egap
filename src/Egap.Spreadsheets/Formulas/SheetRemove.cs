namespace Egap.Spreadsheets.Formulas;

/// <summary>Writes <c>#REF!</c> over a formula's references to a sheet that was deleted, as Excel does.</summary>
internal static class SheetRemove
{
    /// <summary>
    /// The formula with its references to the sheet named <paramref name="name"/>, 3-D ones that start or end at it among
    /// them, as <c>#REF!</c>; the text itself when it has none or does not parse.
    /// </summary>
    public static string Apply(string formula, CellAddress origin, string name)
    {
        if (!formula.Contains('!', StringComparison.Ordinal))
        {
            return formula;
        }

        // A name's union, as print titles are, is read in parentheses and printed back without them.
        if (FormulaParser.TryParse(formula, r1c1: false, origin) is not { } parsed)
        {
            return formula.Contains(',', StringComparison.Ordinal) && !formula.StartsWith('(')
                && Apply("(" + formula + ")", origin, name) is ['(', .. var inner, ')'] ? inner : formula;
        }

        bool changed = false;
        bool Removed(SheetPrefix? prefix) => prefix is { Book: null }
            && (name.Equals(prefix.FirstSheet, StringComparison.OrdinalIgnoreCase) || name.Equals(prefix.LastSheet, StringComparison.OrdinalIgnoreCase));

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
            reference => Removed(reference.Prefix) ? "" : null,
            node =>
            {
                bool gone = node is NameNode named && Removed(named.Prefix);
                changed |= gone;
                return gone;
            });
        return changed ? text : formula;
    }
}
