using System.Globalization;
using System.Text;

using Egap.Pdf.Content;
using Egap.Pdf.Objects;

namespace Egap.Pdf.PostScript;

/// <summary>
/// The PDF output device: each painting operator becomes PDF content through <see cref="PdfContentWriter"/>, in device space
/// (a tenth of a point) under one scaling <c>cm</c>. PostScript's clip, which <c>gsave</c> and <c>grestore</c> keep, becomes
/// nested <c>q</c> and <c>W n</c>: before each mark the clips that differ are closed and opened again. Colour spaces other than
/// the device spaces become resources, made once a job: CIE-based colours as Lab, Separation and DeviceN with their tint
/// transform as a PostScript calculator function when it is one, else sampled.
/// </summary>
internal sealed partial class PostScriptPdfDevice(PdfDocument document) : PostScriptDevice
{
    /// <summary>The largest coordinate written, in device units; further points are drawn at this distance (off any page).</summary>
    private const double MaxCoordinate = 1e8;

    /// <summary>Samples of a sampled tint transform, all inputs together.</summary>
    private const int MaxSamples = 4096;

    private readonly List<PageRecord> pages = [];
    private readonly Dictionary<string, (PdfObject Value, int Index)> spaceObjects = [];
    private readonly Dictionary<PsColorSpace, string> spaceKeys = [];
    private readonly List<PsClip> appliedClips = [];
    private readonly List<Emitted> savedEmitted = [];
    private PdfContentWriter content = new();
    private PdfDictionary colorSpaces = [];
    private PdfDictionary graphicsStates = [];
    private PdfDictionary fonts = [];
    private PdfDictionary xObjects = [];
    private Emitted emitted = Emitted.Initial;
    private bool marks;

    /// <summary>One finished page: its size, content and resources.</summary>
    public sealed record PageRecord(double Width, double Height, byte[] Content, PdfDictionary Resources);

    /// <summary>The graphics state the content has set so far, to leave out operators that change nothing.</summary>
    private record struct Emitted(
        PsColorSpace? FillSpace, double[]? FillColor, object? FillPattern, PsColorSpace? StrokeSpace, double[]? StrokeColor, object? StrokePattern,
        double LineWidth, int Cap, int Join, double Miter, string Dash, double Flatness, string? GraphicsState)
    {
        public static Emitted Initial => new(null, null, null, null, null, null, double.NaN, 0, 0, 10, "", 1, null);
    }

    public IReadOnlyList<PageRecord> Pages => pages;

    public override bool HasMarks => marks;

    public override void ErasePage()
    {
        inText = false;
        pendingText.Clear();
        pendingCodes.Clear();
        content = new PdfContentWriter();
        colorSpaces = [];
        graphicsStates = [];
        fonts = [];
        xObjects = [];
        patterns = [];
        shadings = [];
        appliedClips.Clear();
        savedEmitted.Clear();
        emitted = Emitted.Initial;
        marks = false;
    }

    public override void TransmitPage()
    {
        // The page so far, its clips closed, under the scale from device units to points.
        EndText();
        PdfContentWriter page = new();
        double unit = 1 / PostScriptInterpreter.DeviceScale;
        page.Save().Transform(unit, 0, 0, unit, 0, 0);
        ApplyClip(null);
        page.Raw(content.ToArray());
        page.Restore();
        PdfDictionary resources = [];
        if (colorSpaces.Count > 0)
        {
            resources["ColorSpace"] = colorSpaces.Clone();
        }

        if (graphicsStates.Count > 0)
        {
            resources["ExtGState"] = graphicsStates.Clone();
        }

        if (fonts.Count > 0)
        {
            resources["Font"] = fonts.Clone();
        }

        if (xObjects.Count > 0)
        {
            resources["XObject"] = xObjects.Clone();
        }

        AddResources(resources, "Pattern", patterns);
        AddResources(resources, "Shading", shadings);

        pages.Add(new PageRecord(PageWidth, PageHeight, marks ? page.ToArray() : [], resources));
        PageCount++;
    }

    // ----- painting -----

    public override void Fill(PostScriptInterpreter interpreter, PsGraphicsState state, PsPath path, bool evenOdd)
    {
        if (path.IsEmpty || path.PointCount < 2 && !HasSegments(path))
        {
            return;
        }

        EndText();
        ApplyClip(state.Clip);
        if (!SetColor(interpreter, state, stroke: false))
        {
            return;
        }

        SetGraphicsState(state);
        WritePath(path, capture);
        content.Fill(evenOdd);
        marks = true;
        interpreter.Charge(path.PointCount);
    }

    public override void Stroke(PostScriptInterpreter interpreter, PsGraphicsState state, PsPath path)
    {
        if (path.IsEmpty)
        {
            return;
        }

        PsMatrix m = capture is { } toGlyph ? Snap(state.Matrix.Multiply(toGlyph)) : state.Matrix;
        double scale = Math.Sqrt(Math.Abs(m.Determinant));
        if (!(scale > 0) || !double.IsFinite(scale))
        {
            return;
        }

        EndText();
        ApplyClip(state.Clip);
        if (!SetColor(interpreter, state, stroke: true))
        {
            return;
        }

        SetGraphicsState(state);
        Egami.Drawing.DashPattern? dash = interpreter.DashFor(path, state);
        bool conformal = Math.Abs(m.A - m.D) <= 1e-9 * scale && Math.Abs(m.B + m.C) <= 1e-9 * scale
            || Math.Abs(m.A + m.D) <= 1e-9 * scale && Math.Abs(m.B - m.C) <= 1e-9 * scale;
        if (conformal)
        {
            // A rotation and uniform scale: the pen is a circle in device space too, so the path stays in device space.
            SetLineStyle(state.LineWidth * scale, state, dash, scale, state.Flatness);
            WritePath(path, capture);
            content.Stroke();
        }
        else if (state.Matrix.TryInvert(out PsMatrix inverse))
        {
            // A skewed or stretched pen: the stroke is drawn in user space under the CTM.
            content.Save().Transform(m.A, m.B, m.C, m.D, m.E, m.F);
            Emitted outer = emitted;
            emitted = emitted with { LineWidth = double.NaN, Dash = "\0", Flatness = double.NaN };
            SetLineStyle(state.LineWidth, state, dash, 1, state.Flatness / scale);
            WritePath(path, inverse);
            content.Stroke();
            content.Restore();
            emitted = outer;
        }

        marks = true;
        interpreter.Charge(path.PointCount);
    }

    private static bool HasSegments(PsPath path)
    {
        foreach (PsPathVerb verb in path.Verbs)
        {
            if (verb is PsPathVerb.Line or PsPathVerb.Curve)
            {
                return true;
            }
        }

        return false;
    }

    private void WritePath(PsPath path, PsMatrix? transform)
    {
        int decimals = capture is not null && transform == capture ? snapDecimals : -1;
        ReadOnlySpan<double> p = path.Points;
        int k = 0;
        foreach (PsPathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PsPathVerb.Move:
                    {
                        (double x, double y) = Point(p, k, transform, decimals);
                        content.MoveTo(x, y);
                        k += 2;
                        break;
                    }

                case PsPathVerb.Line:
                    {
                        (double x, double y) = Point(p, k, transform, decimals);
                        content.LineTo(x, y);
                        k += 2;
                        break;
                    }

                case PsPathVerb.Curve:
                    {
                        (double x1, double y1) = Point(p, k, transform, decimals);
                        (double x2, double y2) = Point(p, k + 2, transform, decimals);
                        (double x3, double y3) = Point(p, k + 4, transform, decimals);
                        content.CurveTo(x1, y1, x2, y2, x3, y3);
                        k += 6;
                        break;
                    }

                default:
                    content.ClosePath();
                    break;
            }
        }
    }

    private static (double X, double Y) Point(ReadOnlySpan<double> p, int k, PsMatrix? transform, int decimals)
    {
        (double x, double y) = transform is { } t ? t.Transform(p[k], p[k + 1]) : (p[k], p[k + 1]);
        if (decimals >= 0)
        {
            (x, y) = (Math.Round(x, decimals), Math.Round(y, decimals));
        }

        return (Math.Clamp(x, -MaxCoordinate, MaxCoordinate), Math.Clamp(y, -MaxCoordinate, MaxCoordinate));
    }

    // ----- clip -----

    /// <summary>Brings the content's clip to <paramref name="clip"/>: closes the clips it does not share, opens the ones it lacks.</summary>
    private void ApplyClip(PsClip? clip)
    {
        // In a glyph being captured, only the clips the glyph's procedure set are its own.
        int floor = captureClip?.Depth ?? 0;
        int depth = Math.Max(0, (clip?.Depth ?? 0) - floor);
        PsClip[] chain = new PsClip[depth];
        for (PsClip? c = clip; c is not null && c.Depth > floor; c = c.Parent)
        {
            chain[c.Depth - floor - 1] = c;
        }

        int common = 0;
        while (common < appliedClips.Count && common < chain.Length && ReferenceEquals(appliedClips[common], chain[common]))
        {
            common++;
        }

        while (appliedClips.Count > common)
        {
            content.Restore();
            appliedClips.RemoveAt(appliedClips.Count - 1);
            emitted = savedEmitted[^1];
            savedEmitted.RemoveAt(savedEmitted.Count - 1);
        }

        for (int i = common; i < chain.Length; i++)
        {
            content.Save();
            savedEmitted.Add(emitted);
            appliedClips.Add(chain[i]);
            WritePath(chain[i].Path, capture);
            content.Clip(chain[i].EvenOdd).EndPath();
        }
    }

    // ----- graphics state -----

    private void SetGraphicsState(PsGraphicsState state)
    {
        string? key = state.Overprint || state.StrokeAdjust ? (state.Overprint ? "O" : "") + (state.StrokeAdjust ? "S" : "") : null;
        if (key == emitted.GraphicsState || (key is null && emitted.GraphicsState is null))
        {
            return;
        }

        string name = "GS" + (key ?? "N");
        if (graphicsStates[name] is null)
        {
            PdfDictionary gs = new()
            {
                ["Type"] = PdfName.Get("ExtGState"),
                ["OP"] = state.Overprint,
                ["op"] = state.Overprint,
                ["SA"] = state.StrokeAdjust,
            };
            graphicsStates[name] = gs;
        }

        content.GraphicsState(PdfName.Get(name));
        emitted = emitted with { GraphicsState = key };
    }

    private void SetLineStyle(double width, PsGraphicsState state, Egami.Drawing.DashPattern? dash, double scale, double flatness)
    {
        if (width != emitted.LineWidth)
        {
            content.LineWidth(width);
            emitted = emitted with { LineWidth = width };
        }

        if (state.LineCap != emitted.Cap)
        {
            content.LineCap(state.LineCap);
            emitted = emitted with { Cap = state.LineCap };
        }

        if (state.LineJoin != emitted.Join)
        {
            content.LineJoin(state.LineJoin);
            emitted = emitted with { Join = state.LineJoin };
        }

        if (state.MiterLimit != emitted.Miter)
        {
            content.MiterLimit(state.MiterLimit);
            emitted = emitted with { Miter = state.MiterLimit };
        }

        double[] lengths = dash is null ? [] : state.Dashes.Select(d => d * scale).ToArray();
        double phase = dash is null ? 0 : state.DashOffset * scale;
        string key = dash is null ? "" : string.Join(' ', lengths.Select(l => l.ToString("R", CultureInfo.InvariantCulture))) + "/" + phase.ToString("R", CultureInfo.InvariantCulture);
        if (key != emitted.Dash)
        {
            content.Dash(lengths, phase);
            emitted = emitted with { Dash = key };
        }

        if (flatness != emitted.Flatness && double.IsFinite(flatness))
        {
            content.Flatness(Math.Clamp(flatness, 0, 100));
            emitted = emitted with { Flatness = flatness };
        }
    }

    // ----- colour -----

    /// <summary>Sets the fill or stroke colour; false when the colour paints nothing (a null pattern).</summary>
    private bool SetColor(PostScriptInterpreter interpreter, PsGraphicsState state, bool stroke)
    {
        if (uncolored)
        {
            // A glyph cached without colour (setcachedevice): the colour comes from the text that shows it.
            return true;
        }

        PsColorSpace space = state.ColorSpace;
        double[] color = state.Color;
        object? pattern = space.Family == PsColorFamily.Pattern ? state.Pattern.Reference : null;
        PsColorSpace? lastSpace = stroke ? emitted.StrokeSpace : emitted.FillSpace;
        double[]? lastColor = stroke ? emitted.StrokeColor : emitted.FillColor;

        // A pattern has a cell for each overprint, so a change of that is another colour.
        bool sameCell = pattern is null || state.Overprint == (emitted.GraphicsState?.Contains('O', StringComparison.Ordinal) == true);
        if (sameCell && ReferenceEquals(lastSpace, space) && ReferenceEquals(stroke ? emitted.StrokePattern : emitted.FillPattern, pattern) && lastColor is not null && lastColor.AsSpan().SequenceEqual(color))
        {
            return true;
        }

        if (space.Family != PsColorFamily.Pattern)
        {
            WriteColor(interpreter, space, color, stroke);
        }
        else if (!SetPattern(interpreter, state, stroke))
        {
            return false;
        }

        emitted = stroke
            ? emitted with { StrokeSpace = space, StrokeColor = color, StrokePattern = pattern }
            : emitted with { FillSpace = space, FillColor = color, FillPattern = pattern };
        return true;
    }

    private void WriteColor(PostScriptInterpreter interpreter, PsColorSpace space, double[] color, bool stroke)
    {
        // An Indexed colour is drawn as the base colour it selects.
        if (space.Family == PsColorFamily.Indexed)
        {
            WriteColor(interpreter, space.Base!, PostScriptInterpreter.IndexedColor(space, color[0]), stroke);
            return;
        }

        switch (space.Family)
        {
            case PsColorFamily.DeviceGray:
                content.Gray(color[0], stroke);
                return;
            case PsColorFamily.DeviceRGB:
                content.Rgb(color[0], color[1], color[2], stroke);
                return;
            case PsColorFamily.DeviceCMYK:
                content.Cmyk(color[0], color[1], color[2], color[3], stroke);
                return;
        }

        PdfName name = SpaceResource(interpreter, space);
        content.ColorSpace(name, stroke);
        if (space.Cie is not null)
        {
            (double l, double a, double b) = LabOf(interpreter, space, color);
            content.Color([l, a, b], stroke: stroke);
        }
        else
        {
            content.Color(color, stroke: stroke);
        }
    }

    private static (double L, double A, double B) LabOf(PostScriptInterpreter interpreter, PsColorSpace space, double[] color)
    {
        (double x, double y, double z) = interpreter.CieToXyz(space, color);
        (double l, double a, double b) = PostScriptInterpreter.XyzToLab(x, y, z, space.Cie!.WhitePoint);
        return (Math.Clamp(Finite(l), 0, 100), Math.Clamp(Finite(a), -128, 127), Math.Clamp(Finite(b), -128, 127));
    }

    private static double Finite(double v) => double.IsFinite(v) ? v : 0;

    /// <summary>The page's resource name for a colour space.</summary>
    private PdfName SpaceResource(PostScriptInterpreter interpreter, PsColorSpace space)
    {
        PdfObject value = SpaceObject(interpreter, space);
        string name = SpaceResourceName(space);
        if (colorSpaces[name] is null)
        {
            colorSpaces[name] = value;
        }

        return PdfName.Get(name);
    }

    /// <summary>The resource name of a space <see cref="SpaceObject"/> has made.</summary>
    private string SpaceResourceName(PsColorSpace space)
    {
        return "Cs" + spaceObjects[spaceKeys[space]].Index.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A colour space as a PDF object, a device space's name or a reference, made in the document the first time the job uses it.</summary>
    private PdfObject SpaceObject(PostScriptInterpreter interpreter, PsColorSpace space)
    {
        if (!spaceKeys.TryGetValue(space, out string? key))
        {
            key = SpaceKey(space);
            spaceKeys[space] = key;
        }

        if (!spaceObjects.TryGetValue(key, out (PdfObject Value, int Index) made))
        {
            PdfObject value = MakeSpace(interpreter, space);
            made = (value is PdfArray ? ParentDocument.Objects.Add(value) : value, spaceObjects.Count);
            spaceObjects[key] = made;
        }

        return made.Value;
    }

    /// <summary>What makes two colour spaces the same PDF resource: the family, white point, colorants and procedure.</summary>
    private static string SpaceKey(PsColorSpace space)
    {
        StringBuilder key = new();
        key.Append(space.Family);
        if (space.Cie is { } cie)
        {
            key.Append(':').AppendJoin(',', cie.WhitePoint.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
        }

        if (space.Names is { } names)
        {
            key.Append(':').AppendJoin('\u0001', names);
        }

        if (space.Base is { } alternative)
        {
            key.Append('>').Append(SpaceKey(alternative));
        }

        if (space.TintTransform.Reference is { } tint)
        {
            key.Append('#').Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(tint)).Append('@').Append(space.TintTransform.Start);
        }

        return key.ToString();
    }

    private PdfObject MakeSpace(PostScriptInterpreter interpreter, PsColorSpace space)
    {
        switch (space.Family)
        {
            case PsColorFamily.DeviceGray:
                return PdfName.Get("DeviceGray");
            case PsColorFamily.DeviceRGB:
                return PdfName.Get("DeviceRGB");
            case PsColorFamily.DeviceCMYK:
                return PdfName.Get("DeviceCMYK");
        }

        if (space.Cie is { } cie)
        {
            return new PdfArray
            {
                PdfName.Get("Lab"),
                new PdfDictionary
                {
                    ["WhitePoint"] = new PdfArray { cie.WhitePoint[0], cie.WhitePoint[1], cie.WhitePoint[2] },
                    ["Range"] = new PdfArray { -128, 127, -128, 127 },
                },
            };
        }

        // Separation and DeviceN: the alternative space and the tint transform as a function.
        PsColorSpace alternative = space.Base!;
        PdfObject alternativeObject = MakeSpace(interpreter, alternative);
        PdfObject function = TintFunction(interpreter, space);
        PdfArray array = space.Family == PsColorFamily.Separation
            ? [PdfName.Get("Separation"), PdfName.Get(space.Names![0]), alternativeObject, function]
            : [PdfName.Get("DeviceN"), new PdfArray(space.Names!.Select(n => (PdfObject)PdfName.Get(n))), alternativeObject, function];
        return array;
    }

    /// <summary>
    /// The tint transform as a PDF function: a type 4 (PostScript calculator) function when the procedure uses only the
    /// calculator's operators, else a type 0 function sampled by running it; with a CIE-based alternative space the samples
    /// are Lab colours.
    /// </summary>
    private PdfReference TintFunction(PostScriptInterpreter interpreter, PsColorSpace space)
    {
        int inputs = space.Components;
        PsColorSpace alternative = space.Base!;
        bool lab = alternative.Cie is not null;
        int outputs = lab ? 3 : alternative.Components;
        PdfArray domain = [];
        for (int i = 0; i < inputs; i++)
        {
            domain.Add(0);
            domain.Add(1);
        }

        double[] range = lab ? [0, 100, -128, 127, -128, 127] : Enumerable.Range(0, outputs * 2).Select(i => (double)(i % 2)).ToArray();
        PdfArray rangeArray = new(range.Select(v => (PdfObject)v));
        if (!lab && PsCalculator.TryWrite(space.TintTransform, out string? program))
        {
            PdfStream calculator = new(new PdfDictionary { ["FunctionType"] = 4, ["Domain"] = domain, ["Range"] = rangeArray });
            calculator.SetDecodedBytes(Encoding.ASCII.GetBytes(program!), compress: program!.Length > 64);
            return ParentDocument.Objects.Add(calculator);
        }

        int per = Math.Max(2, (int)Math.Floor(Math.Pow(MaxSamples, 1.0 / inputs)));
        if (inputs == 1)
        {
            per = 256;
        }

        int total = (int)Math.Pow(per, inputs);
        byte[] samples = new byte[total * outputs * 2];
        double[] tints = new double[inputs];
        for (int s = 0; s < total; s++)
        {
            int rest = s;
            for (int i = 0; i < inputs; i++)
            {
                tints[i] = (double)(rest % per) / (per - 1);
                rest /= per;
            }

            double[] value = interpreter.TintTransform(space, tints) ?? new double[alternative.Components];
            if (lab)
            {
                (double l, double a, double b) = LabOf(interpreter, alternative, value);
                value = [l, a, b];
            }

            for (int o = 0; o < outputs; o++)
            {
                double lo = range[2 * o], hi = range[(2 * o) + 1];
                int v = (int)Math.Round(Math.Clamp((value[o] - lo) / (hi - lo), 0, 1) * 65535);
                samples[((s * outputs) + o) * 2] = (byte)(v >> 8);
                samples[(((s * outputs) + o) * 2) + 1] = (byte)v;
            }
        }

        PdfStream sampled = new(new PdfDictionary
        {
            ["FunctionType"] = 0,
            ["Domain"] = domain,
            ["Range"] = rangeArray,
            ["Size"] = new PdfArray(Enumerable.Repeat((PdfObject)per, inputs)),
            ["BitsPerSample"] = 16,
        });
        sampled.SetDecodedBytes(samples);
        return ParentDocument.Objects.Add(sampled);
    }

    /// <summary>The document the device's colour spaces and functions are written into.</summary>
    public PdfDocument ParentDocument { get; } = document;
}
