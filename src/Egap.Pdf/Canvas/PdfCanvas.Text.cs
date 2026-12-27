using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

using Egap.Pdf.Content;

namespace Egap.Pdf;

/// <summary>
/// Text, links and marked content on the PDF canvas (Phase 3 design Q15 and Q16). A glyph run is written as text operators
/// showing glyph ids through an embedded Identity-H subset, so the text stays selectable and searchable: the run's text and
/// clusters give each glyph's Unicode text, and a run whose glyphs cannot say their text one by one (a ligature's parts, a
/// glyph that stands for different text elsewhere) is marked with <c>/ActualText</c>. Synthetic bold strokes the glyphs as
/// well (render mode 2), synthetic italic slants the text matrix, and glyphs with transforms (text on a path) get a text
/// matrix each. Colour glyphs are drawn by Egami's own colour glyph drawing on this canvas; faces whose licence forbids
/// embedding are drawn as outlines with a warning.
/// </summary>
public sealed partial class PdfCanvas
{
    /// <summary>The synthetic oblique of Egami's fonts: tan(14°).</summary>
    private static readonly float SyntheticSkew = MathF.Tan(14 * MathF.PI / 180);

    private int markedContent;

    /// <summary>
    /// The width, in the run's units, of an outline stroked around glyphs in their fill colour: the emboldening a page
    /// description asks for by its own rule (XPS StyleSimulations). Zero for none.
    /// </summary>
    internal float GlyphOutlineWidth { get; set; }

    /// <summary>Whether a run's text is its own, so that its last cluster ends where the text does, rather than a paragraph's.</summary>
    internal bool RunsCarryOwnText { get; set; }

    /// <summary>
    /// Whether text is written to be selected and searched but not seen (render mode 3), as replacements of the invisible
    /// text layer over a scan are.
    /// </summary>
    internal bool InvisibleText { get; set; }

    /// <inheritdoc/>
    protected override void OnDrawGlyphRun(GlyphRun run, Vector2 origin, Paint paint)
    {
        if (recorder is not null)
        {
            recorder.DrawGlyphRun(run, origin, paint);
            return;
        }

        Font font = run.Font;
        Typeface face = font.EffectiveTypeface;
        if (!InvisibleText && font.ColorGlyphs && face.ColorFormats != ColorGlyphFormats.None && HasColorGlyph(run, face))
        {
            // Colour glyphs are drawn by Egami as paths, gradients and images on this canvas; the text they stand for stays.
            DrawGlyphsAsOutlines(run, origin, paint);
            return;
        }

        if (!EmbeddedFont.CanEmbed(face))
        {
            if (options.Strict)
            {
                throw new NotSupportedException($"The licence of {face.FullName} does not allow embedding it.");
            }

            Warn(PdfWarningCode.RasterFallback, $"The licence of {face.FullName} does not allow embedding it; its glyphs were drawn as outlines.");
            DrawGlyphsAsOutlines(run, origin, paint);
            return;
        }

        if (paint.Blur is not null || !PdfBlendModes.ContainsKey(paint.BlendMode))
        {
            UnsupportedGlyphs(run, origin, paint);
            return;
        }

        EmbeddedFont embedded = EmbeddedFont.For(Page.Document, face);
        bool actual = UseGlyphs(run, embedded);
        if (actual)
        {
            CloseGroup();
            content.BeginMarkedContent("Span", new PdfDictionary { ["ActualText"] = PdfString.FromText(OwnText(run)!) });
        }

        WriteRun(run, origin, paint, embedded);
        if (actual)
        {
            CloseGroup();
            content.EndMarkedContent();
        }
    }

    /// <summary>Writes a run's glyphs as text in a <c>q</c> of the call's own, with the paint as fill (and stroke for synthetic bold).</summary>
    private void WriteRun(GlyphRun run, Vector2 origin, Paint paint, EmbeddedFont embedded)
    {
        Font font = run.Font;
        FontSynthesis synthesis = font.AllowSynthesis ? font.Synthesis : FontSynthesis.None;
        bool bold = (synthesis & FontSynthesis.Bold) != 0 || GlyphOutlineWidth > 0;
        float skew = (synthesis & FontSynthesis.Italic) != 0 ? SyntheticSkew : 0;
        GraphicsGroup g = OpenGroup();
        List<ShadingPiece>? shadings = null;
        content.Save();
        if (paint is SolidPaint solid)
        {
            RgbaF32 c = solid.Color;
            if (Ink is { } ink)
            {
                WriteInk(ink, stroke: false);
                if (bold)
                {
                    WriteInk(ink, stroke: true);
                }
            }
            else
            {
                content.Rgb(Math.Clamp(c.R, 0, 1), Math.Clamp(c.G, 0, 1), Math.Clamp(c.B, 0, 1));
                if (bold)
                {
                    content.Rgb(Math.Clamp(c.R, 0, 1), Math.Clamp(c.G, 0, 1), Math.Clamp(c.B, 0, 1), stroke: true);
                }
            }

            SetAlpha(new GraphicsGroup(g.Matrix) { Alpha = g.Alpha, Blend = g.Blend }, Math.Clamp(c.A, 0, 1) * paint.Opacity, paint.BlendMode);
        }
        else
        {
            // Other paints: the glyphs become the clip (render mode 7) and the paint fills it, as Skia's PDF backend does.
            restoreAfterDraw = false;
            content.Restore();
            if (!BeginShaded(paint, null, outline: bold))
            {
                UnsupportedGlyphs(run, origin, paint);
                return;
            }

            restoreAfterDraw = false;
            shadings = pendingShadings;
            pendingShadings = null;
        }

        float outset = GlyphOutlineWidth > 0 ? GlyphOutlineWidth / 2 : bold ? BoldOutset(font.Size) : 0;
        if (bold)
        {
            content.LineWidth(2 * outset).LineJoin(1);
        }

        PdfName name = AddResource("Font", embedded.Reference);
        content.BeginText().Font(name, 1);
        int mode = InvisibleText ? 3 : shadings is not null ? 7 : bold ? 2 : 0;
        if (mode != 0)
        {
            content.TextRenderMode(mode);
        }

        WriteGlyphs(run, origin, embedded, skew);
        content.EndText();
        if (shadings is not null)
        {
            WriteShadings(content, shadings, (reference, image) => AddResource(image ? "XObject" : "Shading", reference));
        }

        content.Restore();
    }

    /// <summary>
    /// Shows the glyphs: a text matrix where a glyph does not follow on from the one before at its advance, in between one
    /// <c>TJ</c> per line with adjustments for kerning and spacing.
    /// </summary>
    private void WriteGlyphs(GlyphRun run, Vector2 origin, EmbeddedFont embedded, float skew)
    {
        float size = run.Font.Size;
        ReadOnlySpan<ushort> glyphs = run.Glyphs;
        ReadOnlySpan<Vector2> positions = run.Positions;
        ReadOnlySpan<GlyphTransform> transforms = run.Transforms;
        List<(byte[] Codes, double Adjustment)> pending = [];
        List<byte> codes = [];
        Vector2 pen = default;
        bool started = false;

        void Flush()
        {
            if (codes.Count > 0 || pending.Count > 0)
            {
                pending.Add(([.. codes], 0));
                codes.Clear();
                content.ShowText(pending, hex: true);
                pending.Clear();
            }
        }

        for (int i = 0; i < glyphs.Length; i++)
        {
            ushort glyph = glyphs[i];
            if (!transforms.IsEmpty)
            {
                // Each glyph its own text matrix: the glyph's transform after the em scale, the slant and the y flip.
                Flush();
                Matrix3x2 t = transforms[i].ToMatrix() * Matrix3x2.CreateTranslation(origin);
                PdfMatrix glyphMatrix = new PdfMatrix(size, 0, size * skew, -size, 0, 0) * new PdfMatrix(t.M11, t.M12, t.M21, t.M22, t.M31, t.M32);
                content.TextMatrix(glyphMatrix);
                content.ShowText([(byte)(glyph >> 8), (byte)glyph], hex: true);
                continue;
            }

            Vector2 at = origin + positions[i];
            double advance = embedded.Width(glyph) / 1000 * size;
            if (!started || Math.Abs(at.Y - pen.Y) > 1e-4)
            {
                Flush();
                content.TextMatrix(size, 0, size * skew, -size, at.X, at.Y);
                started = true;
            }
            else if (Math.Abs(at.X - pen.X) > 1e-4)
            {
                // A kern or spacing: TJ moves left by the number given, in thousandths of the font size.
                pending.Add(([.. codes], Math.Round(-(at.X - pen.X) / size * 1000, 2)));
                codes.Clear();
            }

            codes.Add((byte)(glyph >> 8));
            codes.Add((byte)glyph);
            pen = new Vector2((float)(at.X + advance), at.Y);
        }

        Flush();
    }

    /// <summary>
    /// Records in the font the text each glyph of the run stands for, from the run's clusters (a cluster's text goes with its
    /// first glyph), and says whether the run needs <c>/ActualText</c>: when its text cannot be told glyph by glyph (a cluster of
    /// several glyphs, glyphs not in text order as in right-to-left runs, clusters that do not match the glyphs) or a glyph
    /// already stands for other text.
    /// </summary>
    private bool UseGlyphs(GlyphRun run, EmbeddedFont embedded)
    {
        int count = run.Count;
        string? text = run.Text;
        ReadOnlySpan<int> clusters = run.Clusters;
        if (text is null || clusters.Length != count)
        {
            // No text glyph by glyph: the glyphs are only recorded as shown.
            for (int i = 0; i < count; i++)
            {
                embedded.Use(run.Glyphs[i], default, false);
            }

            return text is not null;
        }

        // The sorted distinct starts tell where each cluster's text ends; one flag each tells the first glyph of a cluster from
        // the glyphs after it. Small runs, the usual case, use the stack.
        const int Stack = 128;
        int[]? rentedStarts = null;
        bool[]? rentedSeen = null;
        Span<int> starts = count <= Stack ? stackalloc int[Stack] : (rentedStarts = System.Buffers.ArrayPool<int>.Shared.Rent(count));
        Span<bool> seen = count <= Stack ? stackalloc bool[Stack] : (rentedSeen = System.Buffers.ArrayPool<bool>.Shared.Rent(count));
        try
        {
            starts = starts[..count];
            seen = seen[..count];
            seen.Clear();
            for (int i = 0; i < count; i++)
            {
                starts[i] = Math.Clamp(clusters[i], 0, text.Length);
            }

            starts.Sort();
            int distinct = 0;
            for (int i = 0; i < count; i++)
            {
                if (i == 0 || starts[i] != starts[i - 1])
                {
                    starts[distinct++] = starts[i];
                }
            }

            starts = starts[..distinct];
            bool actual = false;
            for (int i = 0; i < count; i++)
            {
                int start = Math.Clamp(clusters[i], 0, text.Length);
                int at = starts.BinarySearch(start);
                if (i > 0 && clusters[i] < clusters[i - 1])
                {
                    actual = true;
                }

                if (seen[at])
                {
                    actual = true;
                    embedded.Use(run.Glyphs[i], default, false);
                    continue;
                }

                seen[at] = true;
                int end = at + 1 < starts.Length ? starts[at + 1] : LastClusterEnd(run, text, start, i);
                actual |= !embedded.Use(run.Glyphs[i], text.AsSpan(start, end - start), true);
            }

            return actual;
        }
        finally
        {
            if (rentedStarts is not null)
            {
                System.Buffers.ArrayPool<int>.Shared.Return(rentedStarts);
            }

            if (rentedSeen is not null)
            {
                System.Buffers.ArrayPool<bool>.Shared.Return(rentedSeen);
            }
        }
    }

    /// <summary>
    /// The text a run stands for: from its first cluster to the end of its last. A run laid out by a text layout carries its
    /// whole paragraph's text, so this is the run's own part of it.
    /// </summary>
    private string? OwnText(GlyphRun run)
    {
        string? text = run.Text;
        ReadOnlySpan<int> clusters = run.Clusters;
        if (text is null || clusters.Length != run.Count || run.Count == 0)
        {
            return text;
        }

        int first = int.MaxValue, last = -1, glyph = 0;
        for (int i = 0; i < clusters.Length; i++)
        {
            int c = Math.Clamp(clusters[i], 0, text.Length);
            first = Math.Min(first, c);
            if (c > last)
            {
                last = c;
                glyph = i;
            }
        }

        return text[first..LastClusterEnd(run, text, last, glyph)];
    }

    /// <summary>
    /// Where the run's last cluster ends, which the run does not say: past the characters its glyphs are the font's own glyphs
    /// for, in order, or for a ligature or other substitute the letters after it, at most three (as in <c>ffi</c>).
    /// </summary>
    private int LastClusterEnd(GlyphRun run, string text, int start, int glyph)
    {
        if (RunsCarryOwnText || start >= text.Length)
        {
            return text.Length;
        }

        ReadOnlySpan<int> clusters = run.Clusters;
        Typeface? face = run.Font.Typeface;
        int end = start;
        bool nominal = face is not null;
        for (int i = glyph; nominal && i < run.Count && clusters[i] == start && end < text.Length; i++)
        {
            int code = char.IsHighSurrogate(text[end]) && end + 1 < text.Length && char.IsLowSurrogate(text[end + 1]) ? char.ConvertToUtf32(text[end], text[end + 1]) : text[end];
            if (face!.GetGlyph(code) != run.Glyphs[i])
            {
                nominal = false;
                break;
            }

            end += code > 0xFFFF ? 2 : 1;
        }

        if (!nominal || end == start)
        {
            end = start + System.Globalization.StringInfo.GetNextTextElementLength(text, start);
            while (end < text.Length && end - start < 3 && char.IsLetterOrDigit(text[end]))
            {
                end++;
            }
        }
        else if (end < text.Length)
        {
            // Combining marks after the base character, drawn with its glyph, belong to its cluster.
            end = Math.Max(end, start + System.Globalization.StringInfo.GetNextTextElementLength(text, start));
        }

        return end;
    }

    private static bool HasColorGlyph(GlyphRun run, Typeface face)
    {
        foreach (ushort glyph in run.Glyphs)
        {
            if (face.HasColorGlyph(glyph))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Egami's synthetic bold outset at a size: an em over 24 up to 9 units, over 32 from 36, straight between.</summary>
    private static float BoldOutset(float size)
    {
        float em = MathF.Abs(size);
        float factor = em <= 9 ? 1 / 24f : em >= 36 ? 1 / 32f : (1 / 24f) + (((1 / 32f) - (1 / 24f)) * (em - 9) / 27);
        return em * factor;
    }

    /// <summary>Wraps drawing in marked content carrying its actual text, when it has text.</summary>
    private void DrawGlyphsAsOutlines(GlyphRun run, Vector2 origin, Paint paint) => MarkActualText(OwnText(run), () => base.OnDrawGlyphRun(run, origin, paint));

    private void UnsupportedGlyphs(GlyphRun run, Vector2 origin, Paint paint) => Unsupported(paint, (c, p) => c.DrawGlyphRun(run, origin, p));

    private void MarkActualText(string? text, Action draw)
    {
        if (text is null)
        {
            draw();
            return;
        }

        CloseGroup();
        content.BeginMarkedContent("Span", new PdfDictionary { ["ActualText"] = PdfString.FromText(text) });
        draw();
        CloseGroup();
        content.EndMarkedContent();
    }

    /// <inheritdoc/>
    protected override void OnBeginMarkedContent(MarkedContent content)
    {
        if (recorder is not null)
        {
            recorder.BeginMarkedContent(content);
            return;
        }

        CloseGroup();
        PdfDictionary properties = [];
        if (content.NodeId is int id)
        {
            properties["MCID"] = new PdfInteger(id);
        }

        if (content.ActualText is string actual)
        {
            properties["ActualText"] = PdfString.FromText(actual);
        }

        if (content.AlternateText is string alternate)
        {
            properties["Alt"] = PdfString.FromText(alternate);
        }

        PdfName tag = PdfName.Get(content.Tag);
        if (properties.Count == 0)
        {
            this.content.BeginMarkedContent(tag);
        }
        else
        {
            this.content.BeginMarkedContent(tag, properties);
        }

        markedContent++;
    }

    /// <inheritdoc/>
    protected override void OnEndMarkedContent()
    {
        if (recorder is not null)
        {
            recorder.EndMarkedContent();
            return;
        }

        CloseGroup();
        if (markedContent > 0)
        {
            markedContent--;
            content.EndMarkedContent();
        }
    }

    /// <inheritdoc/>
    protected override void OnDrawAnnotation(RectF area, Annotation annotation)
    {
        if (recorder is not null)
        {
            recorder.DrawAnnotation(area, annotation);
            return;
        }

        Annotate(area, Matrix, annotation);
    }

    private void Annotate(RectF area, Matrix3x2 matrix, Annotation annotation)
    {
        if (pictureAnnotations is not null)
        {
            // The form's canvas starts at the picture's top left corner, which the matrix moves back to picture coordinates.
            Matrix3x2 toPicture = matrix * Matrix3x2.CreateTranslation(pictureOrigin);
            pictureAnnotations.Add(new PictureAnnotation(area, toPicture, annotation));
            return;
        }

        // A form's content (an appearance) cannot hold annotations of its own.
        if (formTarget)
        {
            return;
        }

        // The area as the page sees it: the smallest upright rectangle around its corners in default user space.
        PdfMatrix toPage = Pdf(matrix) * baseMatrix;
        PdfRectangle rectangle = toPage.Transform(new PdfRectangle(area.Left, area.Top, area.Right, area.Bottom));
        PdfDocument document = Page.Document;
        switch (annotation.Kind)
        {
            case AnnotationKind.Url:
                Page.Annotations.Add(new PdfLinkAnnotation(rectangle, new PdfUriAction(annotation.Value)));
                break;
            case AnnotationKind.LinkToDestination:
                Page.Annotations.Add(new PdfLinkAnnotation(rectangle, new PdfGoToAction(annotation.Value)));
                break;
            case AnnotationKind.NamedDestination:
                // The destination is the area's top left corner, as the page shows it.
                document.NamedDestinations.Set(annotation.Value, PdfDestination.ToPage(Page, PdfDestinationFit.Xyz) with { Left = rectangle.Left, Top = rectangle.Top });
                break;
        }
    }
}
