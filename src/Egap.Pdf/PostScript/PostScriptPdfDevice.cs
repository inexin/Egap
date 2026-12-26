using System.Globalization;
using System.Security.Cryptography;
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
    private const int MaxSampleCount = 1 << 22;

    private readonly List<PageRecord> pages = [];
    private readonly Dictionary<string, (PdfObject Value, int Index)> spaceObjects = [];
    // Weakly: a space the program no longer has needs no key.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PsColorSpace, string> spaceKeys = [];
    private readonly List<PsClip> appliedClips = [];
    private readonly List<Emitted> savedEmitted = [];
    private PdfContentWriter content = new();
    private PdfDictionary colorSpaces = [];
    private PdfDictionary graphicsStates = [];
    private PdfDictionary fonts = [];
    private PdfDictionary xObjects = [];
    private Emitted emitted = Emitted.Initial;
    private bool marks, visible;

    /// <summary>One finished page: its size, content and resources.</summary>
    public sealed record PageRecord(double Width, double Height, byte[] Content, PdfDictionary Resources);

    /// <summary>The graphics state the content has set so far, to leave out operators that change nothing.</summary>
    private record struct Emitted(
        PsColorSpace? FillSpace, double[]? FillColor, object? FillPattern, PsColorSpace? StrokeSpace, double[]? StrokeColor, object? StrokePattern,
        double LineWidth, int Cap, int Join, double Miter, string Dash, double Flatness, string? GraphicsState, PsTransfer? FillTransfer = null, PsTransfer? StrokeTransfer = null)
    {
        public static Emitted Initial => new(null, null, null, null, null, null, double.NaN, 0, 0, 10, "", 1, null);
    }

    public IReadOnlyList<PageRecord> Pages => pages;

    public override bool HasMarks => marks;

    public override bool HasVisibleMarks => visible;

    public override void ErasePage()
    {
        inText = false;
        pendingText.Clear();
        pendingCodes.Clear();
        released += counted;
        counted = 0;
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
        marks = visible = false;
    }

    public override long TransmitPage()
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

        byte[] bytes = marks ? page.ToArray() : [];
        pages.Add(new PageRecord(PageWidth, PageHeight, bytes, resources));
        PageCount++;
        int named = colorSpaces.Count + graphicsStates.Count + fonts.Count + xObjects.Count + patterns.Count + shadings.Count;
        return bytes.Length + 1024 + (named * 64L);
    }

    // ----- painting -----

    // Bytes of the content in use counted against MaxMemory, and those of content erased since, still to be given back.
    private long counted, released;

    /// <summary>Counts what the content has grown by against MaxMemory; every painting operator starts here.</summary>
    private void Account(PostScriptInterpreter interpreter)
    {
        if (released > 0)
        {
            interpreter.Release(released);
            released = 0;
        }

        if (content.Length > counted)
        {
            long grown = content.Length - counted;
            counted = content.Length;
            interpreter.Allocate(grown, global: true);
        }
    }

    public override void Fill(PostScriptInterpreter interpreter, PsGraphicsState state, PsPath path, bool evenOdd)
    {
        if (path.IsEmpty || path.PointCount < 2 && !HasSegments(path))
        {
            return;
        }

        EndText();
        Account(interpreter);
        ApplyClip(state.Clip);
        if (!SetColor(interpreter, state, stroke: false))
        {
            return;
        }

        SetGraphicsState(state);
        WritePath(path, capture);
        content.Fill(evenOdd);
        marks = true;
        visible |= !IsWhite(interpreter, state);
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
        Account(interpreter);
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
        visible |= !IsWhite(interpreter, state);
        interpreter.Charge(path.PointCount);
    }

    /// <summary>Whether a state paints in white: the paper's colour in the device spaces.</summary>
    private static bool IsWhite(PostScriptInterpreter interpreter, PsGraphicsState state)
    {
        // Other spaces may show even white as something else, and a pattern is no colour at all: its Color is empty or a tint.
        double white;
        switch (state.ColorSpace.Family)
        {
            case PsColorFamily.DeviceGray or PsColorFamily.DeviceRGB:
                white = 1;
                break;
            case PsColorFamily.DeviceCMYK:
                white = 0;
                break;
            default:
                return false;
        }

        foreach (double component in state.Color)
        {
            if (component != white)
            {
                return false;
            }
        }

        return TransferOf(interpreter, state) is null;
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
            if (chain[i].Path.IsEmpty)
            {
                // W needs a path before it (ISO 32000-1 8.5.4): an empty rectangle clips everything.
                content.Rectangle(0, 0, 0, 0);
            }
            else
            {
                WritePath(chain[i].Path, capture);
            }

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
        PsTransfer? transfer = TransferOf(interpreter, state);
        if (sameCell && ReferenceEquals(transfer, stroke ? emitted.StrokeTransfer : emitted.FillTransfer) && ReferenceEquals(lastSpace, space) && ReferenceEquals(stroke ? emitted.StrokePattern : emitted.FillPattern, pattern) && lastColor is not null && lastColor.AsSpan().SequenceEqual(color))
        {
            return true;
        }

        if (space.Family != PsColorFamily.Pattern)
        {
            WriteColor(interpreter, space, color, stroke, transfer);
        }
        else if (!SetPattern(interpreter, state, stroke))
        {
            return false;
        }

        emitted = stroke
            ? emitted with { StrokeSpace = space, StrokeColor = color, StrokePattern = pattern, StrokeTransfer = transfer }
            : emitted with { FillSpace = space, FillColor = color, FillPattern = pattern, FillTransfer = transfer };
        return true;
    }

    /// <summary>The state's transfer functions, or null when they change nothing.</summary>
    internal static PsTransfer? TransferOf(PostScriptInterpreter interpreter, PsGraphicsState state) =>
        state.AppliedTransfer is { } transfer && transfer.Changes(interpreter) ? transfer : null;

    private void WriteColor(PostScriptInterpreter interpreter, PsColorSpace space, double[] color, bool stroke, PsTransfer? transfer)
    {
        // An Indexed colour is drawn as the base colour it selects.
        if (space.Family == PsColorFamily.Indexed)
        {
            WriteColor(interpreter, space.Base!, PostScriptInterpreter.IndexedColor(space, color[0]), stroke, transfer);
            return;
        }

        if (transfer is not null && space.Cie is null)
        {
            color = transfer.Apply(space, color);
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
            (double l, double a, double b) = LabOf(interpreter, space, color, transfer);
            content.Color([l, a, b], stroke: stroke);
        }
        else
        {
            content.Color(color, stroke: stroke);
        }
    }

    private static (double L, double A, double B) LabOf(PostScriptInterpreter interpreter, PsColorSpace space, double[] color, PsTransfer? transfer = null)
    {
        (double x, double y, double z) = interpreter.CieToXyz(space, color);
        if (transfer is not null)
        {
            (x, y, z) = Transferred(x, y, z, space.Cie!.WhitePoint, transfer);
        }

        (double l, double a, double b) = PostScriptInterpreter.XyzToLab(x, y, z, space.Cie!.WhitePoint);
        return (Math.Clamp(Finite(l), 0, 100), Math.Clamp(Finite(a), -128, 127), Math.Clamp(Finite(b), -128, 127));
    }

    /// <summary>A CIE colour through the transfer functions of an RGB device, sRGB with the space's white.</summary>
    internal static (double X, double Y, double Z) Transferred(double x, double y, double z, double[] white, PsTransfer transfer)
    {
        const double Wx = 0.9505, Wz = 1.0891;
        (x, y, z) = (x / white[0] * Wx, y / white[1], z / white[2] * Wz);
        (double r, double g, double b) = transfer.Apply(
            Encode((3.2406 * x) - (1.5372 * y) - (0.4986 * z)),
            Encode((-0.9689 * x) + (1.8758 * y) + (0.0415 * z)),
            Encode((0.0557 * x) - (0.2040 * y) + (1.0570 * z)));
        (r, g, b) = (Linear(r), Linear(g), Linear(b));
        return (((0.4124 * r) + (0.3576 * g) + (0.1805 * b)) / Wx * white[0],
            ((0.2126 * r) + (0.7152 * g) + (0.0722 * b)) * white[1],
            ((0.0193 * r) + (0.1192 * g) + (0.9505 * b)) / Wz * white[2]);

        static double Encode(double v) => Math.Clamp(v <= 0.0031308 ? v * 12.92 : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055, 0, 1);
        static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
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
        spaceKeys.TryGetValue(space, out string? key);
        return "Cs" + spaceObjects[key!].Index.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A colour space as a PDF object, a device space's name or a reference, made in the document the first time the job uses it.</summary>
    private PdfObject SpaceObject(PostScriptInterpreter interpreter, PsColorSpace space)
    {
        string key = KeyOf(interpreter, space);
        if (!spaceObjects.TryGetValue(key, out (PdfObject Value, int Index) made))
        {
            PdfObject value = MakeSpace(interpreter, space);
            made = (value is PdfArray ? ParentDocument.Objects.Add(value) : value, spaceObjects.Count);
            spaceObjects[key] = made;
            interpreter.Allocate((key.Length * 2L) + 512, global: true);
        }

        return made.Value;
    }

    /// <summary>A space's key, worked out once for each space.</summary>
    private string KeyOf(PostScriptInterpreter interpreter, PsColorSpace space)
    {
        if (!spaceKeys.TryGetValue(space, out string? key))
        {
            key = SpaceKey(interpreter, space);
            spaceKeys.Add(space, key);
        }

        return key;
    }

    /// <summary>What makes two colour spaces the same PDF resource: the family, white point, colorants and procedure.</summary>
    private static string SpaceKey(PostScriptInterpreter interpreter, PsColorSpace space)
    {
        StringBuilder key = new();
        key.Append(space.Family);
        if (space.Cie is { } cie)
        {
            key.Append(':').AppendJoin(',', cie.WhitePoint.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
        }

        if (space.Names is { } names)
        {
            // Long names go in as their digest: the key is kept with every space that says it.
            int length = 0;
            foreach (string name in names)
            {
                length += name.Length;
            }

            interpreter.Charge(length / 64);
            key.Append(':');
            if (length <= 256)
            {
                key.AppendJoin('\u0001', names);
            }
            else
            {
                key.Append(Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(string.Join('\u0001', names)))));
            }
        }

        if (space.Base is { } alternative)
        {
            key.Append('>').Append(SpaceKey(interpreter, alternative));

            // A tint function is sampled through all of a CIE-based alternative, not only its white point.
            if (space.TintTransform.Reference is not null && alternative.Cie is { } through)
            {
                AppendCie(interpreter, key, through);
            }
        }

        if (space.TintTransform.Reference is { } tint)
        {
            key.Append('#').Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(tint)).Append('@').Append(space.TintTransform.Start);
        }

        return key.ToString();
    }

    /// <summary>Every parameter of a CIE-based space: numbers by value, procedures and tables by which they are.</summary>
    private static void AppendCie(PostScriptInterpreter interpreter, StringBuilder key, PsCie cie)
    {
        foreach (double[] numbers in (double[][])[cie.RangeIn, cie.RangeHijk, cie.RangeAbc, cie.MatrixAbc, cie.RangeLmn, cie.MatrixLmn, cie.BlackPoint])
        {
            key.Append('|').AppendJoin(',', numbers.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
        }

        foreach (PsObject[] procedures in (PsObject[][])[cie.DecodeIn, cie.DecodeAbc, cie.DecodeLmn])
        {
            key.Append('|');
            foreach (PsObject procedure in procedures)
            {
                key.Append(procedure.Reference is { } body ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(body) : 0)
                    .Append('@').Append(procedure.Start).Append('+').Append(procedure.Length).Append(',');
            }
        }

        key.Append('|').AppendJoin(',', cie.TableSize);
        if (cie.TableStrings.Length == 0)
        {
            return;
        }

        // One digest of all the strings, which are all of the length the table's size gives.
        long bytes = (long)cie.TableStrings.Length * cie.TableStrings[0].Length;
        interpreter.Charge(cie.TableStrings.Length + (bytes / 64));
        // A few strings go in as a digest each, more of them as one digest of them all, so that the key stays short.
        if (cie.TableStrings.Length <= 64)
        {
            foreach (byte[] table in cie.TableStrings)
            {
                key.Append('|').Append(Convert.ToHexString(SHA256.HashData(table)));
            }

            return;
        }

        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (byte[] table in cie.TableStrings)
        {
            digest.AppendData(table);
        }

        key.Append('|').Append(Convert.ToHexString(digest.GetHashAndReset()));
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

    private readonly Dictionary<(PsTransfer Transfer, string Space), PdfReference> transferSpaces = [];

    /// <summary>
    /// A device, Separation or DeviceN space with transfer functions in it, for images and shadings whose values can't be
    /// changed themselves: a DeviceN space of colorants no device has, whose tint transform is the functions and then the
    /// space's own.
    /// </summary>
    private PdfReference TransferSpace(PostScriptInterpreter interpreter, PsColorSpace space, PsTransfer transfer)
    {
        (PsTransfer, string) key = (transfer, KeyOf(interpreter, space));
        if (!transferSpaces.TryGetValue(key, out PdfReference? made))
        {
            PsColorSpace target = space.Base ?? space;
            PdfReference function = SampledFunction(interpreter, space.Components, target, c =>
            {
                double[] changed = transfer.Apply(space, c);
                return ReferenceEquals(target, space) ? changed : interpreter.TintTransform(space, changed);
            });
            PdfArray names = new(Enumerable.Range(1, space.Components).Select(i => (PdfObject)PdfName.Get("Transfer" + i.ToString(CultureInfo.InvariantCulture))));
            made = ParentDocument.Objects.Add(new PdfArray { PdfName.Get("DeviceN"), names, MakeSpace(interpreter, target), function });
            interpreter.Allocate(1024, global: true);
            transferSpaces[key] = made;
        }

        return made;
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
        if (alternative.Cie is null && PsCalculator.TryWrite(space.TintTransform, out string? program))
        {
            PdfStream calculator = new(new PdfDictionary { ["FunctionType"] = 4, ["Domain"] = UnitRanges(inputs), ["Range"] = UnitRanges(alternative.Components) });
            interpreter.Charge(program!.Length / 64);
            interpreter.Allocate(program.Length + 512, global: true);
            calculator.SetDecodedBytes(Encoding.ASCII.GetBytes(program), compress: program.Length > 64);
            return ParentDocument.Objects.Add(calculator);
        }

        return SampledFunction(interpreter, inputs, alternative, tints => interpreter.TintTransform(space, tints));
    }

    private static PdfArray UnitRanges(int count) => new(Enumerable.Range(0, count * 2).Select(i => (PdfObject)(i % 2)));

    /// <summary>A type 0 function from <paramref name="inputs"/> values of 0 to 1 to colours of a space, Lab for a CIE-based one.</summary>
    private PdfReference SampledFunction(PostScriptInterpreter interpreter, int inputs, PsColorSpace alternative, Func<double[], double[]?> evaluate)
    {
        bool lab = alternative.Cie is not null;
        int outputs = lab ? 3 : alternative.Components;
        double[] range = lab ? [0, 100, -128, 127, -128, 127] : Enumerable.Range(0, outputs * 2).Select(i => (double)(i % 2)).ToArray();
        int per = Math.Max(2, (int)Math.Floor(Math.Pow(MaxSamples, 1.0 / inputs)));
        if (inputs == 1)
        {
            per = 256;
        }

        // Two samples a colorant is the least there can be, so many colorants give too many.
        double count = Math.Pow(per, inputs);
        if (count > MaxSampleCount)
        {
            throw new PdfLimitException(nameof(PostScriptLimits.MaxMemory), $"A tint transform of {inputs} colorants needs too many samples.");
        }

        int total = (int)count;
        interpreter.Allocate((total * outputs * 2L) + 512, global: true);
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

            double[] value = evaluate(tints) ?? new double[alternative.Components];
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
            ["Domain"] = UnitRanges(inputs),
            ["Range"] = new PdfArray(range.Select(v => (PdfObject)v)),
            ["Size"] = new PdfArray(Enumerable.Repeat((PdfObject)per, inputs)),
            ["BitsPerSample"] = 16,
        });
        sampled.SetDecodedBytes(samples);
        return ParentDocument.Objects.Add(sampled);
    }

    /// <summary>The document the device's colour spaces and functions are written into.</summary>
    public PdfDocument ParentDocument { get; } = document;
}
