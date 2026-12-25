using System.Globalization;
using System.Text;

namespace Egap.Pdf.PostScript;

/// <summary>
/// Writes a PostScript procedure as the program of a PDF type 4 function (PDF 32000-1 7.10.5) when it uses only what the
/// calculator allows: numbers, booleans, the calculator's operators, and procedures as the operands of <c>if</c> and
/// <c>ifelse</c>.
/// </summary>
internal static class PsCalculator
{
    private const int MaxLength = 64 * 1024;

    private static readonly HashSet<string> Operators =
    [
        "abs", "add", "atan", "ceiling", "cos", "cvi", "cvr", "div", "exp", "floor", "idiv", "ln", "log", "mod", "mul", "neg",
        "round", "sin", "sqrt", "sub", "truncate", "and", "bitshift", "eq", "false", "ge", "gt", "le", "lt", "ne", "not", "or",
        "true", "xor", "if", "ifelse", "copy", "dup", "exch", "index", "pop", "roll",
    ];

    public static bool TryWrite(in PsObject procedure, out string? program)
    {
        StringBuilder text = new();
        bool ok = Write(procedure, text, 0) && text.Length <= MaxLength;
        program = ok ? text.ToString() : null;
        return ok;
    }

    private static bool Write(in PsObject procedure, StringBuilder text, int depth)
    {
        if (depth > 16 || procedure.Type is not (PsType.Array or PsType.PackedArray) || !procedure.IsExecutable)
        {
            return false;
        }

        ReadOnlySpan<PsObject> items = procedure.ArraySpan;
        text.Append('{');
        for (int i = 0; i < items.Length; i++)
        {
            // Checked as the text grows: procedures may hold one another many times over.
            if (text.Length > MaxLength)
            {
                return false;
            }

            PsObject o = items[i];
            text.Append(' ');
            switch (o.Type)
            {
                case PsType.Integer:
                    text.Append(o.IntegerValue.ToString(CultureInfo.InvariantCulture));
                    break;
                case PsType.Real:
                    if (!double.IsFinite(o.RealValue))
                    {
                        return false;
                    }

                    text.Append(o.RealValue.ToString("0.##########", CultureInfo.InvariantCulture));
                    if (Math.Abs(o.RealValue) < 1e-10 && o.RealValue != 0)
                    {
                        return false;
                    }

                    break;
                case PsType.Boolean:
                    text.Append(o.BooleanValue ? "true" : "false");
                    break;
                case PsType.Name when o.IsExecutable && Operators.Contains(o.AsName.ToString()):
                    text.Append(o.AsName.ToString());
                    break;
                case PsType.Operator when Operators.Contains(o.AsOperator.Name.ToString()):
                    text.Append(o.AsOperator.Name.ToString());
                    break;
                case PsType.Array or PsType.PackedArray when o.IsExecutable:
                    {
                        // A procedure must be the operand of the if or ifelse right after it (or after the next procedure).
                        int next = i + 1;
                        string? follow = next < items.Length ? NameOf(items[next]) : null;
                        bool pair = follow is null && next < items.Length && items[next].Type is PsType.Array or PsType.PackedArray
                            && items[next].IsExecutable && next + 1 < items.Length && NameOf(items[next + 1]) == "ifelse";
                        if (follow != "if" && !pair && !(follow == "ifelse" && i > 0 && items[i - 1].Type is PsType.Array or PsType.PackedArray))
                        {
                            return false;
                        }

                        if (!Write(o, text, depth + 1))
                        {
                            return false;
                        }

                        break;
                    }

                default:
                    return false;
            }
        }

        text.Append(" }");
        return true;
    }

    private static string? NameOf(in PsObject o)
    {
        return o.Type switch
        {
            PsType.Name when o.IsExecutable => o.AsName.ToString(),
            PsType.Operator => o.AsOperator.Name.ToString(),
            _ => null,
        };
    }
}
