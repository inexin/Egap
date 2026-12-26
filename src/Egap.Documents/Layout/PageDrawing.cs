using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

using Egami;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Pixels;

using Egap.Documents.Charts;
using Egap.Documents.Docx;
using Egap.Documents.DrawingML;

using EgamiBorderStyle = Egap.Documents.BorderStyle;

namespace Egap.Documents.Layout;

/// <summary>
/// Draws laid-out pages onto Egami canvases (Phase 6 Build Plan task 21): cell and paragraph shading, text with its
/// backgrounds, underlines and strikes, pictures, shapes and text boxes, borders, with behind-text floats first and
/// in-front floats last.
/// </summary>
internal static class PageDrawing
{
    private static readonly Rgba8 Black = new(0, 0, 0, 255);

    /// <summary>The token an export drawing pages on this thread checks before each picture is decoded; none outside one.</summary>
    [ThreadStatic]
    internal static CancellationToken Cancellation;

    /// <summary>
    /// The page's own coordinates to the canvas's device while a page is drawn on this thread, for pattern fills, which Word
    /// lays from the page's corner; null outside a page.
    /// </summary>
    [ThreadStatic]
    private static Matrix3x2? pageToDevice;

    // Each document's images, decoded once: a PDF canvas writes one image object per EncodedImage instance, so a logo in a
    // running header is embedded once, not once per page. ImageData compares by its bytes' memory, so pictures that share
    // a file (a DOCX media part used twice) share the entry too.
    private static readonly ConditionalWeakTable<Document, ConcurrentDictionary<ImageData, EncodedImage>> Images = [];
    private static readonly ConditionalWeakTable<Document, FontProvider> Fonts = [];

    private static readonly Rgba8 White = new(255, 255, 255, 255);

    public static void Draw(PageLayout page, Canvas canvas, LayoutDrawObserver? observer, bool pageColor)
    {
        Matrix3x2? outer = pageToDevice;
        pageToDevice = canvas.Matrix;
        try
        {
            DrawPage(page, canvas, observer, pageColor);
        }
        finally
        {
            pageToDevice = outer;
        }
    }

    private static void DrawPage(PageLayout page, Canvas canvas, LayoutDrawObserver? observer, bool pageColor)
    {
        if (pageColor && page.Section.Document is { } document && (document.PageColor is not null || document.PageFill is not null))
        {
            DrawPageColor(document, canvas, observer, new RectF(0, 0, (float)page.Width, (float)page.Height));
        }

        IEnumerable<ObjectBox> floats = page.Boxes.OfType<ObjectBox>();
        foreach (ObjectBox box in floats.Where(f => Wrap(f) == WrapMode.BehindText))
        {
            DrawBox(box, canvas, observer);
        }

        foreach (LayoutBox box in page.Boxes.Where(b => b is not ObjectBox))
        {
            DrawBox(box, canvas, observer);
        }

        foreach (ObjectBox box in floats.Where(f => Wrap(f) != WrapMode.BehindText))
        {
            DrawBox(box, canvas, observer);
        }

        if (page.Section.Document.ChangeBars is not null)
        {
            DrawMarkedChangeBars(page, canvas, observer);
        }

        if (page.ChangeBars)
        {
            DrawChangeBars(page, canvas, observer);
        }

        if (page.Balloons != RevisionBalloons.Inline)
        {
            DrawAnchorMarks(page, canvas, observer);
        }

        // The note separator: a third of the body's width, as Word draws it, where the section has none of its own.
        foreach (AreaBox notes in page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes && a.Node is null))
        {
            observer?.BeginDecoration();
            canvas.DrawLine(new Vector2((float)notes.Bounds.X, (float)notes.Bounds.Y + 6), new Vector2((float)(notes.Bounds.X + (notes.Bounds.Width / 3)), (float)notes.Bounds.Y + 6), new Stroke(0.5f), Black);
            observer?.EndDecoration();
        }
    }

    /// <summary>
    /// The document's page colour over <paramref name="area"/>, with the fill effect a DOCX background gives it on top, as one
    /// decoration (an artifact in a tagged PDF) under everything else on the page.
    /// </summary>
    internal static void DrawPageColor(Document document, Canvas canvas, LayoutDrawObserver? observer, RectF area)
    {
        DocumentColor? color = document.PageColor;
        PageFill? fill = document.PageFill;
        if (color is null && fill is null)
        {
            return;
        }

        observer?.BeginDecoration();
        if (color is { } solid)
        {
            canvas.FillRect(area, solid.Resolve(document.Theme, White));
        }

        fill?.Draw(canvas, area, document.Theme);
        observer?.EndDecoration();
    }

    /// <summary>
    /// A small triangle in the change's colour where each change shown in a balloon is, as Word marks them: its tip on a line
    /// 3 points below the baseline (where the balloon's connector will run), pointing down for a deletion and a move's
    /// destination, up for a formatting change and a move's source.
    /// </summary>
    private static void DrawAnchorMarks(PageLayout page, Canvas canvas, LayoutDrawObserver? observer)
    {
        IReadOnlyList<PageRevisionAnchor> anchors = page.RevisionAnchors;
        if (anchors.Count == 0)
        {
            return;
        }

        const float Width = 2.9f;
        const float Height = 3f;
        const float Below = 3f;
        observer?.BeginDecoration();
        foreach (PageRevisionAnchor placed in anchors)
        {
            // A paragraph's formatting change has no mark in the text; Word's pane points at the paragraph with an arrow.
            if (placed.Anchor is { Revision: null, Node: Paragraph })
            {
                continue;
            }

            float x = (float)placed.X;
            float tip = (float)placed.Baseline + Below;
            float bottom = placed.Anchor.PointsUp ? tip + Height : tip - Height;
            Egami.Drawing.Path triangle = Egami.Drawing.Path.Polygon([new Vector2(x, tip), new Vector2(x - (Width / 2), bottom), new Vector2(x + (Width / 2), bottom)], close: true);
            canvas.FillPath(triangle, placed.Anchor.Color);
        }

        observer?.EndDecoration();
    }

    /// <summary>
    /// A bar in the outside margin beside each line with a tracked change, as Word marks changed lines: in the left margin,
    /// or with mirrored margins in the right one on odd pages. Word's bar is black, 0.72 points wide, 36 points out from the
    /// text (half the margin when that is narrower).
    /// </summary>
    /// <summary>
    /// XSL-FO's change bars: beside each marked paragraph's part in a column, from its top to its bottom, at the bar's
    /// offset outside the column on the side its placement names.
    /// </summary>
    private static void DrawMarkedChangeBars(PageLayout page, Canvas canvas, LayoutDrawObserver? observer)
    {
        Dictionary<Paragraph, List<ChangeBar>> marked = page.Section.Document.ChangeBars!;
        bool odd = page.Index % 2 == 0;
        foreach (AreaBox area in page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Body))
        {
            LayoutRect column = area.Bounds;
            bool rtl = false;
            ParagraphBox[] parts = [.. area.Descendants().OfType<ParagraphBox>()];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!marked.TryGetValue(parts[i].Paragraph, out List<ChangeBar>? bars))
                {
                    continue;
                }

                rtl = parts[i].Paragraph.GetEffectiveFormat().Bidi;
                double[] columns = [.. page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Body && Math.Abs(a.Bounds.Y - column.Y) < 0.01).Select(a => a.Bounds.X).Order()];
                foreach (ChangeBar bar in bars)
                {
                    // Each paragraph's lines get their own bar, as FOP draws them.
                    double top = parts[i].Bounds.Y, bottom = parts[i].Bounds.Bottom;

                    bool left = bar.Placement switch
                    {
                        "left" => true,
                        "right" => false,
                        "end" => rtl,
                        "inside" => odd,
                        "outside" => !odd,

                        // Of two columns, outside each of them; else as "outside".
                        "alternate" => columns.Length == 2 ? (column.X < columns[1]) != rtl : !odd,
                        _ => !rtl,
                    };
                    float x = (float)(left ? column.X - bar.Offset : column.X + column.Width + bar.Offset);
                    Stroke stroke = new((float)Math.Max(0.1, bar.Width));
                    if (bar.Style is "dotted" or "dashed")
                    {
                        float w = stroke.Width;
                        stroke = stroke with { Dash = new DashPattern(bar.Style == "dotted" ? [w, w * 2] : [w * 4, w * 2], 0) };
                    }

                    observer?.BeginDecoration();
                    if (bar.Style == "double")
                    {
                        float w = (float)(bar.Width / 3);
                        canvas.DrawLine(new Vector2(x - w, (float)top), new Vector2(x - w, (float)bottom), new Stroke(w), bar.Color);
                        canvas.DrawLine(new Vector2(x + w, (float)top), new Vector2(x + w, (float)bottom), new Stroke(w), bar.Color);
                    }
                    else
                    {
                        canvas.DrawLine(new Vector2(x, (float)top), new Vector2(x, (float)bottom), stroke, bar.Color);
                    }

                    observer?.EndDecoration();
                }
            }
        }
    }

    private static void DrawChangeBars(PageLayout page, Canvas canvas, LayoutDrawObserver? observer)
    {
        if (page.Boxes.OfType<AreaBox>().FirstOrDefault(a => a.Area == PageArea.Body) is not { } body)
        {
            return;
        }

        bool right = page.Section.Document.Settings.MirrorMargins && page.Index % 2 == 0;
        const double Out = 36;
        double rightMargin = page.Width - (body.Bounds.X + body.Bounds.Width);
        float x = (float)(right ? body.Bounds.X + body.Bounds.Width + Math.Min(Out, rightMargin / 2) : body.Bounds.X - Math.Min(Out, body.Bounds.X / 2));
        // One bar for each run of changed lines, over the space between them, as Word draws it.
        List<(double Top, double Bottom)> bars = [];
        bool previousChanged = false;
        bool carried = false;
        LineBox[] lines = [.. page.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>()];

        // Word bars a changed table row from its top to 7.2 points below its bottom, whatever its lines hold, and a deleted
        // row taken out for its balloon over the 12 points above where it was.
        List<(double Top, double Bottom)> rowBars = [];
        HashSet<LineBox> inChangedRows = [];
        if (page.Section.Document.Settings.MarkupVisibility.InsertionsAndDeletions)
        {
            foreach (RowBox rowBox in page.Boxes.SelectMany(b => b.Descendants()).OfType<RowBox>())
            {
                Row row = (Row)rowBox.Node!;
                if (row.Revision is not null)
                {
                    rowBars.Add((rowBox.Bounds.Y, rowBox.Bounds.Bottom + 7.2));
                    inChangedRows.UnionWith(rowBox.Descendants().OfType<LineBox>());
                }

                if (page.Balloons == RevisionBalloons.Revisions && row.PreviousSibling is Row { Revision.Removes: true })
                {
                    rowBars.Add((rowBox.Bounds.Y - 12, rowBox.Bounds.Y));
                }
            }
        }

        for (int i = 0; i < lines.Length; i++)
        {
            LineBox line = lines[i];
            bool changed = line.Content.Changes is { Count: > 0 } changes && Touches(changes, line.Line.Start, line.Line.Length) && !inChangedRows.Contains(line);

            // A line of no height (a deleted paragraph's, with deletions in balloons) bars the line that takes its place.
            if (line.Bounds.Height <= 0)
            {
                carried |= changed;
                continue;
            }

            changed |= carried;
            carried = false;

            // Word's bar covers a paragraph's space before beside its first line, from where the paragraph above ends, and
            // its space after beside its last line.
            double top = line.Bounds.Y, bottom = line.Bounds.Bottom;
            if (changed)
            {
                LineBox? before = i > 0 ? lines[i - 1] : null, after = i + 1 < lines.Length ? lines[i + 1] : null;
                if (before is not null && !ReferenceEquals(before.Node, line.Node) && before.Bounds.Bottom <= top)
                {
                    double above = before.Bounds.Bottom + before.Content.Format.SpaceAfter;
                    top = Math.Min(top, Math.Max(above, top - line.Content.Format.SpaceBefore));
                }

                // A deleted mark joins the paragraph to the next one when deletions are in balloons: no space after to bar.
                bool joined = page.Balloons == RevisionBalloons.Revisions && line.Content.Source.MarkRevision is { Kind: RevisionKind.Deletion };
                if (!joined && (after is null || !ReferenceEquals(after.Node, line.Node)))
                {
                    double below = bottom + line.Content.Format.SpaceAfter;
                    bottom = after is not null && after.Bounds.Y >= bottom ? Math.Min(below, after.Bounds.Y) : below;
                }
            }

            if (changed && previousChanged && bars[^1].Bottom <= top + 0.01)
            {
                bars[^1] = (bars[^1].Top, bottom);
            }
            else if (changed)
            {
                bars.Add((top, bottom));
            }

            previousChanged = changed;
        }

        if (rowBars.Count > 0)
        {
            List<(double Top, double Bottom)> all = [.. bars.Concat(rowBars).OrderBy(b => b.Top)];
            bars = [all[0]];
            foreach ((double top, double bottom) in all.Skip(1))
            {
                if (top <= bars[^1].Bottom + 0.01)
                {
                    bars[^1] = (bars[^1].Top, Math.Max(bars[^1].Bottom, bottom));
                }
                else
                {
                    bars.Add((top, bottom));
                }
            }
        }

        if (bars.Count == 0)
        {
            return;
        }

        observer?.BeginDecoration();
        foreach ((double top, double bottom) in bars)
        {
            canvas.DrawLine(new Vector2(x, (float)top), new Vector2(x, (float)bottom), new Stroke(0.72f), Black);
        }

        observer?.EndDecoration();

        static bool Touches(IReadOnlyList<(int Start, int Length)> changes, int start, int length)
        {
            foreach ((int changeStart, int changeLength) in changes)
            {
                if (changeLength == 0 ? changeStart >= start && changeStart <= start + length : changeStart < start + length && changeStart + changeLength > start)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static WrapMode Wrap(ObjectBox box)
    {
        return box.Node switch
        {
            Picture { Floating: { } f } => f.Wrap,
            Shape { Floating: { } f } => f.Wrap,
            Island { Floating: { } f } => f.Wrap,
            _ => WrapMode.InFrontOfText,
        };
    }

    private static void DrawBox(LayoutBox box, Canvas canvas, LayoutDrawObserver? observer)
    {
        observer?.BeginBox(box);
        DrawBoxContent(box, canvas, observer);
        observer?.EndBox(box);
    }

    private static void DrawBoxContent(LayoutBox box, Canvas canvas, LayoutDrawObserver? observer)
    {
        switch (box)
        {
            case CellBox cell:
                if (cell.Fill is { } fill)
                {
                    observer?.BeginDecoration();
                    canvas.FillRect(Rect(cell.Bounds), fill);
                    observer?.EndDecoration();
                }

                if (cell.Clips)
                {
                    DrawClipped(cell, canvas, observer);
                }
                else
                {
                    DrawChildren(cell, canvas, observer);
                }

                observer?.BeginDecoration();
                DrawBorders(canvas, cell.Bounds, cell.Borders.Top, cell.Borders.Left, cell.Borders.Bottom, cell.Borders.Right, cell.Cell.Document.Theme);
                observer?.EndDecoration();
                return;
            case ParagraphBox paragraph:
                observer?.BeginDecoration();
                DrawParagraphDecorations(paragraph, canvas);
                observer?.EndDecoration();
                DrawChildren(paragraph, canvas, observer);
                return;
            case LineBox line:
                DrawLine(line, canvas, observer);
                return;
            case ObjectBox item:
                DrawObject(item, canvas, observer);
                return;
            case ContainerBox container:
                DrawStyledBox(container, container.Style, container.Block.Document.Theme, container.IsContinuation, container.Continues, canvas, observer);
                return;
            case ItemBox item:
                DrawStyledBox(item, item.Style, item.Item.Document.Theme, item.IsContinuation, item.Continues, canvas, observer);
                return;
            case TurnedBox turned:
                canvas.Save();
                canvas.Translate(0, (float)turned.Down);
                if (turned.Angle != 0)
                {
                    LayoutRect r = turned.Bounds;
                    canvas.Rotate((float)turned.Angle, new Vector2((float)(r.X + (r.Width / 2)), (float)(r.Y + (r.Height / 2))));
                }

                DrawChildren(turned, canvas, observer);
                canvas.Restore();
                return;
            case ScaledBox scaled:
                canvas.Save();
                canvas.Translate((float)scaled.Bounds.X, (float)scaled.Bounds.Y);
                canvas.Scale((float)scaled.Scale);
                canvas.Translate((float)-scaled.Bounds.X, (float)-scaled.Bounds.Y);
                DrawChildren(scaled, canvas, observer);
                canvas.Restore();
                return;
            default:
                DrawChildren(box, canvas, observer);
                return;
        }
    }

    /// <summary>A cell's content cut at the cell's foot; its floating objects are drawn whole.</summary>
    private static void DrawClipped(CellBox cell, Canvas canvas, LayoutDrawObserver? observer)
    {
        LayoutRect bounds = cell.Bounds;
        foreach (LayoutBox child in cell.Children)
        {
            if (child is ObjectBox { IsFloating: true })
            {
                DrawBox(child, canvas, observer);
                continue;
            }

            canvas.Save();
            canvas.ClipRect(new RectF(-1e6f, -1e6f, 2e6f, (float)bounds.Bottom + 1e6f));
            DrawBox(child, canvas, observer);
            canvas.Restore();
        }
    }

    private static void DrawChildren(LayoutBox box, Canvas canvas, LayoutDrawObserver? observer)
    {
        foreach (LayoutBox child in box.Children)
        {
            DrawBox(child, canvas, observer);
        }
    }

    private static void DrawParagraphDecorations(ParagraphBox box, Canvas canvas)
    {
        ResolvedParagraphFormat format = box.Paragraph.GetEffectiveFormat();
        Theme theme = box.Paragraph.Document.Theme;
        LayoutRect bounds = box.Bounds;
        // Word's shading and borders reach out with a hanging first line, and move with the text where mirrored indents do.
        double indent = format.LeftIndent;
        if (box.Paragraph.Document.Settings.WordCompatibility.DecoratesLikeWord)
        {
            indent += Math.Min(0, format.FirstLineIndent);
        }

        LayoutRect area = new(bounds.X + box.MirrorShift + indent, bounds.Y, Math.Max(0, bounds.Width - indent - format.RightIndent), bounds.Height);
        if (format.Shading is { } shading && shading.Fill.Kind != DocumentColorKind.Auto)
        {
            canvas.FillRect(Rect(area), shading.Fill.Resolve(theme, default));
        }

        // The top and bottom borders sit their space away from the text (the page flow leaves that room).
        (bool keepTop, bool keepBottom, _) = box.Paragraph.Document.RetainedBorders is null ? default : box.Paragraph.RetainedBorders;
        Border? top = box.IsContinuation && !keepTop ? null : format.BorderTop;
        Border? bottom = box.Continues && !keepBottom ? null : format.BorderBottom;
        double above = top is { IsVisible: true } ? top.Space + (top.Width / 2) : 0;
        double below = bottom is { IsVisible: true } ? bottom.Space + (bottom.Width / 2) : 0;
        LayoutRect framed = new(area.X, area.Y - above, area.Width, area.Height + above + below);
        DrawBorders(canvas, framed, top, format.BorderLeft, bottom, format.BorderRight, theme);
    }

    /// <summary>
    /// The run with only its own text: a laid-out run carries its whole paragraph's text, and a canvas that writes text
    /// (PDF's ToUnicode and ActualText) would give each line the paragraph's text.
    /// </summary>
    private static GlyphRun OwnText(GlyphRun glyphs, LayoutRun run)
    {
        if (glyphs.Text is not { } text || glyphs.Clusters.Length != glyphs.Count || !glyphs.Transforms.IsEmpty
            || (run.Start <= 0 && run.Start + run.Length >= text.Length))
        {
            return glyphs;
        }

        int start = Math.Clamp(run.Start, 0, text.Length);
        int length = Math.Clamp(run.Length, 0, text.Length - start);
        int[] clusters = new int[glyphs.Count];
        for (int i = 0; i < clusters.Length; i++)
        {
            clusters[i] = Math.Clamp(glyphs.Clusters[i] - start, 0, length);
        }

        return GlyphRun.Create(glyphs.Font, glyphs.Glyphs, glyphs.Positions, text.Substring(start, length), clusters);
    }

    /// <summary>
    /// The number of hyphen glyphs automatic hyphenation added at the end of a line's last run (left to right), or 0: the line
    /// ends inside a word, not at an optional hyphen, and the run ends in the hyphen-minus glyph the paragraph style draws
    /// there, which the word's own last letter cannot be.
    /// </summary>
    private static int AutoHyphenGlyphs(TextLine line, LayoutRun run, GlyphRun glyphs, string text)
    {
        int end = line.Start + line.Length;
        if (run.Start + run.Length != end || (run.BidiLevel & 1) != 0 || end <= 0 || end >= text.Length
            || !char.IsLetter(text[end - 1]) || !char.IsLetter(text[end]) || glyphs.Count < 2
            || !glyphs.Transforms.IsEmpty || glyphs.Clusters.Length != glyphs.Count)
        {
            return 0;
        }

        ushort hyphen = glyphs.Font.Typeface.GetGlyph('-');
        return hyphen != 0 && glyphs.Glyphs[^1] == hyphen && glyphs.Clusters[^1] >= end - 1 ? 1 : 0;
    }

    private static void DrawLine(LineBox line, Canvas canvas, LayoutDrawObserver? observer)
    {
        TextLine text = line.Line;
        Egami.Fonts.Layout.Paragraph paragraph = line.Content.Text;
        Vector2 origin = new((float)line.Bounds.X, (float)(line.Baseline - text.Ascent - text.Top));

        // Backgrounds (highlight and run shading) fill the line's height behind each run.
        foreach (LayoutRun run in text.Runs)
        {
            TextStyle style = paragraph.GetStyle(run.StyleIndex);
            if (style.Background is { } background && run.Advance > 0)
            {
                canvas.FillRect(RectF.FromEdges(origin.X + run.X, (float)line.Bounds.Y, origin.X + run.X + run.Advance, (float)line.Bounds.Bottom), background);
            }
        }

        int? spacesStart = null;
        bool? skipsTrailingSpaces = null;
        foreach (LayoutRun run in text.Runs)
        {
            // A tab's leader in its place among the runs, so text extraction reads it between the text around it.
            if (run.Kind == LayoutRunKind.Tab && line.Content.TabLeaders is { } leaders)
            {
                DrawLeader(line, leaders, run, canvas, origin);
            }

            // A tab has no glyphs; its underline or strikethrough runs its whole width, as a form's blank line.
            if (run.Kind == LayoutRunKind.Tab && run.Advance > 0 && paragraph.GetStyle(run.StyleIndex) is { Decoration: { } under } tabStyle)
            {
                DrawDecoration(canvas, under, tabStyle, origin.X + run.X, run.Advance, (float)line.Baseline - (tabStyle.BaselineShift ?? 0));
            }

            if (run.Glyphs is not GlyphRun glyphs || glyphs.Count == 0)
            {
                continue;
            }

            TextStyle style = paragraph.GetStyle(run.StyleIndex);
            Rgba8 color = style.Color ?? Black;
            if (AutoHyphenGlyphs(text, run, glyphs, paragraph.Text) is > 0 and int hyphen)
            {
                // The hyphen automatic hyphenation adds stands for no text: it is marked as a soft hyphen (U+00AD), as the
                // PDF standard asks (ISO 32000-2, 14.8.2.2.3), so the word reads whole when text is extracted or searched.
                int body = glyphs.Count - hyphen;
                canvas.DrawGlyphRun(OwnText(GlyphRun.Create(glyphs.Font, glyphs.Glyphs[..body], glyphs.Positions[..body], glyphs.Text, glyphs.Clusters[..body]), run), origin, color);
                canvas.BeginMarkedContent(new MarkedContent("Span") { ActualText = "­" });
                canvas.DrawGlyphRun(GlyphRun.Create(glyphs.Font, glyphs.Glyphs[body..], glyphs.Positions[body..]), origin, color);
                canvas.EndMarkedContent();
            }
            else if (observer is not null && line.Content.Rubies is { } rubies && text.AnnotationRuns.Count > 0)
            {
                DrawWithRubyBases(canvas, observer, text, rubies, run, glyphs, origin, color);
            }
            else
            {
                canvas.DrawGlyphRun(OwnText(glyphs, run), origin, color);
            }

            if (style.Decoration is { } decoration && run.Advance > 0)
            {
                // Word ends an underline at a line's last character, before its trailing spaces, unless ulTrailSpace is on.
                (float left, float width) = (run.X, run.Advance);
                if (decoration.Lines.HasFlag(TextDecorationLines.Underline) && (skipsTrailingSpaces ??= SkipsTrailingSpaces(line.Content.Source.Document)))
                {
                    (left, width) = WithoutTrailingSpaces(run, glyphs, spacesStart ??= TrailingSpacesStart(text, paragraph.Text));
                }

                if (width > 0)
                {
                    DrawDecoration(canvas, decoration, style, origin.X + left, width, (float)line.Baseline - (style.BaselineShift ?? 0));
                }
            }
        }

        // Ruby in its own style's color, emphasis marks in theirs (the text's when they set none); the marks stand for no text.
        foreach (LayoutRun run in text.AnnotationRuns)
        {
            if (run.Glyphs is not GlyphRun glyphs || glyphs.Count == 0)
            {
                continue;
            }

            TextStyle style = paragraph.GetStyle(run.StyleIndex);
            Ruby? ruby = run.Kind == LayoutRunKind.Ruby && line.Content.Rubies is { } rubies && run.Annotation >= 0 && run.Annotation < rubies.Count ? rubies[run.Annotation] : null;
            if (ruby is not null)
            {
                observer?.BeginRuby(ruby, true);
            }
            else
            {
                observer?.BeginMarks();
            }

            Rgba8 color = run.Kind == LayoutRunKind.Emphasis && style.Emphasis?.Color is { } mark ? mark : style.Color ?? Black;
            canvas.DrawGlyphRun(glyphs, origin, color);
            observer?.EndLinePart();
        }
    }

    /// <summary>
    /// A run drawn in pieces at the edges of the ruby bases it holds, each base's piece inside
    /// <see cref="LayoutDrawObserver.BeginRuby"/>, so a tagged PDF puts it in its ruby's RB element.
    /// </summary>
    private static void DrawWithRubyBases(Canvas canvas, LayoutDrawObserver observer, TextLine line, IReadOnlyList<Ruby> rubies, LayoutRun run, GlyphRun glyphs, Vector2 origin, Rgba8 color)
    {
        int RubyAt(int index)
        {
            foreach (LayoutRun annotation in line.AnnotationRuns)
            {
                if (annotation.Kind == LayoutRunKind.Ruby && index >= annotation.Start && index < annotation.Start + annotation.Length)
                {
                    return annotation.Annotation;
                }
            }

            return -1;
        }

        int end = run.Start + run.Length;
        bool any = false;
        for (int i = run.Start; i < end && !any; i++)
        {
            any = RubyAt(i) >= 0;
        }

        if (!any || (run.BidiLevel & 1) != 0 || glyphs.Clusters.Length != glyphs.Count || !glyphs.Transforms.IsEmpty || glyphs.Text is not { } text)
        {
            canvas.DrawGlyphRun(OwnText(glyphs, run), origin, color);
            return;
        }

        for (int first = 0; first < glyphs.Count;)
        {
            int ruby = RubyAt(glyphs.Clusters[first]), last = first + 1;
            while (last < glyphs.Count && RubyAt(glyphs.Clusters[last]) == ruby)
            {
                last++;
            }

            int textStart = Math.Clamp(glyphs.Clusters[first], 0, text.Length);
            int textEnd = last < glyphs.Count ? Math.Clamp(glyphs.Clusters[last], textStart, text.Length) : Math.Clamp(end, textStart, text.Length);
            int[] clusters = new int[last - first];
            for (int g = 0; g < clusters.Length; g++)
            {
                clusters[g] = Math.Clamp(glyphs.Clusters[first + g] - textStart, 0, textEnd - textStart);
            }

            GlyphRun piece = GlyphRun.Create(glyphs.Font, glyphs.Glyphs[first..last], glyphs.Positions[first..last], text[textStart..textEnd], clusters);
            if (ruby >= 0 && ruby < rubies.Count)
            {
                observer.BeginRuby(rubies[ruby], false);
                canvas.DrawGlyphRun(piece, origin, color);
                observer.EndLinePart();
            }
            else
            {
                canvas.DrawGlyphRun(piece, origin, color);
            }

            first = last;
        }
    }

    /// <summary>Whether underlines leave out a line's trailing spaces: Word's way, unless its ulTrailSpace is on.</summary>
    internal static bool SkipsTrailingSpaces(Document document)
    {
        return document.Settings.WordCompatibility is { DecoratesLikeWord: true, UnderlineTrailingSpaces: false };
    }

    /// <summary>
    /// Where the spaces at the end of <paramref name="line"/> start, before its line break: the text index after its last
    /// character that is not a space separator (no-break spaces count as text, as Egami's
    /// <c>TextDecoration.SkipTrailingSpaces</c> has it).
    /// </summary>
    private static int TrailingSpacesStart(TextLine line, string text)
    {
        int end = Math.Min(line.End, text.Length);
        while (end > line.Start && text[end - 1] is '\n' or '\r' or '\u2028' or '\u2029' or '\u000B' or '\u000C' or '\u0085')
        {
            end--;
        }

        while (end > line.Start && text[end - 1] is not ('\u00A0' or '\u2007' or '\u202F') && char.GetUnicodeCategory(text[end - 1]) == UnicodeCategory.SpaceSeparator)
        {
            end--;
        }

        return end;
    }

    /// <summary>The part of <paramref name="run"/> a decoration that skips trailing spaces covers: its glyphs before <paramref name="spacesStart"/>.</summary>
    private static (float Left, float Width) WithoutTrailingSpaces(LayoutRun run, GlyphRun glyphs, int spacesStart)
    {
        // Glyphs are in visual order: each one reaches the next one's position, the last the run's end.
        float left = float.MaxValue;
        float right = float.MinValue;
        for (int g = 0; g < glyphs.Count; g++)
        {
            if (glyphs.Clusters[g] < spacesStart)
            {
                float start = glyphs.Positions[g].X;
                float end = g + 1 < glyphs.Count ? glyphs.Positions[g + 1].X : run.X + run.Advance;
                left = Math.Min(left, Math.Min(start, end));
                right = Math.Max(right, Math.Max(start, end));
            }
        }

        return right > left ? (left, right - left) : (run.X, 0);
    }

    /// <summary>The most characters one leader draws, whatever the font size.</summary>
    private const int MaxLeaderCharacters = 4096;

    /// <summary>
    /// A tab's leader, as Word draws it (checked against Word 16's PDF export): the leader's character in the
    /// tab's font, repeated in cells of its advance rounded to whole 1/600 inches (as Word measures it), on a grid from the page's left edge, every
    /// cell that fits wholly between the text before the tab and the text after it, so leaders line up from line to line and
    /// paragraph to paragraph. A heavy leader draws underscores, as Word's PDF export does.
    /// </summary>
    private static void DrawLeader(LineBox line, (float Position, TabLeader Leader)[] leaders, LayoutRun run, Canvas canvas, Vector2 origin)
    {
        TextLine text = line.Line;
        Egami.Fonts.Layout.Paragraph paragraph = line.Content.Text;
        if (run.Advance <= 0)
        {
            return;
        }

        // The stop the tab went to: the first past where it started, as the text layout chooses it. Stops are measured from the
        // box's start edge, which is the line's indent before the text.
        float pen = run.X - text.Left + (float)line.Content.IndentOf(text.Start == 0);
        TabLeader leader = TabLeader.None;
        foreach ((float position, TabLeader stopLeader) in leaders)
        {
            if (position > pen + 0.01f)
            {
                leader = stopLeader;
                break;
            }
        }

        if (leader == TabLeader.Dot && line.Content.Source.Document.LeaderContents is not null && line.Content.Source.LeaderContent is { Length: > 0 } content)
        {
            DrawContentLeader(line, run, content, canvas, origin);
            return;
        }

        char c = leader switch
        {
            TabLeader.Dot => '.',
            TabLeader.Hyphen => '-',
            TabLeader.Underscore or TabLeader.Heavy => '_',
            TabLeader.MiddleDot => '\u00B7',
            _ => '\0',
        };
        if (c == '\0' || (LeaderFont(text, run) ?? line.Content.LeaderFont) is not { } font || font.Typeface.GetGlyph(c) is var glyph && glyph == 0)
        {
            return;
        }

        double advance = font.GetAdvance(glyph);
        if (!(advance > 0))
        {
            return;
        }

        // Word measures the character at its font size rounded to whole 1/600 inches (11 pt is 11.04), then rounds its advance.
        double size = font.Size;
        double rounded = Math.Max(1, Math.Round(size * 600 / 72)) * 72 / 600;
        double pitch = Math.Max(1, Math.Round(advance * (rounded / size) * 600 / 72)) * 72 / 600;
        double from = origin.X + run.X;
        double to = from + run.Advance;
        double first = Math.Ceiling((from / pitch) - 1e-3);
        double last = Math.Floor((to / pitch) + 1e-3);
        int count = (int)Math.Clamp(last - first, 0, MaxLeaderCharacters);
        if (count == 0)
        {
            return;
        }

        TextStyle style = paragraph.GetStyle(run.StyleIndex);
        float y = text.Baseline - (style.BaselineShift ?? 0);
        ushort[] glyphs = new ushort[count];
        Vector2[] positions = new Vector2[count];
        int[] clusters = new int[count];
        for (int i = 0; i < count; i++)
        {
            glyphs[i] = glyph;
            positions[i] = new Vector2((float)(((first + i) * pitch) - origin.X), y);
            clusters[i] = i;
        }

        canvas.DrawGlyphRun(GlyphRun.Create(font, glyphs, positions, new string(c, count), clusters), origin, style.Color ?? Black);
    }

    /// <summary>
    /// A leader that repeats text of its own (XSL-FO's leader-pattern="use-content"): the text, in the tab's font, on a grid
    /// of its width from the page's left edge, each copy wholly between the tab's start and the text after it.
    /// </summary>
    private static void DrawContentLeader(LineBox line, LayoutRun run, string content, Canvas canvas, Vector2 origin)
    {
        TextLine text = line.Line;
        if ((LeaderFont(text, run) ?? line.Content.LeaderFont) is not { } font)
        {
            return;
        }

        ushort[] cell = new ushort[content.Length];
        float[] offsets = new float[content.Length];
        double pitch = 0;
        for (int i = 0; i < content.Length; i++)
        {
            ushort glyph = font.Typeface.GetGlyph(content[i]);
            if (glyph == 0)
            {
                return;
            }

            cell[i] = glyph;
            offsets[i] = (float)pitch;
            pitch += font.GetAdvance(glyph);
        }

        if (!(pitch > 0.1))
        {
            return;
        }

        double from = origin.X + run.X;
        double to = from + run.Advance;
        double first = Math.Ceiling((from / pitch) - 1e-3);
        double last = Math.Floor((to / pitch) + 1e-3);
        int copies = (int)Math.Clamp(last - first, 0, MaxLeaderCharacters / content.Length);
        if (copies == 0)
        {
            return;
        }

        TextStyle style = line.Content.Text.GetStyle(run.StyleIndex);
        float y = text.Baseline - (style.BaselineShift ?? 0);
        int count = copies * content.Length;
        ushort[] glyphs = new ushort[count];
        Vector2[] positions = new Vector2[count];
        int[] clusters = new int[count];
        for (int k = 0; k < copies; k++)
        {
            for (int i = 0; i < content.Length; i++)
            {
                int at = (k * content.Length) + i;
                glyphs[at] = cell[i];
                positions[at] = new Vector2((float)(((first + k) * pitch) + offsets[i] - origin.X), y);
                clusters[at] = at;
            }
        }

        canvas.DrawGlyphRun(GlyphRun.Create(font, glyphs, positions, string.Concat(Enumerable.Repeat(content, copies)), clusters), origin, style.Color ?? Black);
    }

    /// <summary>The font a tab's leader is drawn in: that of the line's glyphs in the tab's style, else of the nearest glyphs.</summary>
    private static Font? LeaderFont(TextLine text, LayoutRun tab)
    {
        Font? nearest = null;
        double distance = double.MaxValue;
        foreach (LayoutRun run in text.Runs)
        {
            if (run.Glyphs is not { Count: > 0 } glyphs)
            {
                continue;
            }

            if (run.StyleIndex == tab.StyleIndex)
            {
                return glyphs.Font;
            }

            double d = Math.Abs(run.X - tab.X);
            if (d < distance)
            {
                (nearest, distance) = (glyphs.Font, d);
            }
        }

        return nearest;
    }

    private static void DrawDecoration(Canvas canvas, TextDecoration decoration, TextStyle style, float x, float width, float baseline)
    {
        float size = style.Size ?? 10;
        float thickness = decoration.Thickness ?? Math.Max(0.5f, size / 18);
        Rgba8 color = decoration.Color ?? style.Color ?? Black;
        Stroke stroke = new(thickness);
        if (decoration.Style is TextDecorationStyle.Dotted or TextDecorationStyle.Dashed)
        {
            stroke = stroke with { Dash = new DashPattern(decoration.Style == TextDecorationStyle.Dotted ? [thickness, thickness * 2] : [thickness * 4, thickness * 2], 0) };
        }

        void Line(float y)
        {
            canvas.DrawLine(new Vector2(x, y), new Vector2(x + width, y), stroke, color);
            if (decoration.Style == TextDecorationStyle.Double)
            {
                canvas.DrawLine(new Vector2(x, y + (thickness * 2)), new Vector2(x + width, y + (thickness * 2)), stroke, color);
            }
        }

        if (decoration.Lines.HasFlag(TextDecorationLines.Underline))
        {
            Line(baseline + (size * 0.12f));
        }

        if (decoration.Lines.HasFlag(TextDecorationLines.LineThrough))
        {
            Line(baseline - (size * 0.28f));
        }

        // An overline at the em box's top, as browsers draw it, clear of capitals and most accents.
        if (decoration.Lines.HasFlag(TextDecorationLines.Overline))
        {
            Line(baseline - (size * 0.86f));
        }
    }

    /// <summary>
    /// The degrees an object is drawn turned about the middle of its bounds, its text with it; 0 for one whose text is
    /// drawn upright, as that of a shape drawn from its DOCX markup is.
    /// </summary>
    internal static double TurnOf(ObjectBox box) =>
        box.Node is Shape shape && shape.Rotation % 360 != 0 && DocxDrawings.ShapeMarkup(shape) is null ? shape.Rotation : 0;

    private static void DrawObject(ObjectBox box, Canvas canvas, LayoutDrawObserver? observer)
    {
        RectF rect = Rect(box.Bounds);

        // A text box's frame is decoration around its text; a picture or a shape without text is the content itself.
        bool frame = box.Children.Count > 0;
        if (frame)
        {
            observer?.BeginDecoration();
        }

        bool turned = false;
        switch (box.Node)
        {
            case Picture picture when picture.Image.Bytes.Length > 0:
                PictureDrawers.Drawing = picture;
                try
                {
                    DrawImage(canvas, picture.Document, picture.Image, rect, picture.Crop);
                }
                finally
                {
                    PictureDrawers.Drawing = null;
                }

                break;
            case Island { Kind: IslandKind.Math } island when OfficeMath.MathRendering.Box(island) is { } math:
                math.Draw(canvas, new Vector2(rect.Left, rect.Top + math.Ascent), new SolidPaint(Black));
                break;
            case Island island when DrawDrawing(island, canvas, rect):
                break;
            case Island { Fallback: { } fallback } island:
                DrawImage(canvas, island.Document, fallback, rect);
                break;
            case Shape shape when DrawDrawing(shape, canvas, rect):
                break;
            case Shape shape:
                {
                    double degrees = TurnOf(box);
                    if (degrees != 0)
                    {
                        canvas.Save();
                        canvas.Rotate((float)degrees, new Vector2(rect.Left + (rect.Width / 2), rect.Top + (rect.Height / 2)));
                        turned = true;
                    }

                    Theme theme = shape.Document.Theme;
                    Egami.Drawing.Path path = shape.Kind switch
                    {
                        ShapeKind.Ellipse => Egami.Drawing.Path.Oval(rect),
                        ShapeKind.Line => Egami.Drawing.Path.Polygon([new Vector2(rect.Left, rect.Top), new Vector2(rect.Right, rect.Bottom)], close: false),
                        ShapeKind.RoundedRectangle => Egami.Drawing.Path.RoundRect(new RoundRect(rect, Corner(shape, rect))),
                        ShapeKind.Rectangle when shape.CornerRadius > 0 => Egami.Drawing.Path.RoundRect(new RoundRect(rect, Corner(shape, rect))),
                        _ => Egami.Drawing.Path.Rect(rect),
                    };
                    if (shape.Shadow is { } shadow && shape.Kind != ShapeKind.Line)
                    {
                        CornerRadii corners = shape.Kind == ShapeKind.RoundedRectangle || shape.CornerRadius > 0 ? new CornerRadii(Corner(shape, rect)) : CornerRadii.Zero;
                        DrawShadow(canvas, rect, corners, shadow, theme, shape.Kind == ShapeKind.Ellipse);
                    }

                    if (shape.Fill is { } fill && shape.Kind != ShapeKind.Line)
                    {
                        canvas.FillPath(path, fill.Resolve(theme, new Rgba8(255, 255, 255, 255)));
                    }

                    if (shape.Outline is { Style: not EgamiBorderStyle.None } outline)
                    {
                        canvas.StrokePath(path, new Stroke((float)Math.Max(0.25, outline.Width)), outline.Color.Resolve(theme, Black));
                    }

                    break;
                }
        }

        if (frame)
        {
            observer?.EndDecoration();
        }

        DrawChildren(box, canvas, observer);
        if (turned)
        {
            canvas.Restore();
        }
    }

    /// <summary>
    /// Draws a drawing Egap draws itself into <paramref name="rect"/>: a chart (one without a picture of its own, or one
    /// the chart renderer draws), a DrawingML shape group, SmartArt, or a DrawingML shape; false, drawing nothing, for
    /// anything else. Formats that hold no such drawing write what this draws as a picture.
    /// </summary>
    internal static bool DrawDrawing(Inline node, Canvas canvas, RectF rect)
    {
        static ShapePaintContext Context(Node owner, Action<Canvas, ImageData, RectF> drawImage) => DocxDrawings.Context(owner, drawImage) with { Page = pageToDevice };

        switch (node)
        {
            case Island { Kind: IslandKind.Chart, Chart: { } chart } island when island.Fallback is null || ChartRenderer.Draws(chart):
                DrawChart(canvas, island, chart, rect);
                return true;
            case Island { Kind: IslandKind.ShapeGroup } island when DocxDrawings.GroupMarkup(island) is { } group:
                GroupPainter.Draw(canvas, rect, group, Context(island, (c, image, r) => DrawImage(c, island.Document, image, r)));
                return true;
            case Island { Kind: IslandKind.SmartArt } island when DocxDrawings.DiagramTree(island) is { } tree:
                GroupPainter.Draw(
                    canvas,
                    rect,
                    tree,
                    Context(island, (c, image, r) => DrawImage(c, island.Document, image, r)),
                    space: (0, 0, island.Width * DrawingNs.EmuPerPoint, island.Height * DrawingNs.EmuPerPoint));
                return true;
            case Island island when DocxDrawings.DrawsAsList(island):
                SmartArtList.Draw(canvas, rect, island.Text, Context(island, (_, _, _) => { }));
                return true;
            case Shape shape when DocxDrawings.ShapeMarkup(shape) is { } wsp:
                ShapePainter.Draw(canvas, rect, wsp.Element(Docx.Ns.Wps + "spPr"), wsp.Element(Docx.Ns.Wps + "style"), Context(shape, (c, image, r) => DrawImage(c, shape.Document, image, r)));
                return true;
            default:
                return false;
        }
    }

    /// <summary>A rounded shape's corner radius: its own, or a sixth of its shorter side, as Word's rounded rectangle draws it.</summary>
    private static float Corner(Shape shape, RectF rect)
    {
        return shape.CornerRadius > 0 ? (float)shape.CornerRadius : Math.Min(rect.Width, rect.Height) / 6;
    }

    /// <summary>
    /// A flex or grid container, an item or a boxed group: its shadow, background, children and borders, the corners rounded;
    /// a part that continues from or on another page is drawn open on that side, square there.
    /// </summary>
    private static void DrawStyledBox(LayoutBox box, BoxStyle? style, Theme theme, bool continued, bool continues, Canvas canvas, LayoutDrawObserver? observer)
    {
        if (style is null || !style.Draws)
        {
            DrawChildren(box, canvas, observer);
            return;
        }

        RectF rect = Rect(box.Bounds);
        BoxCorners r = style.CornerRadius;
        CornerRadii corners = r.IsSquare ? CornerRadii.Zero : new CornerRadii(
            continued ? 0 : (float)r.TopLeft, continued ? 0 : (float)r.TopRight, continues ? 0 : (float)r.BottomRight, continues ? 0 : (float)r.BottomLeft);
        observer?.BeginDecoration();
        if (style.Shadow is { } shadow)
        {
            DrawShadow(canvas, rect, corners, shadow, theme, oval: false);
        }

        if (style.Background is { } background && background.Kind != DocumentColorKind.Auto)
        {
            Rgba8 fill = background.Resolve(theme, default);
            if (r.IsSquare)
            {
                canvas.FillRect(rect, fill);
            }
            else
            {
                canvas.FillRoundRect(new RoundRect(rect, corners), fill);
            }
        }

        observer?.EndDecoration();
        DrawChildren(box, canvas, observer);
        observer?.BeginDecoration();
        Border? top = continued ? null : style.BorderTop;
        Border? bottom = continues ? null : style.BorderBottom;
        if (!r.IsSquare && Uniform(style) is { } border && top is not null && bottom is not null)
        {
            // One border all round with rounded corners: one stroke along the rounded outline, inside the box's edge.
            float half = (float)border.Width / 2;
            RectF inner = RectF.FromEdges(rect.Left + half, rect.Top + half, rect.Right - half, rect.Bottom - half);
            CornerRadii radii = new(Math.Max(0, (float)r.TopLeft - half), Math.Max(0, (float)r.TopRight - half), Math.Max(0, (float)r.BottomRight - half), Math.Max(0, (float)r.BottomLeft - half));
            canvas.StrokeRoundRect(new RoundRect(inner, radii), BorderStroke(border), border.Color.Kind == DocumentColorKind.Auto ? Black : border.Color.Resolve(theme, Black));
        }
        else
        {
            // CSS draws a border inside the box's edge: each line is centred half its width in.
            LayoutRect b = box.Bounds;
            double left = Half(style.BorderLeft), right = Half(style.BorderRight), above = Half(top), below = Half(bottom);
            DrawBorders(canvas, new LayoutRect(b.X + left, b.Y + above, b.Width - left - right, b.Height - above - below), top, style.BorderLeft, bottom, style.BorderRight, theme);
        }

        observer?.EndDecoration();

        static double Half(Border? side) => side is { IsVisible: true } ? side.Width / 2 : 0;
    }

    /// <summary>The border every side has, when all four are the same and visible; null otherwise.</summary>
    private static Border? Uniform(BoxStyle style)
    {
        return style.BorderTop is { IsVisible: true } top && Equals(top, style.BorderRight) && Equals(top, style.BorderBottom) && Equals(top, style.BorderLeft) ? top : null;
    }

    private static Stroke BorderStroke(Border border)
    {
        float width = (float)border.Width;
        Stroke stroke = new(width);
        return border.Style is EgamiBorderStyle.Dotted or EgamiBorderStyle.Dashed or EgamiBorderStyle.DashSmallGap or EgamiBorderStyle.DotDash or EgamiBorderStyle.DotDotDash
            ? stroke with { Dash = new DashPattern(border.Style == EgamiBorderStyle.Dotted ? [width, width * 2] : [width * 4, width * 2], 0) }
            : stroke;
    }

    /// <summary>
    /// A box's shadow (CSS box-shadow): its shape moved, grown by the spread and blurred, the blur's standard deviation half its
    /// radius as CSS defines it, scaled to the canvas's device pixels.
    /// </summary>
    private static void DrawShadow(Canvas canvas, RectF rect, CornerRadii corners, BoxShadow shadow, Theme theme, bool oval)
    {
        float spread = (float)shadow.Spread;
        RectF moved = RectF.FromEdges(rect.Left + (float)shadow.OffsetX - spread, rect.Top + (float)shadow.OffsetY - spread, rect.Right + (float)shadow.OffsetX + spread, rect.Bottom + (float)shadow.OffsetY + spread);
        if (shadow.Opacity <= 0 || moved.Width <= 0 || moved.Height <= 0)
        {
            return;
        }

        Rgba8 color = shadow.Color.Kind == DocumentColorKind.Auto ? Black : shadow.Color.Resolve(theme, Black);
        Matrix3x2 matrix = canvas.Matrix;
        float scale = MathF.Sqrt(MathF.Abs((matrix.M11 * matrix.M22) - (matrix.M12 * matrix.M21)));
        float sigma = Math.Min(MaskBlur.MaxSigma, (float)shadow.Blur / 2 * (scale > 0 ? scale : 1));
        SolidPaint paint = new(color) { Opacity = (float)Math.Clamp(shadow.Opacity, 0, 1), Blur = sigma > 0 ? new MaskBlur(sigma, BlurStyle.Normal) : null };
        if (oval)
        {
            canvas.FillOval(moved, paint);
        }
        else
        {
            canvas.FillRoundRect(new RoundRect(moved, Grow(corners, spread)), paint);
        }
    }

    /// <summary>Each rounded corner grown by <paramref name="by"/>, as CSS grows a shadow's corners with its spread; square ones stay square.</summary>
    private static CornerRadii Grow(CornerRadii corners, float by)
    {
        return new CornerRadii(G(corners.TopLeft), G(corners.TopRight), G(corners.BottomRight), G(corners.BottomLeft));

        float G(Vector2 radius) => radius.X <= 0 ? 0 : Math.Max(0, radius.X + by);
    }

    /// <summary>Draws an image the file stores, decoding it with Egami's codecs; one Egami cannot decode is left out.</summary>
    /// <summary>The font chain of a document's last layout, for what draws later than it lays out.</summary>
    internal static void RememberFonts(Document document, FontProvider fonts) => Fonts.AddOrUpdate(document, fonts);

    /// <summary>The fonts the document was laid out with, if it was.</summary>
    internal static FontProvider? FontsOf(Document document) => Fonts.TryGetValue(document, out FontProvider? fonts) ? fonts : null;

    private static void DrawChart(Canvas canvas, Island island, Chart chart, RectF rect)
    {
        Fonts.TryGetValue(island.Document, out FontProvider? fonts);
        chart.Draw(canvas, rect, new ChartDrawOptions { Theme = island.Document.Theme, Provider = fonts, Host = ChartHost.Word });
    }

    /// <summary>
    /// Draws an image into its box. A crop (fractions cut off each side, as <c>a:srcRect</c> gives them; negative leaves that
    /// much of the box empty) makes the shown part fill the box. A raster image is drawn by its kept part
    /// (<see cref="Cropped"/>): a PDF canvas places the whole image and clips it, or, when the document is optimized as drawn,
    /// cuts the part out of the samples it writes. A vector picture is drawn whole, larger by what is cut off, and clipped.
    /// </summary>
    private static void DrawImage(Canvas canvas, Document document, ImageData image, RectF rect, (double Left, double Top, double Right, double Bottom) crop = default)
    {
        Cancellation.ThrowIfCancellationRequested();
        try
        {
            // EMF, WMF and SVG stay vector, drawn by their own drawer onto whatever canvas this is.
            if (PictureDrawers.For(image.ContentType) is { } drawer)
            {
                DrawVector(canvas, drawer, image, rect, crop);
                return;
            }

            EncodedImage encoded = Images.GetOrCreateValue(document).GetOrAdd(image, i => EncodedImage.Load(i.Bytes, Imaging.Context));
            if (crop == default)
            {
                canvas.DrawImage(encoded, rect);
                MapViewports.Add(canvas, encoded, new RectF(0, 0, encoded.Width, encoded.Height), rect);
            }
            else if (Cropped(encoded, rect, crop) is (RectF source, RectF shown))
            {
                canvas.DrawImage(encoded, source, shown);
                MapViewports.Add(canvas, encoded, source, shown);
            }
        }
        catch (Exception e) when (PictureDrawers.IsDrawFailure(e))
        {
            // A format Egami has no decoder for (or a damaged image): the box stays empty.
        }
    }

    /// <summary>A vector picture in its box: with a crop, drawn whole and larger by what is cut off, clipped to the box.</summary>
    private static void DrawVector(Canvas canvas, IPictureDrawer drawer, ImageData image, RectF rect, (double Left, double Top, double Right, double Bottom) crop)
    {
        if (crop == default)
        {
            drawer.Draw(image.Bytes, image.ContentType, canvas, rect);
            return;
        }

        (double l, double t, double r, double b) = crop;
        double shownWidth = 1 - l - r, shownHeight = 1 - t - b;
        if (!(shownWidth > 1e-6 && shownHeight > 1e-6) || !double.IsFinite(shownWidth + shownHeight))
        {
            return;
        }

        double width = rect.Width / shownWidth, height = rect.Height / shownHeight;
        RectF whole = new((float)(rect.X - (l * width)), (float)(rect.Y - (t * height)), (float)width, (float)height);
        int saved = canvas.Save();
        try
        {
            canvas.ClipRect(rect);
            drawer.Draw(image.Bytes, image.ContentType, canvas, whole);
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }
    }

    /// <summary>
    /// The part of an image a crop keeps and where it goes in the box: a positive crop cuts that fraction of the image off a
    /// side, a negative one leaves that much of the box empty. Null when nothing is left to show.
    /// </summary>
    internal static (RectF Source, RectF Destination)? Cropped(EncodedImage image, RectF box, (double Left, double Top, double Right, double Bottom) crop)
    {
        double spanX = 1 - crop.Left - crop.Right, spanY = 1 - crop.Top - crop.Bottom;
        if (spanX <= 0 || spanY <= 0)
        {
            return null;
        }

        double u0 = Math.Max(0, crop.Left), u1 = Math.Min(1, 1 - crop.Right), v0 = Math.Max(0, crop.Top), v1 = Math.Min(1, 1 - crop.Bottom);
        if (u1 <= u0 || v1 <= v0)
        {
            return null;
        }

        RectF source = RectF.FromEdges((float)(u0 * image.Width), (float)(v0 * image.Height), (float)(u1 * image.Width), (float)(v1 * image.Height));
        RectF destination = RectF.FromEdges(
            (float)(box.Left + ((u0 - crop.Left) / spanX * box.Width)),
            (float)(box.Top + ((v0 - crop.Top) / spanY * box.Height)),
            (float)(box.Left + ((u1 - crop.Left) / spanX * box.Width)),
            (float)(box.Top + ((v1 - crop.Top) / spanY * box.Height)));
        return (source, destination);
    }

    private static void DrawBorders(Canvas canvas, LayoutRect bounds, Border? top, Border? left, Border? bottom, Border? right, Theme? theme = null)
    {
        DrawEdge(canvas, top, theme, bounds.X, bounds.Y, bounds.Right, bounds.Y);
        DrawEdge(canvas, bottom, theme, bounds.X, bounds.Bottom, bounds.Right, bounds.Bottom);
        DrawEdge(canvas, left, theme, bounds.X, bounds.Y, bounds.X, bounds.Bottom);
        DrawEdge(canvas, right, theme, bounds.Right, bounds.Y, bounds.Right, bounds.Bottom);
    }

    private static void DrawEdge(Canvas canvas, Border? border, Theme? theme, double x1, double y1, double x2, double y2)
    {
        if (border is null || border.Style == EgamiBorderStyle.None || border.Width <= 0)
        {
            return;
        }

        BorderPen pen = BorderPen.For(border, theme);
        canvas.StrokePath(BorderPen.Line((float)x1, (float)y1, (float)x2, (float)y2), pen.Stroke, pen.Paint);
        if (border.Style == EgamiBorderStyle.Double)
        {
            // A double border: two lines of the width with a gap of the width between.
            bool horizontal = Math.Abs(y1 - y2) < 0.001;
            float d = pen.Stroke.Width * 2;
            canvas.StrokePath(BorderPen.Line((float)x1 + (horizontal ? 0 : d), (float)y1 + (horizontal ? d : 0), (float)x2 + (horizontal ? 0 : d), (float)y2 + (horizontal ? d : 0)), pen.Stroke, pen.Paint);
        }
    }

    /// <summary>
    /// The stroke and paint of a border. The cells of a table share their borders, so the pen of the last border drawn is kept
    /// and an edge that repeats it draws with the same stroke and paint instead of making new ones.
    /// </summary>
    private sealed class BorderPen
    {
        [ThreadStatic]
        private static BorderPen? last;

        private readonly Border border;
        private readonly Theme? theme;

        private BorderPen(Border border, Theme? theme)
        {
            this.border = border;
            this.theme = theme;
            float width = (float)border.Width;
            Stroke stroke = new(width);
            if (border.Style is EgamiBorderStyle.Dotted or EgamiBorderStyle.Dashed or EgamiBorderStyle.DashSmallGap or EgamiBorderStyle.DotDash or EgamiBorderStyle.DotDotDash)
            {
                stroke = stroke with { Dash = new DashPattern(border.Style == EgamiBorderStyle.Dotted ? [width, width * 2] : [width * 4, width * 2], 0) };
            }

            Stroke = stroke;
            Paint = new SolidPaint(border.Color.Kind == DocumentColorKind.Auto ? Black : border.Color.Resolve(theme, Black));
        }

        public Stroke Stroke { get; }

        public Paint Paint { get; }

        /// <summary>The straight line between two points as a path: the lines of a table's borders repeat from page to page, so they are made once.</summary>
        public static Egami.Drawing.Path Line(float x1, float y1, float x2, float y2)
        {
            Dictionary<(float, float, float, float), Egami.Drawing.Path> lines = Lines ??= [];
            (float, float, float, float) key = (x1, y1, x2, y2);
            if (!lines.TryGetValue(key, out Egami.Drawing.Path? path))
            {
                if (lines.Count >= 4096)
                {
                    lines.Clear();
                }

                path = new PathBuilder().MoveTo(new Vector2(x1, y1)).LineTo(new Vector2(x2, y2)).ToPath();
                lines[key] = path;
            }

            return path;
        }

        [ThreadStatic]
        private static Dictionary<(float, float, float, float), Egami.Drawing.Path>? Lines;

        public static BorderPen For(Border border, Theme? theme)
        {
            BorderPen? pen = last;
            if (pen is null || !ReferenceEquals(pen.border, border) || !ReferenceEquals(pen.theme, theme))
            {
                last = pen = new BorderPen(border, theme);
            }

            return pen;
        }
    }

    private static RectF Rect(LayoutRect rect)
    {
        return RectF.FromEdges((float)rect.X, (float)rect.Y, (float)rect.Right, (float)rect.Bottom);
    }
}
