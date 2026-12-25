using System.Text;

using Egami.Pixels;

using Egap.Pdf;


namespace Egap.Documents.Pdf;

/// <summary>A glyph's character formatting as the model takes it: the mapped family, the size to the half point, and the rest.</summary>
internal readonly record struct GlyphStyle(string Family, double Size, bool Bold, bool Italic, Rgba8? Color, VerticalTextPosition Position, bool Underline,
    bool Strike)
{
    /// <summary>Gives <paramref name="format"/> every property of this style, so a built-in style's own look does not show through.</summary>
    public void ApplyTo(RunFormat format)
    {
        format.FontName = Family.Length == 0 ? null : Family;
        format.ThemeFontAscii = null;
        format.ThemeFontHighAnsi = null;
        format.Size = Size;
        format.SizeComplexScript = Size;
        format.Bold = Bold;
        format.Italic = Italic;
        format.Color = Color is Rgba8 rgb ? DocumentColor.FromRgb(rgb) : DocumentColor.Auto;
        format.Underline = UnderlineStyle.None;
        format.Strikethrough = false;
    }

    /// <summary>Gives <paramref name="format"/> the properties of this style that differ from <paramref name="based"/>, the paragraph style's.</summary>
    public void ApplyDifferences(RunFormat format, GlyphStyle based)
    {
        if (Family != based.Family && Family.Length > 0)
        {
            format.FontName = Family;
        }

        if (Math.Abs(Size - based.Size) > 0.01)
        {
            format.Size = Size;
            format.SizeComplexScript = Size;
        }

        if (Bold != based.Bold)
        {
            format.Bold = Bold;
        }

        if (Italic != based.Italic)
        {
            format.Italic = Italic;
        }

        if (Color != based.Color)
        {
            format.Color = Color is Rgba8 rgb ? DocumentColor.FromRgb(rgb) : DocumentColor.Auto;
        }

        if (Position != VerticalTextPosition.Baseline)
        {
            format.VerticalPosition = Position;
        }

        if (Underline)
        {
            format.Underline = UnderlineStyle.Single;
        }

        if (Strike)
        {
            format.Strikethrough = true;
        }
    }
}

/// <summary>
/// Writes the text of lines into paragraphs as runs (design Q6): consecutive glyphs with the same formatting share a run,
/// words broken at a line end with a hyphen are joined, raised and lowered glyphs become superscript and subscript, drawn
/// lines under or through text become underline and strikethrough, and a footnote's marker becomes the footnote.
/// </summary>
internal sealed class RunWriter(Document document, Func<PageGlyph, BlockDraft?> noteAt, Func<Paragraph, BlockDraft, bool> writeNote, Func<PageGlyph, bool>? swallowed = null)
{
    /// <summary>
    /// How many tests of bars and links against lines and glyphs one page gets: far more than a page of text needs, and a
    /// bound on the time a page with very many of both takes. Text past it has no underlines, strikes or links.
    /// </summary>
    private const int PageWork = 20_000_000;

    /// <summary>The most spaces a code line's indent becomes.</summary>
    private const int MaxIndent = 200;

    /// <summary>The largest font size Word takes, in points.</summary>
    private const double MaxSize = 1638;

    /// <summary>The page's bars, from the top down.</summary>
    private List<Decoration> decorations = [];
    private List<PageAnnotation> links = [];
    private int work = PageWork;

    // What lies by the line being written: the stretches its underlines and strikes cover, and the links over it.
    private PageLine? indexed;
    private readonly List<(double Left, double Right)> under = [];
    private readonly List<(double Left, double Right)> struck = [];
    private readonly List<PageAnnotation> near = [];

    /// <summary>A stretch of text in one style, inside one link or none.</summary>
    private sealed class Piece(string text, GlyphStyle style, PageAnnotation? link)
    {
        public StringBuilder Text { get; } = new(text);

        public GlyphStyle Style { get; } = style;

        public PageAnnotation? Link { get; } = link;
    }

    /// <summary>Called for every hyperlink written, with the link annotation it comes from.</summary>
    public Action<Hyperlink, PageAnnotation>? OnLink { get; set; }

    /// <summary>Words to write as a field instead of text, with the field's code: a page number as PAGE in a header.</summary>
    public Func<PageWord, string?>? Fields { get; set; }

    /// <summary>A drawn line under or through text: its left and right ends and its y on the displayed page.</summary>
    private readonly record struct Decoration(double Left, double Right, double Y);

    /// <summary>The page whose drawn bars are underlines and strikes, and whose links are hyperlinks, from now on.</summary>
    public void SetPage(PageScene scene)
    {
        decorations = [];
        // The bars and links straight from what was read, so Word output does not pay for classifying every path.
        foreach (PagePath path in scene.Content.Paths)
        {
            if (SceneShape.IsBar(path))
            {
                PageBox b = path.Bounds;
                decorations.Add(new Decoration(b.Left, b.Right, (b.Top + b.Bottom) / 2));
            }
        }

        // In place, from the top down, a bar drawn over and over kept once.
        decorations.Sort(static (a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.Left != b.Left ? a.Left.CompareTo(b.Left) : a.Right.CompareTo(b.Right));
        int kept = 0;
        for (int i = 1; i < decorations.Count; i++)
        {
            if (decorations[i] != decorations[kept])
            {
                decorations[++kept] = decorations[i];
            }
        }

        if (decorations.Count > 0)
        {
            decorations.RemoveRange(kept + 1, decorations.Count - kept - 1);
        }

        links = [.. scene.Content.Annotations.Where(SceneLink.GoesSomewhere)];
        work = PageWork;
        indexed = null;
    }

    /// <summary>Gathers the bars and links by a line, once for all its glyphs.</summary>
    private void Index(PageLine line)
    {
        if (ReferenceEquals(line, indexed))
        {
            return;
        }

        indexed = line;
        under.Clear();
        struck.Clear();
        near.Clear();
        double size = line.Size, widest = line.Box.Width + size;
        int from = 0, to = decorations.Count;
        while (from < to)
        {
            int middle = (from + to) / 2;
            if (decorations[middle].Y - line.Baseline < -0.5 * size)
            {
                from = middle + 1;
            }
            else
            {
                to = middle;
            }
        }

        for (int i = from; i < decorations.Count && work > 0; i++, work--)
        {
            Decoration d = decorations[i];
            double below = d.Y - line.Baseline;
            if (below > 0.35 * size)
            {
                break;
            }

            if (d.Right - d.Left > widest || d.Right < line.Box.Left || d.Left > line.Box.Right)
            {
                continue;
            }

            if (below >= -0.05 * size)
            {
                under.Add((d.Left, d.Right));
            }

            if (below <= -0.15 * size && below >= -0.5 * size)
            {
                struck.Add((d.Left, d.Right));
            }
        }

        Merge(under);
        Merge(struck);
        for (int i = 0; i < links.Count && work > 0; i++, work--)
        {
            PageBox box = links[i].Box;
            if (box.Left <= line.Box.Right + size && box.Right >= line.Box.Left - size && box.Top <= line.Box.Bottom + size && box.Bottom >= line.Box.Top - size)
            {
                near.Add(links[i]);
            }
        }
    }

    /// <summary>Sorts stretches and joins those that touch.</summary>
    private static void Merge(List<(double Left, double Right)> stretches)
    {
        if (stretches.Count < 2)
        {
            return;
        }

        stretches.Sort(static (a, b) => a.Left.CompareTo(b.Left));
        int kept = 0;
        for (int i = 1; i < stretches.Count; i++)
        {
            if (stretches[i].Left <= stretches[kept].Right)
            {
                stretches[kept] = (stretches[kept].Left, Math.Max(stretches[kept].Right, stretches[i].Right));
            }
            else
            {
                stretches[++kept] = stretches[i];
            }
        }

        stretches.RemoveRange(kept + 1, stretches.Count - kept - 1);
    }

    private static bool Covers(List<(double Left, double Right)> stretches, double x)
    {
        int from = 0, to = stretches.Count;
        while (from < to)
        {
            int middle = (from + to) / 2;
            if (stretches[middle].Right < x)
            {
                from = middle + 1;
            }
            else
            {
                to = middle;
            }
        }

        return from < stretches.Count && stretches[from].Left <= x;
    }

    private PageAnnotation? LinkAt(PageGlyph glyph)
    {
        foreach (PageAnnotation link in near)
        {
            if (--work < 0)
            {
                break;
            }

            if (link.Box.Contains(glyph.Box.CenterX, glyph.Box.CenterY))
            {
                return link;
            }
        }

        return null;
    }

    /// <summary>The style most of the glyphs of some lines are set in, weighted by characters.</summary>
    public static GlyphStyle Dominant(IEnumerable<PageLine> lines)
    {
        Dictionary<GlyphStyle, int> counts = [];
        foreach (PageLine line in lines)
        {
            foreach (PageGlyph glyph in line.Words.SelectMany(w => w.Glyphs))
            {
                GlyphStyle style = Plain(glyph, line);
                counts[style] = counts.GetValueOrDefault(style) + glyph.Text.Length;
            }
        }

        return counts.Count == 0 ? new GlyphStyle("", 11, false, false, null, VerticalTextPosition.Baseline, false, false) : counts.MaxBy(c => c.Value).Key;
    }

    /// <summary>A glyph's style without decorations or position: what a paragraph style can hold.</summary>
    public static GlyphStyle Plain(PageGlyph glyph, PageLine line)
    {
        double size = Raised(glyph, line) != VerticalTextPosition.Baseline ? line.Size : glyph.Size;
        SceneTextStyle style = SceneTextStyle.Of(glyph);
        return new GlyphStyle(style.Family, Math.Min(Math.Round(size * 2) / 2, MaxSize), style.Bold, style.Italic, style.ModelColor, VerticalTextPosition.Baseline, false, false);
    }

    /// <summary>
    /// Writes <paramref name="lines"/> at the end of <paramref name="paragraph"/>, after a space or joining a broken word when
    /// it already holds text. <paramref name="skip"/> leaves out the first line's first words (a list marker); with
    /// <paramref name="breaks"/> lines are kept apart by line breaks and lead with the spaces their indent stands for (code).
    /// </summary>
    public void Write(Paragraph paragraph, IReadOnlyList<PageLine> lines, GlyphStyle based, int skip = 0, bool breaks = false)
    {
        List<Piece> runs = [];
        bool joining = paragraph.Inlines.Count > 0;
        double left = lines.Count == 0 ? 0 : lines.Min(l => l.Box.Left);
        for (int i = 0; i < lines.Count; i++)
        {
            PageLine line = lines[i];
            Index(line);
            if (i > 0 && breaks)
            {
                Flush(paragraph, runs, based);
                paragraph.AddBreak();
            }

            for (int w = i == 0 ? skip : 0; w < line.Words.Count; w++)
            {
                PageWord word = line.Words[w];
                bool first = w == (i == 0 ? skip : 0);
                if (first && i == 0)
                {
                    if (joining)
                    {
                        Separate(paragraph, runs, word);
                    }
                }
                else if (first && !breaks && Paragraphs.Hyphenated(lines[i - 1], line))
                {
                    // The broken word's hyphen goes; the rest of the word joins it.
                    if (runs.Count > 0 && runs[^1].Text.Length > 0)
                    {
                        runs[^1].Text.Length--;
                    }
                }
                else if (first && breaks)
                {
                    double space = Math.Max(Math.Max(line.Words[0].Glyphs[0].SpaceWidth, line.Size * 0.5), 1);
                    int indent = (int)Math.Clamp(Math.Round((line.Box.Left - left) / space), 0, MaxIndent);
                    Append(runs, new string(' ', indent), Plain(word.Glyphs[0], line));
                }
                else if (!first || !Paragraphs.Unspaced(lines[i - 1].Words[^1].Text, word.Text))
                {
                    PageAnnotation? within = runs.Count > 0 && runs[^1].Link is PageAnnotation open && word.Glyphs.Count(g => LinkAt(g) == open) * 2 > word.Glyphs.Count ? open : null;
                    Append(runs, " ", Space(runs, word, line), within);
                }

                if (Fields?.Invoke(word) is string code)
                {
                    // The field stands for the number; brackets or dashes around it stay text.
                    string text = word.Text;
                    int start = text.TakeWhile(c => !char.IsLetterOrDigit(c)).Count();
                    int end = text.Length - text.Reverse().TakeWhile(c => !char.IsLetterOrDigit(c)).Count();
                    GlyphStyle style = Style(word.Glyphs[0], line);
                    Append(runs, text[..start], style);
                    Flush(paragraph, runs, based);
                    Field field = paragraph.AddField(code, text[start..end]);
                    foreach (Run result in field.ResultNodes.OfType<Run>())
                    {
                        style.ApplyDifferences(result.Format, based);
                    }

                    Append(runs, text[end..], style);
                    continue;
                }

                // A link takes whole words: those with most of their glyphs under it.
                PageAnnotation? link = word.Glyphs.Select(LinkAt).GroupBy(l => l).MaxBy(g => g.Count())?.Key;
                foreach (PageGlyph glyph in word.Glyphs)
                {
                    if (noteAt(glyph) is BlockDraft note)
                    {
                        Flush(paragraph, runs, based);
                        bool taken = writeNote(paragraph, note);

                        // Writing the note's text moved to its own lines.
                        Index(line);
                        if (taken)
                        {
                            continue;
                        }
                    }

                    // The rest of a marker of several glyphs ("12") went with its first.
                    if (swallowed?.Invoke(glyph) == true)
                    {
                        continue;
                    }

                    Append(runs, glyph.Text, Style(glyph, line), link);
                }
            }
        }

        Flush(paragraph, runs, based);
    }

    /// <summary>Joins a paragraph that carries on another: a space, or nothing when the other ends in a broken word.</summary>
    private static void Separate(Paragraph paragraph, List<Piece> runs, PageWord next)
    {
        if (paragraph.Inlines.Count > 0 && paragraph.Inlines[^1] is Run last && last.Text.Length > 1 && last.Text[^1] is '-' or '\u00AD'
            && char.IsLetter(last.Text[^2]) && char.IsLower(next.Text[0]))
        {
            last.Text = last.Text[..^1];
            return;
        }

        Run? before = paragraph.Inlines.Count == 0 ? null : paragraph.Inlines[^1] is Hyperlink { Inlines: [.., Run linked] } ? linked : paragraph.Inlines[^1] as Run;
        if (before is not null && Paragraphs.Unspaced(before.Text, next.Text))
        {
            return;
        }

        if (paragraph.Inlines.Count > 0 && paragraph.Inlines[^1] is Run run)
        {
            run.Text += " ";
        }
        else
        {
            runs.Add(new Piece(" ", Plain(next.Glyphs[0], new PageLine([next])), null));
        }
    }

    /// <summary>The style of the space before a word: the previous text's, underlined only when both sides are, never raised.</summary>
    private static GlyphStyle Space(List<Piece> runs, PageWord next, PageLine line)
    {
        if (runs.Count == 0)
        {
            return Plain(next.Glyphs[0], line);
        }

        GlyphStyle before = runs[^1].Style;
        return before with { Position = VerticalTextPosition.Baseline, Underline = before.Underline && line.Words.Count > 0, Strike = before.Strike };
    }

    private GlyphStyle Style(PageGlyph glyph, PageLine line)
    {
        GlyphStyle plain = Plain(glyph, line);
        VerticalTextPosition position = Raised(glyph, line);
        double x = (glyph.Box.Left + glyph.Box.Right) / 2;
        Index(line);
        return plain with { Position = position, Underline = Covers(under, x), Strike = Covers(struck, x) };
    }

    /// <summary>Superscript for a smaller glyph set above the line's baseline, subscript for one below it.</summary>
    private static VerticalTextPosition Raised(PageGlyph glyph, PageLine line)
    {
        double size = line.Size;
        if (glyph.IsSpace || glyph.Size >= size * 0.8 || !line.IsHorizontal)
        {
            return VerticalTextPosition.Baseline;
        }

        return glyph.Origin.Y < line.Baseline - (size * 0.2) ? VerticalTextPosition.Superscript
            : glyph.Origin.Y > line.Baseline + (size * 0.1) ? VerticalTextPosition.Subscript : VerticalTextPosition.Baseline;
    }

    private static void Append(List<Piece> runs, string text, GlyphStyle style, PageAnnotation? link = null)
    {
        // Control characters and lone surrogates a font maps glyphs to have no place in a document's text.
        if (text.Any(c => (char.IsControl(c) && c != '	') || char.IsSurrogate(c) || c is '￾' or '￿'))
        {
            text = string.Concat(text.Where((c, i) => !(char.IsControl(c) && c != '	') && c is not ('￾' or '￿')
                && !(char.IsHighSurrogate(c) && (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])))
                && !(char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(text[i - 1])))));
        }

        if (text.Length == 0)
        {
            return;
        }

        if (runs.Count > 0 && runs[^1].Style == style && runs[^1].Link == link)
        {
            runs[^1].Text.Append(text);
        }
        else
        {
            runs.Add(new Piece(text, style, link));
        }
    }

    private void Flush(Paragraph paragraph, List<Piece> runs, GlyphStyle based)
    {
        foreach (Piece piece in runs)
        {
            if (piece.Text.Length == 0)
            {
                continue;
            }

            Run run = new(document, piece.Text.ToString());
            piece.Style.ApplyDifferences(run.Format, based);
            if (piece.Link is not PageAnnotation link)
            {
                paragraph.Inlines.Add(run);
                continue;
            }

            // Text under one link annotation is one hyperlink, even across style changes.
            if (paragraph.Inlines.Count == 0 || paragraph.Inlines[^1] is not Hyperlink open || !ReferenceEquals(openLink, link))
            {
                open = new Hyperlink(document);
                if (link.Uri is string uri)
                {
                    open.Address = ModelBuilder.Clean(uri);
                }

                paragraph.Inlines.Add(open);
                openLink = link;
                OnLink?.Invoke(open, link);
            }

            open.Inlines.Add(run);
        }

        runs.Clear();
    }

    private PageAnnotation? openLink;
}
