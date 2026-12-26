namespace Egap.Pdf.PostScript;

/// <summary>A PostScript transformation matrix <c>[a b c d tx ty]</c> (PLRM 4.3.3): x' = a x + c y + tx, y' = b x + d y + ty.</summary>
internal readonly record struct PsMatrix(double A, double B, double C, double D, double E, double F)
{
    public static PsMatrix Identity => new(1, 0, 0, 1, 0, 0);

    /// <summary>The determinant of the linear part; 0 for a matrix that has no inverse.</summary>
    public double Determinant => (A * D) - (B * C);

    /// <summary>Whether every entry is a finite number.</summary>
    public bool IsFinite => double.IsFinite(A) && double.IsFinite(B) && double.IsFinite(C) && double.IsFinite(D) && double.IsFinite(E) && double.IsFinite(F);

    /// <summary>The product <c>this × other</c>: this matrix applied first, then <paramref name="other"/>, as <c>concatmatrix</c> makes it.</summary>
    public PsMatrix Multiply(in PsMatrix other)
    {
        return new PsMatrix(
            (A * other.A) + (B * other.C),
            (A * other.B) + (B * other.D),
            (C * other.A) + (D * other.C),
            (C * other.B) + (D * other.D),
            (E * other.A) + (F * other.C) + other.E,
            (E * other.B) + (F * other.D) + other.F);
    }

    /// <summary>The inverse, or false when the matrix has none (its determinant is 0 or not finite).</summary>
    public bool TryInvert(out PsMatrix inverse)
    {
        double det = Determinant;
        if (det == 0 || !double.IsFinite(det))
        {
            inverse = default;
            return false;
        }

        inverse = new PsMatrix(D / det, -B / det, -C / det, A / det, ((C * F) - (D * E)) / det, ((B * E) - (A * F)) / det);
        return inverse.IsFinite;
    }

    public (double X, double Y) Transform(double x, double y) => ((A * x) + (C * y) + E, (B * x) + (D * y) + F);

    public (double X, double Y) TransformDistance(double x, double y) => ((A * x) + (C * y), (B * x) + (D * y));
}

/// <summary>What a path segment is.</summary>
internal enum PsPathVerb : byte
{
    Move,
    Line,
    Curve,
    Close,
}

/// <summary>
/// A path in device space (PLRM 4.4): its segments, held in device coordinates as the PLRM says the current path is, so a
/// change of matrix after a segment leaves it where it was drawn. A path shared between graphics states (after <c>gsave</c>)
/// is copied before it changes.
/// </summary>
internal sealed class PsPath
{
    private PsPathVerb[] verbs;
    private double[] points;

    public PsPath()
    {
        verbs = [];
        points = [];
    }

    private PsPath(PsPath other)
    {
        verbs = other.verbs.AsSpan(0, other.VerbCount).ToArray();
        points = other.points.AsSpan(0, other.PointCount * 2).ToArray();
        VerbCount = other.VerbCount;
        PointCount = other.PointCount;
        HasCurrentPoint = other.HasCurrentPoint;
        CurrentX = other.CurrentX;
        CurrentY = other.CurrentY;
        StartX = other.StartX;
        StartY = other.StartY;
        Closed = other.Closed;
        Box = other.Box;
    }

    public int VerbCount { get; private set; }

    public int PointCount { get; private set; }

    public bool HasCurrentPoint { get; private set; }

    /// <summary>The current point in device space.</summary>
    public double CurrentX { get; private set; }

    public double CurrentY { get; private set; }

    /// <summary>The start of the current subpath, where <c>closepath</c> returns.</summary>
    public double StartX { get; private set; }

    public double StartY { get; private set; }

    /// <summary>Whether the last segment was a <c>closepath</c>: the next segment starts a new subpath at the current point.</summary>
    public bool Closed { get; private set; }

    /// <summary>A bounding box set by <c>setbbox</c>, in device space, or null.</summary>
    public (double X0, double Y0, double X1, double Y1)? Box { get; set; }

    public bool IsEmpty => VerbCount == 0;

    /// <summary>What a copy of the path takes.</summary>
    public long Bytes => VerbCount + (PointCount * 16L);

    public ReadOnlySpan<PsPathVerb> Verbs => verbs.AsSpan(0, VerbCount);

    /// <summary>The points as x, y pairs: one for a move or line, three for a curve, none for a close.</summary>
    public ReadOnlySpan<double> Points => points.AsSpan(0, PointCount * 2);

    public PsPath Clone() => new(this);

    public void Clear()
    {
        VerbCount = 0;
        PointCount = 0;
        HasCurrentPoint = false;
        Closed = false;
        Box = null;
    }

    public void MoveTo(double x, double y)
    {
        // Two movetos in a row: the second replaces the first (PLRM 4.4.1).
        if (VerbCount > 0 && verbs[VerbCount - 1] == PsPathVerb.Move)
        {
            points[(PointCount * 2) - 2] = x;
            points[(PointCount * 2) - 1] = y;
        }
        else
        {
            AddVerb(PsPathVerb.Move);
            AddPoint(x, y);
        }

        CurrentX = StartX = x;
        CurrentY = StartY = y;
        HasCurrentPoint = true;
        Closed = false;
    }

    public void LineTo(double x, double y)
    {
        StartSubpathIfClosed();
        AddVerb(PsPathVerb.Line);
        AddPoint(x, y);
        CurrentX = x;
        CurrentY = y;
    }

    public void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        StartSubpathIfClosed();
        AddVerb(PsPathVerb.Curve);
        AddPoint(x1, y1);
        AddPoint(x2, y2);
        AddPoint(x3, y3);
        CurrentX = x3;
        CurrentY = y3;
    }

    public void ClosePath()
    {
        if (!HasCurrentPoint || Closed || VerbCount == 0)
        {
            return;
        }

        AddVerb(PsPathVerb.Close);
        CurrentX = StartX;
        CurrentY = StartY;
        Closed = true;
    }

    /// <summary>Appends every segment of <paramref name="other"/>, as <c>charpath</c> and <c>uappend</c> add to the current path.</summary>
    public void Append(PsPath other, double dx = 0, double dy = 0)
    {
        ReadOnlySpan<double> p = other.Points;
        int k = 0;
        foreach (PsPathVerb verb in other.Verbs)
        {
            switch (verb)
            {
                case PsPathVerb.Move:
                    MoveTo(p[k] + dx, p[k + 1] + dy);
                    k += 2;
                    break;
                case PsPathVerb.Line:
                    LineTo(p[k] + dx, p[k + 1] + dy);
                    k += 2;
                    break;
                case PsPathVerb.Curve:
                    CurveTo(p[k] + dx, p[k + 1] + dy, p[k + 2] + dx, p[k + 3] + dy, p[k + 4] + dx, p[k + 5] + dy);
                    k += 6;
                    break;
                default:
                    ClosePath();
                    break;
            }
        }
    }

    /// <summary>The smallest box around every point, control points included; false for an empty path.</summary>
    public bool TryGetBounds(out double x0, out double y0, out double x1, out double y1, bool withoutLastPoint = false)
    {
        x0 = y0 = double.PositiveInfinity;
        x1 = y1 = double.NegativeInfinity;
        ReadOnlySpan<double> p = withoutLastPoint ? Points[..^2] : Points;
        for (int i = 0; i < p.Length; i += 2)
        {
            x0 = Math.Min(x0, p[i]);
            x1 = Math.Max(x1, p[i]);
            y0 = Math.Min(y0, p[i + 1]);
            y1 = Math.Max(y1, p[i + 1]);
        }

        if (p.Length == 0 && HasCurrentPoint)
        {
            x0 = x1 = CurrentX;
            y0 = y1 = CurrentY;
        }

        return x0 <= x1;
    }

    private void StartSubpathIfClosed()
    {
        // After closepath a new subpath starts at the closed one's start (PLRM 4.4.1), as an explicit moveto.
        if (Closed)
        {
            AddVerb(PsPathVerb.Move);
            AddPoint(CurrentX, CurrentY);
            Closed = false;
        }
    }

    private void AddVerb(PsPathVerb verb)
    {
        if (VerbCount == verbs.Length)
        {
            Array.Resize(ref verbs, Math.Max(16, verbs.Length * 2));
        }

        verbs[VerbCount++] = verb;
    }

    private void AddPoint(double x, double y)
    {
        if ((PointCount * 2) + 2 > points.Length)
        {
            Array.Resize(ref points, Math.Max(32, points.Length * 2));
        }

        points[PointCount * 2] = x;
        points[(PointCount * 2) + 1] = y;
        PointCount++;
    }
}

/// <summary>
/// The clipping path (PLRM 4.4.2): the intersection of the page and every path clipped with since the last <c>initclip</c>, as
/// a chain from the newest clip back to the first. Clips are immutable, so graphics states share them.
/// </summary>
internal sealed class PsClip(PsClip? parent, PsPath path, bool evenOdd)
{
    public PsClip? Parent { get; } = parent;

    /// <summary>The path in device space; never changed after the clip is made.</summary>
    public PsPath Path { get; } = path;

    public bool EvenOdd { get; } = evenOdd;

    public int Depth { get; } = (parent?.Depth ?? 0) + 1;
}

/// <summary>The clipping path stack <c>clipsave</c> pushes on (PLRM 4.4.2), an immutable list.</summary>
internal sealed record PsClipStack(PsClip? Clip, PsClipStack? Next);

/// <summary>The kinds of colour space (PLRM 4.8).</summary>
internal enum PsColorFamily : byte
{
    DeviceGray,
    DeviceRGB,
    DeviceCMYK,
    CIEBasedA,
    CIEBasedABC,
    CIEBasedDEF,
    CIEBasedDEFG,
    Indexed,
    Separation,
    DeviceN,
    Pattern,
}

/// <summary>
/// A colour space as <c>setcolorspace</c> took it: its family, how many components a colour in it has, the object to give back
/// from <c>currentcolorspace</c>, and the parts its family has.
/// </summary>
internal sealed class PsColorSpace
{
    public static readonly PsColorSpace Gray = new(PsColorFamily.DeviceGray, 1);
    public static readonly PsColorSpace Rgb = new(PsColorFamily.DeviceRGB, 3);
    public static readonly PsColorSpace Cmyk = new(PsColorFamily.DeviceCMYK, 4);

    public PsColorSpace(PsColorFamily family, int components)
    {
        Family = family;
        Components = components;
    }

    public PsColorFamily Family { get; }

    /// <summary>The number of components of a colour (for a pattern space without an underlying space, 0, as the pattern is the colour).</summary>
    public int Components { get; }

    /// <summary>The array or name the program gave, for <c>currentcolorspace</c>; null for the device spaces, which give a new array.</summary>
    public PsObject? Source { get; init; }

    /// <summary>The base space of Indexed, the alternative space of Separation and DeviceN, or the underlying space of Pattern.</summary>
    public PsColorSpace? Base { get; init; }

    /// <summary>Indexed: the highest index.</summary>
    public int HighValue { get; init; }

    /// <summary>Indexed: the colour table, base components for each index in turn, already read from a string or procedure.</summary>
    public double[]? Lookup { get; init; }

    /// <summary>Separation and DeviceN: the tint transform procedure, run by the interpreter.</summary>
    public PsObject TintTransform { get; init; }

    /// <summary>Separation and DeviceN: the colorant names, as written.</summary>
    public string[]? Names { get; init; }

    /// <summary>The CIE-based dictionary.</summary>
    public PsCie? Cie { get; init; }
}

/// <summary>
/// The parameters of a graphics state (PLRM 4.2), as <c>gsave</c> copies them. Device-only parameters (halftone, transfer,
/// colour rendering) are kept only to be given back by the <c>current</c> operators.
/// </summary>
internal sealed class PsGraphicsState
{
    public PsMatrix Matrix { get; set; }

    /// <summary>The page device <c>setpagedevice</c> made, or null for the job's first.</summary>
    public PsPageDevice? PageDevice { get; set; }

    /// <summary>The current path; copied before it changes while <see cref="PathShared"/>.</summary>
    public PsPath Path { get; set; } = new();

    public bool PathShared { get; set; }

    /// <summary>The clip, or null for the whole page (<c>initclip</c>).</summary>
    public PsClip? Clip { get; set; }

    public PsClipStack? ClipStack { get; set; }

    public PsColorSpace ColorSpace { get; set; } = PsColorSpace.Gray;

    /// <summary>The current colour's components in <see cref="ColorSpace"/>.</summary>
    public double[] Color { get; set; } = [0];

    /// <summary>The pattern dictionary of a colour in a pattern space, else null.</summary>
    public PsObject Pattern { get; set; }

    public double LineWidth { get; set; } = 1;

    public int LineCap { get; set; }

    public int LineJoin { get; set; }

    public double MiterLimit { get; set; } = 10;

    /// <summary>The dash array as <c>setdash</c> got it, for <c>currentdash</c>.</summary>
    public PsObject DashArray { get; set; }

    /// <summary>The dash lengths, or empty for a solid line.</summary>
    public double[] Dashes { get; set; } = [];

    public double DashOffset { get; set; }

    public double Flatness { get; set; } = 1;

    public double Smoothness { get; set; }

    public bool StrokeAdjust { get; set; }

    public bool Overprint { get; set; }

    public PsObject Font { get; set; }

    public PsObject Halftone { get; set; }

    /// <summary>The transfer functions: one for every colorant, or red, green, blue and gray.</summary>
    public PsObject[] Transfer
    {
        get;
        set
        {
            field = value;
            AppliedTransfer = HalftoneTransfer is not null ? AppliedTransfer : Array.Exists(value, p => p.Length != 0) ? new PsTransfer(value) : null;
        }
    } = [];

    /// <summary>The functions the halftone dictionary has in their place (PLRM table 7.3, TransferFunction), or null.</summary>
    public PsObject[]? HalftoneTransfer
    {
        get;
        set
        {
            field = value;
            PsObject[] used = value ?? Transfer;
            AppliedTransfer = Array.Exists(used, p => p.Length != 0) ? new PsTransfer(used) : null;
        }
    }

    /// <summary>The transfer functions colours are painted with; null when they change nothing.</summary>
    public PsTransfer? AppliedTransfer { get; private set; }

    public PsObject BlackGeneration { get; set; }

    public PsObject UnderColorRemoval { get; set; }

    public PsObject ColorRendering { get; set; }

    /// <summary>The screens <c>setscreen</c> or <c>setcolorscreen</c> set, as three operands for each of up to four colorants.</summary>
    public PsObject[] Screen { get; set; } = [];

    /// <summary>Whether painting goes nowhere (<c>nulldevice</c>).</summary>
    public bool NullDevice { get; set; }

    /// <summary>The page device the state paints on, by the number <c>setpagedevice</c> gave it.</summary>
    public int DeviceId { get; set; }

    /// <summary>A copy that shares the path until either changes it.</summary>
    public PsGraphicsState Copy()
    {
        PathShared = true;
        PsGraphicsState copy = (PsGraphicsState)MemberwiseClone();
        copy.PathShared = true;
        return copy;
    }

    /// <summary>The path, ready to change.</summary>
    public PsPath WritablePath()
    {
        if (PathShared)
        {
            Path = Path.Clone();
            PathShared = false;
        }

        return Path;
    }
}

/// <summary>A gstate object (PLRM 4.2): a graphics state held in VM, restored by <c>restore</c> like an array's contents.</summary>
internal class PsGState(PsGraphicsState state, bool global, int saveLevel) : PsComposite(global, saveLevel)
{
    public PsGraphicsState State { get; set; } = state;
}
