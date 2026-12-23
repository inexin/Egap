using System.Numerics;

using Egami.Drawing;

using DrawingPath = Egami.Drawing.Path;

namespace Egap.Pdf.Xps;

/// <summary>A line cap (ECMA-388 18.6.5).</summary>
internal enum XpsCap
{
    Flat,
    Square,
    Round,
    Triangle,
}

/// <summary>
/// The outline of a stroke that PDF's pen cannot draw (ECMA-388 18.6): caps that differ between a line's start, end and
/// dashes or are triangles, and miters clipped at the limit where PDF would bevel them. The outline is filled with the
/// nonzero rule, so every piece of it winds the same way.
/// </summary>
internal static class XpsStroke
{
    /// <summary>Joins that turn less than this, in radians, need no miter of their own.</summary>
    private const float Straight = 0.01f;

    /// <summary>Which way Egami winds a stroke's outline, which the added pieces must follow.</summary>
    private static readonly bool Positive = Area(new Stroke(1).ToPath(DrawingPath.Line(Vector2.Zero, new Vector2(10, 0)), 1).Points) > 0;

    /// <summary>What writing a stroke's outline costs: the path's segments and each of its dashes.</summary>
    public static long Cost(DrawingPath path, Stroke pen)
    {
        double dashes = 0;
        if (pen.Dash is { } dash)
        {
            double period = 0, length = 0;
            foreach (float interval in dash.Intervals)
            {
                period += interval;
            }

            ReadOnlySpan<Vector2> points = path.Points;
            for (int i = 1; i < points.Length; i++)
            {
                length += Vector2.Distance(points[i - 1], points[i]);
            }

            dashes = period > 0 ? Math.Min(length / period * (dash.Intervals.Count / 2.0), 1e9) : 0;
        }

        return (8L * path.Verbs.Length) + (64 * (long)dashes);
    }

    /// <summary>Whether the stroke's outline has to be filled, because PDF's own pen would not draw it as XPS does.</summary>
    public static bool NeedsOutline(XpsGeometry geometry, Stroke pen, XpsCap start, XpsCap end, XpsCap between) =>
        start != end || start == XpsCap.Triangle || (pen.Dash is not null && between != start)
        // PDF caps every end of a line; beside a segment that is not stroked XPS does not.
        || (pen.Dash is null && geometry.Gaps.Any(g => (g.Start && start != XpsCap.Flat) || (g.End && end != XpsCap.Flat)))
        || (pen.Join == LineJoin.Miter && (Exceeds(geometry.Stroke, pen.MiterLimit, []) || (geometry.Blunt.Count > 0 && Exceeds(geometry.Stroke, pen.MiterLimit, geometry.Blunt))));

    /// <summary>The outline of the caps of figures of no length, and of the dots of closed ones (ECMA-388 18.6.8).</summary>
    public static DrawingPath Dots(IEnumerable<(Vector2 At, bool Closed)> dots, float width, XpsCap start, XpsCap end)
    {
        PathBuilder outline = new();
        foreach ((Vector2 at, bool closed) in dots)
        {
            Cap(outline, at, -Vector2.UnitX, width / 2, closed ? XpsCap.Round : start);
            Cap(outline, at, Vector2.UnitX, width / 2, closed ? XpsCap.Round : end);
        }

        return outline.ToPath(FillRule.NonZero);
    }

    /// <summary>
    /// Adds a filled path grown by half of <paramref name="width"/> all round, for the nonzero rule: the path, and its
    /// stroke's outline wound the same way, so that where they overlap leaves no hole.
    /// </summary>
    public static void AddGrown(PathBuilder to, DrawingPath path, float width, Matrix3x2 transform, float scale)
    {
        to.AddPath(path, transform);
        float area = 0;
        foreach (Figure figure in Figures(path))
        {
            area += Area(figure.ToPath().Points);
        }

        // The outline of a mirrored path, mirrored back, winds the other way.
        Matrix3x2 mirror = (area > 0) == Positive ? Matrix3x2.Identity : Matrix3x2.CreateScale(-1, 1);
        PathBuilder mirrored = new();
        mirrored.AddPath(path, mirror);
        to.AddPath(new Stroke(width) { Join = LineJoin.Round }.ToPath(mirrored.ToPath(FillRule.NonZero), scale), mirror * transform);
    }

    /// <summary>The outline to fill for a stroke.</summary>
    /// <param name="geometry">What is stroked.</param>
    /// <param name="pen">The width, join, miter limit and dashes; its cap is not used.</param>
    /// <param name="start">The cap at the start of an open figure.</param>
    /// <param name="end">The cap at its end.</param>
    /// <param name="between">The cap at the ends of dashes.</param>
    /// <param name="scale">How much larger than its units the outline is drawn, for how finely curves are cut.</param>
    public static DrawingPath Outline(XpsGeometry geometry, Stroke pen, XpsCap start, XpsCap end, XpsCap between, float scale)
    {
        DrawingPath path = geometry.Stroke;
        IReadOnlyList<Vector2> blunt = geometry.Blunt;
        bool miters = pen.Join == LineJoin.Miter && (Exceeds(path, pen.MiterLimit, []) || (blunt.Count > 0 && Exceeds(path, pen.MiterLimit, blunt)));
        int at = 0;
        float half = pen.Width / 2;
        Stroke body = new(pen.Width) { Cap = LineCap.Butt, Join = miters ? LineJoin.Bevel : pen.Join, MiterLimit = pen.MiterLimit };
        PathBuilder outline = new();
        foreach (Figure figure in Figures(path))
        {
            (bool gapStart, bool gapEnd) = at < geometry.Gaps.Count ? geometry.Gaps[at] : default;
            at++;
            DrawingPath whole = figure.ToPath();
            DrawingPath pieces = pen.Dash is { } dash ? whole.Apply(PathEffect.Dash(dash)) : whole;
            bool dashed = !ReferenceEquals(pieces, whole);
            foreach (Figure piece in dashed ? Figures(pieces) : [figure])
            {
                DrawingPath line = piece.ToPath();
                outline.AddPath(body.ToPath(line, scale));
                if (miters)
                {
                    Miters(outline, piece, half, pen.MiterLimit, blunt);
                }

                if (!piece.Closed)
                {
                    // The line's own caps go on its true ends; a dash cut short, by the pattern or a gap, gets the dash cap.
                    bool fromStart = !dashed || (!figure.Closed && Vector2.DistanceSquared(piece.Start, figure.Start) < 1e-6f);
                    bool toEnd = !dashed || (!figure.Closed && Vector2.DistanceSquared(piece.End, figure.End) < 1e-6f);
                    XpsCap first = !fromStart ? between : !gapStart ? start : dashed ? between : XpsCap.Flat;
                    XpsCap last = !toEnd ? between : !gapEnd ? end : dashed ? between : XpsCap.Flat;
                    Cap(outline, piece.Start, -piece.StartDirection(), half, first);
                    Cap(outline, piece.End, piece.EndDirection(), half, last);
                }
            }
        }

        return outline.ToPath(FillRule.NonZero);
    }

    /// <summary>A cap beyond the end of a line, <paramref name="direction"/> pointing away from the line.</summary>
    private static void Cap(PathBuilder outline, Vector2 at, Vector2 direction, float half, XpsCap cap)
    {
        Vector2 across = new Vector2(-direction.Y, direction.X) * half, along = direction * half;
        switch (cap)
        {
            case XpsCap.Square:
                Polygon(outline, [at + across, at + across + along, at - across + along, at - across]);
                break;
            case XpsCap.Triangle:
                Polygon(outline, [at + across, at + along, at - across]);
                break;
            case XpsCap.Round:
                // A half circle as two quarter arcs, from one side of the line to the other by way of the tip.
                const float K = 0.5522848f;
                Vector2 tip = at + along;
                if (Area([at + across, tip, at - across]) > 0 != Positive)
                {
                    across = -across;
                }

                outline.MoveTo(at + across);
                outline.CubicTo(at + across + (along * K), tip + (across * K), tip);
                outline.CubicTo(tip - (across * K), at - across + (along * K), at - across);
                outline.Close();
                break;
        }
    }

    /// <summary>Whether any corner's miter is longer than the limit times half the width.</summary>
    private static bool Exceeds(DrawingPath path, float limit, IReadOnlyList<Vector2> blunt)
    {
        foreach (Figure figure in Figures(path))
        {
            foreach ((Vector2 corner, Vector2 into, Vector2 outOf) in figure.Joins())
            {
                // The miter is 1 / cos(turn / 2) half widths long, and cos²(turn / 2) = (1 + cos turn) / 2.
                float most = blunt.Count > 0 && blunt.Contains(corner) ? 1 : limit;
                if ((1 + Vector2.Dot(into, outOf)) / 2 * most * most < 0.9999f)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The outer corner of each join: the two edges run on until they meet, cut off square to the bisector at the miter limit
    /// times half the width (ECMA-388 18.6.7.3).
    /// </summary>
    private static void Miters(PathBuilder outline, Figure figure, float half, float limit, IReadOnlyList<Vector2> blunt)
    {
        foreach ((Vector2 at, Vector2 into, Vector2 outOf) in figure.Joins())
        {
            float cross = (into.X * outOf.Y) - (into.Y * outOf.X);
            float turn = MathF.Atan2(MathF.Abs(cross), Vector2.Dot(into, outOf));
            if (turn < Straight)
            {
                continue;
            }

            float side = cross > 0 ? -1 : 1;
            Vector2 a = at + (new Vector2(-into.Y, into.X) * side * half), b = at + (new Vector2(-outOf.Y, outOf.X) * side * half);
            (float sin, float cos) = MathF.SinCos(turn / 2);
            float most = blunt.Count > 0 && blunt.Contains(at) ? 1 : limit;
            if (cos * most >= 1)
            {
                // The edges meet within the limit: the corner is half / cos along the bisector.
                Polygon(outline, [at, a, a + (into * (half * sin / cos)), b]);
            }
            else
            {
                float run = half * (most - cos) / sin;
                Polygon(outline, [at, a, a + (into * run), b - (outOf * run), b]);
            }
        }
    }

    private static void Polygon(PathBuilder outline, Span<Vector2> points)
    {
        if (Area(points) > 0 != Positive)
        {
            points.Reverse();
        }

        outline.AddPolygon(points, true);
    }

    private static float Area(ReadOnlySpan<Vector2> points)
    {
        float area = 0;
        for (int i = 0; i < points.Length; i++)
        {
            Vector2 a = points[i], b = points[(i + 1) % points.Length];
            area += (a.X * b.Y) - (b.X * a.Y);
        }

        return area;
    }

    private static List<Figure> Figures(DrawingPath path)
    {
        List<Figure> figures = [];
        Figure? figure = null;
        ReadOnlySpan<Vector2> points = path.Points;
        int p = 0;
        foreach (PathVerb verb in path.Verbs)
        {
            if (verb == PathVerb.Move)
            {
                figure = new Figure(points[p++]);
                figures.Add(figure);
            }
            else if (verb == PathVerb.Close)
            {
                figure!.Closed = true;
            }
            else
            {
                int count = verb switch { PathVerb.Line => 1, PathVerb.Quad => 2, _ => 3 };
                figure!.Segments.Add((verb, points[p], count > 1 ? points[p + 1] : default, count > 2 ? points[p + 2] : default));
                p += count;
            }
        }

        return figures;
    }

    private sealed class Figure(Vector2 start)
    {
        public Vector2 Start { get; } = start;

        public List<(PathVerb Verb, Vector2 A, Vector2 B, Vector2 C)> Segments { get; } = [];

        public bool Closed { get; set; }

        public Vector2 End => Segments.Count == 0 ? Start : Last(Segments[^1]);

        public DrawingPath ToPath()
        {
            PathBuilder path = new();
            path.MoveTo(Start);
            foreach ((PathVerb verb, Vector2 a, Vector2 b, Vector2 c) in Segments)
            {
                if (verb == PathVerb.Line)
                {
                    path.LineTo(a);
                }
                else if (verb == PathVerb.Quad)
                {
                    path.QuadTo(a, b);
                }
                else
                {
                    path.CubicTo(a, b, c);
                }
            }

            if (Closed)
            {
                path.Close();
            }

            return path.ToPath(FillRule.NonZero);
        }

        // A figure of no length has its caps along the x axis (18.6.8).
        public Vector2 StartDirection()
        {
            Vector2 from = Start;
            foreach ((PathVerb, Vector2, Vector2, Vector2) segment in Segments)
            {
                if (Tangents(from, segment) is { } tangents)
                {
                    return tangents.In;
                }

                from = Last(segment);
            }

            return Vector2.UnitX;
        }

        public Vector2 EndDirection()
        {
            for (int i = Segments.Count - 1; i >= 0; i--)
            {
                if (Tangents(i == 0 ? Start : Last(Segments[i - 1]), Segments[i]) is { } tangents)
                {
                    return tangents.Out;
                }
            }

            return Vector2.UnitX;
        }

        /// <summary>Where two segments meet, with the directions into and out of the corner; segments of no length do not count.</summary>
        public IEnumerable<(Vector2 At, Vector2 Into, Vector2 OutOf)> Joins()
        {
            Vector2 from = Start;
            Vector2? last = null, first = null;
            foreach ((PathVerb, Vector2, Vector2, Vector2) segment in Segments)
            {
                if (Tangents(from, segment) is { } tangents)
                {
                    if (last is { } into)
                    {
                        yield return (from, into, tangents.In);
                    }

                    first ??= tangents.In;
                    last = tangents.Out;
                }

                from = Last(segment);
            }

            if (Closed && last is { } end && first is { } begin)
            {
                // The closing line, when the figure does not already end where it began, and the corners at both its ends.
                if (Unit(Start - from) is { } closing)
                {
                    yield return (from, end, closing);
                    yield return (Start, closing, begin);
                }
                else
                {
                    yield return (Start, end, begin);
                }
            }
        }

        private static Vector2 Last((PathVerb Verb, Vector2 A, Vector2 B, Vector2 C) segment) =>
            segment.Verb switch { PathVerb.Line => segment.A, PathVerb.Quad => segment.B, _ => segment.C };

        private static (Vector2 In, Vector2 Out)? Tangents(Vector2 from, (PathVerb Verb, Vector2 A, Vector2 B, Vector2 C) segment)
        {
            (Vector2 a, Vector2 b, Vector2 to) = segment.Verb switch
            {
                PathVerb.Line => (segment.A, segment.A, segment.A),
                PathVerb.Quad => (segment.A, segment.A, segment.B),
                _ => (segment.A, segment.B, segment.C),
            };
            Vector2? into = Unit(a - from) ?? Unit(b - from) ?? Unit(to - from);
            Vector2? outOf = Unit(to - b) ?? Unit(to - a) ?? Unit(to - from);
            return into is { } i && outOf is { } o ? (i, o) : null;
        }

        private static Vector2? Unit(Vector2 v) => v.LengthSquared() > 1e-10f ? Vector2.Normalize(v) : null;
    }
}
