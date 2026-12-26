using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Fonts.Layout;
using Egami.Pixels;

using Egap.Documents.DrawingML;
using Egap.Presentations.Pptx;

using Path = Egami.Drawing.Path;

namespace Egap.Presentations.Drawing;

/// <summary>
/// WordArt: text fitted to a preset text warp (<c>a:prstTxWarp</c>, ECMA-376 Part 1, 20.1.9.19). The warp's paths are the lines
/// the text is fitted to: one path, or each of three, is a line the text sits on at its own size; two paths are the text's
/// top and bottom, four or six the tops and bottoms of two or three bands, each band taking its share of the lines.
/// </summary>
internal static partial class TextEngine
{
    /// <summary>A laid-out line as glyph outlines, one path a run, with its baseline and where its advances start and end.</summary>
    private sealed record WarpLine(List<(Path Path, RunLook Look)> Runs, float Baseline, float Left, float Right, float Descent);

    /// <summary>
    /// Draws the text warped by <paramref name="warp"/> to fill <paramref name="box"/>, the shape's text box before its insets, as
    /// PowerPoint fills it; false when the warp is not one ECMA-376 defines.
    /// </summary>
    private static bool DrawWarped(Canvas canvas, Settings settings, XElement warp, RectF box)
    {
        if (PresetTextWarps.Get((string?)warp.Attribute("prst")) is not { } geometry)
        {
            return false;
        }

        RectF inner = box;
        List<WarpLine> lines = WarpLines(settings);
        if (lines.Count == 0 || inner.Width <= 0 || inner.Height <= 0)
        {
            return true;
        }

        Matrix3x2 place = Matrix3x2.CreateTranslation(inner.X, inner.Y);
        List<ContourMeasure> paths = [];
        foreach (GeometryPath path in geometry.Layout(inner.Width, inner.Height, warp.Element(PptxNames.A + "avLst")).Paths)
        {
            PathMeasure measure = new(path.Path.Transform(place));
            if (measure.Contours.Count > 0)
            {
                paths.Add(measure.Contours[0]);
            }
        }

        if (paths.Count == 0)
        {
            return false;
        }

        if (paths.Count % 2 == 1)
        {
            // Lines on paths: the first line on the first path, the next on the next, the rest on the last.
            for (int p = 0; p < paths.Count; p++)
            {
                List<WarpLine> mine = paths.Count == 1 ? lines : p < paths.Count - 1 ? lines.Skip(p).Take(1).ToList() : lines.Skip(p).ToList();
                if (mine.Count > 0)
                {
                    OnPath(canvas, mine, paths[p], settings.Frame);
                }
            }

            return true;
        }

        // Bands share the text's width, so a short line stays short in its band; each band takes its lines' height.
        int bands = paths.Count / 2;
        RectF all = Ink(lines);
        if (lines.Count < bands)
        {
            Between(canvas, lines, all, paths[0], paths[^1], settings.Frame);
            return true;
        }

        // A poured button is different (measured): its middle line fills the straight band, its first and last lines sit on
        // the inner top arc and the outer bottom arc at their own size.
        bool button = (string?)warp.Attribute("prst") == "textButtonPour" && bands == 3;
        for (int b = 0; b < bands; b++)
        {
            int from = b * lines.Count / bands, to = (b + 1) * lines.Count / bands;
            List<WarpLine> mine = lines.GetRange(from, to - from);
            RectF ink = Ink(mine);
            if (button && b != 1)
            {
                OnPath(canvas, mine, b == 0 ? paths[1] : paths[5], settings.Frame, sit: true);
                continue;
            }

            Between(canvas, mine, button ? ink : RectF.FromEdges(all.X, ink.Y, all.X + all.Width, ink.Y + ink.Height), paths[2 * b], paths[(2 * b) + 1], settings.Frame);
        }

        return true;
    }

    /// <summary>The body's lines as glyph outlines, stacked from y = 0 as the box would set them.</summary>
    private static List<WarpLine> WarpLines(Settings settings)
    {
        List<WarpLine> result = [];
        float y = 0;
        foreach (Block block in Lay(settings, settings.Inner.Width, null, TextOrientation.Mixed))
        {
            y += result.Count == 0 ? 0 : block.Before;
            Segment segment = block.Segment;
            IReadOnlyList<TextLine> lines = segment.Layout.Lines;
            int count = lines.Count;
            for (int i = 0; i < count; i++)
            {
                TextLine line = lines[i];
                Vector2 origin = new(segment.X, y - line.Top + segment.Shift);
                List<(Path, RunLook)> runs = [];
                foreach (LayoutRun run in line.Runs)
                {
                    if (run.Glyphs is not { Count: > 0 } glyphs || AtomAt(segment, run.Start) is not { } atom)
                    {
                        continue;
                    }

                    PathSink sink = new(origin);
                    float scale = glyphs.Font.Scale;
                    ReadOnlySpan<Vector2> positions = glyphs.Positions;
                    for (int g = 0; g < glyphs.Count; g++)
                    {
                        sink.Matrix = new Matrix3x2(scale, 0, 0, -scale, positions[g].X, positions[g].Y);
                        glyphs.Font.Typeface.GetGlyphOutline(glyphs.Glyphs[g], sink);
                    }

                    Path path = sink.ToPath();
                    if (!path.Bounds.IsEmpty)
                    {
                        runs.Add((path, atom.Look));
                    }
                }

                if (runs.Count > 0)
                {
                    result.Add(new WarpLine(runs, origin.Y + line.Baseline, origin.X + line.Left, origin.X + line.Left + line.Width, line.Bottom - line.Baseline));
                }

                y += line.Bottom - line.Top;
            }


            y += block.After;
        }

        return result;
    }

    /// <summary>Lines set along <paramref name="path"/> at their own size, centred on it: the first line hanging from it, the rest below.</summary>
    private static void OnPath(Canvas canvas, List<WarpLine> lines, ContourMeasure path, TextFrame frame, bool sit = false)
    {
        RectF ink = Ink(lines);
        // PowerPoint hangs the line below the path by its descent (measured on arches, circles and a button's middle line), or
        // for a poured button's arcs sits its descent on the path.
        float baseline = lines[0].Baseline + (sit ? lines[0].Descent : -lines[0].Descent);
        float length = path.Length;
        Vector2 Map(Vector2 p)
        {
            float distance = p.X - ink.X + ((length - ink.Width) / 2);
            Vector2 at = path.GetPosition(distance);
            Vector2 tangent = path.GetTangent(distance);
            return at + (new Vector2(tangent.Y, -tangent.X) * (baseline - p.Y));
        }

        Paint(canvas, lines, Map, frame);
    }

    /// <summary>Lines fitted between <paramref name="top"/> and <paramref name="bottom"/>, <paramref name="ink"/> across their lengths and from one to the other.</summary>
    private static void Between(Canvas canvas, List<WarpLine> lines, RectF ink, ContourMeasure top, ContourMeasure bottom, TextFrame frame)
    {
        Vector2 Map(Vector2 p)
        {
            float u = ink.Width > 0 ? Math.Clamp((p.X - ink.X) / ink.Width, 0, 1) : 0;
            float v = ink.Height > 0 ? (p.Y - ink.Y) / ink.Height : 0;
            Vector2 high = top.GetPosition(u * top.Length);
            Vector2 low = bottom.GetPosition(u * bottom.Length);
            return high + ((low - high) * v);
        }

        Paint(canvas, lines, Map, frame);
    }

    /// <summary>The lines' extent: across, from their advances, as PowerPoint fits them; up and down, their ink.</summary>
    private static RectF Ink(List<WarpLine> lines)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (WarpLine line in lines)
        {
            minX = Math.Min(minX, line.Left);
            maxX = Math.Max(maxX, line.Right);
            foreach ((Path path, _) in line.Runs)
            {
                RectF bounds = path.TightBounds;
                minY = Math.Min(minY, bounds.Y);
                maxY = Math.Max(maxY, bounds.Y + bounds.Height);
            }
        }

        return RectF.FromEdges(minX, minY, maxX, maxY);
    }

    /// <summary>Fills each run's warped outline with its fill, then strokes its outline when it has one.</summary>
    private static void Paint(Canvas canvas, List<WarpLine> lines, Func<Vector2, Vector2> map, TextFrame frame)
    {
        foreach (WarpLine line in lines)
        {
            foreach ((Path glyphs, RunLook look) in line.Runs)
            {
                Path path = glyphs.Warp(map, 0.1f);
                XElement? fill = look.Fill;
                if (fill?.Name.LocalName == "blipFill" && fill.Element(PptxNames.A + "blip") is { } blip
                    && (string?)blip.Attribute(PptxNames.R + "embed") is { } id && frame.Pictures?.Invoke(fill, id) is { } picture)
                {
                    // A picture fills the letters: the picture across the run, clipped to them.
                    int saved = canvas.Save();
                    canvas.ClipPath(path);
                    picture.Draw(canvas, path.Bounds, blip, frame.Theme);
                    canvas.RestoreToCount(saved);
                }
                else if (fill is { Name.LocalName: "gradFill" or "pattFill" } && ShapePainter.PaintOf(fill, path.Bounds, frame.Theme, null) is { } paint)
                {
                    canvas.FillPath(path, paint);
                }
                else if (fill is not { Name.LocalName: "noFill" })
                {
                    // Also a fill that cannot be painted: the letters in their colour, as unwarped text is drawn.
                    canvas.FillPath(path, new SolidPaint(RgbaF32.FromRgba8(look.Color)));
                }

                if (look.Outline is { } ln && ln.Elements().FirstOrDefault(DrawingFills.IsFill) is { } lineFill
                    && ShapePainter.PaintOf(lineFill, path.Bounds, frame.Theme, null) is { } stroke)
                {
                    float width = (float)((PptxNames.Long(ln, "w") ?? 9525) / (double)ShapeTransform.EmusPerPoint);
                    canvas.StrokePath(path, new Stroke(Math.Max(0.1f, width)) { Join = LineJoin.Round }, stroke);
                }
            }
        }
    }
}
