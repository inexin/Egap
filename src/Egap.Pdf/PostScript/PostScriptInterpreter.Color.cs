using System.Runtime.CompilerServices;

namespace Egap.Pdf.PostScript;

/// <summary>
/// A CIE-based colour space dictionary (PLRM 4.8.3), read once: ranges, decode procedures, matrices and, for DEF and DEFG,
/// the colour table.
/// </summary>
internal sealed class PsCie
{
    public double[] RangeIn { get; init; } = [];

    public PsObject[] DecodeIn { get; init; } = [];

    public double[] RangeHijk { get; init; } = [];

    /// <summary>The table's sizes (m1 … m3 or m4) and its strings, for DEF and DEFG.</summary>
    public int[] TableSize { get; init; } = [];

    public byte[][] TableStrings { get; init; } = [];

    public double[] RangeAbc { get; init; } = [0, 1, 0, 1, 0, 1];

    public PsObject[] DecodeAbc { get; init; } = [];

    /// <summary>MatrixABC (nine numbers), or for CIEBasedA, MatrixA (three).</summary>
    public double[] MatrixAbc { get; init; } = [1, 0, 0, 0, 1, 0, 0, 0, 1];

    public double[] RangeLmn { get; init; } = [0, 1, 0, 1, 0, 1];

    public PsObject[] DecodeLmn { get; init; } = [];

    public double[] MatrixLmn { get; init; } = [1, 0, 0, 0, 1, 0, 0, 0, 1];

    public double[] WhitePoint { get; init; } = [0.9505, 1, 1.089];

    public double[] BlackPoint { get; init; } = [0, 0, 0];
}

/// <summary>Colour spaces and colours (PLRM 4.8; operators in 8.1, "Color Operators").</summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The highest index an Indexed space may have (PLRM 4.8.4).</summary>
    private const int MaxIndexedHighValue = 4095;

    /// <summary>The most colorants a DeviceN space may have (PLRM Appendix B).</summary>
    private const int MaxDeviceNComponents = 32;

    private void InstallColorOperators()
    {
        Define("setcolorspace", static ip => ip.SetColorSpaceOperator());
        Define("currentcolorspace", static ip => ip.CurrentColorSpace());
        Define("setcolor", static ip => ip.SetColorOperator());
        Define("currentcolor", static ip => ip.CurrentColor());
        Define("setgray", static ip => ip.SetDeviceColor(PsColorSpace.Gray));
        Define("setrgbcolor", static ip => ip.SetDeviceColor(PsColorSpace.Rgb));
        Define("setcmykcolor", static ip => ip.SetDeviceColor(PsColorSpace.Cmyk));
        Define("sethsbcolor", static ip => ip.SetHsbColor());
        Define("currentgray", static ip => ip.PushColorAs(PsColorFamily.DeviceGray));
        Define("currentrgbcolor", static ip => ip.PushColorAs(PsColorFamily.DeviceRGB));
        Define("currentcmykcolor", static ip => ip.PushColorAs(PsColorFamily.DeviceCMYK));
        Define("currenthsbcolor", static ip => ip.CurrentHsbColor());
    }

    // ----- device colours -----

    private PsError SetDeviceColor(PsColorSpace space)
    {
        int n = space.Components;
        Span<double> v = stackalloc double[4];
        PsError error = PeekNumbers(n, v);
        if (error != PsError.None)
        {
            return error;
        }

        double[] color = new double[n];
        for (int i = 0; i < n; i++)
        {
            color[i] = Math.Clamp(v[i], 0, 1);
        }

        graphics.ColorSpace = space;
        graphics.Color = color;
        graphics.Pattern = PsObject.Null;
        Pop(n);
        return PsError.None;
    }

    private PsError SetHsbColor()
    {
        Span<double> v = stackalloc double[3];
        PsError error = PeekNumbers(3, v);
        if (error != PsError.None)
        {
            return error;
        }

        (double r, double g, double b) = HsbToRgb(Math.Clamp(v[0], 0, 1), Math.Clamp(v[1], 0, 1), Math.Clamp(v[2], 0, 1));
        graphics.ColorSpace = PsColorSpace.Rgb;
        graphics.Color = [r, g, b];
        graphics.Pattern = PsObject.Null;
        Pop(3);
        return PsError.None;
    }

    private static (double R, double G, double B) HsbToRgb(double h, double s, double v)
    {
        double sector = h * 6;
        int i = (int)Math.Floor(sector) % 6;
        double f = sector - Math.Floor(sector);
        double p = v * (1 - s), q = v * (1 - (s * f)), t = v * (1 - (s * (1 - f)));
        return i switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
    }

    private static (double H, double S, double B) RgbToHsb(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double s = max > 0 ? delta / max : 0;
        if (delta == 0)
        {
            return (0, s, max);
        }

        double h = max == r ? (g - b) / delta : max == g ? 2 + ((b - r) / delta) : 4 + ((r - g) / delta);
        h /= 6;
        if (h < 0)
        {
            h += 1;
        }

        return (h, s, max);
    }

    private PsError CurrentHsbColor()
    {
        if (!HasRoom(3))
        {
            return PsError.StackOverflow;
        }

        double[] rgb = ColorAs(graphics.ColorSpace, graphics.Color, PsColorFamily.DeviceRGB);
        (double h, double s, double b) = RgbToHsb(rgb[0], rgb[1], rgb[2]);
        Push(PsObject.Real(h));
        Push(PsObject.Real(s));
        Push(PsObject.Real(b));
        return PsError.None;
    }

    private PsError PushColorAs(PsColorFamily family)
    {
        double[] values = ColorAs(graphics.ColorSpace, graphics.Color, family);
        if (!HasRoom(values.Length))
        {
            return PsError.StackOverflow;
        }

        foreach (double value in values)
        {
            Push(PsObject.Real(value));
        }

        return PsError.None;
    }

    /// <summary>
    /// The colour in a device space, as <c>currentgray</c>, <c>currentrgbcolor</c> and <c>currentcmykcolor</c> give it (PLRM
    /// 7.2): converted between the device spaces, through the table of an Indexed space and the tint transform of a Separation
    /// or DeviceN space; zeros for any other space.
    /// </summary>
    public double[] ColorAs(PsColorSpace space, double[] color, PsColorFamily family)
    {
        int n = family switch { PsColorFamily.DeviceGray => 1, PsColorFamily.DeviceRGB => 3, _ => 4 };
        for (int depth = 0; depth < 4; depth++)
        {
            switch (space.Family)
            {
                case PsColorFamily.Indexed:
                    color = IndexedColor(space, color[0]);
                    space = space.Base!;
                    continue;
                case PsColorFamily.Separation or PsColorFamily.DeviceN when space.Base is { } alternative:
                    color = TintTransform(space, color) ?? new double[alternative.Components];
                    space = alternative;
                    continue;
            }

            break;
        }

        return (space.Family, family) switch
        {
            (PsColorFamily.DeviceGray, PsColorFamily.DeviceGray) or (PsColorFamily.DeviceRGB, PsColorFamily.DeviceRGB)
                or (PsColorFamily.DeviceCMYK, PsColorFamily.DeviceCMYK) => (double[])color.Clone(),
            (PsColorFamily.DeviceGray, PsColorFamily.DeviceRGB) => [color[0], color[0], color[0]],
            (PsColorFamily.DeviceGray, PsColorFamily.DeviceCMYK) => [0, 0, 0, 1 - color[0]],
            (PsColorFamily.DeviceRGB, PsColorFamily.DeviceGray) => [(0.3 * color[0]) + (0.59 * color[1]) + (0.11 * color[2])],
            (PsColorFamily.DeviceRGB, PsColorFamily.DeviceCMYK) => RgbToCmyk(color[0], color[1], color[2]),
            (PsColorFamily.DeviceCMYK, PsColorFamily.DeviceGray) => [1 - Math.Min(1, (0.3 * color[0]) + (0.59 * color[1]) + (0.11 * color[2]) + color[3])],
            (PsColorFamily.DeviceCMYK, PsColorFamily.DeviceRGB) =>
                [1 - Math.Min(1, color[0] + color[3]), 1 - Math.Min(1, color[1] + color[3]), 1 - Math.Min(1, color[2] + color[3])],
            _ => new double[n],
        };
    }

    /// <summary>RGB to CMYK with the black generation and undercolor removal functions (PLRM 7.2.3), run when they are not the defaults.</summary>
    private double[] RgbToCmyk(double r, double g, double b)
    {
        double c = 1 - r, m = 1 - g, y = 1 - b;
        double k = Math.Min(c, Math.Min(m, y));
        double black = graphics.BlackGeneration.Length == 0 ? k : CallNumber(graphics.BlackGeneration, k) ?? k;
        double ucr = graphics.UnderColorRemoval.Length == 2 && graphics.UnderColorRemoval.ArraySpan[1].IsNumber && graphics.UnderColorRemoval.ArraySpan[1].NumberValue == 0
            ? 0
            : CallNumber(graphics.UnderColorRemoval, k) ?? 0;
        return [Math.Clamp(c - ucr, 0, 1), Math.Clamp(m - ucr, 0, 1), Math.Clamp(y - ucr, 0, 1), Math.Clamp(black, 0, 1)];
    }

    /// <summary>Runs a procedure on one number and returns the number it leaves, or null when it fails.</summary>
    private double? CallNumber(in PsObject procedure, double input)
    {
        if (!IsProcedure(procedure))
        {
            return null;
        }

        double[]? result = CallGuarded(procedure, [input], 1);
        return result?[0];
    }

    /// <summary>
    /// Runs a procedure on <paramref name="inputs"/> and returns the <paramref name="outputs"/> numbers it leaves, or null when
    /// it fails or leaves something else. The caller's operands are put back as they were whatever the procedure does to them.
    /// </summary>
    public double[]? CallGuarded(in PsObject procedure, ReadOnlySpan<double> inputs, int outputs)
    {
        int floor = operandCount;
        int kept = Math.Min(floor, 1024);
        PsObject[] saved = System.Buffers.ArrayPool<PsObject>.Shared.Rent(Math.Max(kept, 1));
        operands.AsSpan(floor - kept, kept).CopyTo(saved);
        double[]? result = null;
        try
        {
            if (!HasRoom(inputs.Length))
            {
                return null;
            }

            foreach (double input in inputs)
            {
                Push(PsObject.Real(input));
            }

            PsError error = Call(procedure);
            if (error == PsError.None && operandCount >= outputs)
            {
                result = new double[outputs];
                for (int i = 0; i < outputs; i++)
                {
                    PsObject o = Peek(outputs - 1 - i);
                    if (!o.IsNumber)
                    {
                        result = null;
                        break;
                    }

                    result[i] = o.NumberValue;
                }
            }

            if (operandCount != floor + outputs)
            {
                Warn(PdfWarningCode.PostScriptFeatureIgnored, "procedure:stack",
                    "A colour procedure left the stack with a different number of operands than it should; the colour may be wrong.");
            }
        }
        finally
        {
            // Back to the caller's stack, untouched.
            if (operandCount < floor)
            {
                operandCount = floor;
            }

            operands.AsSpan(floor - kept, kept).Clear();
            saved.AsSpan(0, kept).CopyTo(operands.AsSpan(floor - kept, kept));
            for (int i = floor; i < operandCount; i++)
            {
                operands[i] = default;
            }

            operandCount = floor;
            System.Buffers.ArrayPool<PsObject>.Shared.Return(saved, clearArray: true);
        }

        return result;
    }

    // ----- colour spaces -----

    private PsError SetColorSpaceOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = ParseColorSpace(Peek(), 0, out PsColorSpace? space);
        if (error != PsError.None)
        {
            return error;
        }

        Pop(1);
        SetColorSpace(space!);
        return PsError.None;
    }

    /// <summary>Sets the colour space and its initial colour (PLRM 8.2, setcolorspace).</summary>
    public void SetColorSpace(PsColorSpace space)
    {
        graphics.ColorSpace = space;
        graphics.Pattern = PsObject.Null;
        graphics.Color = InitialColor(space);
    }

    private static double[] InitialColor(PsColorSpace space)
    {
        switch (space.Family)
        {
            case PsColorFamily.DeviceCMYK:
                return [0, 0, 0, 1];
            case PsColorFamily.Separation or PsColorFamily.DeviceN:
                return Enumerable.Repeat(1.0, space.Components).ToArray();
            case PsColorFamily.Pattern:
                return space.Base is { } under ? InitialColor(under) : [];
            case PsColorFamily.CIEBasedA or PsColorFamily.CIEBasedABC or PsColorFamily.CIEBasedDEF or PsColorFamily.CIEBasedDEFG:
                {
                    // Each component 0, or the nearest value its range allows.
                    double[] range = space.Cie!.RangeIn;
                    double[] color = new double[space.Components];
                    for (int i = 0; i < color.Length; i++)
                    {
                        color[i] = Math.Clamp(0, range[2 * i], range[(2 * i) + 1]);
                    }

                    return color;
                }

            default:
                return new double[space.Components];
        }
    }

    /// <summary>Reads a colour space operand: a family name or an array (PLRM 4.8, Table 4.11).</summary>
    private PsError ParseColorSpace(in PsObject operand, int depth, out PsColorSpace? space)
    {
        space = null;
        PsObject familyObject;
        ReadOnlySpan<PsObject> parameters = default;
        if (operand.Type == PsType.Name)
        {
            familyObject = operand;
        }
        else if (operand.Type is PsType.Array or PsType.PackedArray)
        {
            if (operand.Access >= PsAccess.ExecuteOnly)
            {
                return PsError.InvalidAccess;
            }

            if (operand.Length == 0)
            {
                return PsError.RangeCheck;
            }

            familyObject = operand.ArraySpan[0];
            parameters = operand.ArraySpan[1..];
            if (familyObject.Type != PsType.Name)
            {
                return PsError.TypeCheck;
            }
        }
        else
        {
            return PsError.TypeCheck;
        }

        if (depth > 2)
        {
            return PsError.RangeCheck;
        }

        // No family's name is longer, and a longer one is not made into text to find that out.
        if (familyObject.AsName.Bytes.Length > 32)
        {
            return PsError.Undefined;
        }

        string family = familyObject.AsName.ToString();
        PsObject? source = operand.Type == PsType.Name ? null : operand;
        switch (family)
        {
            case "DeviceGray":
                space = source is null ? PsColorSpace.Gray : new PsColorSpace(PsColorFamily.DeviceGray, 1) { Source = source };
                return PsError.None;
            case "DeviceRGB":
                space = source is null ? PsColorSpace.Rgb : new PsColorSpace(PsColorFamily.DeviceRGB, 3) { Source = source };
                return PsError.None;
            case "DeviceCMYK":
                space = source is null ? PsColorSpace.Cmyk : new PsColorSpace(PsColorFamily.DeviceCMYK, 4) { Source = source };
                return PsError.None;
            case "Pattern":
                {
                    PsColorSpace? under = null;
                    if (parameters.Length >= 1)
                    {
                        PsError e = ParseColorSpace(parameters[0], depth + 1, out under);
                        if (e != PsError.None)
                        {
                            return e;
                        }

                        if (under!.Family == PsColorFamily.Pattern)
                        {
                            return PsError.RangeCheck;
                        }
                    }

                    space = new PsColorSpace(PsColorFamily.Pattern, under?.Components ?? 0) { Source = source ?? MakeArray([operand]), Base = under };
                    return PsError.None;
                }

            case "CIEBasedA" or "CIEBasedABC" or "CIEBasedDEF" or "CIEBasedDEFG":
                return ParseCie(family, parameters, source, out space);
            case "Indexed":
                return ParseIndexed(parameters, source, depth, out space);
            case "Separation":
                return ParseSeparation(parameters, source, depth, out space);
            case "DeviceN":
                return ParseDeviceN(parameters, source, depth, out space);
            case "ICCBased" or "Lab" or "CalRGB" or "CalGray" or "DevicePixel":
                return PsError.Undefined;
            default:
                return PsError.Undefined;
        }
    }

    private PsError ParseAlternative(in PsObject operand, int depth, out PsColorSpace? alternative)
    {
        PsError error = ParseColorSpace(operand, depth + 1, out alternative);
        if (error == PsError.None && alternative!.Family is PsColorFamily.Indexed or PsColorFamily.Pattern or PsColorFamily.Separation or PsColorFamily.DeviceN)
        {
            return PsError.RangeCheck;
        }

        return error;
    }

    private PsError ParseIndexed(ReadOnlySpan<PsObject> parameters, PsObject? source, int depth, out PsColorSpace? space)
    {
        space = null;
        if (parameters.Length < 3)
        {
            return PsError.RangeCheck;
        }

        PsError error = ParseColorSpace(parameters[0], depth + 1, out PsColorSpace? baseSpace);
        if (error != PsError.None)
        {
            return error;
        }

        if (baseSpace!.Family is PsColorFamily.Indexed or PsColorFamily.Pattern)
        {
            return PsError.RangeCheck;
        }

        if (parameters[1].Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int high = parameters[1].IntegerValue;
        if (high is < 0 or > MaxIndexedHighValue)
        {
            return PsError.RangeCheck;
        }

        int n = baseSpace.Components;
        double[] lookup = new double[(high + 1) * n];
        PsObject table = parameters[2];
        if (table.Type == PsType.String)
        {
            if (table.Access >= PsAccess.ExecuteOnly)
            {
                return PsError.InvalidAccess;
            }

            ReadOnlySpan<byte> bytes = table.StringSpan;
            if (bytes.Length < lookup.Length)
            {
                return PsError.RangeCheck;
            }

            double[] range = ComponentRanges(baseSpace);
            for (int i = 0; i < lookup.Length; i++)
            {
                int c = i % n;
                lookup[i] = range[2 * c] + (bytes[i] / 255.0 * (range[(2 * c) + 1] - range[2 * c]));
            }
        }
        else if (IsProcedure(table))
        {
            // The procedure is run for each index now, as a printer would cache it (PLRM 4.8.4).
            for (int i = 0; i <= high; i++)
            {
                double[] entry = CallGuarded(table, [i], n) ?? new double[n];
                entry.CopyTo(lookup, i * n);
            }
        }
        else
        {
            return PsError.TypeCheck;
        }

        Charge(lookup.Length);
        space = new PsColorSpace(PsColorFamily.Indexed, 1) { Source = source, Base = baseSpace, HighValue = high, Lookup = lookup };
        return PsError.None;
    }

    /// <summary>The range of each component of a colour space, as pairs of minimum and maximum.</summary>
    private static double[] ComponentRanges(PsColorSpace space)
    {
        if (space.Cie is { } cie)
        {
            return cie.RangeIn;
        }

        double[] range = new double[space.Components * 2];
        for (int i = 0; i < space.Components; i++)
        {
            range[(2 * i) + 1] = 1;
        }

        return range;
    }

    private PsError ParseSeparation(ReadOnlySpan<PsObject> parameters, PsObject? source, int depth, out PsColorSpace? space)
    {
        space = null;
        if (parameters.Length < 3)
        {
            return PsError.RangeCheck;
        }

        if (parameters[0].Type is not (PsType.Name or PsType.String))
        {
            return PsError.TypeCheck;
        }

        PsError error = ParseAlternative(parameters[1], depth, out PsColorSpace? alternative);
        if (error != PsError.None)
        {
            return error;
        }

        if (!IsProcedure(parameters[2]))
        {
            return PsError.TypeCheck;
        }

        space = new PsColorSpace(PsColorFamily.Separation, 1)
        {
            Source = source,
            Base = alternative,
            TintTransform = parameters[2],
            Names = [ColorantName(parameters[0])],
        };
        return PsError.None;
    }

    /// <summary>A colorant's name as text: one for each name, and for a string a new one, counted before it is made.</summary>
    private string ColorantName(in PsObject o)
    {
        if (o.Type == PsType.Name)
        {
            return NameText(o.AsName);
        }

        Charge(o.Length / 64);
        Allocate((o.Length * 2L) + 32);
        return System.Text.Encoding.Latin1.GetString(o.StringSpan);
    }

    private PsError ParseDeviceN(ReadOnlySpan<PsObject> parameters, PsObject? source, int depth, out PsColorSpace? space)
    {
        space = null;
        if (parameters.Length < 3)
        {
            return PsError.RangeCheck;
        }

        PsObject names = parameters[0];
        if (names.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (names.Length is 0 or > MaxDeviceNComponents)
        {
            return names.Length == 0 ? PsError.RangeCheck : PsError.LimitCheck;
        }

        string[] colorants = new string[names.Length];
        for (int i = 0; i < colorants.Length; i++)
        {
            PsObject name = names.ArraySpan[i];
            if (name.Type is not (PsType.Name or PsType.String))
            {
                return PsError.TypeCheck;
            }

            colorants[i] = ColorantName(name);
        }

        PsError error = ParseAlternative(parameters[1], depth, out PsColorSpace? alternative);
        if (error != PsError.None)
        {
            return error;
        }

        if (!IsProcedure(parameters[2]))
        {
            return PsError.TypeCheck;
        }

        if (parameters.Length >= 4 && parameters[3].Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        space = new PsColorSpace(PsColorFamily.DeviceN, colorants.Length)
        {
            Source = source,
            Base = alternative,
            TintTransform = parameters[2],
            Names = colorants,
        };
        return PsError.None;
    }

    private PsError ParseCie(string family, ReadOnlySpan<PsObject> parameters, PsObject? source, out PsColorSpace? space)
    {
        space = null;
        if (parameters.Length < 1)
        {
            return PsError.RangeCheck;
        }

        if (parameters[0].Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary d = parameters[0].AsDictionary;
        if (d.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        PsError error = PsError.None;
        double[]? white = ReadNumbers(d, "WhitePoint", 3, null, ref error);
        if (error != PsError.None)
        {
            return error;
        }

        if (white is null)
        {
            return PsError.RangeCheck;
        }

        if (!(white[0] > 0 && white[1] == 1 && white[2] > 0))
        {
            return PsError.RangeCheck;
        }

        (PsColorFamily kind, int n, string rangeKey, string decodeKey) = family switch
        {
            "CIEBasedA" => (PsColorFamily.CIEBasedA, 1, "RangeA", "DecodeA"),
            "CIEBasedABC" => (PsColorFamily.CIEBasedABC, 3, "RangeABC", "DecodeABC"),
            "CIEBasedDEF" => (PsColorFamily.CIEBasedDEF, 3, "RangeDEF", "DecodeDEF"),
            _ => (PsColorFamily.CIEBasedDEFG, 4, "RangeDEFG", "DecodeDEFG"),
        };

        double[] unitRange = [0, 1, 0, 1, 0, 1, 0, 1];
        double[] rangeIn = ReadNumbers(d, rangeKey, 2 * n, unitRange[..(2 * n)], ref error)!;
        PsObject[] decodeIn = ReadProcedures(d, decodeKey, n, ref error);
        double[] rangeLmn = ReadNumbers(d, "RangeLMN", 6, [0, 1, 0, 1, 0, 1], ref error)!;
        PsObject[] decodeLmn = ReadProcedures(d, "DecodeLMN", 3, ref error);
        double[] matrixLmn = ReadNumbers(d, "MatrixLMN", 9, [1, 0, 0, 0, 1, 0, 0, 0, 1], ref error)!;
        double[] black = ReadNumbers(d, "BlackPoint", 3, [0, 0, 0], ref error)!;
        double[] rangeAbc = [0, 1, 0, 1, 0, 1];
        PsObject[] decodeAbc = [];
        double[] matrixAbc = kind == PsColorFamily.CIEBasedA ? ReadNumbers(d, "MatrixA", 3, [1, 1, 1], ref error)! : [1, 0, 0, 0, 1, 0, 0, 0, 1];
        double[] rangeHijk = [];
        int[] tableSize = [];
        byte[][] tableStrings = [];
        if (kind != PsColorFamily.CIEBasedA)
        {
            rangeAbc = kind == PsColorFamily.CIEBasedABC ? rangeIn : ReadNumbers(d, "RangeABC", 6, [0, 1, 0, 1, 0, 1], ref error)!;
            decodeAbc = kind == PsColorFamily.CIEBasedABC ? decodeIn : ReadProcedures(d, "DecodeABC", 3, ref error);
            matrixAbc = ReadNumbers(d, "MatrixABC", 9, [1, 0, 0, 0, 1, 0, 0, 0, 1], ref error)!;
        }

        if (kind is PsColorFamily.CIEBasedDEF or PsColorFamily.CIEBasedDEFG && error == PsError.None)
        {
            rangeHijk = ReadNumbers(d, kind == PsColorFamily.CIEBasedDEF ? "RangeHIJ" : "RangeHIJK", 2 * n, unitRange[..(2 * n)], ref error)!;
            error = error != PsError.None ? error : ReadTable(d, n, out tableSize, out tableStrings);
        }

        if (error != PsError.None)
        {
            return error;
        }

        if (!Ordered(rangeIn) || !Ordered(rangeAbc) || !Ordered(rangeLmn) || !Ordered(rangeHijk))
        {
            return PsError.RangeCheck;
        }

        PsCie cie = new()
        {
            RangeIn = rangeIn,
            DecodeIn = decodeIn,
            RangeHijk = rangeHijk,
            TableSize = tableSize,
            TableStrings = tableStrings,
            RangeAbc = rangeAbc,
            DecodeAbc = decodeAbc,
            MatrixAbc = matrixAbc,
            RangeLmn = rangeLmn,
            DecodeLmn = decodeLmn,
            MatrixLmn = matrixLmn,
            WhitePoint = white,
            BlackPoint = black,
        };
        space = new PsColorSpace(kind, n) { Source = source, Cie = cie };
        return PsError.None;
    }

    private double[]? ReadNumbers(PsDictionary d, string key, int count, double[]? fallback, ref PsError error)
    {
        if (error != PsError.None || GetDictionaryValue(d, key) is not { } value)
        {
            return fallback;
        }

        if (value.Type is not (PsType.Array or PsType.PackedArray))
        {
            error = PsError.TypeCheck;
            return fallback;
        }

        if (value.Length != count)
        {
            error = PsError.RangeCheck;
            return fallback;
        }

        double[] numbers = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (!value.ArraySpan[i].IsNumber)
            {
                error = PsError.TypeCheck;
                return fallback;
            }

            numbers[i] = value.ArraySpan[i].NumberValue;
        }

        return numbers;
    }

    /// <summary>Decode procedures: one procedure for a single component, an array of them for more; empty for the identity.</summary>
    private PsObject[] ReadProcedures(PsDictionary d, string key, int count, ref PsError error)
    {
        if (error != PsError.None || GetDictionaryValue(d, key) is not { } value)
        {
            return [];
        }

        if (count == 1)
        {
            if (!IsProcedure(value))
            {
                error = PsError.TypeCheck;
                return [];
            }

            return [value];
        }

        if (value.Type is not (PsType.Array or PsType.PackedArray))
        {
            error = PsError.TypeCheck;
            return [];
        }

        if (value.Length != count)
        {
            error = PsError.RangeCheck;
            return [];
        }

        PsObject[] procedures = value.ArraySpan.ToArray();
        foreach (PsObject p in procedures)
        {
            if (!IsProcedure(p))
            {
                error = PsError.TypeCheck;
                return [];
            }
        }

        return procedures;
    }

    /// <summary>Reads the Table of a DEF or DEFG space (PLRM 4.8.3): sizes, then strings of three-byte entries.</summary>
    private PsError ReadTable(PsDictionary d, int n, out int[] sizes, out byte[][] strings)
    {
        sizes = [];
        strings = [];
        if (GetDictionaryValue(d, "Table") is not { } table)
        {
            return PsError.RangeCheck;
        }

        if (table.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (table.Length != n + 1)
        {
            return PsError.RangeCheck;
        }

        ReadOnlySpan<PsObject> items = table.ArraySpan;
        sizes = new int[n];
        long cells = 1;
        for (int i = 0; i < n; i++)
        {
            if (items[i].Type != PsType.Integer)
            {
                return PsError.TypeCheck;
            }

            if (items[i].IntegerValue < 2)
            {
                return PsError.RangeCheck;
            }

            sizes[i] = items[i].IntegerValue;
            cells *= sizes[i];
            if (cells > 1 << 24)
            {
                return PsError.LimitCheck;
            }
        }

        // DEF: m1 strings of 3·m2·m3 bytes; DEFG: m1·m2 strings of 3·m3·m4 bytes.
        PsObject list = items[n];
        if (list.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        int count = n == 3 ? sizes[0] : sizes[0] * sizes[1];
        int length = n == 3 ? 3 * sizes[1] * sizes[2] : 3 * sizes[2] * sizes[3];
        if (list.Length != count)
        {
            return PsError.RangeCheck;
        }

        // Every string is looked at and compared each time, however short, and the space keeps a reference to each.
        Charge(count + ((long)count * length / 64));
        Allocate(8L * count);
        strings = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            PsObject s = list.ArraySpan[i];
            if (s.Type != PsType.String)
            {
                return PsError.TypeCheck;
            }

            if (s.Length != length)
            {
                return PsError.RangeCheck;
            }

            strings[i] = TableString(s);
        }

        return PsError.None;
    }

    // A copy of each string of a colour table, shared by the spaces made while it says the same.
    private readonly ConditionalWeakTable<PsString, byte[]> tableStringCopies = [];

    private byte[] TableString(in PsObject s)
    {
        if (tableStringCopies.TryGetValue(s.AsString, out byte[]? copy) && s.StringSpan.SequenceEqual(copy))
        {
            return copy;
        }

        Allocate(s.Length + 32L, global: true);
        copy = s.StringSpan.ToArray();
        tableStringCopies.AddOrUpdate(s.AsString, copy);
        return copy;
    }

    private PsError CurrentColorSpace()
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        PsColorSpace space = graphics.ColorSpace;
        if (space.Source is { } source)
        {
            Push(source.Type == PsType.Name ? MakeArray([source]) : source);
            return PsError.None;
        }

        string name = space.Family switch
        {
            PsColorFamily.DeviceGray => "DeviceGray",
            PsColorFamily.DeviceRGB => "DeviceRGB",
            PsColorFamily.DeviceCMYK => "DeviceCMYK",
            _ => "Pattern",
        };
        Push(MakeArray([NameObject(name)]));
        return PsError.None;
    }

    private PsError SetColorOperator()
    {
        PsColorSpace space = graphics.ColorSpace;
        if (space.Family == PsColorFamily.Pattern)
        {
            if (operandCount < 1)
            {
                return PsError.StackUnderflow;
            }

            PsObject pattern = Peek();
            if (pattern.Type == PsType.Null)
            {
                graphics.Pattern = PsObject.Null;
                Pop(1);
                return PsError.None;
            }

            if (pattern.Type != PsType.Dictionary)
            {
                return PsError.TypeCheck;
            }

            // An uncoloured tiling pattern (PaintType 2) takes a colour in the underlying space under it.
            bool uncolored = GetDictionaryValue(pattern.AsDictionary, "PaintType") is { Type: PsType.Integer, IntegerValue: 2 };
            int n = uncolored && space.Base is { } under ? under.Components : 0;
            if (uncolored && space.Base is null)
            {
                return PsError.RangeCheck;
            }

            if (InstanceOf(pattern.AsDictionary) is null)
            {
                return PsError.Undefined;
            }

            Span<double> values = stackalloc double[Math.Max(n, 1)];
            PsError error = PeekNumbers(n, values, 1);
            if (error != PsError.None)
            {
                return error;
            }

            graphics.Pattern = pattern;
            graphics.Color = n > 0 ? ClampColor(space.Base!, values[..n]) : [];
            Pop(n + 1);
            return PsError.None;
        }

        int count = space.Components;
        Span<double> v = stackalloc double[count];
        PsError e = PeekNumbers(count, v);
        if (e != PsError.None)
        {
            return e;
        }

        graphics.Color = ClampColor(space, v);
        Pop(count);
        return PsError.None;
    }

    /// <summary>The colour with each component brought into its space's range; an index rounded to the nearest entry (PLRM 8.2, setcolor).</summary>
    private static double[] ClampColor(PsColorSpace space, ReadOnlySpan<double> values)
    {
        double[] color = values.ToArray();
        if (space.Family == PsColorFamily.Indexed)
        {
            color[0] = Math.Clamp(Math.Round(color[0], MidpointRounding.AwayFromZero), 0, space.HighValue);
            return color;
        }

        double[] range = ComponentRanges(space);
        for (int i = 0; i < color.Length; i++)
        {
            color[i] = Math.Clamp(color[i], range[2 * i], range[(2 * i) + 1]);
        }

        return color;
    }

    private PsError CurrentColor()
    {
        double[] color = graphics.Color;
        bool pattern = graphics.ColorSpace.Family == PsColorFamily.Pattern;
        if (!HasRoom(color.Length + (pattern ? 1 : 0)))
        {
            return PsError.StackOverflow;
        }

        bool integers = graphics.ColorSpace.Family == PsColorFamily.Indexed;
        foreach (double c in color)
        {
            Push(integers ? PsObject.Integer((int)c) : PsObject.Real(c));
        }

        if (pattern)
        {
            Push(graphics.Pattern);
        }

        return PsError.None;
    }

    /// <summary>The base colour an index selects in an Indexed space.</summary>
    public static double[] IndexedColor(PsColorSpace space, double index)
    {
        int n = space.Base!.Components;
        int i = (int)Math.Clamp(Math.Round(index, MidpointRounding.AwayFromZero), 0, space.HighValue);
        return space.Lookup!.AsSpan(i * n, n).ToArray();
    }

    /// <summary>The alternative space's colour for tints of a Separation or DeviceN space, or null when the tint transform fails.</summary>
    public double[]? TintTransform(PsColorSpace space, double[] tints)
    {
        double[]? result = CallGuarded(space.TintTransform, tints, space.Base!.Components);
        if (result is null)
        {
            Warn(PdfWarningCode.PostScriptFeatureIgnored, "tint:failed", "A tint transform procedure failed; its colours were drawn as black.");
            return null;
        }

        return ClampColor(space.Base!, result);
    }

    // ----- CIE-based colour -----

    /// <summary>
    /// The CIE 1931 XYZ of a colour in a CIE-based space (PLRM 4.8.3): the DEF or DEFG table, then the ABC (or A) stage, then
    /// the LMN stage, each with its decode procedures run through the interpreter.
    /// </summary>
    public (double X, double Y, double Z) CieToXyz(PsColorSpace space, double[] color)
    {
        PsCie cie = space.Cie!;
        int n = space.Components;
        double[] values = new double[n];
        for (int i = 0; i < n; i++)
        {
            values[i] = Math.Clamp(color[i], cie.RangeIn[2 * i], cie.RangeIn[(2 * i) + 1]);
        }

        double[] abc;
        if (space.Family is PsColorFamily.CIEBasedDEF or PsColorFamily.CIEBasedDEFG)
        {
            for (int i = 0; i < n; i++)
            {
                values[i] = Decode(cie.DecodeIn, i, values[i]);
                values[i] = Math.Clamp(values[i], cie.RangeHijk[2 * i], cie.RangeHijk[(2 * i) + 1]);
            }

            double[] table = LookupTable(cie, values);
            abc = new double[3];
            for (int i = 0; i < 3; i++)
            {
                abc[i] = cie.RangeAbc[2 * i] + (table[i] * (cie.RangeAbc[(2 * i) + 1] - cie.RangeAbc[2 * i]));
            }
        }
        else
        {
            abc = values;
        }

        double l, m, nn;
        if (space.Family == PsColorFamily.CIEBasedA)
        {
            double a = Decode(cie.DecodeIn, 0, abc[0]);
            (l, m, nn) = (a * cie.MatrixAbc[0], a * cie.MatrixAbc[1], a * cie.MatrixAbc[2]);
        }
        else
        {
            if (space.Family is PsColorFamily.CIEBasedDEF or PsColorFamily.CIEBasedDEFG)
            {
                for (int i = 0; i < 3; i++)
                {
                    abc[i] = Math.Clamp(abc[i], cie.RangeAbc[2 * i], cie.RangeAbc[(2 * i) + 1]);
                }
            }

            double a = Decode(cie.DecodeAbc, 0, abc[0]), b = Decode(cie.DecodeAbc, 1, abc[1]), c = Decode(cie.DecodeAbc, 2, abc[2]);
            double[] mx = cie.MatrixAbc;
            (l, m, nn) = ((a * mx[0]) + (b * mx[3]) + (c * mx[6]), (a * mx[1]) + (b * mx[4]) + (c * mx[7]), (a * mx[2]) + (b * mx[5]) + (c * mx[8]));
        }

        l = Decode(cie.DecodeLmn, 0, Math.Clamp(l, cie.RangeLmn[0], cie.RangeLmn[1]));
        m = Decode(cie.DecodeLmn, 1, Math.Clamp(m, cie.RangeLmn[2], cie.RangeLmn[3]));
        nn = Decode(cie.DecodeLmn, 2, Math.Clamp(nn, cie.RangeLmn[4], cie.RangeLmn[5]));
        double[] ml = cie.MatrixLmn;
        return ((l * ml[0]) + (m * ml[3]) + (nn * ml[6]), (l * ml[1]) + (m * ml[4]) + (nn * ml[7]), (l * ml[2]) + (m * ml[5]) + (nn * ml[8]));
    }

    private double Decode(PsObject[] procedures, int i, double value)
    {
        if (i >= procedures.Length || procedures[i].Length == 0)
        {
            return value;
        }

        return CallNumber(procedures[i], value) ?? value;
    }

    /// <summary>Multilinear interpolation in a DEF or DEFG table; the result in 0 to 1 for each of A, B and C.</summary>
    private static double[] LookupTable(PsCie cie, double[] hijk)
    {
        int n = cie.TableSize.Length;
        Span<int> low = stackalloc int[4];
        Span<double> frac = stackalloc double[4];
        for (int i = 0; i < n; i++)
        {
            double lo = cie.RangeHijk[2 * i], hi = cie.RangeHijk[(2 * i) + 1];
            double position = hi > lo ? (hijk[i] - lo) / (hi - lo) * (cie.TableSize[i] - 1) : 0;
            position = Math.Clamp(position, 0, cie.TableSize[i] - 1);
            low[i] = Math.Min((int)position, cie.TableSize[i] - 2);
            frac[i] = position - low[i];
        }

        double[] result = new double[3];
        Span<int> index = stackalloc int[4];
        for (int corner = 0; corner < 1 << n; corner++)
        {
            double weight = 1;
            for (int i = 0; i < n; i++)
            {
                bool up = (corner >> i & 1) != 0;
                index[i] = low[i] + (up ? 1 : 0);
                weight *= up ? frac[i] : 1 - frac[i];
            }

            if (weight == 0)
            {
                continue;
            }

            byte[] s;
            int offset;
            if (n == 3)
            {
                s = cie.TableStrings[index[0]];
                offset = 3 * ((index[1] * cie.TableSize[2]) + index[2]);
            }
            else
            {
                s = cie.TableStrings[(index[0] * cie.TableSize[1]) + index[1]];
                offset = 3 * ((index[2] * cie.TableSize[3]) + index[3]);
            }

            for (int c = 0; c < 3; c++)
            {
                result[c] += weight * s[offset + c] / 255.0;
            }
        }

        return result;
    }

    /// <summary>CIE XYZ to L*a*b* relative to a white point, for a PDF Lab colour space with that white point.</summary>
    public static (double L, double A, double B) XyzToLab(double x, double y, double z, double[] white)
    {
        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (t * 24389 / 27 / 116) + (16.0 / 116);
        double fx = F(x / white[0]), fy = F(y / white[1]), fz = F(z / white[2]);
        return ((116 * fy) - 16, 500 * (fx - fy), 200 * (fy - fz));
    }
}
