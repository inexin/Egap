namespace Egap.Pdf.PostScript;

/// <summary>
/// The device-dependent graphics state parameters (PLRM 7: halftones, transfer functions, black generation and undercolor
/// removal, colour rendering). A PDF has no use for them, so they are checked, kept for the <c>current</c> operators and
/// otherwise ignored, with a warning where a printer's output could differ.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    private void InstallDeviceParameterOperators()
    {
        Define("setscreen", static ip => ip.SetScreen());
        Define("currentscreen", static ip => ip.CurrentScreen(colors: 1));
        Define("setcolorscreen", static ip => ip.SetColorScreen());
        Define("currentcolorscreen", static ip => ip.CurrentScreen(colors: 4));
        Define("sethalftone", static ip => ip.SetHalftone());
        Define("currenthalftone", static ip => ip.CurrentHalftone());
        Define("settransfer", static ip => ip.SetTransfer(1));
        Define("currenttransfer", static ip => ip.CurrentTransfer(1));
        Define("setcolortransfer", static ip => ip.SetTransfer(4));
        Define("currentcolortransfer", static ip => ip.CurrentTransfer(4));
        Define("setblackgeneration", static ip => ip.SetProcedureParameter(static (s, p) => s.BlackGeneration = p));
        Define("currentblackgeneration", static ip => ip.PushChecked(ip.graphics.BlackGeneration));
        Define("setundercolorremoval", static ip => ip.SetProcedureParameter(static (s, p) => s.UnderColorRemoval = p));
        Define("currentundercolorremoval", static ip => ip.PushChecked(ip.graphics.UnderColorRemoval));
        Define("setcolorrendering", static ip => ip.SetColorRendering());
        Define("currentcolorrendering", static ip => ip.CurrentColorRendering());
    }

    private PsObject IdentityProcedure() => MakeProcedure([]);

    private PsObject ZeroProcedure() => MakeProcedure([PsObject.Name(Names.Get("pop"), true), PsObject.Real(0)]);

    /// <summary>A round dot spot function (PLRM 7.4.2): <c>{ abs exch abs 2 copy add 1 gt ... }</c> reduced to its simplest form.</summary>
    private PsObject DefaultSpotFunction()
    {
        return MakeProcedure([
            PsObject.Name(Names.Get("dup"), true), PsObject.Name(Names.Get("mul"), true), PsObject.Name(Names.Get("exch"), true),
            PsObject.Name(Names.Get("dup"), true), PsObject.Name(Names.Get("mul"), true), PsObject.Name(Names.Get("add"), true),
            PsObject.Integer(1), PsObject.Name(Names.Get("exch"), true), PsObject.Name(Names.Get("sub"), true),
        ]);
    }

    private PsObject MakeProcedure(ReadOnlySpan<PsObject> items)
    {
        bool global = GlobalAllocation;
        GlobalAllocation = true;
        PsObject procedure = MakeArray(items).WithExecutable(true);
        GlobalAllocation = global;
        return procedure;
    }

    /// <summary>
    /// Notes that a parameter was set that belongs to the printer the program was written for: how it makes tints of dots, or
    /// how much black it prints an RGB colour with. The PDF keeps the colours, for whatever shows it to do that its own way.
    /// </summary>
    private void IgnoredParameter(string what)
    {
        Warn(PdfWarningCode.PostScriptFeatureIgnored, "device:" + what,
            $"The program sets a {what} for its printer, which the PDF does not keep; its colours are kept.");
    }

    /// <summary>The transfer functions a halftone dictionary has, one or red, green, blue and gray; null for none (PLRM table 7.3).</summary>
    private PsObject[]? HalftoneTransfer(PsDictionary halftone, int type)
    {
        if (type != 5)
        {
            return Function(halftone) is { } only ? [only] : null;
        }

        PsObject? usual = Of("Default", null);
        PsObject[] all = new PsObject[4];
        bool any = usual is not null;
        (string, string)[] colorants = [("Red", "Cyan"), ("Green", "Magenta"), ("Blue", "Yellow"), ("Gray", "Black")];
        for (int i = 0; i < 4; i++)
        {
            PsObject? own = Of(colorants[i].Item1, colorants[i].Item2);
            any |= own is not null;
            all[i] = own ?? usual ?? (graphics.Transfer.Length == 4 ? graphics.Transfer[i] : graphics.Transfer[0]);
        }

        return any ? all : null;

        PsObject? Of(string name, string? other)
        {
            PsObject? value = GetDictionaryValue(halftone, name) ?? (other is null ? null : GetDictionaryValue(halftone, other));
            return value is { Type: PsType.Dictionary } d && d.AsDictionary.Access < PsAccess.ExecuteOnly ? Function(d.AsDictionary) : null;
        }

        PsObject? Function(PsDictionary d) => GetDictionaryValue(d, "TransferFunction") is { } f && IsProcedure(f) ? f : null;
    }

    private PsError SetScreen()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckScreen(Peek(2), Peek(1), Peek());
        if (error != PsError.None)
        {
            return error;
        }

        graphics.Screen = [Peek(2), Peek(1), Peek()];
        graphics.Halftone = Peek().Type == PsType.Dictionary ? Peek() : PsObject.Null;
        Pop(3);
        graphics.HalftoneTransfer = null;
        IgnoredParameter("halftone screen");
        return RunSpotFunction(graphics.Screen[0].NumberValue, graphics.Screen[2]);
    }

    /// <summary>
    /// Runs a spot function for each pixel of a halftone cell, as printers do when the screen is set (PLRM 7.4.2). Nothing is
    /// made of the result, but programs count on it: FrameMaker's fill patterns add up their gray level in there.
    /// </summary>
    private PsError RunSpotFunction(double frequency, in PsObject procedure)
    {
        if (!IsProcedure(procedure))
        {
            return PsError.None;
        }

        // The cell of a 72 dpi device, which is what defaultmatrix says this one is.
        int size = (int)Math.Clamp(Math.Round(72 / frequency), 1, 16);
        for (int i = 0; i < size * size; i++)
        {
            if (!HasRoom(2))
            {
                return PsError.StackOverflow;
            }

            Push(PsObject.Real(((((i % size) + 0.5) * 2) / size) - 1));
            Push(PsObject.Real(((((i / size) + 0.5) * 2) / size) - 1));
            PsError error = Call(procedure);
            if (error != PsError.None || quit)
            {
                return error;
            }

            if (operandCount < 1)
            {
                return PsError.StackUnderflow;
            }

            if (!Peek().IsNumber)
            {
                return PsError.TypeCheck;
            }

            if (Peek().NumberValue is not (>= -1 and <= 1))
            {
                return PsError.RangeCheck;
            }

            Pop(1);
        }

        return PsError.None;
    }

    private static PsError CheckScreen(in PsObject frequency, in PsObject angle, in PsObject procedure)
    {
        if (!frequency.IsNumber || !angle.IsNumber || !(IsProcedure(procedure) || procedure.Type == PsType.Dictionary))
        {
            return PsError.TypeCheck;
        }

        return frequency.NumberValue > 0 ? PsError.None : PsError.RangeCheck;
    }

    private PsError SetColorScreen()
    {
        if (operandCount < 12)
        {
            return PsError.StackUnderflow;
        }

        for (int i = 11; i >= 0; i -= 3)
        {
            PsError error = CheckScreen(Peek(i), Peek(i - 1), Peek(i - 2));
            if (error != PsError.None)
            {
                return error;
            }
        }

        PsObject[] screen = new PsObject[12];
        for (int i = 0; i < 12; i++)
        {
            screen[i] = Peek(11 - i);
        }

        graphics.Screen = screen;
        graphics.Halftone = PsObject.Null;
        Pop(12);
        graphics.HalftoneTransfer = null;
        IgnoredParameter("halftone screen");
        for (int i = 0; i < 12; i += 3)
        {
            PsError error = RunSpotFunction(screen[i].NumberValue, screen[i + 2]);
            if (error != PsError.None)
            {
                return error;
            }
        }

        return PsError.None;
    }

    /// <summary><c>currentscreen</c> (one colorant) and <c>currentcolorscreen</c> (four, PLRM 8.2): the gray screen repeated where only one was set.</summary>
    private PsError CurrentScreen(int colors)
    {
        int count = colors * 3;
        if (!HasRoom(count))
        {
            return PsError.StackOverflow;
        }

        PsObject[] screen = graphics.Screen;
        bool halftoneOnly = graphics.Halftone.Type == PsType.Dictionary && screen.Length < 3;
        for (int c = 0; c < colors; c++)
        {
            if (halftoneOnly)
            {
                Push(PsObject.Integer(60));
                Push(PsObject.Integer(0));
                Push(graphics.Halftone);
                continue;
            }

            // currentscreen gives the gray screen, the last of setcolorscreen's four.
            int k = screen.Length == 12 ? (colors == 1 ? 9 : c * 3) : 0;
            Push(screen[k]);
            Push(screen[k + 1]);
            Push(screen[k + 2]);
        }

        return PsError.None;
    }

    private PsError SetHalftone()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary halftone = Peek().AsDictionary;
        if (halftone.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        if (GetDictionaryValue(halftone, "HalftoneType") is not { } type)
        {
            return PsError.Undefined;
        }

        if (type.Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        if (type.IntegerValue is not (1 or 2 or 3 or 4 or 5 or 6 or 10 or 16))
        {
            return PsError.RangeCheck;
        }

        PsError error = CheckHalftone(halftone, type.IntegerValue);
        if (error != PsError.None)
        {
            return error;
        }

        graphics.Halftone = Peek();
        graphics.Screen = [];
        Pop(1);
        graphics.HalftoneTransfer = HalftoneTransfer(halftone, type.IntegerValue);
        IgnoredParameter("halftone");
        if (type.IntegerValue == 5)
        {
            foreach (PsObject value in halftone.Entries.Values.ToArray())
            {
                if (value.Type == PsType.Dictionary && value.AsDictionary.Access < PsAccess.ExecuteOnly
                    && GetDictionaryValue(value.AsDictionary, "HalftoneType") is { Type: PsType.Integer, IntegerValue: 1 })
                {
                    error = CheckHalftone(value.AsDictionary, 1);
                    error = error == PsError.None ? RunHalftone(value.AsDictionary) : error;
                    if (error != PsError.None)
                    {
                        return error;
                    }
                }
            }

            return PsError.None;
        }

        return type.IntegerValue == 1 ? RunHalftone(halftone) : PsError.None;
    }

    private PsError RunHalftone(PsDictionary halftone)
    {
        return RunSpotFunction(GetDictionaryValue(halftone, "Frequency")!.Value.NumberValue, GetDictionaryValue(halftone, "SpotFunction")!.Value);
    }

    /// <summary>The entries a screen (type 1) and a set of halftones (type 5) can't do without (PLRM tables 7.6 and 7.14).</summary>
    private PsError CheckHalftone(PsDictionary halftone, int type)
    {
        if (type == 5)
        {
            return GetDictionaryValue(halftone, "Default") is not { } usual ? PsError.Undefined
                : usual.Type == PsType.Dictionary ? PsError.None : PsError.TypeCheck;
        }

        if (type != 1)
        {
            return PsError.None;
        }

        return GetDictionaryValue(halftone, "Frequency") is not { } frequency || GetDictionaryValue(halftone, "Angle") is not { } angle
                || GetDictionaryValue(halftone, "SpotFunction") is not { } spot ? PsError.Undefined
            : CheckScreen(frequency, angle, IsProcedure(spot) ? spot : PsObject.Null);
    }

    private PsError CurrentHalftone()
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        if (graphics.Halftone.Type == PsType.Dictionary)
        {
            Push(graphics.Halftone);
            return PsError.None;
        }

        // A screen set by setscreen or setcolorscreen, given as a type 1 halftone dictionary (PLRM 8.2, currenthalftone).
        PsObject[] screen = graphics.Screen.Length >= 3 ? graphics.Screen : [PsObject.Integer(60), PsObject.Integer(0), DefaultSpotFunction()];
        int k = screen.Length == 12 ? 9 : 0;
        PsObject dictionary = NewDictionary(4);
        PsDictionary d = dictionary.AsDictionary;
        d.Entries[NameObject("HalftoneType")] = PsObject.Integer(1);
        d.Entries[NameObject("Frequency")] = screen[k];
        d.Entries[NameObject("Angle")] = screen[k + 1];
        d.Entries[NameObject("SpotFunction")] = screen[k + 2];
        Push(dictionary);
        return PsError.None;
    }

    private PsError SetTransfer(int count)
    {
        if (operandCount < count)
        {
            return PsError.StackUnderflow;
        }

        for (int i = 0; i < count; i++)
        {
            if (!IsProcedure(Peek(i)))
            {
                return PsError.TypeCheck;
            }
        }

        PsObject[] transfer = new PsObject[count];
        for (int i = 0; i < count; i++)
        {
            transfer[i] = Peek(count - 1 - i);
        }

        graphics.Transfer = transfer;
        Pop(count);
        return PsError.None;
    }

    /// <summary><c>currenttransfer</c> gives the gray function, the last of <c>setcolortransfer</c>'s four; <c>currentcolortransfer</c> all four.</summary>
    private PsError CurrentTransfer(int count)
    {
        if (!HasRoom(count))
        {
            return PsError.StackOverflow;
        }

        PsObject[] transfer = graphics.Transfer;
        for (int i = 0; i < count; i++)
        {
            Push(count == 1 ? transfer[^1] : transfer.Length == 4 ? transfer[i] : transfer[0]);
        }

        return PsError.None;
    }

    private PsError SetProcedureParameter(Action<PsGraphicsState, PsObject> set)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (!IsProcedure(Peek()))
        {
            return PsError.TypeCheck;
        }

        set(graphics, Peek());
        Pop(1);
        IgnoredParameter("black generation or undercolor removal function");
        return PsError.None;
    }

    private PsError SetColorRendering()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        if (GetDictionaryValue(Peek().AsDictionary, "ColorRenderingType") is not { } type)
        {
            return PsError.Undefined;
        }

        if (type.Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        if (type.IntegerValue != 1)
        {
            return PsError.RangeCheck;
        }

        graphics.ColorRendering = Peek();
        Pop(1);
        return PsError.None;
    }

    private PsError CurrentColorRendering()
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        if (graphics.ColorRendering.Type == PsType.Dictionary)
        {
            Push(graphics.ColorRendering);
            return PsError.None;
        }

        Push(DefaultColorRendering());
        return PsError.None;
    }

    /// <summary>A type 1 colour rendering dictionary for a D65 white point (PLRM 7.1.3).</summary>
    private PsObject DefaultColorRendering()
    {
        PsObject dictionary = NewDictionary(4);
        PsDictionary d = dictionary.AsDictionary;
        d.Entries[NameObject("ColorRenderingType")] = PsObject.Integer(1);
        d.Entries[NameObject("WhitePoint")] = MakeArray([PsObject.Real(0.9505), PsObject.Real(1), PsObject.Real(1.089)]);
        return dictionary;
    }
}
