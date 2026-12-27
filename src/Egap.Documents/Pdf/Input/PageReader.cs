using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// Reads one page for layout analysis (Build Plan task 2) in a single walk of its content: glyphs as Phase 3's text extraction
/// reads them (Unicode from the font, ligatures and Arabic presentation forms as their letters, <c>/ActualText</c> spans as
/// one glyph) built into words and lines by the same rules, plus painted paths, images and shadings, each with its marked
/// content, then the page's visible annotations and the outline entries that point to it. Everything is turned into the
/// displayed page's space (<see cref="PageBox"/>). Glyphs whose box lies wholly outside the crop box are left out.
/// </summary>
internal sealed class PageReader : PdfContentWalker
{
    /// <summary>The ascent and descent of a font that gives none, in thousandths of the em (as Phase 3 assumes).</summary>
    private const double DefaultAscent = 800;
    private const double DefaultDescent = -200;

    // The widest page PDF 1.6 lays out, in points; a glyph is taken to be no larger.
    private const double MaxGlyphSize = 14400;

    private readonly PdfMatrix toDisplayed;
    private readonly PageBox bounds;
    private readonly Dictionary<PdfDictionary, PdfFont> fonts = new(ReferenceEqualityComparer.Instance);
    private readonly List<PageGlyph> glyphs = [];
    private readonly List<PagePath> paths = [];
    private readonly List<PageImage> images = [];
    private readonly List<PageShading> shadings = [];
    /// <summary>
    /// What holds inside each open marked content, worked out as it opens so that no glyph walks the whole stack: the
    /// innermost MCID, the artifact kind, and whether it is the one that opened the <c>/ActualText</c> span.
    /// </summary>
    private readonly Stack<(int Mcid, string? Artifact, bool Span)> open = new();
    private readonly Stack<(PdfMatrix Matrix, PdfStream Form)> forms = new();
    private readonly List<FormMark> formMarks = [];
    private readonly Dictionary<IReadOnlyList<PdfClipPath>, IReadOnlyList<PageClip>> clips = new(ReferenceEqualityComparer.Instance);
    private readonly ClipMap clipMap;

    /// <summary>The bounds of each list of clips met, by its last path: a list is the one before it and one path more.</summary>
    private readonly Dictionary<PdfClipPath, (PageBox Box, bool Shaped)> clipped = new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, int>? operations;
    private int painted;
    private int operation = -1;
    private int unmapped;

    /// <summary>The glyphs of the open <c>/ActualText</c> span, and its text; null outside one.</summary>
    private List<PageGlyph>? span;
    private string spanText = "";

    private PageReader(PdfMatrix toDisplayed, PageBox bounds)
    {
        this.toDisplayed = toDisplayed;
        this.bounds = bounds;
        clipMap = new ClipMap(toDisplayed);
    }

    /// <summary>Reads page <paramref name="index"/> of <paramref name="document"/>; <paramref name="outline"/> from <see cref="ReadOutline"/>.</summary>
    public static PageContent Read(PdfDocument document, int index, IReadOnlyList<OutlineEntry>? outline = null, bool operations = false)
    {
        PdfPage page = document.Pages[index];
        (PdfMatrix toDisplayed, double width, double height, int turns) = Displayed(page);
        PageReader reader = new(toDisplayed, new PageBox(0, 0, width, height));
        reader.operations = operations ? new(ReferenceEqualityComparer.Instance) : null;
        reader.Walk(page);
        List<PdfWarning> warnings = [.. reader.Warnings];
        if (reader.unmapped > 0)
        {
            warnings.Add(new PdfWarning(PdfWarningCode.TextWithoutUnicode,
                $"{reader.unmapped} glyphs have no Unicode text: their fonts have no ToUnicode map or glyph names that say; they were given private-use characters."));
        }

        return new PageContent
        {
            Index = index,
            Width = width,
            Height = height,
            QuarterTurns = turns,
            ToDisplayed = toDisplayed,
            Glyphs = reader.glyphs,
            Lines = Lines(reader.glyphs),
            Paths = reader.paths,
            Images = reader.images,
            Shadings = reader.shadings,
            Annotations = Annotations(document, page, toDisplayed),
            Outline = [.. (outline ?? []).Where(e => e.Page == index)],
            Warnings = warnings,
            FormMarks = reader.formMarks,
            Operations = reader.operations ?? (IReadOnlyDictionary<object, int>)new Dictionary<object, int>(),
        };
    }

    protected override void OnOperation(PdfOperation operation)
    {
        // The page's own operations are counted; those of the forms and patterns it draws belong to the operation drawing them.
        if (Depth == 0)
        {
            this.operation++;
        }
    }

    /// <summary>
    /// The matrix from a page's user space to its displayed space (points, y down from the top left of the crop box as a viewer
    /// shows it), with the displayed width and height and the page's rotation in quarter turns.
    /// </summary>
    public static (PdfMatrix ToDisplayed, double Width, double Height, int QuarterTurns) Displayed(PdfPage page)
    {
        PdfRectangle crop = page.CropBox.Normalize();
        double l = crop.Left, b = crop.Bottom, r = crop.Right, t = crop.Top;
        int turns = ((page.Rotate % 360) + 360) % 360 / 90;
        return turns switch
        {
            1 => (new PdfMatrix(0, 1, 1, 0, -b, -l), crop.Height, crop.Width, 1),
            2 => (new PdfMatrix(-1, 0, 0, 1, r, -b), crop.Width, crop.Height, 2),
            3 => (new PdfMatrix(0, -1, -1, 0, t, r), crop.Height, crop.Width, 3),
            _ => (new PdfMatrix(1, 0, 0, -1, -l, t), crop.Width, crop.Height, 0),
        };
    }

    /// <summary>The document's outline, depth first, each entry with its depth and its destination page and displayed top.</summary>
    public static List<OutlineEntry> ReadOutline(PdfDocument document)
    {
        List<OutlineEntry> entries = [];
        Visit(document.Outline.Children, 0);
        return entries;

        void Visit(IReadOnlyList<PdfOutlineItem> items, int level)
        {
            foreach (PdfOutlineItem item in items)
            {
                PdfDestination? destination = item.Destination ?? (item.Action as PdfGoToAction)?.ResolveDestination(document);
                (int? page, double? top) = Target(document, destination);
                entries.Add(new(item.Title, level, page, top));
                if (level < 64)
                {
                    Visit(item.Children, level + 1);
                }
            }
        }
    }

    protected override void OnGlyph(PdfGlyph glyph)
    {
        PdfFont? font = State.Font is PdfDictionary dictionary ? Font(dictionary) : null;
        string? text = font?.ToUnicode(glyph.Code);
        if (text is null)
        {
            unmapped++;
            text = ((char)(0xE000 + (glyph.Code % 0x1900))).ToString();
        }
        else
        {
            text = Compatible(text);
        }

        // The glyph's advance by the font's ascent and descent, in text space units of one em, mapped to the displayed page.
        PdfMatrix m = glyph.Matrix * toDisplayed;
        double ascent = font is { Ascent: not 0 } f1 ? f1.Ascent : DefaultAscent;
        double descent = font is { Descent: not 0 } f2 ? f2.Descent : DefaultDescent;
        double advance = glyph.Width / 1000;
        PdfPoint origin, end;
        PageBox box;
        double dx, dy;
        if (font is { IsVertical: true } && font.GetVerticalMetrics(glyph.Code) is { } vertical)
        {
            // A vertical glyph runs down from its vertical origin, half its width either side (9.7.4.3).
            double x = vertical.OriginX / 1000, top = vertical.OriginY / 1000, bottom = top + (vertical.Advance / 1000), half = advance / 2;
            origin = m.Transform(new PdfPoint(x, top));
            end = m.Transform(new PdfPoint(x, bottom));
            box = PageBox.Around(m.Transform(new PdfPoint(x - half, bottom)), m.Transform(new PdfPoint(x + half, bottom)),
                m.Transform(new PdfPoint(x - half, top)), m.Transform(new PdfPoint(x + half, top)));
            (dx, dy) = Unit(-m.C, -m.D);
        }
        else
        {
            origin = m.Transform(new PdfPoint(0, 0));
            end = m.Transform(new PdfPoint(advance, 0));
            double low = Math.Min(descent, 0) / 1000, high = Math.Max(ascent, 0) / 1000, right = Math.Max(advance, 0);
            box = PageBox.Around(m.Transform(new PdfPoint(0, low)), m.Transform(new PdfPoint(right, low)),
                m.Transform(new PdfPoint(0, high)), m.Transform(new PdfPoint(right, high)));
            (dx, dy) = Unit(m.A, m.B);
        }

        // A matrix large enough overflows the determinant; no page is wider than this.
        double size = Math.Sqrt(Math.Abs((m.A * m.D) - (m.B * m.C)));
        size = size <= MaxGlyphSize ? size : MaxGlyphSize;
        double space = font is not null && !font.IsComposite && font.GetWidth(32) is > 0 and var w ? w : 250;
        (int mcid, string? artifact) = Marked();
        PageGlyph item = new(text, box, origin, end, dx, dy, font, size, State.FillColor, State.TextRenderMode, mcid, artifact, space / 1000 * size);
        // Stroked text (render modes 1 and 5) takes the stroke's alpha.
        double alpha = State.TextRenderMode is 1 or 5 ? State.StrokeAlpha : State.FillAlpha;
        if (operations is not null && alpha < 0.999)
        {
            item = new SeeThroughPageGlyph(item, alpha);
        }

        operations?.Add(item, operation);
        // A glyph inside an /ActualText span belongs to it, however deep other marked content nests within the span.
        if (span is not null)
        {
            span.Add(item);
        }
        else if (Visible(box))
        {
            glyphs.Add(item);
        }
    }

    protected override bool OnBeginType3Glyph(PdfGlyph glyph, PdfStream procedure)
    {
        // A Type 3 glyph's procedure draws the glyph; its paths are not figures and its text operators are not the page's text.
        return false;
    }

    protected override void OnBeginMarkedContent(PdfMarkedContent markedContent)
    {
        (int mcid, string? artifact) = Marked();
        if (markedContent.Mcid is int id)
        {
            // An MCID in a form is the form's own (14.7.5.4): it is kept apart, with the one around the form.
            if (forms.Count > 0)
            {
                formMarks.Add(new FormMark(forms.Peek().Form.Dictionary, id, mcid));
                mcid = -1 - formMarks.Count;
            }
            else
            {
                mcid = id;
            }
        }
        if (markedContent.Tag.Value == "Artifact")
        {
            artifact = markedContent.Properties?.GetName("Subtype")?.Value ?? markedContent.Properties?.GetName("Type")?.Value ?? artifact ?? "";
        }

        // A span with ActualText inside another counts as part of the outer one.
        bool starts = span is null && markedContent.ActualText is not null;
        if (starts)
        {
            span = [];
            spanText = markedContent.ActualText!;
        }

        open.Push((mcid, artifact, starts));
    }

    protected override void OnEndMarkedContent(PdfMarkedContent markedContent)
    {
        if (!open.TryPop(out (int Mcid, string? Artifact, bool Span) ended) || !ended.Span || span is not List<PageGlyph> replaced)
        {
            return;
        }

        span = null;
        if (replaced.Count == 0)
        {
            return;
        }

        // The span becomes one glyph with its actual text, over the boxes of the glyphs it replaces.
        PageBox box = PageBox.Around(replaced.Select(g => g.Box));
        if (Visible(box))
        {
            PageGlyph whole = replaced[0] with { Text = spanText, Box = box, End = replaced[^1].End };
            operations?.TryAdd(whole, operations.GetValueOrDefault(replaced[0], operation));
            glyphs.Add(whole);
        }
    }

    protected override void OnPaintPath(PdfPath path, PdfPathPaint paint)
    {
        bool stroked = (paint & PdfPathPaint.Stroke) != 0, filled = (paint & (PdfPathPaint.Fill | PdfPathPaint.EvenOddFill)) != 0;
        if (!stroked && !filled || path.IsEmpty)
        {
            return;
        }

        PdfMatrix m = State.Matrix * toDisplayed;
        List<PdfPathSegment> segments = new(path.Segments.Count);
        PageBox box = PageBox.Empty;
        foreach (PdfPathSegment segment in path.Segments)
        {
            PdfPathSegment mapped = segment with
            {
                Point = m.Transform(segment.Point),
                Control1 = m.Transform(segment.Control1),
                Control2 = m.Transform(segment.Control2),
            };
            segments.Add(mapped);
            if (segment.Verb != PdfPathVerb.Close)
            {
                box = box.Union(PageBox.Around(mapped.Point));
            }

            if (segment.Verb == PdfPathVerb.CurveTo)
            {
                box = box.Union(PageBox.Around(mapped.Control1, mapped.Control2));
            }
        }

        double scale = Math.Sqrt(Math.Abs((m.A * m.D) - (m.B * m.C)));
        (int mcid, string? artifact) = Marked();
        PagePath item = new(segments, box, stroked, filled, State.LineWidth * scale, State.StrokeColor, State.FillColor, mcid, artifact)
        {
            Dash = stroked && State.DashArray.Count > 0 ? Scaled(State.DashArray, scale) : [],
            Paint = operations is null ? null : Paint(scale, (paint & PdfPathPaint.EvenOddFill) != 0, filled, stroked),
        };
        operations?.Add(item, operation);
        paths.Add(item);
    }

    private static double[] Scaled(IReadOnlyList<double> lengths, double scale)
    {
        double[] scaled = new double[lengths.Count];
        for (int i = 0; i < scaled.Length; i++)
        {
            scaled[i] = lengths[i] * scale;
        }

        return scaled;
    }

    protected override void OnImage(PdfStream? image, PdfInlineImage? inlineImage, PdfName? name)
    {
        PdfMatrix m = State.Matrix * toDisplayed;

        // Image space has (0, 0) at the stored image's bottom left and (0, 1) at its top left.
        PdfPoint[] corners = [m.Transform(new PdfPoint(0, 1)), m.Transform(new PdfPoint(1, 1)), m.Transform(new PdfPoint(1, 0)), m.Transform(new PdfPoint(0, 0))];
        (int mcid, string? artifact) = Marked();
        PageBox box = PageBox.Around(corners), shown = box;
        (PageBox clip, bool shaped) = Clipping();
        if (State.Clips.Count > 0)
        {
            // A clip that leaves the image whole, give or take a point, leaves its bounds as they are.
            PageBox onPage = box.Intersect(bounds), left = box.Intersect(clip);
            if (left.IsEmpty || left.Left > onPage.Left + 1 || left.Top > onPage.Top + 1 || left.Right < onPage.Right - 1 || left.Bottom < onPage.Bottom - 1)
            {
                shown = left;
            }
        }

        PageImage item = new(corners, box, image, inlineImage, name?.Value, m, mcid, artifact)
        {
            Shown = shown,
            Changed = shown != box || shaped || State.FillAlpha < 0.999 || State.SoftMask is not null || State.BlendMode.Value is not ("Normal" or "Compatible"),
            PathsBefore = paths.Count,
            ShadingsBefore = shadings.Count,
            Paint = operations is null ? null : Paint(1, false, true, false),
        };
        operations?.Add(item, operation);
        images.Add(item);
    }

    protected override void OnShading(PdfObject? shading, PdfName name)
    {
        PageBox clip = Clipping().Box;

        (int mcid, string? artifact) = Marked();
        PageShading item = new(clip, mcid, artifact);
        if (operations is not null)
        {
            item = item with { Shading = shading, Matrix = State.Matrix * toDisplayed, Paint = Paint(1, false, true, false) };
            operations.Add(item, operation);
        }

        shadings.Add(item);
    }

    /// <summary>
    /// The part of the page the clipping paths in force leave, by their bounds, and whether one of them is no rectangle.
    /// </summary>
    private (PageBox Box, bool Shaped) Clipping()
    {
        IReadOnlyList<PdfClipPath> list = State.Clips;
        (PageBox Box, bool Shaped) all = (bounds, false);
        int known = list.Count - 1;
        while (known >= 0 && !clipped.TryGetValue(list[known], out all))
        {
            known--;
        }

        if (known < 0)
        {
            all = (bounds, false);
        }

        for (int i = known + 1; i < list.Count; i++)
        {
            PdfClipPath c = list[i];
            if (c.Path.GetBounds(c.Matrix * toDisplayed) is PdfRectangle r)
            {
                all.Box = all.Box.Intersect(new PageBox(r.Left, r.Bottom, r.Right, r.Top));
            }

            all.Shaped = all.Shaped || !IsRectangle(c);
            clipped[c] = all;
        }

        return all;
    }

    /// <summary>Whether a clipping path is a rectangle level with the displayed page.</summary>
    private bool IsRectangle(PdfClipPath clip)
    {
        IReadOnlyList<PdfPathSegment> segments = clip.Path.Segments;
        if (segments.Count is < 4 or > 6)
        {
            return false;
        }

        PdfMatrix m = clip.Matrix * toDisplayed;
        List<PdfPoint> corners = [];
        foreach (PdfPathSegment segment in segments)
        {
            // One outline of straight sides: a curve or a second subpath makes another shape.
            if (segment.Verb == PdfPathVerb.CurveTo || (segment.Verb == PdfPathVerb.MoveTo && corners.Count > 0))
            {
                return false;
            }

            if (segment.Verb != PdfPathVerb.Close)
            {
                corners.Add(m.Transform(segment.Point));
            }
        }

        static bool Meet(PdfPoint a, PdfPoint b) => Math.Abs(a.X - b.X) <= 0.01 && Math.Abs(a.Y - b.Y) <= 0.01;
        if (corners.Count == 5 && Meet(corners[0], corners[4]))
        {
            corners.RemoveAt(4);
        }

        if (corners.Count != 4)
        {
            return false;
        }

        // Each side, the closing one too, runs level or upright.
        for (int i = 0; i < 4; i++)
        {
            PdfPoint from = corners[i], to = corners[(i + 1) % 4];
            if (Math.Abs(to.X - from.X) > 0.01 && Math.Abs(to.Y - from.Y) > 0.01)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Clipping paths in the displayed page's space, each mapped once.</summary>
    private sealed class ClipMap(PdfMatrix toDisplayed)
    {
        private readonly Dictionary<PdfClipPath, PageClip> mapped = new(ReferenceEqualityComparer.Instance);

        public PageClip Map(PdfClipPath clip)
        {
            if (mapped.TryGetValue(clip, out PageClip? known))
            {
                return known;
            }

            PdfMatrix m = clip.Matrix * toDisplayed;
            List<PdfPathSegment> segments = new(clip.Path.Segments.Count);
            PageBox box = PageBox.Empty;
            foreach (PdfPathSegment segment in clip.Path.Segments)
            {
                PdfPathSegment s = segment with { Point = m.Transform(segment.Point), Control1 = m.Transform(segment.Control1), Control2 = m.Transform(segment.Control2) };
                segments.Add(s);
                if (segment.Verb != PdfPathVerb.Close)
                {
                    box = box.Union(PageBox.Around(s.Point));
                }

                if (segment.Verb == PdfPathVerb.CurveTo)
                {
                    box = box.Union(PageBox.Around(s.Control1, s.Control2));
                }
            }

            return mapped[clip] = new PageClip(segments, box, clip.EvenOdd);
        }
    }

    private sealed class ClipList(IReadOnlyList<PdfClipPath> paths, ClipMap map) : IReadOnlyList<PageClip>
    {
        public int Count => paths.Count;

        public PageClip this[int index] => map.Map(paths[index]);

        public IEnumerator<PageClip> GetEnumerator()
        {
            foreach (PdfClipPath path in paths)
            {
                yield return map.Map(path);
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    protected override bool OnBeginForm(PdfStream form, PdfName name)
    {
        // Patterns a form names take its space, the matrix it is drawn with, as theirs.
        forms.Push((State.Matrix, form));
        return base.OnBeginForm(form, name);
    }

    protected override void OnEndForm(PdfStream form, PdfName name)
    {
        forms.TryPop(out _);
        base.OnEndForm(form, name);
    }

    /// <summary>The graphics state's paint beyond colours, for a path or shading drawn now; <paramref name="scale"/> takes lengths to page points.</summary>
    private PagePaint Paint(double scale, bool evenOdd, bool filled, bool stroked)
    {
        PdfGraphicsState state = State;
        if (!clips.TryGetValue(state.Clips, out IReadOnlyList<PageClip>? mapped))
        {
            // A list over the state's own: each path is mapped once, when it is first asked for, however many lists hold it.
            mapped = new ClipList(state.Clips, clipMap);
            clips[state.Clips] = mapped;
        }

        PdfMatrix space = (forms.Count > 0 ? forms.Peek().Matrix : PdfMatrix.Identity) * toDisplayed;
        PdfObject? fillPattern = filled && state.FillColor.Pattern is PdfName fill ? Pattern(fill) : null;
        PdfObject? strokePattern = stroked && state.StrokeColor.Pattern is PdfName stroke ? Pattern(stroke) : null;
        PdfMatrix patternMatrix = space;
        if ((fillPattern ?? strokePattern) is PdfObject pattern && Dictionary(pattern)?.Get<PdfArray>("Matrix") is { Count: 6 } matrix
            && matrix.GetNumber(0) is double a && matrix.GetNumber(1) is double b && matrix.GetNumber(2) is double c && matrix.GetNumber(3) is double d
            && matrix.GetNumber(4) is double e && matrix.GetNumber(5) is double f)
        {
            patternMatrix = new PdfMatrix(a, b, c, d, e, f) * space;
        }

        bool blended = (state.BlendMode.Value != "Normal" && state.BlendMode.Value != "Compatible") || state.SoftMask is not null;
        return new PagePaint(mapped, state.FillAlpha, state.StrokeAlpha, blended)
        {
            LineCap = state.LineCap,
            LineJoin = state.LineJoin,
            MiterLimit = state.MiterLimit,
            Dash = state.DashArray.Count == 0 ? [] : Scaled(state.DashArray, scale),
            DashPhase = state.DashPhase * scale,
            EvenOdd = evenOdd,
            FillPattern = fillPattern,
            StrokePattern = strokePattern,
            PatternMatrix = patternMatrix,
            Sequence = painted++,
        };

        PdfObject? Pattern(PdfName name) => Resources?.Get<PdfDictionary>("Pattern")?.Get(name)?.Resolve() is PdfObject value and not PdfNull ? value : null;

        static PdfDictionary? Dictionary(PdfObject value) => value switch
        {
            PdfStream stream => stream.Dictionary,
            PdfDictionary dictionary => dictionary,
            _ => null,
        };
    }

    /// <summary>
    /// The innermost MCID around the current content (-1 for none) and, inside an artifact, its <c>/Subtype</c> or <c>/Type</c>
    /// (empty when it gives neither); null outside artifacts.
    /// </summary>
    private (int Mcid, string? Artifact) Marked()
    {
        return open.TryPeek(out (int Mcid, string? Artifact, bool Span) top) ? (top.Mcid, top.Artifact) : (-1, null);
    }

    private bool Visible(PageBox box)
    {
        return box.Overlap(bounds) > 0 || (box.Area == 0 && bounds.Contains(box.CenterX, box.CenterY));
    }

    private PdfFont Font(PdfDictionary dictionary)
    {
        if (!fonts.TryGetValue(dictionary, out PdfFont? font))
        {
            font = PdfFont.FromDictionary(dictionary);
            fonts[dictionary] = font;
        }

        return font;
    }

    /// <summary>
    /// Ligatures and Arabic presentation forms as the letters they join (NFKC on those blocks only), as Phase 3 gives them.
    /// </summary>
    private static string Compatible(string text)
    {
        foreach (char c in text)
        {
            if (c is >= '\uFB00' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF')
            {
                return string.Concat(text.Select(ch => ch is >= '\uFB00' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF'
                    ? ch.ToString().Normalize(System.Text.NormalizationForm.FormKC) : ch.ToString()));
            }
        }

        return text;
    }

    private static (double X, double Y) Unit(double x, double y)
    {
        double length = Math.Sqrt((x * x) + (y * y));
        return length > 0 ? (x / length, y / length) : (1, 0);
    }

    /// <summary>Lines in content order: a new line where the baseline moves, the direction turns or the text runs back (Phase 3 Q10).</summary>
    internal static List<PageLine> Lines(IEnumerable<PageGlyph> glyphs)
    {
        List<PageLine> lines = [];
        List<PageGlyph> line = [];
        foreach (PageGlyph glyph in glyphs)
        {
            if (line.Count > 0 && !Continues(line[^1], glyph))
            {
                AddLine(lines, line);
                line = [];
            }

            line.Add(glyph);
        }

        AddLine(lines, line);
        return lines;
    }

    /// <summary>Whether a glyph carries on the line the previous glyph is on.</summary>
    private static bool Continues(PageGlyph previous, PageGlyph next)
    {
        if ((previous.Dx * next.Dx) + (previous.Dy * next.Dy) < 0.99)
        {
            return false;
        }

        // Offsets from the previous glyph's end, across and along the direction of writing.
        double ox = next.Origin.X - previous.End.X, oy = next.Origin.Y - previous.End.Y;
        double across = Math.Abs((ox * -previous.Dy) + (oy * previous.Dx));
        double along = (ox * previous.Dx) + (oy * previous.Dy);
        double size = Math.Max(Math.Max(previous.Size, next.Size), 0.001);
        return across <= size * 0.5 && along >= -size * 1.5;
    }

    /// <summary>Splits a line's glyphs into words at spaces and gaps wider than the font's space, and adds the line when it has any.</summary>
    private static void AddLine(List<PageLine> lines, List<PageGlyph> line)
    {
        List<PageWord> words = [];
        List<PageGlyph> word = [];
        PageGlyph? previous = null;
        List<PageGlyph> logical = Egap.Pdf.Text.RightToLeftOrder.Logical(line, g => g.Text);

        // A right-to-left line is read against the order it is shown in, so its gaps are found between neighbours as shown.
        bool[]? apart = null;
        Dictionary<PageGlyph, int>? places = null;
        if (!ReferenceEquals(logical, line))
        {
            apart = new bool[line.Count];
            places = new Dictionary<PageGlyph, int>(line.Count, ReferenceEqualityComparer.Instance);
            for (int i = 0; i < line.Count; i++)
            {
                places[line[i]] = i;
                apart[i] = i > 0 && Apart(line[i - 1], line[i]);
            }
        }

        foreach (PageGlyph glyph in logical)
        {
            if (glyph.IsSpace || glyph.Text.Length == 0)
            {
                if (word.Count > 0)
                {
                    words.Add(new PageWord(word));
                    word = [];
                }

                previous = glyph.IsSpace ? null : previous;
                continue;
            }

            if (previous is not null && word.Count > 0 && (apart is null ? Gap(previous, glyph) : AnyBetween(apart, places![previous], places[glyph])))
            {
                words.Add(new PageWord(word));
                word = [];
            }

            word.Add(glyph);
            previous = glyph;
        }

        if (word.Count > 0)
        {
            words.Add(new PageWord(word));
        }

        if (words.Count > 0)
        {
            lines.Add(new PageLine(words));
        }
    }

    /// <summary>Whether a word ends between a glyph and the next one along the direction of writing.</summary>
    private static bool Gap(PageGlyph previous, PageGlyph next)
    {
        double gap = ((next.Origin.X - previous.End.X) * previous.Dx) + ((next.Origin.Y - previous.End.Y) * previous.Dy);
        return gap > PdfTextOptions.Default.WordGap * Math.Max(previous.SpaceWidth, previous.Size * 0.1);
    }

    /// <summary>Whether two neighbours as shown are a word gap apart, whichever of them comes first along the line.</summary>
    private static bool Apart(PageGlyph a, PageGlyph b)
    {
        double forward = ((b.Origin.X - a.End.X) * a.Dx) + ((b.Origin.Y - a.End.Y) * a.Dy);
        double backward = ((a.Origin.X - b.End.X) * a.Dx) + ((a.Origin.Y - b.End.Y) * a.Dy);
        return Math.Max(forward, backward) > PdfTextOptions.Default.WordGap * Math.Max(a.SpaceWidth, a.Size * 0.1);
    }

    private static bool AnyBetween(bool[] apart, int first, int second)
    {
        for (int i = Math.Min(first, second) + 1; i <= Math.Max(first, second); i++)
        {
            if (apart[i])
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The page's visible annotations, popups left out, with link targets resolved.</summary>
    private static List<PageAnnotation> Annotations(PdfDocument document, PdfPage page, PdfMatrix toDisplayed)
    {
        List<PageAnnotation> found = [];
        foreach (PdfAnnotation annotation in page.Annotations)
        {
            if ((annotation.Flags & (PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)) != 0 || annotation.Subtype == "Popup")
            {
                continue;
            }

            PdfRectangle r = annotation.Rectangle.Normalize();
            PageBox box = PageBox.Around(toDisplayed.Transform(new PdfPoint(r.Left, r.Bottom)), toDisplayed.Transform(new PdfPoint(r.Right, r.Top)));
            string? uri = null;
            int? target = null;
            double? top = null;
            if (annotation is PdfLinkAnnotation link)
            {
                uri = (link.Action as PdfUriAction)?.Uri;
                PdfDestination? destination = link.Destination ?? (link.Action as PdfGoToAction)?.ResolveDestination(document);
                (target, top) = Target(document, destination);
            }

            string? author = (annotation as PdfMarkupAnnotation)?.Author;
            List<PageBox> quads = [];
            if (annotation is PdfTextMarkupAnnotation markup && markup.QuadPoints is { Count: >= 4 } points)
            {
                for (int q = 0; q + 3 < points.Count; q += 4)
                {
                    PageBox quad = PageBox.Empty;
                    for (int c = q; c < q + 4; c++)
                    {
                        PdfPoint p = toDisplayed.Transform(points[c]);
                        quad = quad.Union(PageBox.Around(p, p));
                    }

                    quads.Add(quad);
                }
            }

            found.Add(new(annotation, box, annotation.Subtype, annotation.Contents, author, uri, target, top) { Quads = quads });
        }

        return found;
    }

    /// <summary>A destination's page and its top on the displayed page, when it says.</summary>
    private static (int? Page, double? Top) Target(PdfDocument document, PdfDestination? destination)
    {
        if (destination is null)
        {
            return (null, null);
        }

        int index = destination.GetPageIndex(document);
        if (index < 0 || index >= document.Pages.Count)
        {
            return (null, null);
        }

        double? top = null;
        if (destination.Top is double y)
        {
            PdfMatrix m = Displayed(document.Pages[index]).ToDisplayed;
            top = m.Transform(new PdfPoint(destination.Left ?? 0, y)).Y;
        }

        return (index, top);
    }
}
