using System.Text;
using System.Text.RegularExpressions;

namespace Egap.Pdf.Text;

/// <summary>
/// Searching a page's text: the lines <see cref="TextCollector"/> builds are grouped into blocks (lines that follow each
/// other closely, one under the next and overlapping across), each block is written as one string with single spaces
/// between words and lines, and every character of it points back to the glyph it came from, so a match turns into
/// glyphs and one quadrilateral per line.
/// </summary>
internal static class TextSearch
{
    /// <summary>The longest a literal pattern's regular expression may run on one block.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>A regular expression for a literal phrase: white space matches any run of it.</summary>
    public static Regex Pattern(string text, PdfFindOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        string[] parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            throw new ArgumentException("The text to find is only white space.", nameof(text));
        }

        string pattern = string.Join(@"\s+", parts.Select(Regex.Escape));
        RegexOptions flags = RegexOptions.CultureInvariant | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
        if (options.WholeWord)
        {
            // Thai, Lao, Khmer and Myanmar have no spaces between words: an edge of such a letter is checked against the
            // dictionary word boundaries instead of the letters next to it.
            bool dictionaryStart = DictionaryWords.IsComplexContext(parts[0], first: true);
            bool dictionaryEnd = DictionaryWords.IsComplexContext(parts[^1], first: false);
            pattern = (dictionaryStart ? string.Empty : @"(?<![\p{L}\p{N}_])") + pattern + (dictionaryEnd ? string.Empty : @"(?![\p{L}\p{N}_])");
            if (dictionaryStart || dictionaryEnd)
            {
                return new DictionaryWords.WholeWordRegex(pattern, flags, Timeout, dictionaryStart, dictionaryEnd);
            }
        }

        return new Regex(pattern, flags, Timeout);
    }

    /// <summary>The matches of <paramref name="pattern"/> in <paramref name="text"/>, whole words only where it says so.</summary>
    public static IEnumerable<Match> Matches(Regex pattern, string text)
    {
        return pattern is DictionaryWords.WholeWordRegex words ? words.WholeWords(text) : pattern.Matches(text);
    }

    /// <summary>Every match on one page.</summary>
    public static List<PdfTextMatch> Find(PdfPage page, int pageIndex, Regex pattern, PdfFindOptions options)
    {
        // Text drawn since the last save needs its font subsets written to be read back.
        page.Document.WrittenResources.Finish();
        PdfTextPage text = page.GetText(options.Text);
        List<PdfTextMatch> matches = [];
        foreach (Block block in Blocks(text.Lines))
        {
            foreach (Match m in Matches(pattern, block.Text))
            {
                if (m.Length > 0 && ToMatch(pageIndex, block, m.Index, m.Length) is { } match)
                {
                    matches.Add(match);
                }
            }
        }

        return matches;
    }

    /// <summary>The page's lines grouped into blocks, each written out with its map back to glyphs and lines.</summary>
    internal static List<Block> Blocks(IReadOnlyList<PdfTextLine> lines)
    {
        List<Block> blocks = [];
        StringBuilder text = new();
        List<PdfTextGlyph?> glyphs = [];
        List<int> lineOf = [];
        PdfTextLine? previous = null;
        for (int l = 0; l < lines.Count; l++)
        {
            PdfTextLine line = lines[l];
            if (previous is not null)
            {
                if (Follows(previous, line))
                {
                    Add(text, glyphs, lineOf, ' ', null, l);
                }
                else
                {
                    blocks.Add(new Block(text.ToString(), [.. glyphs], [.. lineOf]));
                    text.Clear();
                    glyphs.Clear();
                    lineOf.Clear();
                }
            }

            for (int w = 0; w < line.Words.Count; w++)
            {
                if (w > 0)
                {
                    Add(text, glyphs, lineOf, ' ', null, l);
                }

                foreach (PdfTextGlyph glyph in line.Words[w].Glyphs)
                {
                    foreach (char c in glyph.Text)
                    {
                        Add(text, glyphs, lineOf, c, glyph, l);
                    }
                }
            }

            previous = line;
        }

        if (text.Length > 0)
        {
            blocks.Add(new Block(text.ToString(), [.. glyphs], [.. lineOf]));
        }

        return blocks;
    }

    /// <summary>The glyphs and per-line quadrilaterals a match covers; null when it covers only inserted spaces.</summary>
    internal static PdfTextMatch? ToMatch(int pageIndex, Block block, int start, int length)
    {
        List<PdfTextGlyph> glyphs = [];
        List<PdfQuad> quads = [];
        List<PdfRectangle> lineBoxes = [];
        int line = -1, lineStart = 0;
        for (int i = start; i < start + length; i++)
        {
            if (block.Glyphs[i] is not { } glyph)
            {
                continue;
            }

            if (glyphs.Count > 0 && ReferenceEquals(glyphs[^1], glyph))
            {
                continue;    // the glyph stands for more than one character, such as a ligature
            }

            if (block.Lines[i] != line && lineBoxes.Count > 0)
            {
                quads.Add(LineQuad(glyphs, lineStart, lineBoxes));
                lineBoxes.Clear();
                lineStart = glyphs.Count;
            }

            line = block.Lines[i];
            glyphs.Add(glyph);
            lineBoxes.Add(glyph.Box);
        }

        if (glyphs.Count == 0)
        {
            return null;
        }

        quads.Add(LineQuad(glyphs, lineStart, lineBoxes));
        string matched = Regex.Replace(block.Text.Substring(start, length), @"\s+", " ");
        return new PdfTextMatch(pageIndex, matched, glyphs, quads);
    }

    /// <summary>The quadrilateral of a match's glyphs on one line, which start at <paramref name="start"/> and have these boxes.</summary>
    private static PdfQuad LineQuad(List<PdfTextGlyph> glyphs, int start, List<PdfRectangle> boxes)
    {
        // The first glyph that advances says which way the line runs; only a slanted one needs more than the boxes.
        for (int i = start; i < glyphs.Count; i++)
        {
            double dx = glyphs[i].End.X - glyphs[i].Origin.X, dy = glyphs[i].End.Y - glyphs[i].Origin.Y;
            if (dx != 0 || dy != 0)
            {
                if (IsSlanted(dx, dy))
                {
                    return Quad(glyphs.GetRange(start, glyphs.Count - start));
                }

                break;
            }
        }

        return PdfQuad.FromRectangle(PdfTextWord.Union(boxes));
    }

    /// <summary>Whether a direction is neither level nor upright.</summary>
    private static bool IsSlanted(double dx, double dy)
    {
        double least = 0.02 * Math.Sqrt((dx * dx) + (dy * dy));
        return Math.Abs(dx) > least && Math.Abs(dy) > least;
    }

    /// <summary>
    /// The quadrilateral around glyphs on one line: upright for text that runs across or up the page, turned with the
    /// baseline for slanted text.
    /// </summary>
    internal static PdfQuad Quad(IReadOnlyList<PdfTextGlyph> glyphs)
    {
        double dx = 0, dy = 0;
        foreach (PdfTextGlyph glyph in glyphs)
        {
            dx += glyph.End.X - glyph.Origin.X;
            dy += glyph.End.Y - glyph.Origin.Y;
        }

        double run = Math.Sqrt((dx * dx) + (dy * dy));
        if (run > 0)
        {
            dx /= run;
            dy /= run;
        }

        if (!IsSlanted(dx, dy))
        {
            return PdfQuad.FromRectangle(PdfTextWord.Union(glyphs.Select(g => g.Box)));
        }

        // Along the baseline (d) and across it (n), measured from the first glyph's origin.
        double nx = -dy, ny = dx;
        PdfPoint start = glyphs[0].Origin;
        double left = double.MaxValue, right = double.MinValue, bottom = double.MaxValue, top = double.MinValue;
        foreach (PdfTextGlyph glyph in glyphs)
        {
            // A glyph has no ascent and descent of its own: they are what its upright box adds to its baseline.
            double ux = glyph.End.X - glyph.Origin.X, uy = glyph.End.Y - glyph.Origin.Y;
            bool acrossInX = Math.Abs(nx) >= Math.Abs(ny);
            double n = acrossInX ? nx : ny;
            double u = acrossInX ? ux : uy;
            double origin = acrossInX ? glyph.Origin.X : glyph.Origin.Y;
            double min = acrossInX ? glyph.Box.Left : glyph.Box.Bottom;
            double max = acrossInX ? glyph.Box.Right : glyph.Box.Top;
            double atMin = (min - origin - Math.Min(0, u)) / n;
            double atMax = (max - origin - Math.Max(0, u)) / n;
            double limit = 1.5 * Math.Abs(glyph.FontSize);
            double low = Math.Clamp(Math.Min(atMin, atMax), -limit, limit);
            double high = Math.Clamp(Math.Max(atMin, atMax), -limit, limit);

            double across = ((glyph.Origin.X - start.X) * nx) + ((glyph.Origin.Y - start.Y) * ny);
            double from = ((glyph.Origin.X - start.X) * dx) + ((glyph.Origin.Y - start.Y) * dy);
            double to = ((glyph.End.X - start.X) * dx) + ((glyph.End.Y - start.Y) * dy);
            left = Math.Min(left, Math.Min(from, to));
            right = Math.Max(right, Math.Max(from, to));
            bottom = Math.Min(bottom, across + low);
            top = Math.Max(top, across + high);
        }

        PdfPoint At(double along, double across) => new(start.X + (along * dx) + (across * nx), start.Y + (along * dy) + (across * ny));
        return new PdfQuad(At(left, top), At(right, top), At(left, bottom), At(right, bottom));
    }

    /// <summary>Whether a quadrilateral is turned, neither level nor upright.</summary>
    internal static bool IsSlanted(PdfQuad quad)
    {
        return Math.Abs(quad.UpperRight.X - quad.UpperLeft.X) > 1e-6 && Math.Abs(quad.UpperRight.Y - quad.UpperLeft.Y) > 1e-6;
    }

    /// <summary>Whether a line continues the block the previous one is in: just under it, overlapping it across.</summary>
    private static bool Follows(PdfTextLine previous, PdfTextLine line)
    {
        PdfRectangle a = previous.Box, b = line.Box;
        double height = Math.Max(a.Top - a.Bottom, b.Top - b.Bottom);
        if (!(height > 0))
        {
            return false;
        }

        double gap = a.Bottom - b.Top;
        bool below = gap > -0.5 * height && gap < height;
        bool across = Math.Min(a.Right, b.Right) > Math.Max(a.Left, b.Left);
        return below && across;
    }

    private static void Add(StringBuilder text, List<PdfTextGlyph?> glyphs, List<int> lineOf, char c, PdfTextGlyph? glyph, int line)
    {
        text.Append(c);
        glyphs.Add(glyph);
        lineOf.Add(line);
    }

    /// <summary>A block's text and, for each of its characters, the glyph it came from (null for an inserted space) and its line.</summary>
    internal sealed record Block(string Text, PdfTextGlyph?[] Glyphs, int[] Lines);
}
