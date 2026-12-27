using System.Globalization;

namespace Egap.Pdf.Text;

/// <summary>
/// Puts the glyphs of a right-to-left line, which content shows from left to right, into the order they are read in.
/// Text extraction and the layout analysis of Egap.Documents share it.
/// </summary>
internal static class RightToLeftOrder
{
    /// <summary>Whether text has Hebrew or Arabic letters, at least as many as letters of other scripts.</summary>
    public static bool IsRightToLeft(string text)
    {
        int rtl = 0, ltr = 0;
        foreach (char c in text)
        {
            rtl += IsRtl(c) ? 1 : 0;
            ltr += char.IsLetter(c) && !IsRtl(c) ? 1 : 0;
        }

        return rtl > 0 && rtl >= ltr;
    }

    /// <summary>
    /// A line written right to left (more Hebrew or Arabic letters than others) in the logical order text is read in:
    /// content shows such lines left to right, so the runs are turned around, and the glyphs within each right-to-left run;
    /// numbers and left-to-right phrases keep their own order (<see cref="LeftToRight"/>).
    /// </summary>
    public static List<T> Logical<T>(List<T> line, Func<T, string> text)
    {
        int rtl = 0, ltr = 0;
        foreach (T item in line)
        {
            foreach (char c in text(item))
            {
                rtl += IsRtl(c) ? 1 : 0;
                ltr += char.IsLetter(c) && !IsRtl(c) ? 1 : 0;
            }
        }

        if (rtl == 0 || rtl < ltr)
        {
            return line;
        }

        // Runs, last first: those read left to right as they are, the others turned around.
        bool[] keep = LeftToRight(line, text);
        List<T> logical = new(line.Count);
        for (int end = line.Count; end > 0;)
        {
            int start = end - 1;
            while (start > 0 && keep[start - 1] == keep[end - 1])
            {
                start--;
            }

            if (keep[start])
            {
                logical.AddRange(line.GetRange(start, end - start));
            }
            else
            {
                for (int i = end - 1; i >= start; i--)
                {
                    logical.Add(line[i]);
                }
            }

            end = start;
        }

        return logical;
    }

    /// <summary>
    /// The glyphs of a right-to-left line that are read left to right, after the bidirectional algorithm (UAX #9): letters
    /// of left-to-right scripts and digits; a single separator inside a number and signs such as % next to one; and what
    /// stands between a left-to-right word and the next word or number. Numbers with only spaces between them are read
    /// right to left, as the line is.
    /// </summary>
    private static bool[] LeftToRight<T>(List<T> line, Func<T, string> text)
    {
        Bidi[] kinds = new Bidi[line.Count];
        bool arabic = false;
        for (int i = 0; i < line.Count; i++)
        {
            kinds[i] = KindOf(text(line[i]));
            arabic |= text(line[i]).Any(c => c is >= '\u0600' and <= '\u08FF' && !char.IsDigit(c));
        }

        bool[] keep = new bool[line.Count];
        for (int i = 0; i < line.Count; i++)
        {
            keep[i] = kinds[i] is Bidi.Letter or Bidi.Number;
        }

        // A separator inside a number: "12.50", "19.10.2026". In an Arabic line a hyphen or plus does not join digits.
        for (int i = 1; i + 1 < line.Count; i++)
        {
            if ((kinds[i] == Bidi.Separator || (kinds[i] == Bidi.Sign && !arabic)) && kinds[i - 1] == Bidi.Number && kinds[i + 1] == Bidi.Number)
            {
                keep[i] = true;
            }
        }

        // Signs such as % and currency next to a number belong to it.
        for (int i = 1; i < line.Count; i++)
        {
            keep[i] |= kinds[i] == Bidi.Terminator && (kinds[i - 1] == Bidi.Number || (kinds[i - 1] == Bidi.Terminator && keep[i - 1]));
        }

        for (int i = line.Count - 2; i >= 0; i--)
        {
            keep[i] |= kinds[i] == Bidi.Terminator && (kinds[i + 1] == Bidi.Number || (kinds[i + 1] == Bidi.Terminator && keep[i + 1]));
        }

        // Spaces and punctuation after a left-to-right word, up to its next word or number.
        bool afterLetter = false;
        for (int i = 0; i < line.Count; i++)
        {
            if (kinds[i] == Bidi.Letter)
            {
                afterLetter = true;
            }
            else if (kinds[i] == Bidi.RightToLeft)
            {
                afterLetter = false;
            }
            else if (!keep[i] && afterLetter)
            {
                int next = i + 1;
                while (next < line.Count && !keep[next] && kinds[next] != Bidi.RightToLeft)
                {
                    next++;
                }

                // The next word or number, or a sign that belongs to the number, as a currency sign before an amount does.
                if (next < line.Count && keep[next])
                {
                    Array.Fill(keep, true, i, next - i);
                }

                i = next - 1;
            }
        }

        return keep;
    }

    private static Bidi KindOf(string text)
    {
        Bidi kind = Bidi.Neutral;
        foreach (char c in text)
        {
            if (char.IsDigit(c))
            {
                kind = Bidi.Number;
            }
            else if (char.IsLetter(c) && !IsRtl(c) && c < 0x0590)
            {
                return Bidi.Letter;
            }
            else if (kind == Bidi.Neutral)
            {
                kind = c switch
                {
                    '.' or ',' or ':' or '/' or '\u00A0' or '\u066B' or '\u066C' => Bidi.Separator,
                    '+' or '-' or '\u2212' => Bidi.Sign,
                    '#' or '%' or '\u00B0' or '\u2030' or '\u066A' => Bidi.Terminator,
                    _ when char.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol => Bidi.Terminator,
                    _ when IsRtl(c) => Bidi.RightToLeft,
                    _ => Bidi.Neutral,
                };
            }
        }

        return kind;
    }

    private static bool IsRtl(char c)
    {
        return c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF';
    }

    /// <summary>What a glyph is to the order of a right-to-left line.</summary>
    private enum Bidi
    {
        Neutral,
        RightToLeft,
        Letter,
        Number,
        Separator,
        Sign,
        Terminator,
    }
}
