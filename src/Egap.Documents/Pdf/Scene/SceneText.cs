using System.Runtime.CompilerServices;
using System.Text;

using Egami.Pixels;

using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// A glyph's style as an editor would name it: the family mapped to one an editor can find (<see cref="FontNames"/>), the
/// size in points, bold and italic from the font's name and flags, the fill colour in sRGB (black for colours the model
/// cannot convert), and whether the text is drawn at all.
/// </summary>
internal readonly record struct SceneTextStyle(string Family, double Size, bool Bold, bool Italic, Rgba8 Color, bool Invisible)
{
    /// <summary>The style of <paramref name="glyph"/>.</summary>
    public static SceneTextStyle Of(PageGlyph glyph)
    {
        return new SceneTextStyle(MappedFamily(glyph.Font), glyph.Size, FontTraits.IsBold(glyph), FontTraits.IsItalic(glyph.Font),
            ModelColors.Exact(glyph.Color), glyph.IsInvisible);
    }

    /// <summary>Each font's mapped family, worked out once: a style is asked for every glyph.</summary>
    private static readonly ConditionalWeakTable<PdfFont, string> Families = [];

    private static string MappedFamily(PdfFont? font)
    {
        return font is null ? FontNames.Map("") : Families.GetValue(font, f => FontNames.Map(FontTraits.Family(f)));
    }

    /// <summary>The colour as the document model takes text colour: null for black and near black, which stays automatic.</summary>
    public Rgba8? ModelColor => ModelColors.Automatic(Color);

    /// <summary>Whether two styles look the same: sizes within a quarter point.</summary>
    public bool Matches(SceneTextStyle other)
    {
        return Family == other.Family && Math.Abs(Size - other.Size) < 0.25 && Bold == other.Bold && Italic == other.Italic && Color == other.Color
            && Invisible == other.Invisible;
    }
}

/// <summary>
/// A stretch of one line in one style: its text (words joined by single spaces), its box and baseline on the displayed page,
/// its style, the line it is on and its glyphs. A line in one style is one run; the runs of a line joined give its text.
/// </summary>
internal sealed record SceneTextRun(string Text, PageBox Box, double Baseline, SceneTextStyle Style, PageLine Line, IReadOnlyList<PageGlyph> Glyphs)
{
    /// <summary>Whether the run's glyphs are marked as artifacts (page furniture).</summary>
    public bool IsArtifact => Glyphs[0].IsArtifact;

    /// <summary>The direction of writing on the displayed page as a unit vector: (1, 0) for ordinary text, (0, -1) for text read upwards.</summary>
    public (double Dx, double Dy) Direction => Line.Direction;

    /// <summary>Splits each line into runs where the style changes, in line order.</summary>
    public static List<SceneTextRun> Runs(IReadOnlyList<PageLine> lines)
    {
        List<SceneTextRun> runs = [];
        StringBuilder text = new();
        List<PageGlyph> glyphs = [];
        foreach (PageLine line in lines)
        {
            SceneTextStyle? current = null;
            for (int w = 0; w < line.Words.Count; w++)
            {
                PageWord word = line.Words[w];
                for (int g = 0; g < word.Glyphs.Count; g++)
                {
                    PageGlyph glyph = word.Glyphs[g];
                    SceneTextStyle style = SceneTextStyle.Of(glyph);
                    if (current is SceneTextStyle open && !open.Matches(style))
                    {
                        runs.Add(Make(text, glyphs, open, line));
                        current = null;
                    }

                    current ??= style;
                    if (g == 0 && w > 0)
                    {
                        // The space between two words; where the style changes between them, the later run leads with it.
                        text.Append(' ');
                    }

                    text.Append(glyph.Text);
                    glyphs.Add(glyph);
                }
            }

            if (current is SceneTextStyle last)
            {
                runs.Add(Make(text, glyphs, last, line));
            }
        }

        return runs;
    }

    private static SceneTextRun Make(StringBuilder text, List<PageGlyph> glyphs, SceneTextStyle style, PageLine line)
    {
        PageBox box = PageBox.Empty;
        foreach (PageGlyph glyph in glyphs)
        {
            box = box.Union(glyph.Box);
        }

        SceneTextRun run = new(text.ToString(), box, line.Baseline, style, line, [.. glyphs]);
        text.Clear();
        glyphs.Clear();
        return run;
    }

    public override string ToString()
    {
        return Text;
    }
}
