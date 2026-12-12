namespace Egap.Pdf.PostScript;

/// <summary>Painting and device setup (PLRM 4.5, 6.1, 6.2; operators in 8.1, "Painting Operators" and "Device Setup and Output Operators").</summary>
internal sealed partial class PostScriptInterpreter
{
    private void InstallPaintingOperators()
    {
        Define("fill", static ip => ip.FillOperator(evenOdd: false));
        Define("eofill", static ip => ip.FillOperator(evenOdd: true));
        Define("stroke", static ip => ip.StrokeOperator());
        Define("rectfill", static ip => ip.RectFill());
        Define("rectstroke", static ip => ip.RectStroke());
        Define("ufill", static ip => ip.UserPathPaint(fill: true, evenOdd: false));
        Define("ueofill", static ip => ip.UserPathPaint(fill: true, evenOdd: true));
        Define("ustroke", static ip => ip.UserPathPaint(fill: false, evenOdd: false));
        Define("ustrokepath", static ip => ip.UStrokePath());
        Define("erasepage", static ip =>
        {
            ip.Device?.ErasePage();
            return PsError.None;
        });
        Define("showpage", static ip => ip.ShowPage(erase: true));
        Define("copypage", static ip => ip.ShowPage(erase: false));
        Define("nulldevice", static ip => ip.NullDeviceOperator());
        Define("setpagedevice", static ip => ip.SetPageDevice());
        Define("currentpagedevice", static ip => ip.CurrentPageDevice());

        InstallStatusDict();
        Define("cachestatus", static ip => ip.CacheStatus());

        defaultBeginPage = MakeProcedure([PsObject.Name(Names.Get("pop"), true)]);
        defaultEndPage = MakeProcedure([
            PsObject.Name(Names.Get("exch"), true), PsObject.Name(Names.Get("pop"), true), PsObject.Integer(2), PsObject.Name(Names.Get("ne"), true),
        ]);
    }

    /// <summary><c>cachestatus</c> (PLRM 8.2): there is no glyph cache, so it reports an empty one of a fixed size.</summary>
    private PsError CacheStatus()
    {
        if (!HasRoom(7))
        {
            return PsError.StackOverflow;
        }

        foreach (int value in (ReadOnlySpan<int>)[0, 1_000_000, 0, 1_000, 0, 10_000, 12_500])
        {
            Push(PsObject.Integer(value));
        }

        return PsError.None;
    }

    /// <summary>Whether marks go anywhere: a device, and not <c>nulldevice</c>.</summary>
    private bool Painting => Device is not null && !graphics.NullDevice;

    private PsError FillOperator(bool evenOdd)
    {
        if (charPathTarget is not null)
        {
            PsError error = Gather(graphics.Path, graphics, stroke: false);
            return error == PsError.None ? NewPath() : error;
        }

        if (Painting)
        {
            PsError error = PreparePattern(graphics);
            if (error != PsError.None)
            {
                return error;
            }

            Device!.Fill(this, graphics, graphics.Path, evenOdd);
        }

        return NewPath();
    }

    private PsError StrokeOperator()
    {
        if (charPathTarget is not null)
        {
            PsError error = Gather(graphics.Path, graphics, stroke: true);
            return error == PsError.None ? NewPath() : error;
        }

        if (Painting)
        {
            PsError error = PreparePattern(graphics);
            if (error != PsError.None)
            {
                return error;
            }

            Device!.Stroke(this, graphics, graphics.Path);
        }

        return NewPath();
    }

    private PsError RectFill()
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
        if (charPathTarget is not null)
        {
            return Gather(path, graphics, stroke: false);
        }

        PsError prepared = PreparePattern(graphics);
        if (prepared == PsError.None && Painting)
        {
            Device!.Fill(this, graphics, path, evenOdd: false);
        }

        return prepared;
    }

    /// <summary>
    /// In charpath of a Type 3 glyph, what the glyph's procedure paints is gathered into the glyph's outline instead: a
    /// filled path as it is, a stroked one as it is or, when charpath's operand is true, as its outline (PLRM 8.2, charpath).
    /// </summary>
    private PsError Gather(PsPath path, PsGraphicsState state, bool stroke)
    {
        PsPath? gathered = stroke && charPathStroke ? StrokeOutline(path, state) : path;
        if (gathered is null)
        {
            return PsError.None;
        }

        // Counted before the copy: a procedure can paint the same long path again and again.
        Charge(gathered.PointCount);
        if (charPathTarget!.PointCount + gathered.PointCount > limits.MaxPathPoints)
        {
            return PsError.LimitCheck;
        }

        charPathTarget.Append(gathered);
        return PsError.None;
    }

    private PsError RectStroke()
    {
        // x y w h [matrix], or numarray or numstring [matrix]: the rectangles in the CTM, the pen in the matrix and CTM.
        PsMatrix? matrix = null;
        int above = 0;
        if (operandCount >= 2 && Peek().Type is PsType.Array or PsType.PackedArray && Peek().Length == 6
            && (Peek(1).Type is PsType.Array or PsType.PackedArray or PsType.String || Peek(1).IsNumber))
        {
            bool numbers = true;
            foreach (PsObject o in Peek().ArraySpan)
            {
                numbers &= o.IsNumber;
            }

            if (numbers && !(Peek(1).IsNumber && operandCount < 5))
            {
                PsError m = ReadMatrix(Peek(), out PsMatrix read);
                if (m != PsError.None)
                {
                    return m;
                }

                matrix = read;
                above = 1;
            }
        }

        PsError error = ReadRectangles(out List<(double X, double Y, double W, double H)>? rectangles, out int used, above);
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

        Pop(used + above);
        if (Painting || charPathTarget is not null)
        {
            PsGraphicsState state = graphics;
            if (matrix is { } m)
            {
                state = graphics.Copy();
                state.Matrix = m.Multiply(graphics.Matrix);
            }

            if (charPathTarget is not null)
            {
                return Gather(path, state, stroke: true);
            }

            PsError prepared = PreparePattern(state);
            if (prepared != PsError.None)
            {
                return prepared;
            }

            Device!.Stroke(this, state, path);
        }

        return PsError.None;
    }

    /// <summary>
    /// Builds a user path into a fresh path in a copy of the graphics state (PLRM 4.6.3: <c>ufill</c> is like
    /// <c>gsave newpath uappend fill grestore</c>), with a matrix operand for the stroking operators concatenated after.
    /// </summary>
    private PsError BuildUserPath(bool allowMatrix, out PsGraphicsState state, out int used)
    {
        state = graphics;
        used = 0;
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsMatrix? matrix = null;
        int above = 0;
        if (allowMatrix && operandCount >= 2 && Peek().Type is PsType.Array or PsType.PackedArray && Peek().Length == 6
            && Peek(1).Type is PsType.Array or PsType.PackedArray)
        {
            bool numbers = true;
            foreach (PsObject o in Peek().ArraySpan)
            {
                numbers &= o.IsNumber;
            }

            if (numbers)
            {
                PsError m = ReadMatrix(Peek(), out PsMatrix read);
                if (m != PsError.None)
                {
                    return m;
                }

                matrix = read;
                above = 1;
            }
        }

        PsObject userPath = Peek(above);
        PsGraphicsState saved = graphics;
        graphics = graphics.Copy();
        NewPath();
        PsError error = AppendUserPath(userPath);
        state = graphics;
        graphics = saved;
        if (error != PsError.None)
        {
            return error;
        }

        if (matrix is { } mm)
        {
            state.Matrix = mm.Multiply(state.Matrix);
        }

        used = above + 1;
        return PsError.None;
    }

    private PsError UserPathPaint(bool fill, bool evenOdd)
    {
        PsError error = BuildUserPath(allowMatrix: !fill, out PsGraphicsState state, out int used);
        if (error != PsError.None)
        {
            return error;
        }

        Pop(used);
        if (charPathTarget is not null)
        {
            return Gather(state.Path, state, stroke: !fill);
        }

        if (Painting)
        {
            error = PreparePattern(state);
            if (error != PsError.None)
            {
                return error;
            }

            if (fill)
            {
                Device!.Fill(this, state, state.Path, evenOdd);
            }
            else
            {
                Device!.Stroke(this, state, state.Path);
            }
        }

        return PsError.None;
    }

    private PsError UStrokePath()
    {
        PsError error = BuildUserPath(allowMatrix: true, out PsGraphicsState state, out int used);
        if (error != PsError.None)
        {
            return error;
        }

        PsPath outline = StrokeOutline(state.Path, state) ?? new PsPath();
        error = ReplacePath(outline);
        if (error == PsError.None)
        {
            Pop(used);
        }

        return error;
    }
}
