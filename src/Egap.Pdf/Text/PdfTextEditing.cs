using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

using Egap.Pdf.Images;
using Egap.Pdf.Redaction;
using Egap.Pdf.Rendering;
using Egap.Pdf.Text;

namespace Egap.Pdf;

/// <summary>How <see cref="PdfDocument.ReplaceText(string, string, PdfFindOptions?, PdfReplaceOptions?)"/> writes the new text.</summary>
public sealed record PdfReplaceOptions
{
    /// <summary>Gets the defaults: no fallback font.</summary>
    public static PdfReplaceOptions Default { get; } = new();

    /// <summary>
    /// Gets a typeface the new text is written in, embedded as a subset, where the matched text's own font lacks a glyph it
    /// needs; null (the default) to leave such matches as they are, with a warning.
    /// </summary>
    public Typeface? FallbackFont { get; init; }
}

/// <summary>What <see cref="PdfDocument.ReplaceText(string, string, PdfFindOptions?, PdfReplaceOptions?)"/> did.</summary>
/// <param name="Replaced">The matches whose text was replaced.</param>
/// <param name="Skipped">The matches left as they were; <paramref name="Warnings"/> says why.</param>
/// <param name="Warnings">One warning for each match left as it was.</param>
public sealed record PdfReplaceResult(IReadOnlyList<PdfTextMatch> Replaced, IReadOnlyList<PdfTextMatch> Skipped, IReadOnlyList<PdfWarning> Warnings);

/// <summary>Redacting and replacing text by phrase.</summary>
public sealed partial class PdfDocument
{
    /// <summary>
    /// Finds a phrase as <see cref="FindText(string, PdfFindOptions?, CancellationToken)"/> does, marks each match for
    /// redaction and applies it for real: the matched glyphs are removed from the content, with what else the options say
    /// (images under the area, line art, annotations). Redaction marks already in the document stay as they are. The
    /// document must then be saved whole, so nothing redacted survives.
    /// </summary>
    /// <example>
    /// <code>
    /// using PdfDocument pdf = PdfDocument.Open("contract.pdf");
    /// PdfRedactionResult result = pdf.RedactText("Confidential", new PdfFindOptions { MatchCase = false });
    /// pdf.Save("contract-redacted.pdf");
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="text"/> is null or empty.</exception>
    public PdfRedactionResult RedactText(string text, PdfFindOptions? find = null, PdfRedactionOptions? options = null)
    {
        return RedactText(TextSearch.Pattern(text, find ?? PdfFindOptions.Default), find, options);
    }

    /// <summary>Redacts every match of a regular expression, as <see cref="RedactText(string, PdfFindOptions?, PdfRedactionOptions?)"/> does.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> is null.</exception>
    public PdfRedactionResult RedactText(Regex pattern, PdfFindOptions? find = null, PdfRedactionOptions? options = null)
    {
        HashSet<PdfRedactAnnotation> marks = [.. MarkRedactions(pattern, find)];
        return Redactor.Apply(this, options ?? PdfRedactionOptions.Default, marks.Contains);
    }

    /// <summary>
    /// Finds a phrase and adds a redaction annotation over each match, without applying them, so the marks can be checked in
    /// a viewer first; <see cref="ApplyRedactions"/> applies them.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="text"/> is null or empty.</exception>
    public IReadOnlyList<PdfRedactAnnotation> MarkRedactions(string text, PdfFindOptions? find = null)
    {
        return MarkRedactions(TextSearch.Pattern(text, find ?? PdfFindOptions.Default), find);
    }

    /// <summary>Adds a redaction annotation over each match of a regular expression, without applying them.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="pattern"/> is null.</exception>
    public IReadOnlyList<PdfRedactAnnotation> MarkRedactions(Regex pattern, PdfFindOptions? find = null)
    {
        List<PdfRedactAnnotation> marks = [];
        foreach (PdfTextMatch match in FindText(pattern, find))
        {
            // What is removed is the upright box around each quadrilateral, so slanted text is marked glyph by glyph.
            IEnumerable<PdfQuad> quads = match.Quads.Any(TextSearch.IsSlanted) ? match.Glyphs.Select(g => TextSearch.Quad([g])) : match.Quads;
            PdfRedactAnnotation mark = new(match.Box) { QuadPoints = [.. quads.SelectMany(q => q.ToPoints())] };
            marks.Add(Pages[match.PageIndex].Annotations.Add(mark));
        }

        return marks;
    }

    /// <summary>
    /// Replaces a phrase with other text wherever it is shown. Each match's glyphs are removed from the content for real,
    /// and the new text takes their place, in the same font, size and graphics state (colour, opacity, clip, layer, tags and
    /// rendering mode, so invisible OCR text stays invisible), when that font has a glyph for every character of it.
    /// Otherwise the match is written over the page in <see cref="PdfReplaceOptions.FallbackFont"/> with its colour and
    /// opacity, or left as it was with a warning, as it also is when it is in a layer or written vertically. A match that
    /// takes part of a ligature keeps the ligature's other letters. Text after the match does not move.
    /// Where anything is replaced, the editable copy a hybrid PDF carries is removed, as redaction removes it.
    /// </summary>
    /// <example>
    /// <code>
    /// using PdfDocument pdf = PdfDocument.Open("price-list.pdf");
    /// PdfReplaceResult result = pdf.ReplaceText("2025", "2026");
    /// Console.WriteLine($"{result.Replaced.Count} replaced, {result.Skipped.Count} left");
    /// pdf.Save("price-list-2026.pdf");
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="text"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="replacement"/> is null.</exception>
    public PdfReplaceResult ReplaceText(string text, string replacement, PdfFindOptions? find = null, PdfReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(replacement);

        // The regex overload reads $ as naming a group; here the replacement is the text itself.
        return ReplaceText(TextSearch.Pattern(text, find ?? PdfFindOptions.Default), replacement.Replace("$", "$$", StringComparison.Ordinal), find, options);
    }

    /// <summary>
    /// Replaces every match of a regular expression, as <see cref="ReplaceText(string, string, PdfFindOptions?, PdfReplaceOptions?)"/>
    /// does; the replacement may name groups (<c>$1</c>, <c>${year}</c>) as <see cref="Regex.Replace(string, string)"/> takes them.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public PdfReplaceResult ReplaceText(Regex pattern, string replacement, PdfFindOptions? find = null, PdfReplaceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(replacement);
        return TextReplacer.Replace(this, pattern, replacement, find ?? PdfFindOptions.Default, options ?? PdfReplaceOptions.Default);
    }
}

/// <summary>
/// Replacing text: the matches on a page are found first, their glyphs are then removed by redaction limited to text, and
/// each new text is written as its own text object over the page, in the match's font where every character has a glyph,
/// else in the fallback typeface through a <see cref="PdfCanvas"/>.
/// </summary>
internal static class TextReplacer
{
    public static PdfReplaceResult Replace(PdfDocument document, Regex pattern, string replacement, PdfFindOptions find, PdfReplaceOptions options)
    {
        List<PdfTextMatch> replaced = [], skipped = [];
        List<PdfWarning> warnings = [];
        Dictionary<PdfFont, Dictionary<string, byte[]>?> encoders = new(ReferenceEqualityComparer.Instance);
        document.WrittenResources.Finish();
        foreach (int index in (find.Pages ?? PdfPageRange.All).Resolve(document.Pages.Count))
        {
            PdfPage page = document.Pages[index];
            PdfTextPage text = TextCollector.ReadWithDetails(page, find.Text ?? PdfTextOptions.Default, out Dictionary<PdfTextGlyph, GlyphDetails> details);
            List<Edit> found = [];
            foreach (TextSearch.Block block in TextSearch.Blocks(text.Lines))
            {
                Group(index, block, pattern, replacement, found);
            }

            List<Edit> planned = [];
            Dictionary<GlyphPlace, TextInsertions> insertions = [];
            List<Action<PdfPage>> overlays = [];
            foreach (Edit edit in found)
            {
                string matched = edit.Matches[0].Text;
                bool rightToLeft = RightToLeftOrder.IsRightToLeft(matched);

                // Right-to-left text is anchored at its rightmost glyph, other text where the match starts.
                PdfTextGlyph first = rightToLeft ? Rightmost(edit.Glyphs, details) : edit.Glyphs[0];
                void Skip(string why)
                {
                    foreach (PdfTextMatch match in edit.Matches)
                    {
                        skipped.Add(match);
                        warnings.Add(new PdfWarning(PdfWarningCode.TextNotReplaced, $"\"{match.Text}\" on page {index + 1} was left as it was: {why}."));
                    }
                }

                if (!details.TryGetValue(first, out GlyphDetails detail))
                {
                    // A glyph made of a whole /ActualText span has no one matrix to write at.
                    Skip("it is marked-content replacement text, not glyphs");
                }
                else if (Encode(first, detail, Visual(edit.NewText), encoders) is { } codes)
                {
                    GlyphPlace place = new(detail.Matrix, first.Code);
                    insertions[place] = new TextInsertions(new TextInsertion(codes, rightToLeft), insertions.TryGetValue(place, out TextInsertions? there) ? there.Count + 1 : 1);
                    planned.Add(edit);
                }
                else if (options.FallbackFont is null)
                {
                    Skip($"its font has no glyph for some of \"{edit.NewText}\", and no fallback font was given");
                }
                else if (Unseen(detail) && !Content.EmbeddedFont.CanEmbed(options.FallbackFont))
                {
                    // A font that cannot be embedded is drawn as outlines, which would show.
                    Skip("it is invisible text, and the fallback font's licence does not allow embedding it");
                }
                else if (detail.InLayer)
                {
                    Skip("it is in a layer, which the fallback font would be written outside of");
                }
                else if (first.Font?.GetVerticalMetrics(first.Code) is not null)
                {
                    Skip("it is written vertically, and the fallback font writes across");
                }
                else
                {
                    Typeface fallback = options.FallbackFont;
                    overlays.Add(p => WriteInFallback(p, first, detail, edit.NewText, fallback, rightToLeft));
                    planned.Add(edit);
                }
            }

            if (planned.Count == 0)
            {
                continue;
            }

            // Once, before the first page changes.
            if (replaced.Count == 0)
            {
                SourceCopy.Remove(document);
            }

            RemoveGlyphs(document, page, [.. planned.SelectMany(e => e.Glyphs)], details, insertions);
            foreach (Action<PdfPage> write in overlays)
            {
                write(page);
            }

            replaced.AddRange(planned.SelectMany(e => e.Matches));
        }

        return new PdfReplaceResult(replaced, skipped, warnings);
    }

    /// <summary>A run of new text for the glyphs it replaces: one match, or several that share a glyph.</summary>
    private sealed class Edit
    {
        public List<PdfTextMatch> Matches { get; } = [];

        public List<PdfTextGlyph> Glyphs { get; } = [];

        public string NewText { get; set; } = string.Empty;
    }

    /// <summary>
    /// Adds a block's matches as edits. A match that starts or ends inside a glyph of several characters (a ligature) takes
    /// the whole glyph, so its other characters are written again with the new text.
    /// </summary>
    private static void Group(int pageIndex, TextSearch.Block block, Regex pattern, string replacement, List<Edit> edits)
    {
        Edit? edit = null;
        int written = 0, end = 0;
        StringBuilder text = new();
        // A right-to-left pattern finds the last match first; the edits are made from the start.
        IEnumerable<Match> matches = TextSearch.Matches(pattern, block.Text);
        foreach (Match m in pattern.RightToLeft ? matches.Reverse() : matches)
        {
            if (m.Length == 0 || TextSearch.ToMatch(pageIndex, block, m.Index, m.Length) is not { } match)
            {
                continue;
            }

            int from = m.Index, to = m.Index + m.Length;
            while (from > 0 && block.Glyphs[from] is { } glyph && ReferenceEquals(block.Glyphs[from - 1], glyph))
            {
                from--;
            }

            while (to < block.Text.Length && block.Glyphs[to - 1] is { } last && ReferenceEquals(block.Glyphs[to], last))
            {
                to++;
            }

            if (edit is null || from >= end)
            {
                Close();
                edit = new Edit();
                edits.Add(edit);
                written = from;
            }

            text.Append(block.Text, written, m.Index - written).Append(m.Result(replacement));
            written = m.Index + m.Length;
            end = Math.Max(end, to);
            edit.Matches.Add(match);
            foreach (PdfTextGlyph glyph in match.Glyphs)
            {
                if (edit.Glyphs.Count == 0 || !ReferenceEquals(edit.Glyphs[^1], glyph))
                {
                    edit.Glyphs.Add(glyph);
                }
            }
        }

        Close();

        void Close()
        {
            if (edit is null)
            {
                return;
            }

            if (end > written)
            {
                text.Append(block.Text, written, end - written);
            }

            edit.NewText = text.ToString();
            text.Clear();
        }
    }

    /// <summary>The glyph furthest along the baseline of the first glyph's line.</summary>
    private static PdfTextGlyph Rightmost(List<PdfTextGlyph> glyphs, Dictionary<PdfTextGlyph, GlyphDetails> details)
    {
        PdfTextGlyph first = glyphs[0], rightmost = first;
        double dx = first.End.X - first.Origin.X, dy = first.End.Y - first.Origin.Y;
        double length = Math.Sqrt((dx * dx) + (dy * dy));
        if (length == 0)
        {
            return first;
        }

        (dx, dy) = (dx / length, dy / length);
        double furthest = (first.End.X * dx) + (first.End.Y * dy);
        foreach (PdfTextGlyph glyph in glyphs)
        {
            double across = Math.Abs(((glyph.Origin.Y - first.Origin.Y) * dx) - ((glyph.Origin.X - first.Origin.X) * dy));
            double along = (glyph.End.X * dx) + (glyph.End.Y * dy);
            if (across <= first.FontSize * 0.5 && along > furthest && details.ContainsKey(glyph))
            {
                (rightmost, furthest) = (glyph, along);
            }
        }

        return rightmost;
    }

    /// <summary>Text in the order its glyphs are shown from left to right (right-to-left text turned around).</summary>
    private static string Visual(string text)
    {
        if (!RightToLeftOrder.IsRightToLeft(text))
        {
            return text;
        }

        List<string> elements = [];
        TextElementEnumerator e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            elements.Add(e.GetTextElement());
        }

        return string.Concat(RightToLeftOrder.Logical(elements, element => element));
    }

    /// <summary>
    /// Removes exactly these glyphs from the page's content, and nothing else, putting each insertion's codes where its
    /// glyph was.
    /// </summary>
    private static void RemoveGlyphs(PdfDocument document, PdfPage page, List<PdfTextGlyph> glyphs,
        Dictionary<PdfTextGlyph, GlyphDetails> details, Dictionary<GlyphPlace, TextInsertions> insertions)
    {
        // The areas lead the redaction into the forms that draw the glyphs; a glyph is known by its code and where it is
        // shown, and one without a place of its own (in replacement text) by its box.
        List<PdfRectangle> areas = [], boxes = [];
        HashSet<GlyphPlace> shown = [];
        foreach (PdfTextGlyph glyph in glyphs)
        {
            PdfRectangle box = glyph.Box.Normalize();
            areas.Add(box);
            if (details.TryGetValue(glyph, out GlyphDetails detail))
            {
                shown.Add(new GlyphPlace(detail.Matrix, glyph.Code));
            }
            else
            {
                double inset = box.Width * 0.1;
                boxes.Add(new PdfRectangle(box.Left + inset, box.Bottom, box.Right - inset, box.Top));
            }
        }

        PdfRedactionOptions textOnly = new() { Images = PdfRedactImages.None, Paths = PdfRedactPaths.None, GlyphOverlap = 0.5 };
        Redactor.RedactContent(document, page, areas, textOnly, new TextEdit(shown, boxes, insertions));
    }

    /// <summary>The new text as codes of the glyph's own font, when it can show every character; null when it cannot.</summary>
    private static byte[]? Encode(PdfTextGlyph glyph, GlyphDetails detail, string text, Dictionary<PdfFont, Dictionary<string, byte[]>?> encoders)
    {
        if (glyph.Font is not { } font || detail.FontResource is null || font.Type == PdfFontType.Type3)
        {
            return null;
        }

        if (!encoders.TryGetValue(font, out Dictionary<string, byte[]>? encoder))
        {
            encoder = Encoder(font);
            encoders[font] = encoder;
        }

        if (encoder is null)
        {
            return null;
        }

        List<byte> codes = [];
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            if (!encoder.TryGetValue(elements.GetTextElement(), out byte[]? code))
            {
                return null;
            }

            codes.AddRange(code);
        }

        return [.. codes];
    }

    /// <summary>
    /// The characters a font can show, each with its code: a simple font's 256 codes, or a two-byte Identity font's codes, kept
    /// where the font maps the code to text and (when embedded) its program has a glyph with ink for it, or it is a space.
    /// </summary>
    private static Dictionary<string, byte[]>? Encoder(PdfFont font)
    {
        bool identity = font.IsComposite && font.Dictionary.GetName("Encoding")?.Value is "Identity-H" or "Identity-V";
        if (font.IsComposite && !identity)
        {
            return null;
        }

        Typeface? face = font.IsEmbedded ? font.GetTypeface() : null;
        if (font.IsEmbedded && face is null)
        {
            return null;
        }

        Dictionary<string, byte[]> map = [];
        int last = identity ? 0xFFFF : 0xFF;
        for (int code = 0; code <= last; code++)
        {
            if (font.ToUnicode(code) is not { Length: > 0 } text || map.ContainsKey(text))
            {
                continue;
            }

            if (face is not null)
            {
                if (font.GetGlyphId(code) is not ushort id || id == 0 || id >= face.GlyphCount)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(text) && face.GetGlyphExtents(id).IsEmpty)
                {
                    continue;
                }
            }

            map[text] = identity ? [(byte)(code >> 8), (byte)code] : [(byte)code];
        }

        return map;
    }

    /// <summary>Whether the render mode paints nothing, as the text layer over a scan is written.</summary>
    private static bool Unseen(GlyphDetails detail) => detail.RenderMode is 3 or 7;

    private static void WriteInFallback(PdfPage page, PdfTextGlyph glyph, GlyphDetails detail, string text, Typeface face, bool rightToLeft)
    {
        PdfMatrix m = detail.Matrix;
        Font font = new(face, 1);

        // Right-to-left text ends where its rightmost glyph did.
        float at = rightToLeft && glyph.Font is { } own ? (float)(own.GetWidth(glyph.Code) / 1000) - font.MeasureText(text).Advance : 0;
        RgbaF32 color = new ColorCache(ColorContext.ForDocument(page.Document, useOutputIntent: true))
            .ToRgb(glyph.Color, page.Resources, Egami.Colors.RenderingIntent.RelativeColorimetric) ?? new RgbaF32(0, 0, 0, 1);
        using PdfCanvas canvas = new(page, new PdfCanvasOptions { Coordinates = PdfCanvasCoordinates.Pdf });
        canvas.InvisibleText = Unseen(detail);

        // Glyph space is y down on the canvas and y up in PDF text space: flip, then the match's own text matrix.
        canvas.Concat(new Matrix3x2((float)m.A, (float)m.B, (float)-m.C, (float)-m.D, (float)m.E, (float)m.F));
        canvas.DrawText(text, new Vector2(at, 0), font, new SolidPaint(new RgbaF32(color.R, color.G, color.B, color.A * detail.Alpha)));
    }
}
