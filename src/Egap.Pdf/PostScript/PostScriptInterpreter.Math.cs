namespace Egap.Pdf.PostScript;

/// <summary>Operand stack, arithmetic, relational, boolean and bitwise operators (PLRM 8.1).</summary>
internal sealed partial class PostScriptInterpreter
{
    private uint randomSeed;

    private void InstallStackAndMathOperators()
    {
        Define("pop", static ip => ip.operandCount < 1 ? PsError.StackUnderflow : ip.PopAndSucceed(1));
        Define("exch", static ip => ip.Exch());
        Define("dup", static ip => ip.operandCount < 1 ? PsError.StackUnderflow : ip.PushChecked(ip.Peek()));
        Define("copy", static ip => ip.Copy());
        Define("index", static ip => ip.Index());
        Define("roll", static ip => ip.Roll());
        Define("clear", static ip => ip.PopAndSucceed(ip.operandCount));
        Define("count", static ip => ip.PushChecked(PsObject.Integer(ip.operandCount)));
        Define("mark", static ip => ip.PushChecked(PsObject.Mark));
        Define("[", static ip => ip.PushChecked(PsObject.Mark));
        Define("<<", static ip => ip.PushChecked(PsObject.Mark));
        Define("cleartomark", static ip => ip.ClearToMark());
        Define("counttomark", static ip => ip.CountToMark(out int n) ? ip.PushChecked(PsObject.Integer(n)) : PsError.UnmatchedMark);

        Define("add", static ip => ip.Arithmetic(static (a, b) => (long)a + b, static (a, b) => a + b));
        Define("sub", static ip => ip.Arithmetic(static (a, b) => (long)a - b, static (a, b) => a - b));
        Define("mul", static ip => ip.Arithmetic(static (a, b) => (long)a * b, static (a, b) => a * b));
        Define("div", static ip => ip.Divide());
        Define("idiv", static ip => ip.IntegerDivide(modulo: false));
        Define("mod", static ip => ip.IntegerDivide(modulo: true));
        Define("neg", static ip => ip.UnaryNumber(static i => -(long)i, static r => -r));
        Define("abs", static ip => ip.UnaryNumber(static i => Math.Abs((long)i), Math.Abs));
        Define("ceiling", static ip => ip.UnaryNumber(static i => i, Math.Ceiling));
        Define("floor", static ip => ip.UnaryNumber(static i => i, Math.Floor));
        Define("round", static ip => ip.UnaryNumber(static i => i, static r => Math.Floor(r + 0.5)));
        Define("truncate", static ip => ip.UnaryNumber(static i => i, Math.Truncate));
        Define("sqrt", static ip => ip.RealFunction(static x => x < 0 ? double.NaN : Math.Sqrt(x), PsError.RangeCheck));
        Define("ln", static ip => ip.RealFunction(static x => x <= 0 ? double.NaN : Math.Log(x), PsError.RangeCheck));
        Define("log", static ip => ip.RealFunction(static x => x <= 0 ? double.NaN : Math.Log10(x), PsError.RangeCheck));
        Define("sin", static ip => ip.RealFunction(static x => Math.Sin(DegreesToRadians(x)), PsError.UndefinedResult));
        Define("cos", static ip => ip.RealFunction(static x => Math.Cos(DegreesToRadians(x)), PsError.UndefinedResult));
        Define("atan", static ip => ip.Atan());
        Define("exp", static ip => ip.Exp());
        Define("rand", static ip => ip.PushChecked(PsObject.Integer(ip.NextRandom())));
        Define("srand", static ip => ip.SetRandomSeed());
        Define("rrand", static ip => ip.PushChecked(PsObject.Integer((int)(ip.randomSeed & 0x7fffffff))));

        Define("eq", static ip => ip.Equal(negate: false));
        Define("ne", static ip => ip.Equal(negate: true));
        Define("gt", static ip => ip.Compare(static c => c > 0));
        Define("ge", static ip => ip.Compare(static c => c >= 0));
        Define("lt", static ip => ip.Compare(static c => c < 0));
        Define("le", static ip => ip.Compare(static c => c <= 0));
        Define("and", static ip => ip.Logical(static (a, b) => a & b));
        Define("or", static ip => ip.Logical(static (a, b) => a | b));
        Define("xor", static ip => ip.Logical(static (a, b) => a ^ b));
        Define("not", static ip => ip.Not());
        Define("bitshift", static ip => ip.BitShift());
        Define("true", static ip => ip.PushChecked(PsObject.Boolean(true)));
        Define("false", static ip => ip.PushChecked(PsObject.Boolean(false)));
        Define("null", static ip => ip.PushChecked(PsObject.Null));
    }

    private PsError PopAndSucceed(int n)
    {
        Pop(n);
        return PsError.None;
    }

    private PsError ReplaceTwo(in PsObject result)
    {
        Pop(1);
        Peek() = result;
        return PsError.None;
    }

    private PsError ReplaceOne(in PsObject result)
    {
        Peek() = result;
        return PsError.None;
    }

    private PsError Exch()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        (Peek(), Peek(1)) = (Peek(1), Peek());
        return PsError.None;
    }

    private PsError Copy()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject top = Peek();
        if (top.Type != PsType.Integer)
        {
            return CopyComposite();
        }

        int n = top.IntegerValue;
        if (n < 0)
        {
            return PsError.RangeCheck;
        }

        if (operandCount - 1 < n)
        {
            return PsError.StackUnderflow;
        }

        if (!HasRoom(n - 1))
        {
            return PsError.StackOverflow;
        }

        Charge(n / 8);
        Pop(1);
        int from = operandCount - n;
        for (int i = 0; i < n; i++)
        {
            Push(operands[from + i]);
        }

        return PsError.None;
    }

    private PsError Index()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int n = Peek().IntegerValue;
        if (n < 0)
        {
            return PsError.RangeCheck;
        }

        if (n > operandCount - 2)
        {
            return PsError.StackUnderflow;
        }

        Peek() = Peek(n + 1);
        return PsError.None;
    }

    private PsError Roll()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer || Peek(1).Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int n = Peek(1).IntegerValue;
        int j = Peek().IntegerValue;
        if (n < 0)
        {
            return PsError.RangeCheck;
        }

        if (n > operandCount - 2)
        {
            return PsError.StackUnderflow;
        }

        Pop(2);
        if (n == 0)
        {
            return PsError.None;
        }

        Charge(n / 8);
        int shift = (int)(((long)j % n + n) % n);
        if (shift != 0)
        {
            Span<PsObject> window = operands.AsSpan(operandCount - n, n);
            // Rotate right by shift: reverse the whole, then each part.
            window.Reverse();
            window[..shift].Reverse();
            window[shift..].Reverse();
        }

        return PsError.None;
    }

    private bool CountToMark(out int n)
    {
        for (int i = operandCount - 1; i >= 0; i--)
        {
            if (operands[i].Type == PsType.Mark)
            {
                n = operandCount - 1 - i;
                Charge(n / 8);
                return true;
            }
        }

        Charge(operandCount / 8);

        n = 0;
        return false;
    }

    private PsError ClearToMark()
    {
        if (!CountToMark(out int n))
        {
            return PsError.UnmatchedMark;
        }

        Pop(n + 1);
        return PsError.None;
    }

    // ----- arithmetic -----

    private PsError Arithmetic(Func<int, int, long> integer, Func<double, double, double> real)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject a = ref Peek(1);
        ref PsObject b = ref Peek();
        if (!a.IsNumber || !b.IsNumber)
        {
            return PsError.TypeCheck;
        }

        if (a.Type == PsType.Integer && b.Type == PsType.Integer)
        {
            long result = integer(a.IntegerValue, b.IntegerValue);
            return ReplaceTwo(result is >= int.MinValue and <= int.MaxValue ? PsObject.Integer((int)result) : PsObject.Real(result));
        }

        return RealResult(real(a.NumberValue, b.NumberValue), 2);
    }

    /// <summary>Replaces <paramref name="operandsUsed"/> operands with a real result, or fails with <c>undefinedresult</c> when it is not finite.</summary>
    private PsError RealResult(double value, int operandsUsed)
    {
        if (!float.IsFinite((float)value))
        {
            return PsError.UndefinedResult;
        }

        Pop(operandsUsed - 1);
        Peek() = PsObject.Real(value);
        return PsError.None;
    }

    private PsError Divide()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (!Peek(1).IsNumber || !Peek().IsNumber)
        {
            return PsError.TypeCheck;
        }

        double divisor = Peek().NumberValue;
        return divisor == 0 ? PsError.UndefinedResult : RealResult(Peek(1).NumberValue / divisor, 2);
    }

    private PsError IntegerDivide(bool modulo)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek(1).Type != PsType.Integer || Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        long a = Peek(1).IntegerValue;
        long b = Peek().IntegerValue;
        if (b == 0)
        {
            return PsError.UndefinedResult;
        }

        long result = modulo ? a % b : a / b;
        if (result is < int.MinValue or > int.MaxValue)
        {
            return PsError.UndefinedResult;
        }

        return ReplaceTwo(PsObject.Integer((int)result));
    }

    private PsError UnaryNumber(Func<int, long> integer, Func<double, double> real)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject a = ref Peek();
        if (a.Type == PsType.Integer)
        {
            long result = integer(a.IntegerValue);
            a = result is >= int.MinValue and <= int.MaxValue ? PsObject.Integer((int)result) : PsObject.Real(result);
            return PsError.None;
        }

        return a.Type == PsType.Real ? RealResult(real(a.RealValue), 1) : PsError.TypeCheck;
    }

    private PsError RealFunction(Func<double, double> function, PsError domainError)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (!Peek().IsNumber)
        {
            return PsError.TypeCheck;
        }

        double result = function(Peek().NumberValue);
        return double.IsNaN(result) ? domainError : RealResult(result, 1);
    }

    private static double DegreesToRadians(double degrees)
    {
        // Reduce first, so that multiples of 90 degrees give exact zeros and ones.
        double reduced = Math.IEEERemainder(degrees, 360);
        return reduced switch
        {
            0 => 0,
            90 or -270 => Math.PI / 2,
            180 or -180 => Math.PI,
            270 or -90 => -Math.PI / 2,
            _ => reduced * Math.PI / 180,
        };
    }

    private PsError Atan()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (!Peek(1).IsNumber || !Peek().IsNumber)
        {
            return PsError.TypeCheck;
        }

        double num = Peek(1).NumberValue;
        double den = Peek().NumberValue;
        if (num == 0 && den == 0)
        {
            return PsError.UndefinedResult;
        }

        double degrees = Math.Atan2(num, den) * 180 / Math.PI;
        if (degrees < 0)
        {
            degrees += 360;
        }

        return RealResult(degrees, 2);
    }

    private PsError Exp()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (!Peek(1).IsNumber || !Peek().IsNumber)
        {
            return PsError.TypeCheck;
        }

        double b = Peek(1).NumberValue;
        double e = Peek().NumberValue;
        if (b < 0 && e != Math.Floor(e))
        {
            return PsError.UndefinedResult;
        }

        if (b == 0 && e < 0)
        {
            return PsError.UndefinedResult;
        }

        return RealResult(Math.Pow(b, e), 2);
    }

    /// <summary>A pseudo-random integer from 0 to 2^31 - 2 (the minimal standard generator, so a job always gets the same numbers).</summary>
    private int NextRandom()
    {
        ulong seed = randomSeed == 0 ? 1u : randomSeed;
        seed = seed * 16807 % 2147483647;
        randomSeed = (uint)seed;
        return (int)seed;
    }

    private PsError SetRandomSeed()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        randomSeed = (uint)Peek().IntegerValue;
        Pop(1);
        return PsError.None;
    }

    // ----- relational, boolean and bitwise -----

    private PsError Compare(Func<int, bool> test)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject a = ref Peek(1);
        ref PsObject b = ref Peek();
        // Where the PLRM gives no order, the one other interpreters use: the top operand's access, then the types.
        if (b.Type == PsType.String && b.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        int c;
        if (a.IsNumber && b.IsNumber)
        {
            if (a.Type == PsType.Integer && b.Type == PsType.Integer)
            {
                c = a.IntegerValue.CompareTo(b.IntegerValue);
            }
            else
            {
                double x = a.NumberValue;
                double y = b.NumberValue;
                if (double.IsNaN(x) || double.IsNaN(y))
                {
                    return ReplaceTwo(PsObject.Boolean(false));
                }

                c = x.CompareTo(y);
            }
        }
        else if (a.Type == PsType.String && b.Type == PsType.String)
        {
            if (a.Access >= PsAccess.ExecuteOnly || b.Access >= PsAccess.ExecuteOnly)
            {
                return PsError.InvalidAccess;
            }

            Charge(Math.Min(a.StringSpan.Length, b.StringSpan.Length) / 64);
            c = a.StringSpan.SequenceCompareTo(b.StringSpan);
        }
        else
        {
            return PsError.TypeCheck;
        }

        return ReplaceTwo(PsObject.Boolean(test(c)));
    }

    private PsError Logical(Func<int, int, int> op)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject a = ref Peek(1);
        ref PsObject b = ref Peek();
        if (a.Type == PsType.Boolean && b.Type == PsType.Boolean)
        {
            return ReplaceTwo(PsObject.Boolean(op(a.BooleanValue ? 1 : 0, b.BooleanValue ? 1 : 0) != 0));
        }

        if (a.Type == PsType.Integer && b.Type == PsType.Integer)
        {
            return ReplaceTwo(PsObject.Integer(op(a.IntegerValue, b.IntegerValue)));
        }

        return PsError.TypeCheck;
    }

    private PsError Not()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject a = ref Peek();
        return a.Type switch
        {
            PsType.Boolean => ReplaceOne(PsObject.Boolean(!a.BooleanValue)),
            PsType.Integer => ReplaceOne(PsObject.Integer(~a.IntegerValue)),
            _ => PsError.TypeCheck,
        };
    }

    private PsError BitShift()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek(1).Type != PsType.Integer || Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        // 32-bit integers (PLRM appendix B). A right shift copies the sign bit, as C's >> does on a signed int: the PLRM
        // leaves negative values to the implementation.
        int value = Peek(1).IntegerValue;
        int shift = Peek().IntegerValue;
        int result = shift switch
        {
            >= 32 => 0,
            <= -32 => value < 0 ? -1 : 0,
            >= 0 => (int)((uint)value << shift),
            _ => value >> -shift,
        };
        return ReplaceTwo(PsObject.Integer(result));
    }

    /// <summary><c>eq</c> and <c>ne</c> (PLRM 8.2): strings compare by value, and need read access to be compared.</summary>
    private PsError Equal(bool negate)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsObject a = Peek(1);
        PsObject b = Peek();
        if ((a.Type == PsType.String && a.Access >= PsAccess.ExecuteOnly) || (b.Type == PsType.String && b.Access >= PsAccess.ExecuteOnly))
        {
            return PsError.InvalidAccess;
        }

        if (a.Type == PsType.String && b.Type == PsType.String)
        {
            Charge(Math.Min(a.StringSpan.Length, b.StringSpan.Length) / 64);
        }

        return ReplaceTwo(PsObject.Boolean(a.PsEquals(b) != negate));
    }
}
