using System.Runtime.CompilerServices;
namespace Egap.Pdf.PostScript;

/// <summary>
/// The graphics state and its stack, coordinate systems and matrices, line style and the device-dependent parameters
/// (PLRM 4.2, 4.3 and 7; operators in 8.1, "Graphics State Operators" and "Coordinate System and Matrix Operators").
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The device resolution in dots per inch: device space has ten units to a point, as a PDF writer's does.</summary>
    public const double DeviceResolution = 720;

    /// <summary>The scale from points to device units.</summary>
    public const double DeviceScale = DeviceResolution / 72;

    private readonly List<GraphicsEntry> graphicsStack = [];
    private readonly HashSet<string> warned = [];
    private PsGraphicsState graphics = new();

    /// <summary>A graphics state on the stack: saved by <c>gsave</c>, or, with a save level, by <c>save</c>.</summary>
    private readonly record struct GraphicsEntry(PsGraphicsState State, int SaveLevel);

    /// <summary>Where painting goes; null paints nothing, as when only the language is wanted.</summary>
    public PostScriptDevice? Device { get; set; }

    /// <summary>The current graphics state.</summary>
    public PsGraphicsState Graphics => graphics;

    /// <summary>The warnings the job gave, each once: a code and a message.</summary>
    public List<(PdfWarningCode Code, string Message)> Warnings { get; } = [];

    /// <summary>Records a warning the first time <paramref name="key"/> is seen in the job.</summary>
    public void Warn(PdfWarningCode code, string key, string message)
    {
        if (warned.Add(key))
        {
            Warnings.Add((code, message));
        }
    }

    private void InstallGraphicsOperators()
    {
        Define("gsave", static ip => ip.GSave());
        Define("grestore", static ip => ip.GRestore());
        Define("grestoreall", static ip => ip.GRestoreAll());
        Define("clipsave", static ip => ip.ClipSave());
        Define("cliprestore", static ip => ip.ClipRestore());
        Define("initgraphics", static ip => ip.InitGraphics());
        Define("gstate", static ip => ip.GStateOperator());
        Define("setgstate", static ip => ip.SetGState());
        Define("currentgstate", static ip => ip.CurrentGState());

        Define("setlinewidth", static ip => ip.SetNumber(static (s, v) => s.LineWidth = Math.Abs(v)));
        Define("currentlinewidth", static ip => ip.PushChecked(PsObject.Real(ip.graphics.LineWidth)));
        Define("setlinecap", static ip => ip.SetLineStyle(static (s, v) => s.LineCap = v));
        Define("currentlinecap", static ip => ip.PushChecked(PsObject.Integer(ip.graphics.LineCap)));
        Define("setlinejoin", static ip => ip.SetLineStyle(static (s, v) => s.LineJoin = v));
        Define("currentlinejoin", static ip => ip.PushChecked(PsObject.Integer(ip.graphics.LineJoin)));
        Define("setmiterlimit", static ip => ip.SetMiterLimit());
        Define("currentmiterlimit", static ip => ip.PushChecked(PsObject.Real(ip.graphics.MiterLimit)));
        Define("setstrokeadjust", static ip => ip.SetBoolean(static (s, v) => s.StrokeAdjust = v));
        Define("currentstrokeadjust", static ip => ip.PushChecked(PsObject.Boolean(ip.graphics.StrokeAdjust)));
        Define("setdash", static ip => ip.SetDash());
        Define("currentdash", static ip => ip.CurrentDash());
        Define("setflat", static ip => ip.SetNumber(static (s, v) => s.Flatness = Math.Clamp(v, 0.2, 100)));
        Define("currentflat", static ip => ip.PushChecked(PsObject.Real(ip.graphics.Flatness)));
        Define("setsmoothness", static ip => ip.SetNumber(static (s, v) => s.Smoothness = Math.Clamp(v, 0, 1)));
        Define("currentsmoothness", static ip => ip.PushChecked(PsObject.Real(ip.graphics.Smoothness)));
        Define("setoverprint", static ip => ip.SetBoolean(static (s, v) => s.Overprint = v));
        Define("currentoverprint", static ip => ip.PushChecked(PsObject.Boolean(ip.graphics.Overprint)));

        Define("matrix", static ip => ip.MatrixOperator());
        Define("initmatrix", static ip => ip.SetCtm(ip.DefaultMatrix));
        Define("identmatrix", static ip => ip.FillMatrix(PsMatrix.Identity));
        Define("defaultmatrix", static ip => ip.FillMatrix(ip.DefaultMatrix));
        Define("currentmatrix", static ip => ip.FillMatrix(ip.graphics.Matrix));
        Define("setmatrix", static ip => ip.SetMatrix());
        Define("translate", static ip => ip.Translate());
        Define("scale", static ip => ip.Scale());
        Define("rotate", static ip => ip.Rotate());
        Define("concat", static ip => ip.Concat());
        Define("concatmatrix", static ip => ip.ConcatMatrix());
        Define("transform", static ip => ip.TransformOperator(distance: false, inverse: false));
        Define("dtransform", static ip => ip.TransformOperator(distance: true, inverse: false));
        Define("itransform", static ip => ip.TransformOperator(distance: false, inverse: true));
        Define("idtransform", static ip => ip.TransformOperator(distance: true, inverse: true));
        Define("invertmatrix", static ip => ip.InvertMatrix());

        InstallDeviceParameterOperators();
    }

    /// <summary>The largest path copied without adding up what all of them hold.</summary>
    private const long SmallPathBytes = 1 << 16;

    /// <summary>The gstate objects and patterns, which keep graphics states, and so paths, outside the stack.</summary>
    private readonly ConditionalWeakTable<PsGState, object?> gstates = [];
    private readonly HashSet<PsPath> heldPaths = new(ReferenceEqualityComparer.Instance);

    // ----- paths shared between graphics states -----

    /// <summary>The current path, ready to change: copied first when a saved state shares it.</summary>
    private PsPath WritablePath()
    {
        if (graphics.PathShared)
        {
            ChargePathCopy(graphics.Path);
        }

        return graphics.WritablePath();
    }

    /// <summary>
    /// Before a path is copied: counts the work, and stops the job when a large copy would take what graphics states hold in
    /// paths past the memory left.
    /// </summary>
    private void ChargePathCopy(PsPath path)
    {
        Charge(path.PointCount / 4);
        if (path.Bytes <= SmallPathBytes)
        {
            return;
        }

        heldPaths.Clear();
        long held = path.Bytes;
        Hold(graphics, ref held);
        foreach (GraphicsEntry entry in graphicsStack)
        {
            Hold(entry.State, ref held);
        }

        foreach (KeyValuePair<PsGState, object?> kept in gstates)
        {
            Hold(kept.Key.State, ref held);
        }

        heldPaths.Clear();
        if (held > MemoryLeft)
        {
            throw new PdfLimitException(nameof(PostScriptLimits.MaxMemory), $"The PostScript program made more than {limits.MaxMemory:N0} bytes.");
        }
    }

    /// <summary>Adds the paths a graphics state holds to <paramref name="held"/>, and counts the walk over it as work.</summary>
    private void Hold(PsGraphicsState state, ref long held)
    {
        long visited = 1;
        Count(state.Path, ref held);
        for (PsClip? clip = state.Clip; clip is not null; clip = clip.Parent)
        {
            visited++;
            Count(clip.Path, ref held);
        }

        for (PsClipStack? stack = state.ClipStack; stack is not null; stack = stack.Next)
        {
            visited++;
            for (PsClip? clip = stack.Clip; clip is not null; clip = clip.Parent)
            {
                visited++;
                Count(clip.Path, ref held);
            }
        }

        Charge(1 + (visited / 4));

        void Count(PsPath path, ref long total)
        {
            if (path.PointCount > 0 && heldPaths.Add(path))
            {
                total += path.Bytes;
            }
        }
    }

    // ----- the graphics state stack -----

    private PsError GSave()
    {
        if (graphicsStack.Count >= limits.MaxNesting)
        {
            return PsError.LimitCheck;
        }

        graphicsStack.Add(new GraphicsEntry(graphics.Copy(), 0));
        graphics.ClipStack = null;
        return PsError.None;
    }

    private PsError GRestore()
    {
        if (graphicsStack.Count == 0)
        {
            return PsError.None;
        }

        PsError error = LeaveDevice(graphicsStack[^1].State, out PsLeftDevice? left);
        if (error != PsError.None || graphicsStack.Count == 0)
        {
            return error;
        }

        GraphicsEntry top = graphicsStack[^1];
        if (top.SaveLevel != 0)
        {
            // Saved by save: restored, but left on the stack for restore to pop.
            graphics = top.State.Copy();
        }
        else
        {
            graphics = top.State;
            graphicsStack.RemoveAt(graphicsStack.Count - 1);
        }

        return ReturnToDevice(left);
    }

    private PsError GRestoreAll()
    {
        if (graphicsStack.Count == 0)
        {
            return PsError.None;
        }

        // The state it ends at: the bottommost, or the one the innermost save kept.
        int at = graphicsStack.Count - 1;
        while (at > 0 && graphicsStack[at].SaveLevel == 0)
        {
            at--;
        }

        PsError error = LeaveDevice(graphicsStack[at].State, out PsLeftDevice? left);
        if (error != PsError.None)
        {
            return error;
        }

        while (graphicsStack.Count > 0)
        {
            GraphicsEntry top = graphicsStack[^1];
            if (top.SaveLevel != 0)
            {
                graphics = top.State.Copy();
                break;
            }

            graphics = top.State;
            graphicsStack.RemoveAt(graphicsStack.Count - 1);
        }

        return ReturnToDevice(left);
    }

    /// <summary>The implicit <c>gsave</c> of <c>save</c> (PLRM 4.2.1).</summary>
    private void SaveGraphics(int level)
    {
        graphicsStack.Add(new GraphicsEntry(graphics.Copy(), level));
        graphics.ClipStack = null;
    }

    /// <summary>The graphics state part of <c>restore</c>: back to the state the save at <paramref name="level"/> kept.</summary>
    private void RestoreGraphics(int level)
    {
        for (int i = graphicsStack.Count - 1; i >= 0; i--)
        {
            GraphicsEntry entry = graphicsStack[i];
            graphicsStack.RemoveAt(i);
            if (entry.SaveLevel == level)
            {
                graphics = entry.State;
                return;
            }
        }
    }

    private PsError ClipSave()
    {
        int depth = 0;
        for (PsClipStack? s = graphics.ClipStack; s is not null; s = s.Next)
        {
            depth++;
        }

        if (depth >= limits.MaxNesting)
        {
            return PsError.LimitCheck;
        }

        graphics.ClipStack = new PsClipStack(graphics.Clip, graphics.ClipStack);
        return PsError.None;
    }

    private PsError ClipRestore()
    {
        if (graphics.ClipStack is { } stack)
        {
            graphics.Clip = stack.Clip;
            graphics.ClipStack = stack.Next;
        }
        else if (graphicsStack.Count > 0)
        {
            // No clipsave since the last gsave: the clip the gsave kept (PLRM 8.2, cliprestore).
            graphics.Clip = graphicsStack[^1].State.Clip;
        }

        return PsError.None;
    }

    /// <summary>Sets the state <c>initgraphics</c> gives (PLRM 8.2): default matrix, no path, page clip, black, default line style.</summary>
    public PsError InitGraphics()
    {
        graphics.Matrix = DefaultMatrix;
        NewPath();
        graphics.Clip = null;
        graphics.ColorSpace = PsColorSpace.Gray;
        graphics.Color = [0];
        graphics.Pattern = PsObject.Null;
        graphics.LineWidth = 1;
        graphics.LineCap = 0;
        graphics.LineJoin = 0;
        graphics.MiterLimit = 10;
        graphics.Dashes = [];
        graphics.DashArray = MakeArray([]);
        graphics.DashOffset = 0;
        return PsError.None;
    }

    /// <summary>Sets up the first graphics state of a job.</summary>
    private void ResetGraphics()
    {
        graphics = new PsGraphicsState();
        graphicsStack.Clear();
        InitGraphics();
        SetDeviceDefaults();
        graphics.Font = PsObject.Null;
    }

    /// <summary>The device-dependent parameters' defaults, which <c>setpagedevice</c> gives back too (PLRM 8.2).</summary>
    private void SetDeviceDefaults()
    {
        graphics.Halftone = PsObject.Null;
        graphics.Transfer = [IdentityProcedure()];
        graphics.BlackGeneration = IdentityProcedure();
        graphics.UnderColorRemoval = ZeroProcedure();
        graphics.Screen = [PsObject.Integer(60), PsObject.Integer(0), DefaultSpotFunction()];
        graphics.ColorRendering = PsObject.Null;
    }

    private PsError GStateOperator()
    {
        if (GlobalAllocation && HoldsLocal(graphics))
        {
            return PsError.InvalidAccess;
        }

        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        Allocate(512);
        PsGState made = new(graphics.Copy(), GlobalAllocation, SaveLevel);
        gstates.Add(made, null);
        Push(PsObject.GState(made));
        return PsError.None;
    }

    private PsError SetGState()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.GState)
        {
            return PsError.TypeCheck;
        }

        PsObject operand = Peek();
        PsGState given = (PsGState)operand.Reference!;
        Pop(1);
        PsError error = LeaveDevice(given.State, out PsLeftDevice? left);
        if (error != PsError.None)
        {
            return HasRoom(1) ? Returned(operand, error) : error;
        }

        graphics = given.State.Copy();
        return ReturnToDevice(left);
    }

    private PsError CurrentGState()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.GState)
        {
            return PsError.TypeCheck;
        }

        PsGState target = (PsGState)Peek().Reference!;
        if (target.Global && HoldsLocal(graphics))
        {
            return PsError.InvalidAccess;
        }

        BeforeWrite(target);
        target.State = graphics.Copy();
        return PsError.None;
    }

    /// <summary>Whether the state refers to a composite object in local VM, which a gstate in global VM may not (PLRM 8.2, gstate).</summary>
    private static bool HoldsLocal(PsGraphicsState state)
    {
        if (IsLocal(state.DashArray) || IsLocal(state.Halftone) || IsLocal(state.BlackGeneration) || IsLocal(state.UnderColorRemoval)
            || IsLocal(state.ColorRendering) || IsLocal(state.Font) || IsLocal(state.Pattern)
            || (state.ColorSpace.Source is { } source && IsLocal(source)))
        {
            return true;
        }

        foreach (PsObject o in state.Transfer)
        {
            if (IsLocal(o))
            {
                return true;
            }
        }

        foreach (PsObject o in state.Screen)
        {
            if (IsLocal(o))
            {
                return true;
            }
        }

        return false;
    }

    // ----- line style -----

    private PsError SetNumber(Action<PsGraphicsState, double> set)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (!Peek().IsNumber)
        {
            return PsError.TypeCheck;
        }

        set(graphics, Peek().NumberValue);
        Pop(1);
        return PsError.None;
    }

    private PsError SetBoolean(Action<PsGraphicsState, bool> set)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Boolean)
        {
            return PsError.TypeCheck;
        }

        set(graphics, Peek().BooleanValue);
        Pop(1);
        return PsError.None;
    }

    private PsError SetLineStyle(Action<PsGraphicsState, int> set)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        if (Peek().IntegerValue is < 0 or > 2)
        {
            return PsError.RangeCheck;
        }

        set(graphics, Peek().IntegerValue);
        Pop(1);
        return PsError.None;
    }

    private PsError SetMiterLimit()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (!Peek().IsNumber)
        {
            return PsError.TypeCheck;
        }

        if (!(Peek().NumberValue >= 1))
        {
            return PsError.RangeCheck;
        }

        graphics.MiterLimit = Peek().NumberValue;
        Pop(1);
        return PsError.None;
    }

    /// <summary>The most elements a dash array may have.</summary>
    private const int MaxDashLength = 1000;

    private PsError SetDash()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsObject array = Peek(1);
        PsObject offset = Peek();
        if (array.Type is not (PsType.Array or PsType.PackedArray) || !offset.IsNumber)
        {
            return PsError.TypeCheck;
        }

        if (array.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        if (array.Length > MaxDashLength)
        {
            return PsError.LimitCheck;
        }

        ReadOnlySpan<PsObject> items = array.ArraySpan;
        double[] dashes = new double[items.Length];
        double total = 0;
        for (int i = 0; i < items.Length; i++)
        {
            if (!items[i].IsNumber)
            {
                return PsError.TypeCheck;
            }

            dashes[i] = items[i].NumberValue;
            if (dashes[i] < 0)
            {
                return PsError.RangeCheck;
            }

            total += dashes[i];
        }

        if (items.Length > 0 && !(total > 0))
        {
            return PsError.RangeCheck;
        }

        graphics.DashArray = array;
        graphics.Dashes = dashes;
        graphics.DashOffset = offset.NumberValue;
        Pop(2);
        return PsError.None;
    }

    private PsError CurrentDash()
    {
        if (!HasRoom(2))
        {
            return PsError.StackOverflow;
        }

        Push(graphics.DashArray);
        Push(PsObject.Real(graphics.DashOffset));
        return PsError.None;
    }

    // ----- matrices -----

    /// <summary>Reads a matrix operand: an array or packed array of six numbers (PLRM 4.3.3).</summary>
    private static PsError ReadMatrix(in PsObject o, out PsMatrix matrix)
    {
        matrix = default;
        if (o.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (o.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        if (o.Length != 6)
        {
            return PsError.RangeCheck;
        }

        ReadOnlySpan<PsObject> m = o.ArraySpan;
        for (int i = 0; i < 6; i++)
        {
            if (!m[i].IsNumber)
            {
                return PsError.TypeCheck;
            }
        }

        matrix = new PsMatrix(m[0].NumberValue, m[1].NumberValue, m[2].NumberValue, m[3].NumberValue, m[4].NumberValue, m[5].NumberValue);
        return PsError.None;
    }

    /// <summary>Checks that <paramref name="o"/> is an array a matrix can be written into.</summary>
    private static PsError CheckMatrixTarget(in PsObject o)
    {
        if (o.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (o.Length != 6)
        {
            return PsError.RangeCheck;
        }

        return o.Type == PsType.PackedArray || o.Access != PsAccess.Unlimited ? PsError.InvalidAccess : PsError.None;
    }

    /// <summary>Writes <paramref name="matrix"/> into the array <paramref name="o"/>, checked with <see cref="CheckMatrixTarget"/>.</summary>
    private PsError WriteMatrix(in PsObject o, in PsMatrix matrix)
    {
        if (!(FitsReal(matrix.A) && FitsReal(matrix.B) && FitsReal(matrix.C) && FitsReal(matrix.D) && FitsReal(matrix.E) && FitsReal(matrix.F)))
        {
            return PsError.UndefinedResult;
        }

        BeforeWrite(o.AsArray);
        Span<PsObject> m = o.ArraySpan;
        m[0] = PsObject.Real(matrix.A);
        m[1] = PsObject.Real(matrix.B);
        m[2] = PsObject.Real(matrix.C);
        m[3] = PsObject.Real(matrix.D);
        m[4] = PsObject.Real(matrix.E);
        m[5] = PsObject.Real(matrix.F);
        return PsError.None;
    }

    /// <summary>Whether a real result fits a PostScript real (single precision, PLRM Appendix B).</summary>
    private static bool FitsReal(double value) => float.IsFinite((float)value);

    private PsError SetCtm(in PsMatrix matrix)
    {
        if (!(FitsReal(matrix.A) && FitsReal(matrix.B) && FitsReal(matrix.C) && FitsReal(matrix.D) && FitsReal(matrix.E) && FitsReal(matrix.F)))
        {
            return PsError.UndefinedResult;
        }

        graphics.Matrix = matrix;
        return PsError.None;
    }

    private PsError MatrixOperator()
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        PsObject array = NewArray(6);
        WriteMatrix(array, PsMatrix.Identity);
        Push(array);
        return PsError.None;
    }

    /// <summary><c>identmatrix</c>, <c>defaultmatrix</c> and <c>currentmatrix</c>: fills the matrix operand and leaves it.</summary>
    private PsError FillMatrix(in PsMatrix matrix)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckMatrixTarget(Peek());
        return error != PsError.None ? error : WriteMatrix(Peek(), matrix);
    }

    private PsError SetMatrix()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = ReadMatrix(Peek(), out PsMatrix m);
        if (error == PsError.None)
        {
            error = SetCtm(m);
        }

        if (error == PsError.None)
        {
            Pop(1);
        }

        return error;
    }

    /// <summary>
    /// <c>translate</c>, <c>scale</c> and <c>rotate</c>: with a matrix operand on top, the transformation is written into it;
    /// without, it is put before the CTM.
    /// </summary>
    private PsError ModifyCtm(int numbers, Func<double, double, PsMatrix> make)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        bool intoMatrix = Peek().Type is PsType.Array or PsType.PackedArray;
        int needed = numbers + (intoMatrix ? 1 : 0);
        if (operandCount < needed)
        {
            return PsError.StackUnderflow;
        }

        int first = intoMatrix ? 1 : 0;
        for (int i = first; i < needed; i++)
        {
            if (!Peek(i).IsNumber)
            {
                return PsError.TypeCheck;
            }
        }

        PsMatrix t = numbers == 2 ? make(Peek(first + 1).NumberValue, Peek(first).NumberValue) : make(Peek(first).NumberValue, 0);
        if (intoMatrix)
        {
            PsObject target = Peek();
            PsError error = CheckMatrixTarget(target);
            if (error == PsError.None)
            {
                error = WriteMatrix(target, t);
            }

            if (error != PsError.None)
            {
                return error;
            }

            Pop(needed);
            Push(target);
            return PsError.None;
        }

        PsError set = SetCtm(t.Multiply(graphics.Matrix));
        if (set == PsError.None)
        {
            Pop(needed);
        }

        return set;
    }

    private PsError Translate() => ModifyCtm(2, static (x, y) => new PsMatrix(1, 0, 0, 1, x, y));

    private PsError Scale() => ModifyCtm(2, static (x, y) => new PsMatrix(x, 0, 0, y, 0, 0));

    private PsError Rotate() => ModifyCtm(1, static (angle, _) =>
    {
        (double sin, double cos) = SinCosDegrees(angle);
        return new PsMatrix(cos, sin, -sin, cos, 0, 0);
    });

    /// <summary>The sine and cosine of an angle in degrees, exact at multiples of 90.</summary>
    public static (double Sin, double Cos) SinCosDegrees(double degrees)
    {
        double reduced = Math.IEEERemainder(degrees, 360);
        if (reduced % 90 == 0)
        {
            return ((int)(reduced / 90)) switch
            {
                0 => (0, 1),
                1 or -3 => (1, 0),
                2 or -2 => (0, -1),
                _ => (-1, 0),
            };
        }

        return Math.SinCos(reduced * Math.PI / 180);
    }

    private PsError Concat()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = ReadMatrix(Peek(), out PsMatrix m);
        if (error == PsError.None)
        {
            error = SetCtm(m.Multiply(graphics.Matrix));
        }

        if (error == PsError.None)
        {
            Pop(1);
        }

        return error;
    }

    private PsError ConcatMatrix()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        PsError error = ReadMatrix(Peek(2), out PsMatrix a);
        if (error == PsError.None)
        {
            error = ReadMatrix(Peek(1), out PsMatrix b);
            if (error == PsError.None)
            {
                error = CheckMatrixTarget(Peek());
                if (error == PsError.None)
                {
                    error = WriteMatrix(Peek(), a.Multiply(b));
                }
            }
        }

        if (error != PsError.None)
        {
            return error;
        }

        PsObject result = Peek();
        Pop(3);
        Push(result);
        return PsError.None;
    }

    private PsError TransformOperator(bool distance, bool inverse)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsMatrix m = graphics.Matrix;
        int first = 0;
        if (Peek().Type is PsType.Array or PsType.PackedArray)
        {
            if (operandCount < 3)
            {
                return PsError.StackUnderflow;
            }

            PsError error = ReadMatrix(Peek(), out m);
            if (error != PsError.None)
            {
                return error;
            }

            first = 1;
        }
        else if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (!Peek(first).IsNumber || !Peek(first + 1).IsNumber)
        {
            return PsError.TypeCheck;
        }

        if (inverse && !m.TryInvert(out m))
        {
            return PsError.UndefinedResult;
        }

        double x = Peek(first + 1).NumberValue, y = Peek(first).NumberValue;
        (double rx, double ry) = distance ? m.TransformDistance(x, y) : m.Transform(x, y);
        if (!FitsReal(rx) || !FitsReal(ry))
        {
            return PsError.UndefinedResult;
        }

        Pop(first + 2);
        Push(PsObject.Real(rx));
        Push(PsObject.Real(ry));
        return PsError.None;
    }

    private PsError InvertMatrix()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = ReadMatrix(Peek(1), out PsMatrix m);
        if (error == PsError.None)
        {
            error = CheckMatrixTarget(Peek());
        }

        if (error != PsError.None)
        {
            return error;
        }

        if (!m.TryInvert(out PsMatrix inverse))
        {
            return PsError.UndefinedResult;
        }

        error = WriteMatrix(Peek(), inverse);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject result = Peek();
        Pop(2);
        Push(result);
        return PsError.None;
    }

    /// <summary>Transforms a user space point by the CTM, or fails with <c>undefinedresult</c> when it leaves the range of reals.</summary>
    private PsError ToDevice(double x, double y, out double dx, out double dy)
    {
        (dx, dy) = graphics.Matrix.Transform(x, y);
        return FitsReal(dx) && FitsReal(dy) ? PsError.None : PsError.LimitCheck;
    }
}
