using Egap.Pdf.Objects;

namespace Egap.Pdf.PostScript;

/// <summary>
/// A pattern instance (PLRM 4.9.1): what <c>makepattern</c> puts in the Implementation entry of its copy of the pattern
/// dictionary. It is the graphics state the cell is painted in, its CTM the pattern's coordinate system, with the
/// pattern's parts, read and checked.
/// </summary>
internal sealed class PsPattern(PsGraphicsState state, bool global, int saveLevel) : PsGState(state, global, saveLevel)
{
    /// <summary>A shading pattern's shading (PatternType 2), else null.</summary>
    public PsShading? Shading { get; init; }

    /// <summary>The cell's box, left, bottom, right and top, in the pattern's coordinates.</summary>
    public double[] Box { get; init; } = [];

    public double XStep { get; init; }

    public double YStep { get; init; }

    public int TilingType { get; init; } = 1;

    /// <summary>Whether the cell has no colours of its own (PaintType 2).</summary>
    public bool Uncolored { get; init; }

    public PsObject PaintProc { get; init; }

    /// <summary>Set while PaintProc runs: a cell painted with its own pattern gets none.</summary>
    public bool Painting { get; set; }

    /// <summary>The cell's content and resources, once PaintProc has run.</summary>
    public (byte[] Content, PdfDictionary Resources)? Cell { get; set; }
}

/// <summary>
/// Patterns and forms (PLRM 4.9, 4.7, 8.2): <c>makepattern</c>, <c>setpattern</c>, <c>shfill</c> and <c>execform</c>. A tiling
/// pattern's PaintProc runs once, the first time something is painted with the pattern, and its marks become a PDF tiling
/// pattern; a form's PaintProc runs each time.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>Whether a tiling pattern's cell without colours of its own is being painted.</summary>
    private bool paintsUncoloredCell;

    /// <summary>Whether a glyph is being painted after <c>setcachedevice</c>, where images with colours are an error.</summary>
    private bool PaintsStencil => build is { Uncolored: true };

    private void InstallPatternOperators()
    {
        Define("makepattern", static ip => ip.MakePattern());
        Define("setpattern", static ip => ip.SetPattern());
        Define("shfill", static ip => ip.ShadingFill());
        Define("execform", static ip => ip.ExecForm());
    }

    /// <summary><c>makepattern</c>: a read-only copy of the pattern dictionary, locked to the user space as it is now.</summary>
    private PsError MakePattern()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = ReadMatrix(Peek(), out PsMatrix matrix);
        if (error != PsError.None)
        {
            return error;
        }

        if (Peek(1).Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary source = Peek(1).AsDictionary;
        if (source.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        int type = 0;
        error = Required(source, "PatternType", ref type, 1, 2);
        if (error != PsError.None)
        {
            return error;
        }

        PsGraphicsState state = graphics.Copy();
        state.Matrix = matrix.Multiply(graphics.Matrix);
        state.Path = new PsPath();
        state.PathShared = false;
        state.Clip = null;
        state.ClipStack = null;
        error = type == 1 ? ReadTiling(source, state, out PsPattern? pattern) : ReadShadingPattern(source, state, out pattern);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject copy = PsObject.Dictionary(new PsDictionary(source.Count + 1, global: false, SaveLevel));
        Allocate(256 + (source.Count * 48L), global: false);
        Charge(source.Count / 4);
        foreach (KeyValuePair<PsObject, PsObject> entry in source.Entries)
        {
            copy.AsDictionary.Entries[entry.Key] = entry.Value;
        }

        copy.AsDictionary.Entries[NameObject("Implementation")] = PsObject.GState(pattern!);
        copy.AsDictionary.Access = PsAccess.ReadOnly;
        Pop(2);
        Push(copy);
        return PsError.None;
    }

    /// <summary>A type 1 pattern dictionary (PLRM table 4.9).</summary>
    private PsError ReadTiling(PsDictionary d, PsGraphicsState state, out PsPattern? pattern)
    {
        pattern = null;
        int paint = 0, tiling = 0;
        double x = 0, y = 0;
        PsError error = First(Required(d, "PaintType", ref paint, 1, 2), Required(d, "TilingType", ref tiling, 1, 3), Required(d, "XStep", ref x), Required(d, "YStep", ref y));
        if (error != PsError.None)
        {
            return error;
        }

        if (Lookup(d, "BBox") is null || Lookup(d, "PaintProc") is not { } procedure)
        {
            return PsError.Undefined;
        }

        double[]? box = ReadNumbers(d, "BBox", 4, null, ref error);
        if (error != PsError.None)
        {
            return error;
        }

        if (!IsProcedure(procedure))
        {
            return PsError.TypeCheck;
        }

        if (x == 0 || y == 0 || !state.Matrix.TryInvert(out _))
        {
            return x == 0 || y == 0 ? PsError.RangeCheck : PsError.UndefinedResult;
        }

        Allocate(512, global: false);
        pattern = new PsPattern(state, global: false, SaveLevel)
        {
            Box = [Math.Min(box![0], box[2]), Math.Min(box[1], box[3]), Math.Max(box[0], box[2]), Math.Max(box[1], box[3])],
            XStep = x,
            YStep = y,
            TilingType = tiling,
            Uncolored = paint == 2,
            PaintProc = procedure,
        };
        gstates.Add(pattern, null);
        return PsError.None;
    }

    /// <summary>A type 2 pattern dictionary (PLRM table 4.10).</summary>
    private PsError ReadShadingPattern(PsDictionary d, PsGraphicsState state, out PsPattern? pattern)
    {
        pattern = null;
        if (Lookup(d, "Shading") is not { } shadingObject)
        {
            return PsError.Undefined;
        }

        if (shadingObject.Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsError error = ReadShading(shadingObject.AsDictionary, out PsShading? shading);
        if (error != PsError.None || quit)
        {
            return error;
        }

        Allocate(512, global: false);
        pattern = new PsPattern(state, global: false, SaveLevel) { Shading = shading };
        gstates.Add(pattern, null);
        return PsError.None;
    }

    /// <summary>
    /// <c>setpattern</c> (PLRM 8.2): unless the current space is a Pattern space, one with it as the underlying space, and
    /// then <c>setcolor</c> with the pattern and the components below it.
    /// </summary>
    private PsError SetPattern()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type is not (PsType.Dictionary or PsType.Null))
        {
            return PsError.TypeCheck;
        }

        PsGraphicsState before = graphics;
        if (before.ColorSpace.Family == PsColorFamily.Pattern)
        {
            return SetColorOperator();
        }

        PsColorSpace under = before.ColorSpace;
        double[] color = before.Color;
        SetColorSpace(new PsColorSpace(PsColorFamily.Pattern, under.Components)
        {
            Source = MakeArray([NameObject("Pattern"), under.Source ?? MakeArray([NameObject(under.Family.ToString())])]),
            Base = under,
        });
        PsError error = SetColorOperator();
        if (error != PsError.None)
        {
            (graphics.ColorSpace, graphics.Color) = (under, color);
        }

        return error;
    }

    /// <summary>The pattern instance of a colour in a Pattern space; null when it paints nothing.</summary>
    public PsPattern? PatternOf(PsGraphicsState state)
    {
        return state.ColorSpace.Family == PsColorFamily.Pattern && state.Pattern.Type == PsType.Dictionary ? InstanceOf(state.Pattern.AsDictionary) : null;
    }

    private PsPattern? InstanceOf(PsDictionary pattern)
    {
        return Lookup(pattern, "Implementation") is { } implementation ? implementation.Reference as PsPattern : null;
    }

    /// <summary>
    /// Before something is painted in <paramref name="state"/>: when its colour is a tiling pattern whose cell has not been
    /// painted yet, runs its PaintProc (PLRM 4.9.2) and keeps the content for the device.
    /// </summary>
    private PsError PreparePattern(PsGraphicsState state)
    {
        if (PatternOf(state) is not { Shading: null, Painting: false, Cell: null } pattern || Device is not PostScriptPdfDevice pdf || !Painting)
        {
            return PsError.None;
        }

        if (buildDepth >= MaxBuildDepth)
        {
            return PsError.LimitCheck;
        }

        if (!pattern.State.Matrix.TryInvert(out PsMatrix toPattern))
        {
            return PsError.UndefinedResult;
        }

        int depth = graphicsStack.Count, operands = operandCount;
        TopOperands saved = default;
        SaveTop(ref saved);
        PsGraphicsState outer = graphics;
        PsError error = GSave();
        if (error != PsError.None)
        {
            return error;
        }

        GlyphBuild? outerBuild = build;
        PsPath? outerTarget = charPathTarget;
        bool outerStencil = paintsUncoloredCell;
        graphics = pattern.State.Copy();
        graphics.NullDevice = false;

        // The cell is painted for the page being drawn, whatever device the pattern was made on.
        graphics.PageDevice = outer.PageDevice;

        // The cell is painted with the overprint of whatever it is painted on; the device writes both before the content.
        graphics.Overprint = false;
        graphics.StrokeAdjust = false;
        pattern.Painting = true;
        paintsUncoloredCell = pattern.Uncolored;
        build = null;
        charPathTarget = null;
        buildDepth++;
        pdf.BeginGlyph(toPattern, null);
        bool open = true;
        try
        {
            if (pattern.Uncolored)
            {
                pdf.SetUncolored();
            }

            if (!HasRoom(1))
            {
                error = PsError.StackOverflow;
            }
            else
            {
                Push(state.Pattern);
                error = Call(pattern.PaintProc);
            }

            open = false;
            (byte[] content, PdfDictionary resources) = pdf.EndGlyph();
            if (error == PsError.None)
            {
                Charge(64 + (content.Length / 16));
                Allocate(content.Length + 512, global: true);
                pattern.Cell = (content, resources);
            }
        }
        finally
        {
            if (open)
            {
                pdf.EndGlyph();
            }

            buildDepth--;
            build = outerBuild;
            charPathTarget = outerTarget;
            paintsUncoloredCell = outerStencil;
            pattern.Painting = false;

            // Whatever gsaves the procedure left go with it.
            while (graphicsStack.Count > depth + 1 && graphicsStack[^1].SaveLevel == 0)
            {
                graphicsStack.RemoveAt(graphicsStack.Count - 1);
            }

            // Put back as it was, not by grestore, which would take the page for another device's.
            if (graphicsStack.Count == depth + 1 && graphicsStack[^1].SaveLevel == 0)
            {
                graphics = graphicsStack[^1].State;
                graphicsStack.RemoveAt(depth);
            }
            else
            {
                GRestore();
            }
        }

        // The operands of the operator that paints are as they were, whatever the procedure did with the stack.
        if (error == PsError.None || operandCount < operands)
        {
            operandCount = operands;
            int top = Math.Min(operands, 8);
            ((ReadOnlySpan<PsObject>)saved)[..top].CopyTo(this.operands.AsSpan(operands - top, top));
        }

        return error;
    }

    /// <summary><c>shfill</c> (PLRM 8.2): paints a shading over the clipping region, in current user space.</summary>
    private PsError ShadingFill()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (PaintsStencil)
        {
            return PsError.Undefined;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsError error = ReadShading(Peek().AsDictionary, out PsShading? shading);
        if (error != PsError.None || quit)
        {
            return error;
        }

        Pop(1);
        if (Painting && charPathTarget is null && !paintsUncoloredCell && Device is PostScriptPdfDevice pdf)
        {
            pdf.ShadingFill(this, graphics, shading!);
        }

        return PsError.None;
    }

    /// <summary>
    /// <c>execform</c> (PLRM 4.7, 8.2): the form's PaintProc is run each time, with the form dictionary on the stack, in a
    /// saved graphics state whose CTM is concatenated with the form's Matrix and whose clip is its BBox.
    /// </summary>
    private PsError ExecForm()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsObject form = Peek();
        PsDictionary d = form.AsDictionary;
        if (d.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        int type = 0;
        PsError error = Required(d, "FormType", ref type, 1, 1);
        if (error != PsError.None)
        {
            return error;
        }

        if (Lookup(d, "BBox") is null || Lookup(d, "Matrix") is not { } matrix || Lookup(d, "PaintProc") is not { } paint)
        {
            return PsError.Undefined;
        }

        error = ReadMatrix(matrix, out PsMatrix m);
        double[]? b = ReadNumbers(d, "BBox", 4, null, ref error);
        if (error != PsError.None)
        {
            return error;
        }

        if (!IsProcedure(paint))
        {
            return PsError.TypeCheck;
        }

        // The first time, the dictionary gets the interpreter's entry and is made read-only, even if it was already.
        PsObject implementation = NameObject("Implementation");
        if (!d.Entries.ContainsKey(implementation))
        {
            BeforeWrite(d);
            Allocate(48, d.Global);
            d.Entries[implementation] = PsObject.Null;
            d.Access = PsAccess.ReadOnly;
        }

        error = GSave();
        if (error != PsError.None)
        {
            return error;
        }

        graphics.Matrix = m.Multiply(graphics.Matrix);
        PsPath box = new();
        error = AppendRectangle(box, b![0], b[1], b[2] - b[0], b[3] - b[1]);
        if (error == PsError.None)
        {
            graphics.Clip = new PsClip(graphics.Clip, box, evenOdd: false);
            NewPath();
            error = Call(paint);
        }

        PsError restore = GRestore();
        return error != PsError.None ? error : restore;
    }

    // ----- required entries -----

    private PsError Required(PsDictionary d, string key, ref int value, int min, int max)
    {
        return Lookup(d, key) is null ? PsError.Undefined : Optional(d, key, ref value, min, max);
    }

    private PsError Required(PsDictionary d, string key, ref double value)
    {
        if (Lookup(d, key) is not { } o)
        {
            return PsError.Undefined;
        }

        if (!o.IsNumber)
        {
            return PsError.TypeCheck;
        }

        value = o.NumberValue;
        return PsError.None;
    }
}
