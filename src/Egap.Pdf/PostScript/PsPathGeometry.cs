using System.Numerics;

using Egami.Drawing;

namespace Egap.Pdf.PostScript;

/// <summary>Path geometry for the path operators: flattening, reversing, and the trip through Egami.Drawing for outlines and clips.</summary>
internal static class PsPathGeometry
{
    /// <summary>The most lines one curve is flattened into.</summary>
    public const int MaxFlattenSegments = 1000;

    /// <summary>How many lines flatten a curve to within <paramref name="tolerance"/> (the flatness, in device units).</summary>
    public static int FlattenCount(ReadOnlySpan<double> p, int k, double x0, double y0, double tolerance)
    {
        double ddx1 = x0 - (2 * p[k]) + p[k + 2], ddy1 = y0 - (2 * p[k + 1]) + p[k + 3];
        double ddx2 = p[k] - (2 * p[k + 2]) + p[k + 4], ddy2 = p[k + 1] - (2 * p[k + 3]) + p[k + 5];
        double dd = Math.Max(Math.Sqrt((ddx1 * ddx1) + (ddy1 * ddy1)), Math.Sqrt((ddx2 * ddx2) + (ddy2 * ddy2)));
        double n = Math.Ceiling(Math.Sqrt(0.75 * dd / Math.Max(tolerance, 0.01)));
        return double.IsFinite(n) ? (int)Math.Clamp(n, 1, MaxFlattenSegments) : MaxFlattenSegments;
    }

    /// <summary>The points <see cref="Flatten"/> would make, counted without making them.</summary>
    public static long FlattenedPoints(PsPath path, double tolerance)
    {
        ReadOnlySpan<double> p = path.Points;
        int k = 0;
        double x = 0, y = 0, startX = 0, startY = 0;
        long points = 0;
        foreach (PsPathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PsPathVerb.Move:
                    (x, y) = (startX, startY) = (p[k], p[k + 1]);
                    k += 2;
                    points++;
                    break;
                case PsPathVerb.Line:
                    (x, y) = (p[k], p[k + 1]);
                    k += 2;
                    points++;
                    break;
                case PsPathVerb.Curve:
                    points += FlattenCount(p, k, x, y, tolerance);
                    (x, y) = (p[k + 4], p[k + 5]);
                    k += 6;
                    break;
                default:
                    (x, y) = (startX, startY);
                    break;
            }
        }

        return points;
    }

    /// <summary>The path with every curve replaced by lines within <paramref name="tolerance"/> device units.</summary>
    public static PsPath Flatten(PsPath path, double tolerance)
    {
        PsPath result = new();
        ReadOnlySpan<double> p = path.Points;
        int k = 0;
        double x = 0, y = 0;
        foreach (PsPathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PsPathVerb.Move:
                    result.MoveTo(x = p[k], y = p[k + 1]);
                    k += 2;
                    break;
                case PsPathVerb.Line:
                    result.LineTo(x = p[k], y = p[k + 1]);
                    k += 2;
                    break;
                case PsPathVerb.Curve:
                    {
                        int n = FlattenCount(p, k, x, y, tolerance);
                        for (int i = 1; i <= n; i++)
                        {
                            double t = (double)i / n, u = 1 - t;
                            double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
                            result.LineTo((a * x) + (b * p[k]) + (c * p[k + 2]) + (d * p[k + 4]), (a * y) + (b * p[k + 1]) + (c * p[k + 3]) + (d * p[k + 5]));
                        }

                        x = p[k + 4];
                        y = p[k + 5];
                        k += 6;
                        break;
                    }

                default:
                    result.ClosePath();
                    (x, y) = (result.CurrentX, result.CurrentY);
                    break;
            }
        }

        KeepCurrentPoint(path, result);
        return result;
    }

    /// <summary>The path with every subpath running the other way (PLRM 8.2, reversepath).</summary>
    public static PsPath Reverse(PsPath path)
    {
        PsPath result = new();
        ReadOnlySpan<PsPathVerb> verbs = path.Verbs;
        ReadOnlySpan<double> p = path.Points;
        int v = 0, k = 0;
        while (v < verbs.Length)
        {
            // One subpath: a move, then segments, perhaps a close.
            int startVerb = v;
            v++;
            k += 2;
            while (v < verbs.Length && verbs[v] is PsPathVerb.Line or PsPathVerb.Curve)
            {
                k += verbs[v] == PsPathVerb.Line ? 2 : 6;
                v++;
            }

            bool closed = v < verbs.Length && verbs[v] == PsPathVerb.Close;
            int endVerb = v;
            if (closed)
            {
                v++;
            }

            result.MoveTo(p[k - 2], p[k - 1]);
            int q = k;
            for (int i = endVerb - 1; i > startVerb; i--)
            {
                if (verbs[i] == PsPathVerb.Line)
                {
                    q -= 2;
                    result.LineTo(p[q - 2], p[q - 1]);
                }
                else
                {
                    q -= 6;
                    result.CurveTo(p[q + 2], p[q + 3], p[q], p[q + 1], p[q - 2], p[q - 1]);
                }
            }

            if (closed)
            {
                result.ClosePath();
            }

        }

        KeepCurrentPoint(path, result);
        return result;
    }

    /// <summary>A path that is only a current point (a lone moveto leaves no segment once flattened) keeps it.</summary>
    private static void KeepCurrentPoint(PsPath source, PsPath result)
    {
        if (result.IsEmpty && source.HasCurrentPoint)
        {
            result.MoveTo(source.CurrentX, source.CurrentY);
        }
    }

    /// <summary>The path in Egami.Drawing's form, each point through <paramref name="matrix"/>; null when a point does not fit a float.</summary>
    public static Egami.Drawing.Path? ToDrawing(PsPath path, in PsMatrix matrix, bool evenOdd)
    {
        PathBuilder builder = new();
        ReadOnlySpan<double> p = path.Points;
        int k = 0;
        foreach (PsPathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PsPathVerb.Move:
                    builder.MoveTo(Point(matrix, p[k], p[k + 1]));
                    k += 2;
                    break;
                case PsPathVerb.Line:
                    builder.LineTo(Point(matrix, p[k], p[k + 1]));
                    k += 2;
                    break;
                case PsPathVerb.Curve:
                    builder.CubicTo(Point(matrix, p[k], p[k + 1]), Point(matrix, p[k + 2], p[k + 3]), Point(matrix, p[k + 4], p[k + 5]));
                    k += 6;
                    break;
                default:
                    builder.Close();
                    break;
            }
        }

        try
        {
            return builder.ToPath(evenOdd ? FillRule.EvenOdd : FillRule.NonZero);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static Vector2 Point(in PsMatrix m, double x, double y)
    {
        (double tx, double ty) = m.Transform(x, y);
        return new Vector2((float)tx, (float)ty);
    }

    /// <summary>A path of Egami.Drawing's, each point through <paramref name="matrix"/>, as a PostScript path (quadratics raised to cubics).</summary>
    public static PsPath FromDrawing(Egami.Drawing.Path path, in PsMatrix matrix)
    {
        PsPath result = new();
        ReadOnlySpan<Vector2> points = path.Points;
        int k = 0;
        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.Move:
                    {
                        (double x, double y) = matrix.Transform(points[k].X, points[k].Y);
                        result.MoveTo(x, y);
                        k++;
                        break;
                    }

                case PathVerb.Line:
                    {
                        (double x, double y) = matrix.Transform(points[k].X, points[k].Y);
                        result.LineTo(x, y);
                        k++;
                        break;
                    }

                case PathVerb.Quad:
                    {
                        Vector2 start = k > 0 ? points[k - 1] : points[k];
                        Vector2 c1 = start + ((points[k] - start) * (2f / 3));
                        Vector2 c2 = points[k + 1] + ((points[k] - points[k + 1]) * (2f / 3));
                        (double x1, double y1) = matrix.Transform(c1.X, c1.Y);
                        (double x2, double y2) = matrix.Transform(c2.X, c2.Y);
                        (double x3, double y3) = matrix.Transform(points[k + 1].X, points[k + 1].Y);
                        result.CurveTo(x1, y1, x2, y2, x3, y3);
                        k += 2;
                        break;
                    }

                case PathVerb.Cubic:
                    {
                        (double x1, double y1) = matrix.Transform(points[k].X, points[k].Y);
                        (double x2, double y2) = matrix.Transform(points[k + 1].X, points[k + 1].Y);
                        (double x3, double y3) = matrix.Transform(points[k + 2].X, points[k + 2].Y);
                        result.CurveTo(x1, y1, x2, y2, x3, y3);
                        k += 3;
                        break;
                    }

                default:
                    result.ClosePath();
                    break;
            }
        }

        return result;
    }

    /// <summary>The total length of the path's control polygons in device units, an upper bound of its length.</summary>
    public static double PolygonLength(PsPath path)
    {
        ReadOnlySpan<double> p = path.Points;
        double length = 0;
        for (int i = 2; i < p.Length; i += 2)
        {
            length += Math.Sqrt(((p[i] - p[i - 2]) * (p[i] - p[i - 2])) + ((p[i + 1] - p[i - 1]) * (p[i + 1] - p[i - 1])));
        }

        return length;
    }

    /// <summary>Whether the path is one axis-aligned rectangle, and which.</summary>
    public static bool IsRectangle(PsPath path, out double x0, out double y0, out double x1, out double y1)
    {
        x0 = y0 = x1 = y1 = 0;
        ReadOnlySpan<PsPathVerb> v = path.Verbs;
        int lines = v.Length >= 4 && v[0] == PsPathVerb.Move ? v.Length - 1 - (v[^1] == PsPathVerb.Close ? 1 : 0) : -1;
        if (lines is not (3 or 4))
        {
            return false;
        }

        for (int i = 1; i <= lines; i++)
        {
            if (v[i] != PsPathVerb.Line)
            {
                return false;
            }
        }

        ReadOnlySpan<double> p = path.Points;
        if (lines == 4 && (p[8] != p[0] || p[9] != p[1]))
        {
            return false;
        }

        // Edges alternate horizontal and vertical, starting with either.
        bool horizontalFirst = p[1] == p[3] && p[2] == p[4] && p[5] == p[7] && p[6] == p[0];
        bool verticalFirst = p[0] == p[2] && p[3] == p[5] && p[4] == p[6] && p[7] == p[1];
        if (!horizontalFirst && !verticalFirst)
        {
            return false;
        }

        x0 = Math.Min(Math.Min(p[0], p[2]), p[4]);
        x1 = Math.Max(Math.Max(p[0], p[2]), p[4]);
        y0 = Math.Min(Math.Min(p[1], p[3]), p[5]);
        y1 = Math.Max(Math.Max(p[1], p[3]), p[5]);
        return true;
    }

    /// <summary>A closed rectangle path.</summary>
    public static PsPath Rectangle(double x0, double y0, double x1, double y1)
    {
        PsPath path = new();
        path.MoveTo(x0, y0);
        path.LineTo(x1, y0);
        path.LineTo(x1, y1);
        path.LineTo(x0, y1);
        path.ClosePath();
        return path;
    }
}
