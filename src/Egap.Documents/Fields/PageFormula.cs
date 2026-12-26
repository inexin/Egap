using System.Globalization;
using System.Text;

namespace Egap.Documents;

/// <summary>
/// A formula that counts from the page's own number, <c>{ = { PAGE } - 1 }</c>, which the layout works out on every page and
/// the ODT writer writes as <c>text:page-number</c>: the number added, and the formula's switches.
/// </summary>
internal static class PageFormula
{
    /// <summary>The longest text of each part that is looked at; a longer code is some other formula.</summary>
    private const int Longest = 64;

    /// <summary>The formula of <paramref name="field"/>, or null when it is not a PAGE field plus or minus a whole number.</summary>
    public static (int Offset, string Switches)? Parse(Field field)
    {
        StringBuilder before = new(), inner = new(), after = new();
        int depth = 0;
        bool met = false, separated = false;
        foreach (Inline node in field.CodeNodes)
        {
            switch (node)
            {
                case FieldStart when !met:
                    met = true;
                    depth = 1;
                    break;
                case FieldSeparator when depth == 1:
                    separated = true;
                    break;
                case FieldEnd when depth == 1:
                    depth = 0;
                    break;
                case Run run when depth == 0:
                    StringBuilder outer = met ? after : before;
                    if (outer.Length + run.Text.Length > Longest)
                    {
                        return null;
                    }

                    outer.Append(run.Text);
                    break;
                case Run run when !separated:
                    if (inner.Length + run.Text.Length > Longest)
                    {
                        return null;
                    }

                    inner.Append(run.Text);
                    break;
                case Run:
                    break;
                default:
                    return null;
            }
        }

        if (!met || depth != 0 || !before.ToString().AsSpan().Trim().SequenceEqual("=") || !IsPlainPage(inner.ToString()))
        {
            return null;
        }

        ReadOnlySpan<char> rest = after.ToString().AsSpan().Trim();
        int offset = 0;
        if (rest is ['+' or '-', ..])
        {
            bool minus = rest[0] == '-';
            rest = rest[1..].TrimStart();
            int digits = 0;
            while (digits < rest.Length && char.IsAsciiDigit(rest[digits]))
            {
                digits++;
            }

            if (!int.TryParse(rest[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset > 32767)
            {
                return null;
            }

            offset = minus ? -offset : offset;
            rest = rest[digits..].TrimStart();
        }

        return rest.Length == 0 || rest[0] == '\\' ? (offset, rest.ToString()) : null;
    }

    /// <summary>A PAGE field's code whose result is a plain number: no switches but those that keep it one.</summary>
    private static bool IsPlainPage(string code)
    {
        string[] words = code.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || !words[0].Equals("PAGE", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        for (int i = 1; i < words.Length; i += 2)
        {
            if (words[i] != "\\*" || i + 1 >= words.Length
                || !(words[i + 1].Equals("MERGEFORMAT", StringComparison.OrdinalIgnoreCase) || words[i + 1].Equals("Arabic", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }
}
