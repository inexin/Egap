using System.Globalization;
using System.Text.RegularExpressions;

using Egap.Pdf;


namespace Egap.Documents.Pdf;

/// <summary>A list marker read apart: bullet or numbering, the number's value and the text around it ("(" and ")" in "(a)").</summary>
internal readonly record struct Marker(NumberStyle Style, int Value, string Prefix, string Suffix, string Bullet, int Depth)
{
    /// <summary>Every number of a multi-part marker ("2", "3", "1" of "2.3.1"); null for any other.</summary>
    public int[]? Parts { get; init; }

    /// <summary>The one letter a letter or roman marker is made of; '\0' for any other. Some read either way ("c", "i", "v").</summary>
    public char Letter { get; init; }

    /// <summary>The level text the marker stands for at level <paramref name="level"/>: "%1." for "3.", "(%2)" for "(b)", the bullet itself.</summary>
    public string LevelText(int level)
    {
        if (Style == NumberStyle.Bullet)
        {
            return Bullet;
        }

        if (Depth > 1)
        {
            return string.Join('.', Enumerable.Range(level - Depth + 2, Depth).Select(i => "%" + i.ToString(CultureInfo.InvariantCulture))) + Suffix;
        }

        return Prefix + "%" + (level + 1).ToString(CultureInfo.InvariantCulture) + Suffix;
    }

    /// <summary>Whether two markers are written the same way, so items with them can share a list level.</summary>
    public bool SameKind(Marker other)
    {
        return Style == other.Style && Prefix == other.Prefix && Suffix == other.Suffix && Depth == other.Depth && (Style != NumberStyle.Bullet || Bullet == other.Bullet);
    }
}

/// <summary>
/// List items to the model's lists (design Q4, Q6): each marker read as a bullet or a number in decimal, letters or roman
/// numerals with its punctuation, a list per run of items that carry on one numbering, a level per nesting depth with the
/// marker's level text, start number and the indents the items are set with.
/// </summary>
internal sealed partial class ListBuilder(Document document)
{
    private readonly List<State> lists = [];
    private State? current;

    /// <summary>Reads a marker; null for one that is neither a bullet nor a number.</summary>
    public static Marker? Parse(string marker, bool romanFirst)
    {
        if (marker.Length == 0)
        {
            return null;
        }

        if (!marker.Any(char.IsLetterOrDigit))
        {
            return new Marker(NumberStyle.Bullet, 0, "", "", marker, 1);
        }

        Match legal = Legal().Match(marker);
        if (legal.Success)
        {
            string[] texts = legal.Groups[1].Value.Split('.');

            // A list has nine levels; a marker with more parts stays text.
            if (texts.Length > 9)
            {
                return null;
            }

            int[] parts = [.. texts.Select(p => int.Parse(p, CultureInfo.InvariantCulture))];
            return new Marker(NumberStyle.Decimal, parts[^1], "", legal.Groups[2].Value, "", parts.Length) { Parts = parts };
        }

        Match match = Numbered().Match(marker);
        if (!match.Success)
        {
            return null;
        }

        string prefix = match.Groups[1].Value, body = match.Groups[2].Value, suffix = match.Groups[3].Value;
        if (body.All(char.IsAsciiDigit))
        {
            return body.Length <= 4 ? new Marker(NumberStyle.Decimal, int.Parse(body, CultureInfo.InvariantCulture), prefix, suffix, "", 1) : null;
        }

        bool lower = char.IsLower(body[0]);
        if (Roman(body.ToUpperInvariant()) is int roman && (body.Length > 1 || romanFirst))
        {
            return new Marker(lower ? NumberStyle.LowerRoman : NumberStyle.UpperRoman, roman, prefix, suffix, "", 1) { Letter = body.Length == 1 ? body[0] : '\0' };
        }

        return body.Length == 1 ? AsLetter(body[0], prefix, suffix) : null;
    }

    private static Marker AsLetter(char letter, string prefix, string suffix)
    {
        return new Marker(char.IsLower(letter) ? NumberStyle.LowerLetter : NumberStyle.UpperLetter, char.ToUpperInvariant(letter) - 'A' + 1, prefix, suffix, "", 1)
        {
            Letter = letter,
        };
    }

    /// <summary>
    /// How a single letter that is also a roman numeral reads here: the way some list goes on with it; else "i" as roman and
    /// the others as letters.
    /// </summary>
    private Marker Reading(Marker marker, int level)
    {
        if (marker.Letter == '\0' || Roman(char.ToUpperInvariant(marker.Letter).ToString()) is not int number)
        {
            return marker;
        }

        Marker letter = AsLetter(marker.Letter, marker.Prefix, marker.Suffix);
        Marker roman = marker with { Style = char.IsLower(marker.Letter) ? NumberStyle.LowerRoman : NumberStyle.UpperRoman, Value = number };
        (Marker usual, Marker other) = marker.Letter is 'i' or 'I' ? (roman, letter) : (letter, roman);
        return !Expected(usual, level) && Expected(other, level) ? other : usual;
    }

    /// <summary>Whether a list goes on with <paramref name="marker"/>: its number is the next at that level.</summary>
    private bool Expected(Marker marker, int level)
    {
        return lists.Any(l => l.Levels.TryGetValue(level, out Marker known) && known.SameKind(marker) && !l.Unwritten.Contains(level)
            && l.Last.TryGetValue(level, out int last) && marker.Value == last + 1);
    }

    /// <summary>
    /// Puts a list item's paragraph in a list: the open list when its marker carries on that list's numbering at its level
    /// (or is a bullet like it), a list from before when the numbering picks up where that one stopped, else a new list.
    /// </summary>
    /// <param name="paragraph">The item's paragraph.</param>
    /// <param name="marker">The item's marker.</param>
    /// <param name="level">The nesting level, from 0.</param>
    /// <param name="markerLeft">The marker's left on the page, from the item's frame.</param>
    /// <param name="textLeft">Where the item's text starts, from the frame.</param>
    public void Add(Paragraph paragraph, Marker marker, int level, double markerLeft, double textLeft)
    {
        level = Math.Clamp(marker.Depth > 1 ? marker.Depth - 1 : level, 0, 8);
        marker = Reading(marker, level);
        State? target = Fits(current, marker, level) ? current : lists.LastOrDefault(l => Continues(l, marker, level));
        if (target is null)
        {
            target = new State(document.Lists.Add(document.Lists.AddDefinition()));
            lists.Add(target);
        }

        (List list0, Dictionary<int, Marker> levels, Dictionary<int, int> last) = (target.List, target.Levels, target.Last);

        // The levels above a clause number ("3" of "3.1") count from its parts, so its label reads as written.
        for (int above = 0; marker.Parts is int[] parts && above < level; above++)
        {
            if (!levels.ContainsKey(above))
            {
                Marker parent = new(NumberStyle.Decimal, parts[above], "", "", "", above + 1) { Parts = parts[..(above + 1)] };
                Define(target, above, parent, markerLeft, textLeft);
                target.Unwritten.Add(above);
                last[above] = parts[above];
            }
        }

        if (!levels.ContainsKey(level))
        {
            Define(target, level, marker, markerLeft, textLeft);
        }

        last[level] = marker.Value;
        foreach (int deeper in last.Keys.Where(k => k > level).ToList())
        {
            last.Remove(deeper);
        }

        current = target;
        paragraph.SetList(list0, level);
    }

    /// <summary>Ends the open list: the next item starts a new one unless its numbering carries on an earlier list.</summary>
    public void Break()
    {
        current = null;
    }

    /// <summary>Sets a level up from its first marker.</summary>
    private static void Define(State state, int level, Marker marker, double markerLeft, double textLeft)
    {
        List list0 = state.List;
        state.Levels[level] = marker;
        ListLevel format = list0.GetLevel(level);
        format.NumberStyle = marker.Style;
        format.LevelText = marker.LevelText(level);
        format.StartAt = marker.Style == NumberStyle.Bullet ? 1 : Math.Max(marker.Value, 0);
        format.IsLegal = marker.Depth > 1;
        format.Suffix = ListLabelSuffix.Tab;
        format.ParagraphFormat.LeftIndent = StyleSheet.Indent(textLeft);
        format.ParagraphFormat.FirstLineIndent = StyleSheet.Indent(markerLeft - textLeft);
        if (marker.Style == NumberStyle.Bullet && marker.Bullet.Length == 1 && marker.Bullet[0] is '\uF0B7' or '\u2022' or '\u25CF')
        {
            format.LevelText = "\u2022";
        }

        if (state.Levels.Count > 1)
        {
            list0.Definition.Kind = ListKind.Multilevel;
        }
    }

    /// <summary>Whether the parent numbers of a multi-part marker are the ones the list's upper levels stand at.</summary>
    private static bool Under(State l, Marker marker)
    {
        for (int i = 0; marker.Parts is int[] parts && i < parts.Length - 1; i++)
        {
            // A bulleted level has no number for a clause number to count from.
            if (l.Levels.TryGetValue(i, out Marker above)
                && (above.Style == NumberStyle.Bullet || (l.Last.TryGetValue(i, out int value) ? value : l.List.GetLevel(i).StartAt) != parts[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Fits(State? l, Marker marker, int level)
    {
        if (l is null || !Under(l, marker))
        {
            return false;
        }

        if (!l.Levels.TryGetValue(level, out Marker known))
        {
            return l.Levels.Keys.Any(k => k < level) || l.Levels.Count == 0;
        }

        // A level that only counted for the levels below has no item to count on from: its first item would repeat its number.
        if (l.Unwritten.Contains(level) || !known.SameKind(marker))
        {
            return false;
        }

        if (marker.Style == NumberStyle.Bullet)
        {
            return true;
        }

        // A clause level that restarts under its parent starts at its start number.
        return l.Last.TryGetValue(level, out int last) ? marker.Value == last + 1 : marker.Depth == 1 || marker.Value == l.List.GetLevel(level).StartAt;
    }

    private static bool Continues(State list, Marker marker, int level)
    {
        return marker.Style != NumberStyle.Bullet && marker.Value > 1 && list.Levels.TryGetValue(level, out Marker known) && known.SameKind(marker) && !list.Unwritten.Contains(level)
            && list.Last.TryGetValue(level, out int last) && marker.Value == last + 1 && Under(list, marker);
    }

    /// <summary>A list being built: the model's list, the marker each level was first written with, and each level's last number.</summary>
    private sealed class State(List list)
    {
        public List List { get; } = list;

        public Dictionary<int, Marker> Levels { get; } = [];

        public Dictionary<int, int> Last { get; } = [];

        /// <summary>Levels no item has been written at yet, set up from a deeper item's marker.</summary>
        public HashSet<int> Unwritten { get; } = [];
    }

    private static int? Roman(string text)
    {
        int total = 0, previous = 0;
        for (int i = text.Length - 1; i >= 0; i--)
        {
            int value = text[i] switch
            {
                'I' => 1,
                'V' => 5,
                'X' => 10,
                'L' => 50,
                'C' => 100,
                'D' => 500,
                'M' => 1000,
                _ => 0,
            };

            if (value == 0)
            {
                return null;
            }

            total += value < previous ? -value : value;
            previous = Math.Max(previous, value);
        }

        return total;
    }

    // ASCII digits only, and no more than an int holds.
    [GeneratedRegex(@"^([0-9]{1,9}(?:\.[0-9]{1,9})+)(\.?)$")]
    private static partial Regex Legal();

    [GeneratedRegex(@"^([(\[]?)([0-9]+|[A-Za-z]+)([.):\]]?)$")]
    private static partial Regex Numbered();
}
