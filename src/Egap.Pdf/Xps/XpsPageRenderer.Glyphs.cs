using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

using DrawingPath = Egami.Drawing.Path;

namespace Egap.Pdf.Xps;

/// <summary>Glyphs elements (ECMA-388 12).</summary>
internal sealed partial class XpsPageRenderer
{
    /// <summary>The slant of ItalicSimulation (ECMA-388 12.1.5): 20 degrees.</summary>
    private static readonly float ItalicSlant = MathF.Tan(20 * MathF.PI / 180);

    private void Glyphs(XElement element, XpsResources resources, string part)
    {
        float size = (float)XpsValues.Number((string?)element.Attribute("FontRenderingEmSize"), -1);
        if (size <= 0 || !XpsValues.TryNumber((string?)element.Attribute("OriginX"), out double x)
            || !XpsValues.TryNumber((string?)element.Attribute("OriginY"), out double y)
            || (string?)element.Attribute("FontUri") is not { } uri)
        {
            // A size of zero shows nothing, and is allowed.
            if (size != 0)
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, "A Glyphs element lacks its font, size or origin; it was left out.");
            }

            return;
        }

        if (converter.Assets.Font(part, uri) is not { } face)
        {
            return;
        }

        string? text = (string?)element.Attribute("UnicodeString");
        if (text is not null && text.StartsWith("{}", StringComparison.Ordinal))
        {
            text = text[2..];
        }

        string simulations = (string?)element.Attribute("StyleSimulations") ?? "None";
        bool bold = simulations is "BoldSimulation" or "BoldItalicSimulation";
        bool italic = simulations is "ItalicSimulation" or "BoldItalicSimulation";
        bool sideways = (string?)element.Attribute("IsSideways") == "true";
        bool rightToLeft = !sideways && (int)XpsValues.Number((string?)element.Attribute("BidiLevel"), 0) % 2 == 1;

        List<Glyph> glyphs = Layout(face, size, text, (string?)element.Attribute("Indices") ?? "", bold, sideways, rightToLeft);
        if (glyphs.Count == 0)
        {
            converter.Warn(PdfWarningCode.XpsContentSkipped, "A Glyphs element has no text and no glyphs; it was left out.");
            return;
        }

        // Text with nothing to paint it is invisible but still text, as a scanned page's recognised words are.
        XpsBrush? brush = Brush(element, "Fill", resources, part);
        if (!converter.Spend(8L * glyphs.Count) || !Enter(element, resources, part))
        {
            return;
        }

        if (marks is { Wants: true })
        {
            // A line's height about the baseline, and each glyph's advance along it.
            float units = face.UnitsPerEm;
            float low = float.MaxValue, high = float.MinValue, top = float.MaxValue, bottom = float.MinValue;
            foreach (Glyph g in glyphs)
            {
                float advance = sideways ? size : face.GetAdvance(g.Id) * size / units;
                low = Math.Min(low, g.Position.X - (sideways ? size : 0));
                high = Math.Max(high, g.Position.X + (sideways ? size * 0.25f : advance));
                // A turned glyph's width goes up from its origin.
                top = Math.Min(top, g.Position.Y - (sideways ? face.GetAdvance(g.Id) * size / units : 0.9f * size));
                bottom = Math.Max(bottom, g.Position.Y + (sideways ? 0 : 0.25f * size));
            }

            marks.Cover(new RectF((float)x + low, (float)y + top, high - low, bottom - top), canvas.Matrix);
        }

        float opacity = Opacity(element);
        bool layer = Layer(element, resources, part, ref opacity, false);
        SolidPaint paint = brush is XpsSolidBrush solid
            ? new SolidPaint(solid.Color) { Opacity = opacity }
            : new SolidPaint(new RgbaF32(0, 0, 0, 0));
        canvas.Ink = (brush as XpsSolidBrush)?.Ink;

        // Any other brush paints the glyphs' shapes, over the text written invisibly for searching and copying.
        PathBuilder? shapes = brush is null or XpsSolidBrush ? null : new PathBuilder();
        Matrix3x2 space = canvas.Matrix;

        Font font = new(face, size) { ColorGlyphs = false, AllowSynthesis = false };
        Vector2 origin = new((float)x, (float)y);
        canvas.GlyphOutlineWidth = bold ? 0.02f * size : 0;
        if (!sideways)
        {
            if (italic)
            {
                // The top leans right about the baseline the run sits on.
                canvas.Concat(new Matrix3x2(1, 0, -ItalicSlant, 1, ItalicSlant * origin.Y, 0));
                for (int i = 0; i < glyphs.Count; i++)
                {
                    // A glyph off the baseline is slanted about its own, not the run's.
                    Glyph g = glyphs[i];
                    glyphs[i] = g with { Position = new Vector2(g.Position.X + (ItalicSlant * g.Position.Y), g.Position.Y) };
                }
            }

            if (rightToLeft)
            {
                // Shown left to right, as PDF text is read; the run's text stays in reading order.
                glyphs.Reverse();
            }

            Draw(GlyphRun.Create(font, Ids(glyphs), [.. glyphs.Select(g => g.Position)], text, Clusters(glyphs, text)), origin, paint);
        }
        else
        {
            if (italic)
            {
                // Each turned glyph leans about its own origin, its right edge going down: one shear about the run's origin,
                // and each glyph moved back up by what the shear moves its origin down, so the run stays one piece of text.
                canvas.Concat(new Matrix3x2(1, ItalicSlant, 0, 1, 0, -ItalicSlant * origin.X));
                for (int i = 0; i < glyphs.Count; i++)
                {
                    Glyph g = glyphs[i];
                    glyphs[i] = g with { Position = new Vector2(g.Position.X, g.Position.Y - (ItalicSlant * g.Position.X)) };
                }
            }

            // Turned 90 degrees counter-clockwise: (x, y) goes to (y, -x).
            GlyphTransform[] turned = [.. glyphs.Select(g => new GlyphTransform(0, -1, g.Position.X, g.Position.Y))];
            Draw(GlyphRun.CreateTransformed(font, Ids(glyphs), turned, text, Clusters(glyphs, text)), origin, paint);
        }

        canvas.GlyphOutlineWidth = 0;
        canvas.Ink = null;
        if (shapes is not null)
        {
            if (italic)
            {
                // The brush is in the element's own space, not the slanted one.
                canvas.Concat(sideways
                    ? new Matrix3x2(1, -ItalicSlant, 0, 1, 0, ItalicSlant * origin.X)
                    : new Matrix3x2(1, 0, ItalicSlant, 1, -ItalicSlant * origin.Y, 0));
            }

            DrawingPath shape = shapes.ToPath(FillRule.NonZero);
            if (converter.Spend(8L * shape.Verbs.Length))
            {
                Paint(brush!, shape, null, opacity);
            }
        }

        if (layer)
        {
            canvas.Restore();
        }

        canvas.Restore();

        void Draw(GlyphRun run, Vector2 at, SolidPaint ink)
        {
            canvas.DrawGlyphRun(run, at, ink);
            if (shapes is not null && Matrix3x2.Invert(space, out Matrix3x2 back))
            {
                Matrix3x2 here = canvas.Matrix * back;
                for (int i = 0; i < run.Glyphs.Length; i++)
                {
                    Matrix3x2 glyph = run.Transforms.IsEmpty
                        ? Matrix3x2.CreateTranslation(at + run.Positions[i])
                        : run.Transforms[i].ToMatrix() * Matrix3x2.CreateTranslation(at);
                    DrawingPath outline = run.Font.GetGlyphPath(run.Glyphs[i]);
                    if (bold)
                    {
                        XpsStroke.AddGrown(shapes, outline, 0.02f * size, glyph * here, 1);
                    }
                    else
                    {
                        shapes.AddPath(outline, glyph * here);
                    }
                }
            }
        }
    }

    /// <summary>The character's glyph; a symbol font's characters are read in the private use area (ECMA-388 9.1.7).</summary>
    private static int Mapped(Typeface face, int character)
    {
        int glyph = face.GetGlyph(character);
        return glyph == 0 && character is >= 0x20 and <= 0xFF ? face.GetGlyph(0xF000 + character) : glyph;
    }

    private static ushort[] Ids(List<Glyph> glyphs) => [.. glyphs.Select(g => g.Id)];

    // A run with no text, given by glyph indices alone, has no clusters either.
    private static int[] Clusters(List<Glyph> glyphs, string? text) => text is null ? [] : [.. glyphs.Select(g => g.Cluster)];

    /// <summary>
    /// The glyphs of a run with their places relative to its origin, from UnicodeString and Indices (ECMA-388 12.1.3):
    /// each Indices entry may name a cluster of code units and glyphs, a glyph, an advance and offsets in hundredths of the
    /// em; what it leaves out comes from the text through the font's character map and from the font's metrics. For sideways
    /// glyphs the place is the glyph's own origin after turning.
    /// </summary>
    private List<Glyph> Layout(Typeface face, float size, string? text, string indices, bool bold, bool sideways, bool rightToLeft)
    {
        string[] entries = indices.Length == 0 ? [] : indices.Split(';');
        List<Glyph> glyphs = new(Math.Max(entries.Length, text?.Length ?? 0));
        float units = face.UnitsPerEm;
        float em = size / 100;
        float pen = 0;
        int at = 0, entry = 0, made = 0;
        SidewaysMetrics? vertical = sideways ? new SidewaysMetrics(face) : null;
        while (entry < entries.Length || (text is not null && at < text.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Index index = Index.Parse(entry < entries.Length ? entries[entry] : "");
            bool pair = text is not null && at + 1 < text.Length && char.IsSurrogatePair(text[at], text[at + 1]);
            int codeUnits = index.CodeUnits ?? (pair ? 2 : 1);
            int count = index.Glyphs ?? 1;
            int cluster = text is null ? 0 : Math.Min(at, text.Length);
            if (index.Glyph is null && (text is null || at >= text.Length))
            {
                // A spare separator at the end, or a glyph nothing names.
                entry++;
                continue;
            }

            for (int i = 0; i < count && made < 100_000; i++, made++)
            {
                Index each = i == 0 ? index : Index.Parse(entry < entries.Length ? entries[entry] : "");
                entry++;
                int id = each.Glyph ?? (i == 0 && text is not null && at < text.Length ? Mapped(face, pair ? char.ConvertToUtf32(text[at], text[at + 1]) : text[at]) : 0);
                if (id >= face.GlyphCount)
                {
                    converter.Warn(PdfWarningCode.XpsContentSkipped, "A glyph index is beyond the font's glyphs; its missing-glyph box is shown.");
                    id = 0;
                }

                ushort glyph = (ushort)id;
                float nominal = face.GetAdvance(glyph) * size / units;
                float advance = each.Advance is { } a
                    ? (float)a * em
                    : (sideways ? vertical!.Advance(glyph) * size / units : nominal) + (bold ? 2 * em : 0);
                float u = (float)(each.UOffset ?? 0) * em, v = (float)(each.VOffset ?? 0) * em;

                // The emboldened glyph grows up and to the right of where the plain one stands.
                float shift = bold ? em : 0;
                Vector2 position;
                if (sideways)
                {
                    // The glyph's top centre is put at the pen, turned: its origin is the top's height along and half its
                    // width down.
                    position = new Vector2(pen + u + (vertical!.TopOrigin(glyph) * size / units) + shift, -v + (nominal / 2) - shift);
                }
                else if (rightToLeft)
                {
                    position = new Vector2(-pen - nominal - u - shift, -v - shift);
                }
                else
                {
                    position = new Vector2(pen + u + shift, -v - shift);
                }

                if (float.IsFinite(position.X) && float.IsFinite(position.Y))
                {
                    glyphs.Add(new Glyph(glyph, position, cluster));
                }

                pen += advance;
            }

            if (made >= 100_000)
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, "A Glyphs element holds too many glyphs; the rest were left out.");
                break;
            }

            at = Math.Min(at + codeUnits, text?.Length ?? 0);
        }

        return glyphs;
    }

    private readonly record struct Glyph(ushort Id, Vector2 Position, int Cluster);

    /// <summary>One entry of Indices: <c>[(codeUnits[:glyphs])]index[,advance[,uOffset[,vOffset]]]</c>.</summary>
    private readonly record struct Index(int? CodeUnits, int? Glyphs, int? Glyph, double? Advance, double? UOffset, double? VOffset)
    {
        public static Index Parse(string entry)
        {
            ReadOnlySpan<char> rest = entry.AsSpan().Trim();
            int? codeUnits = null, glyphs = null;
            if (rest.StartsWith("("))
            {
                int close = rest.IndexOf(')');
                if (close > 0)
                {
                    ReadOnlySpan<char> cluster = rest[1..close];
                    int colon = cluster.IndexOf(':');
                    codeUnits = Count(colon < 0 ? cluster : cluster[..colon]);
                    glyphs = colon < 0 ? null : Count(cluster[(colon + 1)..]);
                    rest = rest[(close + 1)..];
                }
            }

            string[] fields = rest.ToString().Split(',');
            int? glyph = int.TryParse(fields[0], out int g) && g >= 0 ? g : null;
            double? Field(int i) => i < fields.Length && XpsValues.TryNumber(fields[i], out double value) ? value : null;
            return new Index(codeUnits, glyphs, glyph, Field(1), Field(2), Field(3));
        }

        private static int? Count(ReadOnlySpan<char> text) => int.TryParse(text, out int n) && n is > 0 and <= 100_000 ? n : null;
    }

    /// <summary>Where a sideways glyph's top is and how far it advances, in font units (ECMA-388 12.1.6.1).</summary>
    private sealed class SidewaysMetrics
    {
        private readonly Typeface face;
        private readonly ReadOnlyMemory<byte> vmtx;
        private readonly ReadOnlyMemory<byte> vorg;
        private readonly int longMetrics;
        private readonly float ascender;
        private readonly float descender;

        public SidewaysMetrics(Typeface face)
        {
            this.face = face;
            if (face.TryGetTable(new FontTag("vmtx"), out ReadOnlyMemory<byte> metrics) && face.TryGetTable(new FontTag("vhea"), out ReadOnlyMemory<byte> header) && header.Length >= 36)
            {
                vmtx = metrics;
                longMetrics = BinaryPrimitives.ReadUInt16BigEndian(header.Span[34..]);
            }

            _ = face.TryGetTable(new FontTag("VORG"), out vorg);
            if (face.TryGetTable(new FontTag("OS/2"), out ReadOnlyMemory<byte> os2) && os2.Length >= 78)
            {
                ascender = BinaryPrimitives.ReadInt16BigEndian(os2.Span[68..]);
                descender = Math.Abs((float)BinaryPrimitives.ReadInt16BigEndian(os2.Span[70..]));
            }
            else if (face.TryGetTable(new FontTag("hhea"), out ReadOnlyMemory<byte> hhea) && hhea.Length >= 8)
            {
                ascender = BinaryPrimitives.ReadInt16BigEndian(hhea.Span[4..]);
                descender = Math.Abs((float)BinaryPrimitives.ReadInt16BigEndian(hhea.Span[6..]));
            }
        }

        public float Advance(ushort glyph)
        {
            return longMetrics > 0 && Math.Min(glyph, longMetrics - 1) * 4 is var at && at + 2 <= vmtx.Length
                ? BinaryPrimitives.ReadUInt16BigEndian(vmtx.Span[at..])
                : ascender + descender;
        }

        /// <summary>How far above the baseline the glyph's top origin is.</summary>
        public float TopOrigin(ushort glyph)
        {
            if (vorg.Length >= 8)
            {
                ReadOnlySpan<byte> table = vorg.Span;
                int count = BinaryPrimitives.ReadUInt16BigEndian(table[6..]);
                for (int i = 0; i < count && 8 + (4 * i) + 4 <= table.Length; i++)
                {
                    if (BinaryPrimitives.ReadUInt16BigEndian(table[(8 + (4 * i))..]) == glyph)
                    {
                        return BinaryPrimitives.ReadInt16BigEndian(table[(10 + (4 * i))..]);
                    }
                }

                return BinaryPrimitives.ReadInt16BigEndian(table[4..]);
            }

            if (longMetrics > 0 && face.GetGlyphExtents(glyph) is var box)
            {
                int at = glyph < longMetrics ? (4 * glyph) + 2 : (4 * longMetrics) + (2 * (glyph - longMetrics));
                if (at + 2 <= vmtx.Length)
                {
                    return box.YMax + BinaryPrimitives.ReadInt16BigEndian(vmtx.Span[at..]);
                }
            }

            return ascender;
        }
    }
}
