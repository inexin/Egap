namespace Egap.Pdf.PostScript;

/// <summary>
/// The transfer functions of a graphics state (PLRM 7.3): red, green, blue and gray, each from a colour's additive value (0 is
/// dark) to the device's. They are run once, the first time something is painted with them, and kept as tables. A PDF
/// viewer leaves a PDF's own transfer functions out more often than not, so colours and images are written with them applied.
/// </summary>
internal sealed class PsTransfer
{
    private const int Steps = 256;

    private readonly PsObject[] procedures;
    private double[]?[]? tables;
    private bool running;

    public PsTransfer(PsObject[] procedures)
    {
        this.procedures = procedures;
    }

    /// <summary>Whether the functions change anything.</summary>
    public bool Changes(PostScriptInterpreter interpreter)
    {
        if (running)
        {
            // The functions paint something themselves, which they may not.
            return false;
        }

        if (tables is null)
        {
            running = true;
            double[]?[] made = new double[]?[4];
            for (int i = 0; i < 4; i++)
            {
                made[i] = i > 0 && procedures.Length == 1 ? made[0] : Table(interpreter, procedures.Length == 1 ? procedures[0] : procedures[i]);
            }

            tables = made;
            running = false;
        }

        return Array.Exists(tables, t => t is not null);
    }

    /// <summary>A function's values at 256 even steps, or null for one that changes nothing.</summary>
    private static double[]? Table(PostScriptInterpreter interpreter, PsObject procedure)
    {
        if (procedure.Length == 0)
        {
            return null;
        }

        interpreter.Allocate(Steps * sizeof(double));
        double[] table = new double[Steps];
        bool changes = false;
        for (int i = 0; i < Steps; i++)
        {
            double x = (double)i / (Steps - 1);
            double y = interpreter.CallGuarded(procedure, [x], 1)?[0] ?? x;
            table[i] = double.IsFinite(y) ? Math.Clamp(y, 0, 1) : x;
            changes |= Math.Abs(table[i] - x) > 0.001;
        }

        return changes ? table : null;
    }

    /// <summary>The colour a device gets for <paramref name="color"/> of a device, Separation or DeviceN space.</summary>
    public double[] Apply(PsColorSpace space, double[] color)
    {
        double[] changed = new double[color.Length];
        for (int i = 0; i < color.Length; i++)
        {
            (int function, bool subtractive) = FunctionOf(space, i);
            changed[i] = function < 0 ? color[i] : Value(function, subtractive, color[i]);
        }

        return changed;
    }

    /// <summary>An RGB colour with the functions applied.</summary>
    public (double R, double G, double B) Apply(double r, double g, double b) => (Value(0, false, r), Value(1, false, g), Value(2, false, b));

    /// <summary>
    /// The Decode array that does to an image's samples what the functions do to its colours, after its own
    /// <paramref name="decode"/>; null when a function it needs is not a straight line.
    /// </summary>
    public double[]? Decode(PsColorSpace space, double[]? decode)
    {
        double[] made = new double[space.Components * 2];
        for (int i = 0; i < space.Components; i++)
        {
            (double from, double to) = decode is null ? (0, 1) : (decode[2 * i], decode[(2 * i) + 1]);
            (int function, bool subtractive) = FunctionOf(space, i);
            if (function >= 0)
            {
                if (tables![function] is { } table)
                {
                    for (int k = 0; k < Steps; k++)
                    {
                        if (Math.Abs(table[k] - (table[0] + ((table[^1] - table[0]) * k / (Steps - 1)))) > 0.002)
                        {
                            return null;
                        }
                    }
                }

                if (from is >= 0 and <= 1 && to is >= 0 and <= 1)
                {
                    (from, to) = (Value(function, subtractive, from), Value(function, subtractive, to));
                }
                else
                {
                    // Values are clipped before the function (PLRM 4.8). A line that takes 0 to 1 onto all of 0 to 1 gives
                    // the same when extended and clipped after; any other line does not.
                    double zero = Value(function, subtractive, 0), one = Value(function, subtractive, 1);
                    if (Math.Abs(Math.Min(zero, one)) > 1e-6 || Math.Abs(Math.Max(zero, one) - 1) > 1e-6)
                    {
                        return null;
                    }

                    (from, to) = (zero + ((one - zero) * from), zero + ((one - zero) * to));
                }
            }

            (made[2 * i], made[(2 * i) + 1]) = (from, to);
        }

        return made;
    }

    private double Value(int function, bool subtractive, double value)
    {
        if (tables![function] is not { } table)
        {
            return value;
        }

        double x = Math.Clamp(subtractive ? 1 - value : value, 0, 1) * (Steps - 1);
        int at = Math.Min((int)x, Steps - 2);
        double y = table[at] + ((table[at + 1] - table[at]) * (x - at));
        return subtractive ? 1 - y : y;
    }

    /// <summary>The function a component goes through, by its colorant, and whether its values are amounts of ink; -1 for none.</summary>
    private static (int Function, bool Subtractive) FunctionOf(PsColorSpace space, int component)
    {
        switch (space.Family)
        {
            case PsColorFamily.DeviceGray:
                return (3, false);
            case PsColorFamily.DeviceRGB:
                return (component, false);
            case PsColorFamily.DeviceCMYK:
                return (component, true);
        }

        return space.Names?[component] switch
        {
            "Red" or "Cyan" => (0, true),
            "Green" or "Magenta" => (1, true),
            "Blue" or "Yellow" => (2, true),
            "None" or null => (-1, false),
            _ => (3, true),
        };
    }
}
