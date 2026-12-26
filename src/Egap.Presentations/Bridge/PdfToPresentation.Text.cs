using System.Text;
using System.Xml.Linq;

using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

internal static partial class PdfToPresentation
{
    /// <summary>
    /// How far below the top of a line set at an exact spacing PowerPoint puts its baseline, as a share of the spacing:
    /// measured against PowerPoint's own rendering, so a text box's top is its first baseline less this much of a line.
    /// </summary>
    internal const double BaselineShare = 0.8;

    /// <summary>A run's look: the character formatting PowerPoint gives it, and the link it is in.</summary>
    private readonly record struct RunStyle(string Family, double Size, bool Bold, bool Italic, Rgba8 Color, bool Invisible, int Baseline, bool Underline,
        bool Strike, SceneLink? Link, int Pitch = 0, double Alpha = 1);

    /// <summary>A line's place in its writing direction: where it starts (and its text, after a list marker), ends and sits.</summary>
    private readonly record struct LineSpan(PageLine Line, double Start, double TextStart, double End, double Base);

    private sealed partial class SlideWriter
    {
        private readonly HashSet<SceneShape> usedDecorations = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<PageGlyph> owned = new(ReferenceEqualityComparer.Instance);
        private List<SceneShape>? decorations;

        /// <summary>The text boxes of the page: one per block, per table cell, per line of a figure and per line nothing else holds.</summary>
        private List<XElement> Text()
        {
            List<XElement> boxes = [];
            decorations = [.. scene.Shapes.Where(s => s.Role == SceneShapeRole.TextDecoration)];
            foreach (BlockDraft block in scene.Blocks.OrderBy(b => b.Order))
            {
                Own(block.Lines);
                Marker? marker = null;
                if (block.Role == LayoutRole.ListItem && block.Marker is string text && block.Lines.Count > 0 && block.Lines[0].Words.Count > 1
                    && block.Lines[0].Words[0].Text.Trim() == text.Trim() && ListBuilder.Parse(text, true) is Marker parsed && (Numbering(parsed) is not null || IsBullet(parsed)))
                {
                    marker = parsed;
                }

                TextBoxes(block.Lines, marker, boxes);
            }

            foreach (TableDraft table in scene.Tables)
            {
                if (options.Tables && Table(table) is XElement frame)
                {
                    boxes.Add(frame);
                }
                else
                {
                    Cells(table, boxes);
                }
            }

            foreach (FigureDraft figure in scene.Figures)
            {
                Own(figure.Lines);
                foreach (PageLine line in figure.Lines)
                {
                    TextBoxes([line], null, boxes);
                }
            }

            // Whatever no block, cell or figure took: headers and footers left out of the flow, stray words.
            foreach (PageLine line in Content.Lines)
            {
                List<PageWord> words = [];
                bool whole = true;
                foreach (PageWord word in line.Words)
                {
                    List<PageGlyph> glyphs = [.. word.Glyphs.Where(g => !owned.Contains(g))];
                    whole &= glyphs.Count == word.Glyphs.Count;
                    if (glyphs.Count > 0)
                    {
                        words.Add(glyphs.Count == word.Glyphs.Count ? word : new PageWord(glyphs));
                    }
                }

                if (words.Count > 0)
                {
                    PageLine rest = whole ? line : new PageLine(words);
                    Own([rest]);
                    TextBoxes([rest], null, boxes);
                }
            }

            return boxes;
        }

        private void Cells(TableDraft table, List<XElement> boxes)
        {
            foreach (CellDraft cell in table.Cells)
            {
                Own(cell.Lines);
                TextBoxes(cell.Lines, null, boxes);
                foreach (TableDraft nested in cell.Tables)
                {
                    Cells(nested, boxes);
                }
            }
        }

        private void Own(IEnumerable<PageLine> lines)
        {
            foreach (PageLine line in lines)
            {
                foreach (PageWord word in line.Words)
                {
                    owned.UnionWith(word.Glyphs);
                }
            }
        }

        /// <summary>
        /// Text boxes for lines in reading order: one for each stretch written in one direction whose lines are evenly spaced
        /// and line up left, centred or right; a box per line for the rest.
        /// </summary>
        private void TextBoxes(List<PageLine> lines, Marker? marker, List<XElement> boxes)
        {
            List<PageLine> shown = [.. lines.Where(l => l.Words.Count > 0 && l.Words.Any(w => w.Glyphs.Any(g => !g.IsSpace)))];
            if (shown.Count == 0)
            {
                return;
            }

            if (!ReferenceEquals(shown[0], lines[0]))
            {
                marker = null;
            }

            int start = 0;
            while (start < shown.Count)
            {
                (double dx, double dy) = shown[start].Direction;
                int end = start + 1;
                while (end < shown.Count && Math.Abs(shown[end].Direction.Dx - dx) < 0.01 && Math.Abs(shown[end].Direction.Dy - dy) < 0.01)
                {
                    end++;
                }

                List<PageLine> group = shown[start..end];
                Marker? first = start == 0 ? marker : null;
                if (Box(group, first) is XElement box)
                {
                    boxes.Add(box);
                }
                else
                {
                    for (int i = 0; i < group.Count; i++)
                    {
                        if (Box([group[i]], i == 0 ? first : null) is XElement single)
                        {
                            boxes.Add(single);
                        }
                    }
                }

                start = end;
            }
        }

        /// <summary>
        /// A text box holding <paramref name="lines"/> as one paragraph, broken with line breaks where they break, set at their
        /// baselines' spacing; null when they are not evenly spaced or do not line up in a way a paragraph can hold.
        /// </summary>
        private XElement? Box(List<PageLine> lines, Marker? marker)
        {
            (double dx, double dy) = lines[0].Direction;
            double length = Math.Sqrt((dx * dx) + (dy * dy));
            if (!(length > 0.5))
            {
                return null;
            }

            (dx, dy) = (dx / length, dy / length);
            List<LineSpan> spans = [.. lines.Select((l, i) => Span(l, dx, dy, i == 0 && marker is not null))];
            double size = Median(lines.Select(l => l.Size));
            if (!(size > 0))
            {
                return null;
            }

            double spacing = 1.2 * size;
            if (lines.Count > 1)
            {
                List<double> gaps = [.. spans.Zip(spans.Skip(1), (a, b) => b.Base - a.Base)];
                double gap = Median(gaps);
                if (!(gap >= 0.5 * size && gap <= 3 * size) || gaps.Any(g => Math.Abs(g - gap) > Math.Max(0.75, 0.08 * size)))
                {
                    return null;
                }

                spacing = gap;
            }

            double tolerance = Math.Max(1.5, 0.15 * size), slack = Math.Max(1, 0.25 * size);
            string align = "l";
            double boxLeft, boxRight, indent = 0, margin = 0;
            bool bullet = false;
            List<double> others = [.. spans.Skip(1).Select(s => s.Start)];
            if (marker is not null && others.All(o => Math.Abs(o - spans[0].TextStart) <= tolerance))
            {
                // A hanging list item: the marker at the box's left, the text (and the lines after it) at the margin.
                bullet = true;
                boxLeft = spans[0].Start;
                margin = spans[0].TextStart - boxLeft;
                indent = -margin;
                boxRight = spans.Max(s => s.End) + slack;
            }
            else if (others.Count == 0 || others.Max() - others.Min() <= tolerance)
            {
                double rest = others.Count == 0 ? spans[0].Start : others.Min();
                boxLeft = Math.Min(spans[0].Start, rest);
                margin = rest - boxLeft;
                indent = spans[0].Start - rest;
                boxRight = spans.Max(s => s.End) + slack;
            }
            else
            {
                List<double> centres = [.. spans.Select(s => (s.Start + s.End) / 2)];
                List<double> ends = [.. spans.Select(s => s.End)];
                if (centres.Max() - centres.Min() <= tolerance)
                {
                    align = "ctr";
                    double centre = centres.Average();
                    double half = spans.Max(s => Math.Max(s.End - centre, centre - s.Start)) + (slack / 2);
                    (boxLeft, boxRight) = (centre - half, centre + half);
                }
                else if (ends.Max() - ends.Min() <= tolerance)
                {
                    align = "r";
                    boxRight = ends.Average();
                    boxLeft = spans.Min(s => s.Start) - slack;
                }
                else
                {
                    return null;
                }
            }

            double height = spacing * lines.Count, boxTop = spans[0].Base - (BaselineShare * spacing);
            double cu = (boxLeft + boxRight) / 2, cv = boxTop + (height / 2);
            double cx = (cu * dx) - (cv * dy), cy = (cu * dy) + (cv * dx);
            PageBox around = new(cx - ((boxRight - boxLeft) / 2), cy - (height / 2), cx + ((boxRight - boxLeft) / 2), cy + (height / 2));
            if (!Placeable(around))
            {
                return null;
            }

            XElement paragraph = new(A + "p");
            XElement properties = new(A + "pPr");
            if (Length(margin) != 0)
            {
                properties.Add(new XAttribute("marL", PptxNames.Text(Length(margin))));
            }

            if (Length(indent) != 0)
            {
                properties.Add(new XAttribute("indent", PptxNames.Text(Length(indent))));
            }

            properties.Add(new XAttribute("algn", align),
                new XElement(A + "lnSpc", new XElement(A + "spcPts", new XAttribute("val", PptxNames.Text(Math.Clamp((long)Math.Round(spacing * emus / EmusPerPoint * 100), 0, 158400))))),
                new XElement(A + "spcBef", new XElement(A + "spcPts", new XAttribute("val", "0"))),
                new XElement(A + "spcAft", new XElement(A + "spcPts", new XAttribute("val", "0"))));
            if (bullet)
            {
                properties.Add(BulletOf(marker!.Value, lines[0]));
            }
            else
            {
                properties.Add(new XElement(A + "buNone"));
            }

            paragraph.Add(properties);
            RunStyle? last = null;
            SortedSet<long> tabs = [];
            for (int i = 0; i < spans.Count; i++)
            {
                if (i > 0)
                {
                    paragraph.Add(new XElement(A + "br", RunProperties(last ?? Plain(lines[i]), 0, "rPr")));
                }

                last = Runs(paragraph, spans[i], i == 0 && bullet ? 1 : 0, bullet || i > 0 ? spans[i].TextStart : spans[i].Start, boxLeft, dx, dy, tabs) ?? last;
            }

            if (tabs.Count > 0)
            {
                properties.Add(new XElement(A + "tabLst", tabs.Take(32).Select(t => new XElement(A + "tab", new XAttribute("pos", PptxNames.Text(t)), new XAttribute("algn", "l")))));
            }

            paragraph.Add(RunProperties(last ?? Plain(lines[0]), 0, "endParaRPr"));

            uint id = NewId();
            XElement nonVisual = new(P + "nvSpPr", new XElement(P + "cNvPr", new XAttribute("id", PptxNames.Text(id)), new XAttribute("name", "TextBox " + PptxNames.Text(id - 1))),
                new XElement(P + "cNvSpPr", new XAttribute("txBox", "1")), new XElement(P + "nvPr"));
            return new XElement(P + "sp", nonVisual,
                new XElement(P + "spPr", Transform(left + (cx * emus), top + (cy * emus), (boxRight - boxLeft) * emus, height * emus, Degrees(dx, dy), false, false),
                    Preset("rect"), new XElement(A + "noFill")),
                new XElement(P + "txBody",
                    new XElement(A + "bodyPr", new XAttribute("wrap", "none"), new XAttribute("lIns", "0"), new XAttribute("tIns", "0"), new XAttribute("rIns", "0"),
                        new XAttribute("bIns", "0"), new XAttribute("rtlCol", "0"), new XAttribute("anchor", "t"), new XElement(A + "noAutofit")),
                    new XElement(A + "lstStyle"),
                    paragraph));
        }

        /// <summary>A line's start, end and baseline along and across <paramref name="dx"/>, <paramref name="dy"/>; with a marker, where its text starts after it.</summary>
        private static LineSpan Span(PageLine line, double dx, double dy, bool marked)
        {
            List<PageGlyph> glyphs = [.. line.Words.SelectMany(w => w.Glyphs).Where(g => !g.IsSpace)];
            if (glyphs.Count == 0)
            {
                glyphs = [.. line.Words.SelectMany(w => w.Glyphs)];
            }

            double start = glyphs.Min(g => Along(g.Origin)), end = glyphs.Max(g => Along(g.End));
            double textStart = marked && line.Words.Count > 1 ? line.Words[1].Glyphs.Min(g => Along(g.Origin)) : start;
            double size = line.Size;
            List<PageGlyph> body = [.. glyphs.Where(g => g.Size >= size * 0.8)];
            double baseline = Mode((body.Count > 0 ? body : glyphs).Select(g => Math.Round((-g.Origin.X * dy) + (g.Origin.Y * dx), 1)));
            return new LineSpan(line, start, textStart, end, baseline);

            double Along(Egap.Pdf.PdfPoint p) => (p.X * dx) + (p.Y * dy);
        }

        /// <summary>
        /// Writes a line's runs into <paramref name="paragraph"/> from its word <paramref name="skip"/>. A gap far wider than
        /// a space is a tab to a stop where the next word starts (added to <paramref name="tabs"/>, from the box's left side
        /// <paramref name="boxLeft"/>); each stretch between tabs gets the character spacing that makes its width the PDF's,
        /// the first from <paramref name="from"/>. Returns the last run's style.
        /// </summary>
        private RunStyle? Runs(XElement paragraph, LineSpan span, int skip, double from, double boxLeft, double dx, double dy, SortedSet<long> tabs)
        {
            PageLine line = span.Line;
            double size = line.Size;
            List<(StringBuilder Text, RunStyle Style, int Stretch)> pieces = [];
            List<(double Start, double End)> stretches = [(from, span.End)];
            SceneLink? previousLink = null;
            double previousEnd = double.NaN;
            for (int w = skip; w < line.Words.Count; w++)
            {
                PageWord word = line.Words[w];
                SceneLink? link = word.Glyphs.Select(LinkAt).GroupBy(l => l).MaxBy(g => g.Count())?.Key;
                double wordStart = word.Glyphs.Min(g => Along(g.Origin)), wordEnd = word.Glyphs.Max(g => Along(g.End));
                if (pieces.Count > 0)
                {
                    RunStyle before = pieces[^1].Style, after = Style(word.Glyphs[0], line, link);
                    RunStyle space = before with
                    {
                        Baseline = 0,
                        Size = before.Baseline != 0 ? Math.Round(size, 1) : before.Size,
                        Underline = before.Underline && after.Underline,
                        Strike = before.Strike && after.Strike,
                        Link = previousLink == link ? link : null,
                    };
                    double spaceWidth = Math.Max(word.Glyphs[0].SpaceWidth, 0.2 * size);
                    if (wordStart - previousEnd > Math.Max(1.2 * size, 2.5 * spaceWidth))
                    {
                        stretches[^1] = (stretches[^1].Start, previousEnd);
                        stretches.Add((wordStart, span.End));
                        tabs.Add(Length(wordStart - boxLeft));
                        Append(pieces, "\t", space with { Underline = false, Strike = false, Link = null }, stretches.Count - 2);
                    }
                    else
                    {
                        Append(pieces, " ", space, stretches.Count - 1);
                    }
                }

                foreach (PageGlyph glyph in word.Glyphs)
                {
                    Append(pieces, glyph.Text, Style(glyph, line, link), stretches.Count - 1);
                }

                previousLink = link;
                previousEnd = wordEnd;
            }

            if (pieces.Count == 0)
            {
                return null;
            }

            // Spacing per character that takes each stretch as PowerPoint sets it to the PDF's width.
            long[] spacings = new long[stretches.Count];
            for (int i = 0; i < stretches.Count; i++)
            {
                double measured = 0;
                int characters = 0;
                bool known = true;
                foreach ((StringBuilder text, RunStyle style, int stretch) in pieces)
                {
                    if (stretch != i || text[0] == '\t')
                    {
                        continue;
                    }

                    string t = text.ToString();
                    if (measurer.Width(t, style.Family, style.Bold, style.Italic, style.Baseline != 0 ? style.Size * 2 / 3 : style.Size) is double width)
                    {
                        measured += width;
                    }
                    else
                    {
                        known = false;
                    }

                    characters += t.Count(c => !char.IsLowSurrogate(c));
                }

                if (known && characters > 0)
                {
                    double spacing = Math.Clamp((stretches[i].End - stretches[i].Start - measured) / characters, -0.3 * size, 3 * size);
                    if (double.IsFinite(spacing) && Math.Abs(spacing) >= 0.05)
                    {
                        spacings[i] = (long)Math.Round(spacing * emus / EmusPerPoint * 100);
                    }
                }
            }

            foreach ((StringBuilder text, RunStyle style, int stretch) in pieces)
            {
                paragraph.Add(new XElement(A + "r", RunProperties(style, text[0] == '\t' ? 0 : spacings[stretch], "rPr"), new XElement(A + "t", text.ToString())));
            }

            return pieces[^1].Style;

            double Along(Egap.Pdf.PdfPoint p) => (p.X * dx) + (p.Y * dy);
        }

        private static void Append(List<(StringBuilder Text, RunStyle Style, int Stretch)> pieces, string text, RunStyle style, int stretch)
        {
            text = text == "\t" ? text : Clean(text).Replace('\t', ' ');
            if (text.Length == 0)
            {
                return;
            }

            if (pieces.Count > 0 && pieces[^1].Style == style && pieces[^1].Stretch == stretch && (text[0] == '\t') == (pieces[^1].Text[0] == '\t'))
            {
                pieces[^1].Text.Append(text);
            }
            else
            {
                pieces.Add((new StringBuilder(text), style, stretch));
            }
        }

        /// <summary>A run's <c>a:rPr</c> (or <c>a:endParaRPr</c>): size, bold, italic, decorations, spacing, raise, colour, font and link.</summary>
        private XElement RunProperties(RunStyle style, long spacing, string name)
        {
            XElement properties = new(A + name, new XAttribute("lang", "en-US"),
                new XAttribute("sz", PptxNames.Text(Math.Clamp((long)Math.Round(style.Size * emus / EmusPerPoint * 100), 100, 400000))));
            if (style.Bold)
            {
                properties.Add(new XAttribute("b", "1"));
            }

            if (style.Italic)
            {
                properties.Add(new XAttribute("i", "1"));
            }

            if (style.Underline)
            {
                properties.Add(new XAttribute("u", "sng"));
            }

            if (style.Strike)
            {
                properties.Add(new XAttribute("strike", "sngStrike"));
            }

            if (spacing != 0)
            {
                properties.Add(new XAttribute("spc", PptxNames.Text(Math.Clamp(spacing, -400000, 400000))));
            }

            if (style.Baseline != 0)
            {
                properties.Add(new XAttribute("baseline", PptxNames.Text(style.Baseline)));
            }

            properties.Add(new XAttribute("dirty", "0"));
            properties.Add(style.Invisible ? SolidFill(new Rgba8(style.Color.R, style.Color.G, style.Color.B, 0)) : Solid(style.Color, style.Alpha));
            if (style.Family.Length > 0)
            {
                // The pitch and family tell PowerPoint what to put in place of a font it does not have: a serif for a serif.
                XAttribute? pitch = style.Pitch == 0 ? null : new XAttribute("pitchFamily", PptxNames.Text(style.Pitch));
                properties.Add(new XElement(A + "latin", new XAttribute("typeface", style.Family), pitch),
                    new XElement(A + "ea", new XAttribute("typeface", style.Family), pitch),
                    new XElement(A + "cs", new XAttribute("typeface", style.Family), pitch));
            }

            if (name == "rPr" && style.Link is SceneLink link && Hyperlink(link) is XElement click)
            {
                properties.Add(new XElement(click));
            }

            return properties;
        }

        /// <summary>The style of a glyph on <paramref name="line"/>: raised and lowered glyphs at the line's size, decorations from the bars under and through it.</summary>
        private RunStyle Style(PageGlyph glyph, PageLine line, SceneLink? link)
        {
            int raised = Raised(glyph, line);
            double size = raised != 0 ? line.Size : glyph.Size;
            (bool under, bool strike) = Decorations(glyph, line);
            return new RunStyle(measurer.Family(glyph.Font), Math.Round(size, 1), FontTraits.IsBold(glyph), FontTraits.IsItalic(glyph.Font), ModelColors.Exact(glyph.Color),
                glyph.IsInvisible, raised, under, strike, link, measurer.Pitch(glyph.Font), glyph.Alpha);
        }

        /// <summary>The style of a line's first glyph, for an empty line's break.</summary>
        private RunStyle Plain(PageLine line) => Style(line.Words[0].Glyphs[0], line, null) with { Baseline = 0, Underline = false, Strike = false, Link = null };

        /// <summary>Superscript (30 %) for a smaller glyph set above the line's baseline, subscript (-25 %) for one below it, 0 otherwise.</summary>
        private static int Raised(PageGlyph glyph, PageLine line)
        {
            double size = line.Size;
            if (glyph.IsSpace || glyph.Size >= size * 0.8 || !line.IsHorizontal)
            {
                return 0;
            }

            return glyph.Origin.Y < line.Baseline - (size * 0.2) ? 30000 : glyph.Origin.Y > line.Baseline + (size * 0.1) ? -25000 : 0;
        }

        /// <summary>Whether a drawn bar underlines or strikes through a glyph; the bars that do are not drawn as shapes.</summary>
        private (bool Under, bool Strike) Decorations(PageGlyph glyph, PageLine line)
        {
            if (decorations is not { Count: > 0 } || !line.IsHorizontal)
            {
                return (false, false);
            }

            double size = line.Size, x = glyph.Box.CenterX;
            bool under = false, strike = false;
            foreach (SceneShape bar in decorations)
            {
                PageBox b = bar.Bounds;
                if (x < b.Left || x > b.Right || b.Width > line.Box.Width + size)
                {
                    continue;
                }

                double below = b.CenterY - line.Baseline;
                bool u = below >= -0.05 * size && below <= 0.35 * size, s = below <= -0.15 * size && below >= -0.5 * size;
                if (u || s)
                {
                    usedDecorations.Add(bar);
                }

                under |= u;
                strike |= s;
            }

            return (under, strike);
        }

        private SceneLink? LinkAt(PageGlyph glyph)
        {
            foreach (SceneLink link in scene.Links)
            {
                if (link.Box.Contains(glyph.Box.CenterX, glyph.Box.CenterY))
                {
                    return link;
                }
            }

            return null;
        }

        /// <summary>A link's <c>a:hlinkClick</c>: a jump to the slide of its target page, or its web address; null for one that goes nowhere a slide can.</summary>
        private XElement? Hyperlink(SceneLink link)
        {
            if (hyperlinks.TryGetValue(link, out XElement? made))
            {
                return made;
            }

            if (link.TargetPage is int page && slides.TryGetValue(page, out Slide? target))
            {
                string rid = NewRelationship();
                package.AddRelationship(slide.PartName, PptxNames.SlideRelationship, target.PartName, rid, external: false);
                made = new XElement(A + "hlinkClick", new XAttribute(R + "id", rid), new XAttribute("action", "ppaction://hlinksldjump"));
            }
            else if (link.Uri is string uri && Uri.TryCreate(uri.Trim(), UriKind.Absolute, out Uri? address))
            {
                string rid = NewRelationship();
                package.AddRelationship(slide.PartName, PptxNames.Office + "hyperlink", address.AbsoluteUri, rid, external: true);
                made = new XElement(A + "hlinkClick", new XAttribute(R + "id", rid));
            }

            if (made is not null)
            {
                // The link keeps the text's own colour rather than the theme's hyperlink colour.
                XNamespace colour = "http://schemas.microsoft.com/office/drawing/2018/hyperlinkcolor";
                made.Add(new XElement(A + "extLst", new XElement(A + "ext", new XAttribute("uri", "{A12FA001-AC4F-418D-AE19-62706E023703}"),
                    new XElement(colour + "hlinkClr", new XAttribute(XNamespace.Xmlns + "ahyp", colour), new XAttribute("val", "tx")))));
            }

            hyperlinks[link] = made;
            return made;
        }

        /// <summary>A list marker as a paragraph's bullet: its character in the marker's font, colour and relative size, or its numbering.</summary>
        private IEnumerable<XElement> BulletOf(Marker marker, PageLine line)
        {
            PageGlyph glyph = line.Words[0].Glyphs[0];
            double textSize = line.Words.Count > 1 ? Median(line.Words.Skip(1).SelectMany(w => w.Glyphs).Select(g => g.Size)) : line.Size;
            if (Numbering(marker) is string scheme)
            {
                XElement number = new(A + "buAutoNum", new XAttribute("type", scheme));
                if (marker.Value != 1)
                {
                    number.Add(new XAttribute("startAt", PptxNames.Text(Math.Clamp(marker.Value, 1, 32767))));
                }

                return [number];
            }

            long share = textSize > 0 ? Math.Clamp((long)Math.Round(glyph.Size / textSize * 100) * 1000, 25000, 400000) : 100000;
            return
            [
                new XElement(A + "buClr", Solid(ModelColors.Exact(glyph.Color), glyph.Alpha).Elements()),
                new XElement(A + "buSzPct", new XAttribute("val", PptxNames.Text(share))),
                new XElement(A + "buFont", new XAttribute("typeface", measurer.Family(glyph.Font) is { Length: > 0 } family ? family : "Arial")),
                new XElement(A + "buChar", new XAttribute("char", Clean(marker.Bullet))),
            ];
        }

        private static bool IsBullet(Marker marker) => marker.Style == NumberStyle.Bullet && Clean(marker.Bullet).Length > 0;

        /// <summary>PowerPoint's numbering scheme for a marker (<c>arabicPeriod</c> for "3.", <c>alphaLcParenBoth</c> for "(b)"), or null when it has none.</summary>
        private static string? Numbering(Marker marker)
        {
            if (marker.Depth > 1 || marker.Value < 1)
            {
                return null;
            }

            string? kind = marker.Style switch
            {
                NumberStyle.Decimal => "arabic",
                NumberStyle.LowerLetter => "alphaLc",
                NumberStyle.UpperLetter => "alphaUc",
                NumberStyle.LowerRoman => "romanLc",
                NumberStyle.UpperRoman => "romanUc",
                _ => null,
            };
            string? form = (marker.Prefix, marker.Suffix) switch
            {
                ("", ".") => "Period",
                ("", ")") => "ParenR",
                ("(", ")") => "ParenBoth",
                ("", "") when kind == "arabic" => "Plain",
                _ => null,
            };
            return kind is null || form is null ? null : kind + form;
        }
    }

    /// <summary>Text without the control characters, lone surrogates and noncharacters a font may map glyphs to, which XML cannot hold.</summary>
    internal static string Clean(string text)
    {
        if (!text.Any(c => (char.IsControl(c) && c != '\t') || char.IsSurrogate(c) || c is '￾' or '￿'))
        {
            return text;
        }

        StringBuilder clean = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if ((char.IsControl(c) && c != '\t') || c is '￾' or '￿')
            {
                continue;
            }

            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    clean.Append(c).Append(text[i + 1]);
                    i++;
                }

                continue;
            }

            if (!char.IsLowSurrogate(c))
            {
                clean.Append(c);
            }
        }

        return clean.ToString();
    }

    private static double Median(IEnumerable<double> values)
    {
        List<double> sorted = [.. values.Where(double.IsFinite).Order()];
        return sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
    }

    private static double Mode(IEnumerable<double> values)
    {
        return values.GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault();
    }
}
