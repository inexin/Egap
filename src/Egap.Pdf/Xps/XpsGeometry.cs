using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;

using DrawingPath = Egami.Drawing.Path;

namespace Egap.Pdf.Xps;

/// <summary>
/// A geometry (ECMA-388 11.2) as the two paths PDF needs: what is filled (the figures with IsFilled, closed by filling) and
/// what is stroked (only the segments with IsStroked).
/// </summary>
internal sealed class XpsGeometry
{
    private readonly PathBuilder fill = new();
    private readonly PathBuilder stroke = new();

    // The figure being built: its stretches of stroked segments, and whether its first and last segments are among them.
    private readonly List<PathBuilder> runs = [];
    private PathBuilder? run;
    private Vector2 start;
    private Vector2 current;
    private bool filled = true;
    private bool whole = true;
    private bool segments;
    private bool startStroked;
    private bool length;

    private readonly List<(bool Start, bool End)> gaps = [];
    private List<Vector2>? dots;
    private List<bool>? closedDots;
    private List<Vector2>? blunt;

    /// <summary>What is filled.</summary>
    public DrawingPath Fill { get; private set; } = null!;

    /// <summary>What is stroked.</summary>
    public DrawingPath Stroke { get; private set; } = null!;

    /// <summary>
    /// For each figure of <see cref="Stroke"/>, whether it starts and whether it ends beside a segment that is not stroked,
    /// where no line cap goes (ECMA-388 18.6.5).
    /// </summary>
    public IReadOnlyList<(bool Start, bool End)> Gaps => gaps;

    /// <summary>The figures of no length, which show as their caps, or a dot when closed (ECMA-388 18.6.8).</summary>
    public IEnumerable<(Vector2 At, bool Closed)> Dots => dots is null ? [] : dots.Zip(closedDots!);

    /// <summary>How many <see cref="Dots"/> there are.</summary>
    public int DotCount => dots?.Count ?? 0;

    /// <summary>The corners with a segment of no length in them, whose miters are cut at 1 (ECMA-388 18.6.7.3).</summary>
    public IReadOnlyList<Vector2> Blunt => blunt ?? [];

    /// <summary>
    /// A geometry in abbreviated syntax (ECMA-388 11.2.3). Parsing stops at the first thing that is not in the syntax, and
    /// what came before it is kept.
    /// </summary>
    /// <param name="data">The text.</param>
    /// <param name="valid">Whether all of it was read.</param>
    public static XpsGeometry Parse(string data, out bool valid)
    {
        XpsGeometry geometry = new();
        FillRule rule = geometry.Read(data, out valid);
        geometry.Finish(rule, Matrix3x2.Identity);
        return geometry;
    }

    /// <summary>A <c>PathGeometry</c> element (ECMA-388 11.2.1.1).</summary>
    public static XpsGeometry FromElement(XElement element, Matrix3x2 transform, out bool valid)
    {
        XpsGeometry geometry = new();
        valid = true;
        FillRule rule = (string?)element.Attribute("FillRule") == "NonZero" ? FillRule.NonZero : FillRule.EvenOdd;
        if ((string?)element.Attribute("Figures") is { } figures)
        {
            geometry.Read(figures, out valid);
        }

        foreach (XElement figure in element.Elements().Where(e => e.Name.LocalName == "PathFigure"))
        {
            valid &= geometry.Figure(figure);
        }

        geometry.Finish(rule, transform);
        return geometry;
    }

    private void Finish(FillRule rule, Matrix3x2 transform)
    {
        EndFigure(closed: false);
        for (int i = 0; i < (dots?.Count ?? 0); i++)
        {
            dots![i] = Vector2.Transform(dots[i], transform);
        }

        for (int i = 0; i < (blunt?.Count ?? 0); i++)
        {
            blunt![i] = Vector2.Transform(blunt[i], transform);
        }

        Fill = fill.ToPath(rule);
        Stroke = stroke.ToPath(rule);
        if (!transform.IsIdentity)
        {
            // A geometry's own transform moves its points, not the width of its stroke (14.4.5).
            Fill = Fill.Transform(transform);
            Stroke = Stroke.Transform(transform);
        }
    }

    private bool Figure(XElement figure)
    {
        if (Point((string?)figure.Attribute("StartPoint")) is not { } at)
        {
            return false;
        }

        Move(at, XpsValues.Boolean(figure, "IsFilled", true));
        foreach (XElement segment in figure.Elements())
        {
            bool stroked = XpsValues.Boolean(segment, "IsStroked", true);
            if (segment.Name.LocalName == "ArcSegment")
            {
                double[]? size = XpsValues.Numbers((string?)segment.Attribute("Size"), 2);
                if (size is null || Point((string?)segment.Attribute("Point")) is not { } end || size[0] < 0 || size[1] < 0
                    || !XpsValues.TryNumber((string?)segment.Attribute("RotationAngle"), out double angle))
                {
                    return false;
                }

                Arc(new Vector2((float)size[0], (float)size[1]), (float)(angle % 360), XpsValues.Boolean(segment, "IsLargeArc", false),
                    (string?)segment.Attribute("SweepDirection") == "Clockwise", end, stroked);
                continue;
            }

            if (Points((string?)segment.Attribute("Points")) is not { } points)
            {
                return false;
            }

            switch (segment.Name.LocalName)
            {
                case "PolyLineSegment":
                    foreach (Vector2 p in points)
                    {
                        Line(p, stroked);
                    }

                    break;
                case "PolyBezierSegment" when points.Count % 3 == 0:
                    for (int i = 0; i < points.Count; i += 3)
                    {
                        Cubic(points[i], points[i + 1], points[i + 2], stroked);
                    }

                    break;
                case "PolyQuadraticBezierSegment" when points.Count % 2 == 0:
                    for (int i = 0; i < points.Count; i += 2)
                    {
                        Quad(points[i], points[i + 1], stroked);
                    }

                    break;
                default:
                    return false;
            }
        }

        if (XpsValues.Boolean(figure, "IsClosed", false))
        {
            Close();
        }

        return true;
    }

    private static Vector2? Point(string? text) => XpsValues.Numbers(text, 2) is { } p ? new Vector2((float)p[0], (float)p[1]) : null;

    private static List<Vector2>? Points(string? text)
    {
        if (text is null)
        {
            return null;
        }

        Scanner scanner = new(text);
        List<Vector2> points = [];
        while (!scanner.AtEnd)
        {
            if (!scanner.TryPoint(out Vector2 p))
            {
                return null;
            }

            points.Add(p);
        }

        return points;
    }

    private void Move(Vector2 to, bool isFilled)
    {
        EndFigure(closed: false);
        start = current = to;
        filled = isFilled;
        if (filled)
        {
            fill.MoveTo(to);
        }
    }

    /// <summary>Puts the stroke's pen at the current point before a stroked segment, or lifts it over one that is not.</summary>
    private bool Pen(bool stroked)
    {
        if (!segments)
        {
            segments = true;
            startStroked = stroked;
        }

        if (!stroked)
        {
            run = null;
            whole = false;
            return false;
        }

        if (run is null)
        {
            run = new PathBuilder();
            run.MoveTo(current);
            runs.Add(run);
        }

        return true;
    }

    /// <summary>A segment of no length is not drawn, and blunts the corner it sits in (18.6.8, 18.6.7.3).</summary>
    private void Nothing(bool stroked)
    {
        if (stroked && blunt is not { Count: >= 1000 })
        {
            (blunt ??= []).Add(current);
        }
    }

    private void Line(Vector2 to, bool stroked)
    {
        if (Pen(stroked))
        {
            if (to != current)
            {
                run!.LineTo(to);
                length = true;
            }
            else
            {
                Nothing(stroked);
            }
        }

        if (filled)
        {
            fill.LineTo(to);
        }

        current = to;
    }

    private void Cubic(Vector2 c1, Vector2 c2, Vector2 to, bool stroked)
    {
        if (Pen(stroked))
        {
            if (to != current || c1 != current || c2 != current)
            {
                run!.CubicTo(c1, c2, to);
                length = true;
            }
            else
            {
                Nothing(stroked);
            }
        }

        if (filled)
        {
            fill.CubicTo(c1, c2, to);
        }

        current = to;
    }

    private void Quad(Vector2 control, Vector2 to, bool stroked)
    {
        if (Pen(stroked))
        {
            if (to != current || control != current)
            {
                run!.QuadTo(control, to);
                length = true;
            }
            else
            {
                Nothing(stroked);
            }
        }

        if (filled)
        {
            fill.QuadTo(control, to);
        }

        current = to;
    }

    private void Arc(Vector2 radii, float rotation, bool large, bool clockwise, Vector2 to, bool stroked)
    {
        // An arc to where it starts is left out; one with a zero radius is a line (11.2.2.2.1).
        if (to == current)
        {
            return;
        }

        if (radii.X == 0 || radii.Y == 0)
        {
            Line(to, stroked);
            return;
        }

        if (Pen(stroked))
        {
            run!.ArcTo(radii, rotation, large, clockwise, to);
            length = true;
        }

        if (filled)
        {
            fill.ArcTo(radii, rotation, large, clockwise, to);
        }

        current = to;
    }

    private void Close()
    {
        if (filled)
        {
            fill.Close();
        }

        EndFigure(closed: true);
        current = start;
    }

    /// <summary>Writes the figure's stroked stretches to the stroke, and starts over.</summary>
    private void EndFigure(bool closed)
    {
        bool endStroked = run is not null;
        if (closed)
        {
            if (whole && run is not null)
            {
                run.Close();
                endStroked = false;
            }
            else if (current != start)
            {
                // With a gap in the figure, the closing segment is one more stroked line.
                Pen(true);
                run!.LineTo(start);
                length = true;
                endStroked = true;
            }
            else
            {
                endStroked = run is not null;
            }
        }

        if (runs.Count > 0 && !length)
        {
            (dots ??= []).Add(start);
            (closedDots ??= []).Add(closed);
        }
        else if (runs.Count > 0)
        {
            // A closed figure goes on round through its start, so what ends there and what begins there are one stretch.
            bool round = closed && !whole && startStroked && endStroked;
            if (round && runs.Count > 1)
            {
                Continue(runs[^1], runs[0].ToPath(FillRule.NonZero));
                runs.RemoveAt(0);
            }

            for (int i = 0; i < runs.Count; i++)
            {
                DrawingPath stretch = runs[i].ToPath(FillRule.NonZero);
                if (stretch.Verbs.Length < 2)
                {
                    continue;
                }

                stroke.AddPath(stretch);
                gaps.Add(closed
                    ? (!whole, !whole)
                    : (i > 0 || !startStroked, i < runs.Count - 1 || !endStroked));
            }
        }

        runs.Clear();
        run = null;
        whole = true;
        segments = false;
        startStroked = false;
        length = false;
    }

    /// <summary>Adds a figure's segments to the end of another that stops where it starts.</summary>
    private static void Continue(PathBuilder to, DrawingPath from)
    {
        ReadOnlySpan<Vector2> points = from.Points;
        int p = 1;
        foreach (PathVerb verb in from.Verbs)
        {
            switch (verb)
            {
                case PathVerb.Line:
                    to.LineTo(points[p++]);
                    break;
                case PathVerb.Quad:
                    to.QuadTo(points[p], points[p + 1]);
                    p += 2;
                    break;
                case PathVerb.Cubic:
                    to.CubicTo(points[p], points[p + 1], points[p + 2]);
                    p += 3;
                    break;
            }
        }
    }

    private FillRule Read(string data, out bool valid)
    {
        Scanner scanner = new(data);
        FillRule rule = FillRule.EvenOdd;
        valid = true;
        if (scanner.TryCommand(out char first))
        {
            if (first == 'F')
            {
                if (!scanner.TryNumber(out double f) || f is not (0 or 1))
                {
                    valid = false;
                    return rule;
                }

                rule = f == 1 ? FillRule.NonZero : FillRule.EvenOdd;
            }
            else
            {
                scanner.Back();
            }
        }

        char command = '\0';
        bool closed = false;
        bool moved = false;
        Vector2? control = null;
        while (!scanner.AtEnd)
        {
            if (scanner.TryCommand(out char next))
            {
                command = next;
            }
            else if (command is '\0' or 'Z' or 'z')
            {
                valid = false;
                break;
            }

            bool relative = char.IsLower(command);
            Vector2 origin = relative ? current : Vector2.Zero;
            char kind = char.ToUpperInvariant(command);
            if (!moved && kind != 'M')
            {
                // The first figure must begin with a Move (M4.8).
                valid = false;
                break;
            }

            if (closed && kind is not ('M' or 'Z'))
            {
                // Drawing on after Z starts a new figure where the closed one started.
                Move(current, true);
                closed = false;
            }

            Vector2 a = default, b = default, c = default;
            switch (kind)
            {
                case 'M' when scanner.TryPoint(out a):
                    Move(origin + a, true);
                    moved = true;
                    closed = false;

                    // Further points after a Move's are lines.
                    command = relative ? 'l' : 'L';
                    break;
                case 'L' when scanner.TryPoint(out a):
                    Line(origin + a, true);
                    break;
                case 'H' when scanner.TryNumber(out double x):
                    Line(new Vector2((float)x + origin.X, current.Y), true);
                    break;
                case 'V' when scanner.TryNumber(out double y):
                    Line(new Vector2(current.X, (float)y + origin.Y), true);
                    break;
                case 'C' when scanner.TryPoint(out a) && scanner.TryPoint(out b) && scanner.TryPoint(out c):
                    Cubic(origin + a, origin + b, origin + c, true);
                    control = origin + b;
                    continue;
                case 'S' when scanner.TryPoint(out b) && scanner.TryPoint(out c):
                    Vector2 mirrored = control is { } previous ? (2 * current) - previous : current;
                    Cubic(mirrored, origin + b, origin + c, true);
                    control = origin + b;
                    continue;
                case 'Q' when scanner.TryPoint(out a) && scanner.TryPoint(out b):
                    Quad(origin + a, origin + b, true);
                    break;
                case 'A' when scanner.TryPoint(out a) && scanner.TryNumber(out double angle) && scanner.TryNumber(out double large) && scanner.TryNumber(out double sweep) && scanner.TryPoint(out b):
                    Arc(Vector2.Abs(a), (float)(angle % 360), large != 0, sweep != 0, origin + b, true);
                    break;
                case 'Z':
                    Close();
                    closed = true;
                    break;
                default:
                    valid = false;
                    return rule;
            }

            control = null;
        }

        return rule;
    }

    /// <summary>Reads commands and numbers, separated by white space and commas, or by nothing where a sign or point tells.</summary>
    private ref struct Scanner(string text)
    {
        private int at;
        private int before;

        public bool AtEnd
        {
            get
            {
                Skip();
                return at >= text.Length;
            }
        }

        private void Skip()
        {
            while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == ','))
            {
                at++;
            }
        }

        public bool TryCommand(out char command)
        {
            Skip();
            command = at < text.Length ? text[at] : '\0';
            if (!char.IsAsciiLetter(command))
            {
                return false;
            }

            before = at++;
            return true;
        }

        public void Back() => at = before;

        public bool TryNumber(out double value)
        {
            Skip();
            int start = at;
            if (at < text.Length && text[at] is '+' or '-')
            {
                at++;
            }

            while (at < text.Length && char.IsAsciiDigit(text[at]))
            {
                at++;
            }

            if (at < text.Length && text[at] == '.')
            {
                at++;
                while (at < text.Length && char.IsAsciiDigit(text[at]))
                {
                    at++;
                }
            }

            if (at < text.Length - 1 && text[at] is 'e' or 'E' && (char.IsAsciiDigit(text[at + 1]) || text[at + 1] is '+' or '-'))
            {
                at += 2;
                while (at < text.Length && char.IsAsciiDigit(text[at]))
                {
                    at++;
                }
            }

            return XpsValues.TryNumber(text[start..at], out value);
        }

        public bool TryPoint(out Vector2 point)
        {
            bool ok = TryNumber(out double x);
            ok &= TryNumber(out double y);
            point = new Vector2((float)x, (float)y);
            return ok;
        }
    }
}
