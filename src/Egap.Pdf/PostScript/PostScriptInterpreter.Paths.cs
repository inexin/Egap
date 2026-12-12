using Egami.Drawing;

namespace Egap.Pdf.PostScript;

/// <summary>Path construction, the clipping path, user paths and insideness testing (PLRM 4.4, 4.6; operators in 8.1).</summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>Arcs sweeping more than this many degrees are reduced by whole pairs of turns, which draw the same.</summary>
    private const double MaxArcSweep = 1080;

    private void InstallPathOperators()
    {
        Define("newpath", static ip => ip.NewPath());
        Define("currentpoint", static ip => ip.CurrentPoint());
        Define("moveto", static ip => ip.MoveTo(relative: false));
        Define("rmoveto", static ip => ip.MoveTo(relative: true));
        Define("lineto", static ip => ip.LineTo(relative: false));
        Define("rlineto", static ip => ip.LineTo(relative: true));
        Define("curveto", static ip => ip.CurveTo(relative: false));
        Define("rcurveto", static ip => ip.CurveTo(relative: true));
        Define("closepath", static ip =>
        {
            ip.graphics.WritablePath().ClosePath();
            return PsError.None;
        });
        Define("arc", static ip => ip.ArcOperator(clockwise: false));
        Define("arcn", static ip => ip.ArcOperator(clockwise: true));
        Define("arct", static ip => ip.ArcTangent(returnPoints: false));
        Define("arcto", static ip => ip.ArcTangent(returnPoints: true));
        Define("flattenpath", static ip => ip.ReplacePath(PsPathGeometry.Flatten(ip.graphics.Path, ip.graphics.Flatness)));
        Define("reversepath", static ip => ip.ReplacePath(PsPathGeometry.Reverse(ip.graphics.Path)));
        Define("strokepath", static ip => ip.StrokePath());
        Define("charpath", static ip => ip.CharPath());
        Define("clippath", static ip => ip.ReplacePath(ip.ClipAsPath(ip.graphics.Clip)));
        Define("setbbox", static ip => ip.SetBoundingBox());
        Define("pathbbox", static ip => ip.PathBoundingBox());
        Define("pathforall", static ip => ip.PathForAll());
        Define("initclip", static ip =>
        {
            ip.graphics.Clip = null;
            return PsError.None;
        });
        Define("clip", static ip => ip.ClipOperator(evenOdd: false));
        Define("eoclip", static ip => ip.ClipOperator(evenOdd: true));
        Define("rectclip", static ip => ip.RectClip());
        Define("upath", static ip => ip.UPath());
        Define("uappend", static ip => ip.UAppend());
        Define("ucache", static _ => PsError.None);
        Define("infill", static ip => ip.Inside(fill: true, evenOdd: false, user: false));
        Define("ineofill", static ip => ip.Inside(fill: true, evenOdd: true, user: false));
        Define("inufill", static ip => ip.Inside(fill: true, evenOdd: false, user: true));
        Define("inueofill", static ip => ip.Inside(fill: true, evenOdd: true, user: true));
        Define("instroke", static ip => ip.Inside(fill: false, evenOdd: false, user: false));
        Define("inustroke", static ip => ip.Inside(fill: false, evenOdd: false, user: true));
    }

    /// <summary>Empties the current path.</summary>
    public PsError NewPath()
    {
        graphics.Path = new PsPath();
        graphics.PathShared = false;
        return PsError.None;
    }

    private PsError ReplacePath(PsPath path)
    {
        Charge(path.PointCount);
        if (path.PointCount > limits.MaxPathPoints)
        {
            return PsError.LimitCheck;
        }

        graphics.Path = path;
        graphics.PathShared = false;
        return PsError.None;
    }

    /// <summary>Checks the stack holds <paramref name="count"/> numbers and reads them, deepest first.</summary>
    private PsError PeekNumbers(int count, Span<double> values, int above = 0)
    {
        if (operandCount < count + above)
        {
            return PsError.StackUnderflow;
        }

        for (int i = 0; i < count; i++)
        {
            ref PsObject o = ref Peek(count - 1 - i + above);
            if (!o.IsNumber)
            {
                return PsError.TypeCheck;
            }

            values[i] = o.NumberValue;
        }

        return PsError.None;
    }

    /// <summary>Checks the path may grow by <paramref name="points"/> points.</summary>
    private PsError PathRoom(int points)
    {
        Charge(points);
        return graphics.Path.PointCount + points > limits.MaxPathPoints ? PsError.LimitCheck : PsError.None;
    }

    private PsError CurrentPoint()
    {
        PsPath path = graphics.Path;
        if (!path.HasCurrentPoint)
        {
            return PsError.NoCurrentPoint;
        }

        if (!graphics.Matrix.TryInvert(out PsMatrix inverse))
        {
            return PsError.UndefinedResult;
        }

        if (!HasRoom(2))
        {
            return PsError.StackOverflow;
        }

        (double x, double y) = inverse.Transform(path.CurrentX, path.CurrentY);
        Push(PsObject.Real(x));
        Push(PsObject.Real(y));
        return PsError.None;
    }

    /// <summary>Transforms an operand point: user space by the CTM, or for a relative operator a distance added to the current point.</summary>
    private PsError DevicePoint(double x, double y, bool relative, out double dx, out double dy)
    {
        PsError error;
        if (relative)
        {
            (double ddx, double ddy) = graphics.Matrix.TransformDistance(x, y);
            dx = graphics.Path.CurrentX + ddx;
            dy = graphics.Path.CurrentY + ddy;
            error = FitsReal(dx) && FitsReal(dy) ? PsError.None : PsError.LimitCheck;
        }
        else
        {
            error = ToDevice(x, y, out dx, out dy);
        }

        // A point outside a box setbbox set is a rangecheck (PLRM 8.2, setbbox); the box is widened by a hundredth of a
        // device unit for rounding.
        if (error == PsError.None && graphics.Path.Box is { } box
            && (dx < box.X0 - BoxSlack || dx > box.X1 + BoxSlack || dy < box.Y0 - BoxSlack || dy > box.Y1 + BoxSlack))
        {
            error = PsError.RangeCheck;
        }

        return error;
    }

    private const double BoxSlack = 0.01;

    private PsError MoveTo(bool relative)
    {
        Span<double> v = stackalloc double[2];
        PsError error = PeekNumbers(2, v);
        if (error != PsError.None)
        {
            return error;
        }

        if (relative && !graphics.Path.HasCurrentPoint)
        {
            return PsError.NoCurrentPoint;
        }

        error = DevicePoint(v[0], v[1], relative, out double x, out double y);
        if (error == PsError.None)
        {
            error = PathRoom(1);
        }

        if (error != PsError.None)
        {
            return error;
        }

        graphics.WritablePath().MoveTo(x, y);
        Pop(2);
        return PsError.None;
    }

    private PsError LineTo(bool relative)
    {
        Span<double> v = stackalloc double[2];
        PsError error = PeekNumbers(2, v);
        if (error != PsError.None)
        {
            return error;
        }

        if (!graphics.Path.HasCurrentPoint)
        {
            return PsError.NoCurrentPoint;
        }

        error = DevicePoint(v[0], v[1], relative, out double x, out double y);
        if (error == PsError.None)
        {
            error = PathRoom(2);
        }

        if (error != PsError.None)
        {
            return error;
        }

        graphics.WritablePath().LineTo(x, y);
        Pop(2);
        return PsError.None;
    }

    private PsError CurveTo(bool relative)
    {
        Span<double> v = stackalloc double[6];
        PsError error = PeekNumbers(6, v);
        if (error != PsError.None)
        {
            return error;
        }

        if (!graphics.Path.HasCurrentPoint)
        {
            return PsError.NoCurrentPoint;
        }

        Span<double> d = stackalloc double[6];
        for (int i = 0; i < 6 && error == PsError.None; i += 2)
        {
            error = DevicePoint(v[i], v[i + 1], relative, out d[i], out d[i + 1]);
        }

        if (error == PsError.None)
        {
            error = PathRoom(4);
        }

        if (error != PsError.None)
        {
            return error;
        }

        graphics.WritablePath().CurveTo(d[0], d[1], d[2], d[3], d[4], d[5]);
        Pop(6);
        return PsError.None;
    }

    private PsError ArcOperator(bool clockwise)
    {
        Span<double> v = stackalloc double[5];
        PsError error = PeekNumbers(5, v);
        if (error != PsError.None)
        {
            return error;
        }

        double sweep = v[4] - v[3];
        if (!double.IsFinite(sweep))
        {
            return PsError.RangeCheck;
        }

        // arc runs counterclockwise: angle2 is raised by turns until it is at least angle1; arcn the other way (PLRM 8.2).
        if (!clockwise)
        {
            if (sweep < 0)
            {
                sweep = Math.IEEERemainder(sweep, 360);
                if (sweep < 0)
                {
                    sweep += 360;
                }
            }
            else if (sweep > MaxArcSweep)
            {
                sweep -= 720 * Math.Floor((sweep - 360) / 720);
            }
        }
        else if (sweep > 0)
        {
            sweep = Math.IEEERemainder(sweep, 360);
            if (sweep > 0)
            {
                sweep -= 360;
            }
        }
        else if (sweep < -MaxArcSweep)
        {
            sweep += 720 * Math.Floor((-sweep - 360) / 720);
        }

        error = AppendArc(v[0], v[1], v[2], v[3], sweep, connect: true);
        if (error == PsError.None)
        {
            Pop(5);
        }

        return error;
    }

    /// <summary>
    /// Appends an arc of the circle at (<paramref name="cx"/>, <paramref name="cy"/>) in user space, from
    /// <paramref name="startDegrees"/> through <paramref name="sweepDegrees"/> (positive counterclockwise), as at most four
    /// Bézier curves a turn, joined to the current point by a line when there is one.
    /// </summary>
    private PsError AppendArc(double cx, double cy, double r, double startDegrees, double sweepDegrees, bool connect)
    {
        int segments = (int)Math.Ceiling(Math.Abs(sweepDegrees) / 90);
        PsError error = PathRoom(2 + (segments * 3));
        if (error != PsError.None)
        {
            return error;
        }

        (double sin, double cos) = SinCosDegrees(startDegrees);
        error = ToDevice(cx + (r * cos), cy + (r * sin), out double sx, out double sy);
        if (error != PsError.None)
        {
            return error;
        }

        Span<double> d = stackalloc double[6 * Math.Max(segments, 1)];
        double step = segments > 0 ? sweepDegrees / segments : 0;
        double k = 4.0 / 3.0 * Math.Tan(step * Math.PI / 720);
        for (int i = 0; i < segments; i++)
        {
            (double s0, double c0) = SinCosDegrees(startDegrees + (step * i));
            (double s1, double c1) = SinCosDegrees(i == segments - 1 ? startDegrees + sweepDegrees : startDegrees + (step * (i + 1)));
            error = ToDevice(cx + (r * (c0 - (k * s0))), cy + (r * (s0 + (k * c0))), out d[i * 6], out d[(i * 6) + 1]);
            if (error == PsError.None)
            {
                error = ToDevice(cx + (r * (c1 + (k * s1))), cy + (r * (s1 - (k * c1))), out d[(i * 6) + 2], out d[(i * 6) + 3]);
            }

            if (error == PsError.None)
            {
                error = ToDevice(cx + (r * c1), cy + (r * s1), out d[(i * 6) + 4], out d[(i * 6) + 5]);
            }

            if (error != PsError.None)
            {
                return error;
            }
        }

        PsPath path = graphics.WritablePath();
        if (connect && path.HasCurrentPoint)
        {
            path.LineTo(sx, sy);
        }
        else
        {
            path.MoveTo(sx, sy);
        }

        for (int i = 0; i < segments; i++)
        {
            path.CurveTo(d[i * 6], d[(i * 6) + 1], d[(i * 6) + 2], d[(i * 6) + 3], d[(i * 6) + 4], d[(i * 6) + 5]);
        }

        return PsError.None;
    }

    /// <summary><c>arct</c> and <c>arcto</c> (PLRM 8.2): a line to where the arc of radius r touches the first tangent, and the arc.</summary>
    private PsError ArcTangent(bool returnPoints)
    {
        Span<double> v = stackalloc double[5];
        PsError error = PeekNumbers(5, v);
        if (error != PsError.None)
        {
            return error;
        }

        if (!graphics.Path.HasCurrentPoint)
        {
            return PsError.NoCurrentPoint;
        }

        if (!graphics.Matrix.TryInvert(out PsMatrix inverse))
        {
            return PsError.UndefinedResult;
        }

        // arcto takes five operands and gives back four, so the stack has room.
        (double x0, double y0) = inverse.Transform(graphics.Path.CurrentX, graphics.Path.CurrentY);
        double x1 = v[0], y1 = v[1], x2 = v[2], y2 = v[3], r = v[4];
        double ax = x0 - x1, ay = y0 - y1, bx = x2 - x1, by = y2 - y1;
        double la = Math.Sqrt((ax * ax) + (ay * ay)), lb = Math.Sqrt((bx * bx) + (by * by));
        double cross = (ax * by) - (ay * bx);
        double t1x = x1, t1y = y1, t2x = x1, t2y = y1;
        if (r == 0 || la == 0 || lb == 0 || cross == 0 || !double.IsFinite(cross))
        {
            // No turn to round: a line to the corner.
            error = ToDevice(x1, y1, out double dx, out double dy);
            if (error == PsError.None)
            {
                error = PathRoom(2);
            }

            if (error != PsError.None)
            {
                return error;
            }

            graphics.WritablePath().LineTo(dx, dy);
        }
        else
        {
            // A negative radius puts the tangent points behind the corner and the circle on the far side, turning the other
            // way, as the formulas give it with r signed.
            double cosTheta = Math.Clamp(((ax * bx) + (ay * by)) / (la * lb), -1, 1);
            double half = Math.Acos(cosTheta) / 2;
            double distance = r / Math.Tan(half);
            t1x = x1 + (ax / la * distance);
            t1y = y1 + (ay / la * distance);
            t2x = x1 + (bx / lb * distance);
            t2y = y1 + (by / lb * distance);

            // The centre lies along the bisector, r / sin(half) from the corner.
            double ux = (ax / la) + (bx / lb), uy = (ay / la) + (by / lb);
            double lu = Math.Sqrt((ux * ux) + (uy * uy));
            double centre = r / Math.Sin(half);
            double cx = x1 + (ux / lu * centre), cy = y1 + (uy / lu * centre);
            double start = Math.Atan2(t1y - cy, t1x - cx) * 180 / Math.PI;
            double end = Math.Atan2(t2y - cy, t2x - cx) * 180 / Math.PI;
            double sweep = end - start;
            bool clockwise = (cross > 0) == (r > 0);
            if (clockwise && sweep > 0)
            {
                sweep -= 360;
            }
            else if (!clockwise && sweep < 0)
            {
                sweep += 360;
            }

            error = AppendArc(cx, cy, Math.Abs(r), start, sweep, connect: true);
            if (error != PsError.None)
            {
                return error;
            }
        }

        Pop(5);
        if (returnPoints)
        {
            Push(PsObject.Real(t1x));
            Push(PsObject.Real(t1y));
            Push(PsObject.Real(t2x));
            Push(PsObject.Real(t2y));
        }

        return PsError.None;
    }

    /// <summary>The most dashes a path is cut into; a finer pattern is stroked solid, as it would look (bounded work).</summary>
    public const double MaxDashes = 100_000;

    /// <summary>The outline the current pen draws around the current path, in device space, or null when the CTM has no inverse.</summary>
    public PsPath? StrokeOutline(PsPath path, PsGraphicsState state)
    {
        if (path.IsEmpty || !state.Matrix.TryInvert(out PsMatrix inverse))
        {
            return null;
        }

        double scale = Math.Sqrt(Math.Abs(state.Matrix.Determinant));
        if (!(scale > 0) || !double.IsFinite(scale))
        {
            return null;
        }

        Egami.Drawing.Path? user = PsPathGeometry.ToDrawing(path, inverse, evenOdd: false);
        if (user is null)
        {
            return null;
        }

        double width = state.LineWidth > 0 ? state.LineWidth : 1 / scale;
        Stroke pen = new((float)Math.Min(width, float.MaxValue / 4))
        {
            Cap = (LineCap)state.LineCap,
            Join = (LineJoin)state.LineJoin,
            MiterLimit = (float)Math.Max(1, state.MiterLimit),
            Dash = DashFor(path, state),
        };

        Charge(path.PointCount * 4);
        try
        {
            return PsPathGeometry.FromDrawing(pen.ToPath(user, (float)scale), state.Matrix);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The dash pattern to cut the path with, or null for solid: no dashes, or so many that the line looks solid.</summary>
    public DashPattern? DashFor(PsPath path, PsGraphicsState state)
    {
        if (state.Dashes.Length == 0)
        {
            return null;
        }

        double period = 0;
        foreach (double d in state.Dashes)
        {
            period += d;
        }

        double scale = Math.Sqrt(Math.Abs(state.Matrix.Determinant));
        double length = PsPathGeometry.PolygonLength(path) / (scale > 0 ? scale : 1);
        if (!(period > 0) || length / period * state.Dashes.Length > MaxDashes)
        {
            Warn(PdfWarningCode.PostScriptFeatureIgnored, "dash:fine", "A dash pattern was too fine for its path; the line was drawn solid.");
            return null;
        }

        float[] intervals = new float[state.Dashes.Length % 2 == 0 ? state.Dashes.Length : state.Dashes.Length * 2];
        for (int i = 0; i < intervals.Length; i++)
        {
            intervals[i] = (float)state.Dashes[i % state.Dashes.Length];
        }

        try
        {
            return new DashPattern(intervals, (float)state.DashOffset);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private PsError StrokePath()
    {
        PsPath? outline = StrokeOutline(graphics.Path, graphics);
        return ReplacePath(outline ?? new PsPath());
    }

    /// <summary>The clipping path as a path in device space: the page for none, else the intersection of every clip.</summary>
    public PsPath ClipAsPath(PsClip? clip)
    {
        if (clip is null)
        {
            (double width, double height) = Device?.PageSizeInDeviceUnits ?? (612 * DeviceScale, 792 * DeviceScale);
            return PsPathGeometry.Rectangle(0, 0, width, height);
        }

        if (clip.Parent is null && !clip.EvenOdd)
        {
            return clip.Path.IsEmpty ? EmptyClipPath() : clip.Path.Clone();
        }

        List<Egami.Drawing.Path> paths = [];
        for (PsClip? c = clip; c is not null; c = c.Parent)
        {
            if (PsPathGeometry.ToDrawing(c.Path, PsMatrix.Identity, c.EvenOdd) is { } p)
            {
                paths.Add(p);
            }
        }

        Charge(paths.Sum(p => p.Points.Length) * 8);
        try
        {
            Egami.Drawing.Path combined = paths.Count == 1 ? paths[0].Simplify() : Egami.Drawing.Path.Combine(paths, PathOp.Intersect);
            PsPath result = paths.Count < CountClips(clip) ? new PsPath() : PsPathGeometry.FromDrawing(combined, PsMatrix.Identity);
            return result.IsEmpty ? EmptyClipPath() : result;
        }
        catch (ArgumentException)
        {
            return clip.Path.Clone();
        }
    }

    /// <summary>The clipping path of a clip that lets nothing through: a rectangle of no size at the origin.</summary>
    private static PsPath EmptyClipPath() => PsPathGeometry.Rectangle(0, 0, 0, 0);

    private static int CountClips(PsClip clip)
    {
        int n = 0;
        for (PsClip? c = clip; c is not null; c = c.Parent)
        {
            n++;
        }

        return n;
    }

    private PsError ClipOperator(bool evenOdd)
    {
        // clip keeps the current path; an open subpath counts as closed (PLRM 4.4.2).
        AddClip(graphics.Path.Clone(), evenOdd);
        return PsError.None;
    }

    /// <summary>The most clips kept as a chain before they are merged into one path.</summary>
    private const int MaxClipDepth = 32;

    /// <summary>Intersects the clip with <paramref name="path"/> (device space): two rectangles become one, a long chain one path.</summary>
    private void AddClip(PsPath path, bool evenOdd)
    {
        PsClip? current = graphics.Clip;
        if (PsPathGeometry.IsRectangle(path, out double x0, out double y0, out double x1, out double y1))
        {
            PsPath page = ClipAsPath(null);
            page.TryGetBounds(out double px0, out double py0, out double px1, out double py1);
            if (current is null && x0 <= px0 && y0 <= py0 && x1 >= px1 && y1 >= py1)
            {
                // A clip around the whole page leaves the clip as it is.
                return;
            }

            if (current is not null && !current.EvenOdd && PsPathGeometry.IsRectangle(current.Path, out double cx0, out double cy0, out double cx1, out double cy1))
            {
                double nx0 = Math.Max(x0, cx0), ny0 = Math.Max(y0, cy0), nx1 = Math.Max(Math.Min(x1, cx1), nx0), ny1 = Math.Max(Math.Min(y1, cy1), ny0);
                graphics.Clip = new PsClip(current.Parent, PsPathGeometry.Rectangle(nx0, ny0, nx1, ny1), evenOdd: false);
                return;
            }

            path = PsPathGeometry.Rectangle(x0, y0, x1, y1);
            evenOdd = false;
        }

        PsClip clip = new(current, path, evenOdd);
        if (clip.Depth > MaxClipDepth)
        {
            clip = new PsClip(null, ClipAsPath(clip), evenOdd: false);
        }

        graphics.Clip = clip;
    }

    private PsError RectClip()
    {
        PsError error = ReadRectangles(out List<(double X, double Y, double W, double H)>? rectangles, out int used);
        if (error != PsError.None)
        {
            return error;
        }

        PsPath path = new();
        foreach ((double x, double y, double w, double h) in rectangles!)
        {
            if (AppendRectangle(path, x, y, w, h) is var e and not PsError.None)
            {
                return e;
            }
        }

        Pop(used);
        AddClip(path, evenOdd: false);
        return NewPath();
    }

    /// <summary>
    /// Reads the rectangle operands of <c>rectfill</c>, <c>rectstroke</c> and <c>rectclip</c> (PLRM 4.6.5): four numbers, an
    /// array of numbers in fours, or an encoded number string.
    /// </summary>
    private PsError ReadRectangles(out List<(double X, double Y, double W, double H)>? rectangles, out int used, int above = 0)
    {
        rectangles = null;
        used = 0;
        if (operandCount < 1 + above)
        {
            return PsError.StackUnderflow;
        }

        PsObject top = Peek(above);
        List<double> numbers = [];
        if (top.Type is PsType.Array or PsType.PackedArray)
        {
            if (top.Access >= PsAccess.ExecuteOnly)
            {
                return PsError.InvalidAccess;
            }

            foreach (PsObject o in top.ArraySpan)
            {
                if (!o.IsNumber)
                {
                    return PsError.TypeCheck;
                }

                numbers.Add(o.NumberValue);
            }

            used = 1;
        }
        else if (top.Type == PsType.String)
        {
            if (top.Access >= PsAccess.ExecuteOnly)
            {
                return PsError.InvalidAccess;
            }

            PsError decoded = DecodeNumberString(top.StringSpan, numbers);
            if (decoded != PsError.None)
            {
                return decoded;
            }

            used = 1;
        }
        else
        {
            Span<double> v = stackalloc double[4];
            PsError error = PeekNumbers(4, v, above);
            if (error != PsError.None)
            {
                return error;
            }

            numbers.AddRange(v);
            used = 4;
        }

        // A list that is not whole rectangles is the wrong operand: rectfill lists no rangecheck (PLRM 8.2).
        if (numbers.Count % 4 != 0)
        {
            return PsError.TypeCheck;
        }

        Charge(numbers.Count);
        rectangles = new List<(double, double, double, double)>(numbers.Count / 4);
        for (int i = 0; i < numbers.Count; i += 4)
        {
            rectangles.Add((numbers[i], numbers[i + 1], numbers[i + 2], numbers[i + 3]));
        }

        return PsError.None;
    }

    /// <summary>Decodes an encoded number string (PLRM 3.14.5): a header of 149, the representation and a count, then the numbers.</summary>
    private static PsError DecodeNumberString(ReadOnlySpan<byte> s, List<double> numbers)
    {
        if (s.Length < 4 || s[0] != 149)
        {
            return PsError.TypeCheck;
        }

        int representation = s[1];
        bool bigEndian = representation < 128;
        int r = representation % 128;
        int count = bigEndian ? (s[2] << 8) | s[3] : s[2] | (s[3] << 8);
        int size = r switch
        {
            < 32 => 4,
            < 48 => 2,
            48 or 49 => 4,
            _ => 0,
        };

        if (size == 0 || s.Length < 4 + (count * size))
        {
            return size == 0 ? PsError.TypeCheck : PsError.RangeCheck;
        }

        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> b = s.Slice(4 + (i * size), size);
            double value;
            if (r < 32)
            {
                int raw = bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(b) : System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(b);
                value = raw / Math.Pow(2, r);
            }
            else if (r < 48)
            {
                short raw = bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(b) : System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(b);
                value = raw / Math.Pow(2, r - 32);
            }
            else
            {
                value = bigEndian ? System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(b) : System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(b);
            }

            numbers.Add(value);
        }

        return PsError.None;
    }

    /// <summary>Appends a rectangle (PLRM 4.6.5: a moveto, three linetos and a closepath, in that direction) in user space.</summary>
    private PsError AppendRectangle(PsPath path, double x, double y, double w, double h)
    {
        Span<double> d = stackalloc double[8];
        PsError error = ToDevice(x, y, out d[0], out d[1]);
        if (error == PsError.None)
        {
            error = ToDevice(x + w, y, out d[2], out d[3]);
        }

        if (error == PsError.None)
        {
            error = ToDevice(x + w, y + h, out d[4], out d[5]);
        }

        if (error == PsError.None)
        {
            error = ToDevice(x, y + h, out d[6], out d[7]);
        }

        if (error != PsError.None)
        {
            return error;
        }

        if (path.PointCount + 4 > limits.MaxPathPoints)
        {
            return PsError.LimitCheck;
        }

        path.MoveTo(d[0], d[1]);
        path.LineTo(d[2], d[3]);
        path.LineTo(d[4], d[5]);
        path.LineTo(d[6], d[7]);
        path.ClosePath();
        return PsError.None;
    }

    private PsError SetBoundingBox()
    {
        Span<double> v = stackalloc double[4];
        PsError error = PeekNumbers(4, v);
        if (error != PsError.None)
        {
            return error;
        }

        if (v[2] < v[0] || v[3] < v[1])
        {
            return PsError.RangeCheck;
        }

        // The box in device space: around the four corners, merged with one set before (PLRM 8.2, setbbox).
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        foreach ((double x, double y) in (ReadOnlySpan<(double, double)>)[(v[0], v[1]), (v[2], v[1]), (v[2], v[3]), (v[0], v[3])])
        {
            error = ToDevice(x, y, out double dx, out double dy);
            if (error != PsError.None)
            {
                return error;
            }

            x0 = Math.Min(x0, dx);
            y0 = Math.Min(y0, dy);
            x1 = Math.Max(x1, dx);
            y1 = Math.Max(y1, dy);
        }

        PsPath path = graphics.WritablePath();
        if (path.Box is { } old)
        {
            (x0, y0, x1, y1) = (Math.Min(x0, old.X0), Math.Min(y0, old.Y0), Math.Max(x1, old.X1), Math.Max(y1, old.Y1));
        }

        path.Box = (x0, y0, x1, y1);
        Pop(4);
        return PsError.None;
    }

    private PsError PathBoundingBox()
    {
        PsPath path = graphics.Path;
        if (!path.HasCurrentPoint && path.IsEmpty && path.Box is null)
        {
            return PsError.NoCurrentPoint;
        }

        double x0, y0, x1, y1;
        if (path.Box is { } box)
        {
            (x0, y0, x1, y1) = box;
        }
        else
        {
            // A trailing moveto does not count unless it is the whole path (PLRM 8.2, pathbbox).
            PsPath measured = path;
            ReadOnlySpan<PsPathVerb> verbs = path.Verbs;
            if (verbs.Length > 1 && verbs[^1] == PsPathVerb.Move)
            {
                measured = path.Clone();
                measured = TrimTrailingMove(measured);
            }

            if (!measured.TryGetBounds(out x0, out y0, out x1, out y1))
            {
                return PsError.NoCurrentPoint;
            }
        }

        if (!graphics.Matrix.TryInvert(out PsMatrix inverse))
        {
            return PsError.UndefinedResult;
        }

        if (!HasRoom(4))
        {
            return PsError.StackOverflow;
        }

        double ux0 = double.PositiveInfinity, uy0 = double.PositiveInfinity, ux1 = double.NegativeInfinity, uy1 = double.NegativeInfinity;
        foreach ((double x, double y) in (ReadOnlySpan<(double, double)>)[(x0, y0), (x1, y0), (x1, y1), (x0, y1)])
        {
            (double ux, double uy) = inverse.Transform(x, y);
            ux0 = Math.Min(ux0, ux);
            uy0 = Math.Min(uy0, uy);
            ux1 = Math.Max(ux1, ux);
            uy1 = Math.Max(uy1, uy);
        }

        Push(PsObject.Real(ux0));
        Push(PsObject.Real(uy0));
        Push(PsObject.Real(ux1));
        Push(PsObject.Real(uy1));
        return PsError.None;
    }

    private static PsPath TrimTrailingMove(PsPath path)
    {
        PsPath result = new();
        ReadOnlySpan<PsPathVerb> verbs = path.Verbs;
        ReadOnlySpan<double> p = path.Points;
        int k = 0;
        for (int i = 0; i < verbs.Length - 1; i++)
        {
            switch (verbs[i])
            {
                case PsPathVerb.Move:
                    result.MoveTo(p[k], p[k + 1]);
                    k += 2;
                    break;
                case PsPathVerb.Line:
                    result.LineTo(p[k], p[k + 1]);
                    k += 2;
                    break;
                case PsPathVerb.Curve:
                    result.CurveTo(p[k], p[k + 1], p[k + 2], p[k + 3], p[k + 4], p[k + 5]);
                    k += 6;
                    break;
                default:
                    result.ClosePath();
                    break;
            }
        }

        return result;
    }

    /// <summary>
    /// <c>pathforall</c>: the path's elements in user space become one procedure, each element's coordinates followed by its
    /// procedure and <c>exec</c>, run as the body of a loop that runs once, so <c>exit</c> in a procedure ends the enumeration.
    /// </summary>
    private PsError PathForAll()
    {
        if (operandCount < 4)
        {
            return PsError.StackUnderflow;
        }

        for (int i = 0; i < 4; i++)
        {
            if (!IsProcedure(Peek(i)))
            {
                return PsError.TypeCheck;
            }
        }

        if (!graphics.Matrix.TryInvert(out PsMatrix inverse))
        {
            return PsError.UndefinedResult;
        }

        PsObject move = Peek(3), line = Peek(2), curve = Peek(1), close = Peek();
        PsPath path = graphics.Path;
        PsObject exec = SystemOperator("exec");
        List<PsObject> body = new(path.PointCount * 2 + (path.VerbCount * 2) + 1);
        ReadOnlySpan<double> p = path.Points;
        int k = 0;
        foreach (PsPathVerb verb in path.Verbs)
        {
            int points = verb switch { PsPathVerb.Move or PsPathVerb.Line => 1, PsPathVerb.Curve => 3, _ => 0 };
            for (int j = 0; j < points; j++)
            {
                (double x, double y) = inverse.Transform(p[k], p[k + 1]);
                body.Add(PsObject.Real(x));
                body.Add(PsObject.Real(y));
                k += 2;
            }

            body.Add(verb switch { PsPathVerb.Move => move, PsPathVerb.Line => line, PsPathVerb.Curve => curve, _ => close });
            body.Add(exec);
        }

        body.Add(SystemOperator("exit"));
        Allocate(body.Count * 24L);
        Charge(body.Count);
        PsObject procedure = MakeArray(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(body)).WithExecutable(true);
        PsError error = PushFrame(new ExecFrame { Kind = FrameKind.Loop, Proc = procedure });
        if (error == PsError.None)
        {
            Pop(4);
        }

        return error;
    }

    // ----- user paths -----

    /// <summary>The operators a user path may hold (PLRM 4.6.2, Table 4.10), with their operand counts.</summary>
    private static readonly Dictionary<string, int> UserPathOperators = new(StringComparer.Ordinal)
    {
        ["setbbox"] = 4,
        ["moveto"] = 2,
        ["rmoveto"] = 2,
        ["lineto"] = 2,
        ["rlineto"] = 2,
        ["curveto"] = 6,
        ["rcurveto"] = 6,
        ["arc"] = 5,
        ["arcn"] = 5,
        ["arct"] = 5,
        ["closepath"] = 0,
        ["ucache"] = 0,
    };

    /// <summary>The operation codes of encoded user paths, in order (PLRM 4.6.2, Table 4.3).</summary>
    private static readonly string[] UserPathCodes =
        ["setbbox", "moveto", "rmoveto", "lineto", "rlineto", "curveto", "rcurveto", "arc", "arcn", "arct", "closepath", "ucache"];

    /// <summary>
    /// Appends a user path to the current path (PLRM 4.6.2): an array of numbers and path operator names, checked and then run
    /// by the path operators themselves. An encoded user path is written out as a plain one first.
    /// </summary>
    private PsError AppendUserPath(in PsObject userPath)
    {
        if (userPath.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (userPath.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        ReadOnlySpan<PsObject> items = userPath.ArraySpan;
        if (items.Length == 2 && items[1].Type == PsType.String)
        {
            PsError decoded = DecodeUserPath(items[0], items[1], out PsObject[] plain);
            if (decoded != PsError.None)
            {
                return decoded;
            }

            items = plain;
        }

        // Check the whole path first: operands before each operator, and the operators a user path allows.
        int pending = 0;
        for (int i = 0; i < items.Length; i++)
        {
            PsObject o = items[i];
            if (o.IsNumber)
            {
                pending++;
                continue;
            }

            if (!(o.Type == PsType.Name && o.IsExecutable) && o.Type != PsType.Operator)
            {
                return PsError.TypeCheck;
            }

            string name = o.Type == PsType.Operator ? o.AsOperator.Name.ToString() : o.AsName.ToString();
            if (!UserPathOperators.TryGetValue(name, out int count) || count != pending)
            {
                return PsError.TypeCheck;
            }

            if (name == "ucache" && i != 0)
            {
                return PsError.TypeCheck;
            }

            pending = 0;
        }

        if (pending != 0)
        {
            return PsError.TypeCheck;
        }

        int start = operandCount;
        foreach (PsObject o in items)
        {
            if (o.IsNumber)
            {
                PsError pushed = PushChecked(o);
                if (pushed != PsError.None)
                {
                    Pop(operandCount - start);
                    return pushed;
                }

                continue;
            }

            string name = o.Type == PsType.Operator ? o.AsOperator.Name.ToString() : o.AsName.ToString();
            PsError error = SystemOperator(name).AsOperator.Run(this);
            if (error != PsError.None)
            {
                Pop(operandCount - start);
                return error;
            }
        }

        return PsError.None;
    }

    /// <summary>
    /// An encoded user path (PLRM 4.6.2): its numbers, in an array or an encoded number string, and a string of operation codes,
    /// where a code above 32 repeats the one after it. The result is the plain user path with the same elements.
    /// </summary>
    private PsError DecodeUserPath(in PsObject data, in PsObject codes, out PsObject[] items)
    {
        items = [];
        List<double> numbers = [];
        if (data.Type is not (PsType.Array or PsType.PackedArray or PsType.String))
        {
            return PsError.TypeCheck;
        }

        if (data.Access >= PsAccess.ExecuteOnly || codes.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        if (data.Type == PsType.String)
        {
            PsError error = DecodeNumberString(data.StringSpan, numbers);
            if (error != PsError.None)
            {
                // Data that ends early is a typecheck here, not the rangecheck of a rectangle list.
                return PsError.TypeCheck;
            }
        }
        else
        {
            foreach (PsObject o in data.ArraySpan)
            {
                if (!o.IsNumber)
                {
                    return PsError.TypeCheck;
                }

                numbers.Add(o.NumberValue);
            }
        }

        // The size first: a few bytes can stand for many operators.
        long count = 0, used = 0;
        int repeat = 1;
        ReadOnlySpan<byte> operators = codes.StringSpan;
        foreach (byte code in operators)
        {
            if (code > 32)
            {
                if (repeat != 1)
                {
                    return PsError.TypeCheck;
                }

                repeat = code - 32;
                continue;
            }

            if (code >= UserPathCodes.Length)
            {
                return PsError.TypeCheck;
            }

            count += repeat;
            used += (long)repeat * UserPathOperators[UserPathCodes[code]];
            repeat = 1;
        }

        if (used > numbers.Count || (operators.Length > 0 && operators[^1] > 32))
        {
            return PsError.TypeCheck;
        }

        PsError room = CheckRoom((count + used) * 24);
        if (room != PsError.None)
        {
            return room;
        }

        Charge(count + used);
        items = new PsObject[count + used];
        int at = 0, next = 0;
        foreach (byte code in operators)
        {
            if (code > 32)
            {
                repeat = code - 32;
                continue;
            }

            PsObject name = SystemOperator(UserPathCodes[code]);
            for (int operands = UserPathOperators[UserPathCodes[code]]; repeat > 0; repeat--)
            {
                for (int i = 0; i < operands; i++)
                {
                    items[at++] = PsObject.Real(numbers[next++]);
                }

                items[at++] = name;
            }

            repeat = 1;
        }

        return PsError.None;
    }

    private PsError UAppend()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject userPath = Peek();
        Pop(1);
        PsError error = AppendUserPath(userPath);
        if (error != PsError.None)
        {
            Push(userPath);
        }

        return error;
    }

    /// <summary><c>upath</c>: the current path as a user path, in user space, with <c>ucache</c> first when asked (PLRM 8.2).</summary>
    private PsError UPath()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Boolean)
        {
            return PsError.TypeCheck;
        }

        if (!graphics.Matrix.TryInvert(out PsMatrix inverse))
        {
            return PsError.UndefinedResult;
        }

        bool cache = Peek().BooleanValue;
        PsPath path = graphics.Path;
        List<PsObject> items = [];
        if (cache)
        {
            items.Add(NameObject("ucache", executable: true));
        }

        // The bounding box first, in user space.
        double bx0 = 0, by0 = 0, bx1 = 0, by1 = 0;
        if (path.TryGetBounds(out double x0, out double y0, out double x1, out double y1))
        {
            bx0 = by0 = double.PositiveInfinity;
            bx1 = by1 = double.NegativeInfinity;
            foreach ((double x, double y) in (ReadOnlySpan<(double, double)>)[(x0, y0), (x1, y0), (x1, y1), (x0, y1)])
            {
                (double ux, double uy) = inverse.Transform(x, y);
                bx0 = Math.Min(bx0, ux);
                by0 = Math.Min(by0, uy);
                bx1 = Math.Max(bx1, ux);
                by1 = Math.Max(by1, uy);
            }
        }

        items.AddRange([PsObject.Real(bx0), PsObject.Real(by0), PsObject.Real(bx1), PsObject.Real(by1), NameObject("setbbox", executable: true)]);
        ReadOnlySpan<double> p = path.Points;
        int k = 0;
        foreach (PsPathVerb verb in path.Verbs)
        {
            int points = verb switch { PsPathVerb.Move or PsPathVerb.Line => 1, PsPathVerb.Curve => 3, _ => 0 };
            for (int j = 0; j < points; j++)
            {
                (double x, double y) = inverse.Transform(p[k], p[k + 1]);
                items.Add(PsObject.Real(x));
                items.Add(PsObject.Real(y));
                k += 2;
            }

            items.Add(NameObject(verb switch { PsPathVerb.Move => "moveto", PsPathVerb.Line => "lineto", PsPathVerb.Curve => "curveto", _ => "closepath" }, executable: true));
        }

        if (items.Count > limits.MaxArrayLength)
        {
            return PsError.LimitCheck;
        }

        Charge(items.Count);
        PsObject result = MakeArray(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(items)).WithExecutable(true);
        Peek() = result;
        return PsError.None;
    }

    /// <summary>
    /// The insideness operators (PLRM 4.5.3): whether a device pixel, given as a user space point, or any part of a user path
    /// aperture, would be painted by filling or stroking the current path, or for the <c>inu</c> forms a user path.
    /// </summary>
    private static bool AllNumbers(ReadOnlySpan<PsObject> items)
    {
        foreach (PsObject o in items)
        {
            if (!o.IsNumber)
            {
                return false;
            }
        }

        return true;
    }

    private PsError Inside(bool fill, bool evenOdd, bool user)
    {
        // Operands: x y | userpath, then for inu forms the user path, and for inustroke perhaps a matrix on top.
        int above = 0;
        PsMatrix? strokeMatrix = null;
        // A matrix is six numbers; a user path holds operators, so it never looks like one.
        if (user && !fill && operandCount >= 2 && Peek().Type is PsType.Array or PsType.PackedArray && !Peek().IsExecutable
            && Peek().Length == 6 && AllNumbers(Peek().ArraySpan) && Peek(1).Type is PsType.Array or PsType.PackedArray)
        {
            PsError m = ReadMatrix(Peek(), out PsMatrix matrix);
            if (m != PsError.None)
            {
                return m;
            }

            strokeMatrix = matrix;
            above = 1;
        }

        PsPath target;
        PsGraphicsState saved = graphics;
        int consumed = above;
        if (user)
        {
            if (operandCount < 1 + above)
            {
                return PsError.StackUnderflow;
            }

            PsObject userPath = Peek(above);
            graphics = graphics.Copy();
            NewPath();
            PsError error = AppendUserPath(userPath);
            if (error == PsError.None && strokeMatrix is { } sm)
            {
                graphics.Matrix = sm.Multiply(graphics.Matrix);
            }

            target = graphics.Path;
            PsGraphicsState pathState = graphics;
            graphics = saved;
            if (error != PsError.None)
            {
                return error;
            }

            consumed++;
            if (!fill)
            {
                target = StrokeOutline(target, pathState) ?? new PsPath();
            }
        }
        else
        {
            target = fill ? graphics.Path : StrokeOutline(graphics.Path, graphics) ?? new PsPath();
        }

        // The point or aperture.
        if (operandCount < consumed + 1)
        {
            return PsError.StackUnderflow;
        }

        bool inside;
        PsObject probe = Peek(consumed);
        Egami.Drawing.Path? area = PsPathGeometry.ToDrawing(target, PsMatrix.Identity, evenOdd && fill);
        if (probe.Type is PsType.Array or PsType.PackedArray)
        {
            graphics = graphics.Copy();
            NewPath();
            PsError error = AppendUserPath(probe);
            PsPath aperture = graphics.Path;
            graphics = saved;
            if (error != PsError.None)
            {
                return error;
            }

            Egami.Drawing.Path? a = PsPathGeometry.ToDrawing(aperture, PsMatrix.Identity, evenOdd: false);
            inside = area is not null && a is not null && !area.IsEmpty && !a.IsEmpty
                && !Egami.Drawing.Path.Combine([area, a], PathOp.Intersect).IsEmpty;
            consumed++;
        }
        else
        {
            Span<double> v = stackalloc double[2];
            PsError error = PeekNumbers(2, v, consumed);
            if (error != PsError.None)
            {
                return error;
            }

            error = ToDevice(v[0], v[1], out double dx, out double dy);
            if (error != PsError.None)
            {
                return error;
            }

            // The device pixel the point falls in, tested at its centre.
            inside = area is not null && area.Contains(new System.Numerics.Vector2((float)(Math.Floor(dx) + 0.5), (float)(Math.Floor(dy) + 0.5)));
            consumed += 2;
        }

        Charge(target.PointCount * 4);
        Pop(consumed);
        Push(PsObject.Boolean(inside));
        return PsError.None;
    }
}
