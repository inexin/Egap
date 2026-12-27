using System.Globalization;
using System.Text;

namespace Egap.Pdf.PostScript;

/// <summary>Control, type, attribute and conversion operators (PLRM 8.1).</summary>
internal sealed partial class PostScriptInterpreter
{
    private void InstallControlOperators()
    {
        Define("exec", static ip => ip.Exec());
        Define("if", static ip => ip.If());
        Define("ifelse", static ip => ip.IfElse());
        Define("for", static ip => ip.For());
        Define("repeat", static ip => ip.Repeat());
        Define("loop", static ip => ip.LoopOperator());
        Define("exit", static ip => ip.Exit());
        Define("stop", static ip =>
        {
            ip.Stop();
            return PsError.None;
        });
        Define("stopped", static ip => ip.Stopped());
        Define("forall", static ip => ip.ForAll());
        Define("countexecstack", static ip => ip.PushChecked(PsObject.Integer(ip.frameCount)));
        Define("execstack", static ip => ip.ExecStack());
        Define("quit", static ip =>
        {
            ip.quit = true;
            return PsError.None;
        });

        Define("type", static ip => ip.TypeOperator());
        Define("cvlit", static ip => ip.operandCount < 1 ? PsError.StackUnderflow : ip.ReplaceOne(ip.Peek().WithExecutable(false)));
        Define("cvx", static ip => ip.operandCount < 1 ? PsError.StackUnderflow : ip.ReplaceOne(ip.Peek().WithExecutable(true)));
        Define("xcheck", static ip => ip.operandCount < 1 ? PsError.StackUnderflow : ip.ReplaceOne(PsObject.Boolean(ip.Peek().IsExecutable)));
        Define("executeonly", static ip => ip.ReduceAccess(PsAccess.ExecuteOnly));
        Define("noaccess", static ip => ip.ReduceAccess(PsAccess.None));
        Define("readonly", static ip => ip.ReduceAccess(PsAccess.ReadOnly));
        Define("rcheck", static ip => ip.CheckAccess(PsAccess.ReadOnly));
        Define("wcheck", static ip => ip.CheckAccess(PsAccess.Unlimited));
        Define("cvi", static ip => ip.Cvi());
        Define("cvr", static ip => ip.Cvr());
        Define("cvn", static ip => ip.Cvn());
        Define("cvs", static ip => ip.Cvs());
        Define("cvrs", static ip => ip.Cvrs());
        Define("bind", static ip => ip.Bind());
    }

    private static bool IsProcedure(in PsObject o)
    {
        return o.Type is PsType.Array or PsType.PackedArray && o.IsExecutable;
    }

    private PsError Exec()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject o = Peek();
        if (!o.IsExecutable)
        {
            // A literal object executed is pushed back: nothing changes.
            return PsError.None;
        }

        if (o.Access >= PsAccess.None && o.Type != PsType.Name && o.Type != PsType.Operator)
        {
            return PsError.InvalidAccess;
        }

        PsError error = PushFrame(new ExecFrame { Kind = FrameKind.Single, Target = o });
        if (error == PsError.None)
        {
            Pop(1);
        }

        return error;
    }

    private PsError If()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek(1).Type != PsType.Boolean || !IsProcedure(Peek()))
        {
            return PsError.TypeCheck;
        }

        PsObject proc = Peek();
        bool condition = Peek(1).BooleanValue;
        Pop(2);
        return condition ? ExecuteValue(proc, proc) : PsError.None;
    }

    private PsError IfElse()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        if (Peek(2).Type != PsType.Boolean || !IsProcedure(Peek(1)) || !IsProcedure(Peek()))
        {
            return PsError.TypeCheck;
        }

        PsObject proc = Peek(2).BooleanValue ? Peek(1) : Peek();
        Pop(3);
        return ExecuteValue(proc, proc);
    }

    private PsError For()
    {
        if (operandCount < 4)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject init = ref Peek(3);
        ref PsObject increment = ref Peek(2);
        ref PsObject limit = ref Peek(1);
        if (!init.IsNumber || !increment.IsNumber || !limit.IsNumber || !IsProcedure(Peek()))
        {
            return PsError.TypeCheck;
        }

        bool integer = init.Type == PsType.Integer && increment.Type == PsType.Integer;
        ExecFrame frame = new()
        {
            Kind = FrameKind.For,
            Proc = Peek(),
            Current = init.NumberValue,
            Increment = increment.NumberValue,
            Limit = integer ? Math.Clamp(limit.NumberValue, int.MinValue, int.MaxValue) : limit.NumberValue,
            Index = integer ? 1 : 0,
        };
        PsError error = PushFrame(frame);
        if (error == PsError.None)
        {
            Pop(4);
        }

        return error;
    }

    private PsError Repeat()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek(1).Type != PsType.Integer || !IsProcedure(Peek()))
        {
            return PsError.TypeCheck;
        }

        if (Peek(1).IntegerValue < 0)
        {
            return PsError.RangeCheck;
        }

        PsError error = PushFrame(new ExecFrame { Kind = FrameKind.Repeat, Count = Peek(1).IntegerValue, Proc = Peek() });
        if (error == PsError.None)
        {
            Pop(2);
        }

        return error;
    }

    private PsError LoopOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (!IsProcedure(Peek()))
        {
            return PsError.TypeCheck;
        }

        PsError error = PushFrame(new ExecFrame { Kind = FrameKind.Loop, Proc = Peek() });
        if (error == PsError.None)
        {
            Pop(1);
        }

        return error;
    }

    /// <summary>Leaves the innermost loop; <c>invalidexit</c> when a <c>stopped</c>, a nested run or the program file comes first.</summary>
    private PsError Exit()
    {
        for (int i = frameCount - 1; i >= 0; i--)
        {
            switch (frames[i].Kind)
            {
                case FrameKind.For or FrameKind.Repeat or FrameKind.Loop or FrameKind.ForallArray or FrameKind.ForallString or FrameKind.ForallDictionary:
                    frameCount = i;
                    return PsError.None;
                case FrameKind.Stopped or FrameKind.Barrier:
                    return PsError.InvalidExit;
                case FrameKind.File when frames[i].Target.AsFile.IsProgram:
                    return PsError.InvalidExit;
            }
        }

        return PsError.InvalidExit;
    }

    private PsError Stopped()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject o = Peek();
        if (frameCount + 2 > limits.MaxExecutionStack)
        {
            return PsError.ExecStackOverflow;
        }

        PushFrame(new ExecFrame { Kind = FrameKind.Stopped });
        Pop(1);
        if (o.IsExecutable)
        {
            PushFrame(new ExecFrame { Kind = FrameKind.Single, Target = o });
        }
        else
        {
            Push(o);
        }

        return PsError.None;
    }

    private PsError ForAll()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsObject target = Peek(1);
        PsObject proc = Peek();
        if (!IsProcedure(proc))
        {
            return PsError.TypeCheck;
        }

        ExecFrame frame;
        switch (target.Type)
        {
            case PsType.Array or PsType.PackedArray:
                if (target.Access >= PsAccess.ExecuteOnly)
                {
                    return PsError.InvalidAccess;
                }

                frame = new ExecFrame { Kind = FrameKind.ForallArray, Target = target, Proc = proc };
                break;
            case PsType.String:
                if (target.Access >= PsAccess.ExecuteOnly)
                {
                    return PsError.InvalidAccess;
                }

                frame = new ExecFrame { Kind = FrameKind.ForallString, Target = target, Proc = proc };
                break;
            case PsType.Dictionary:
                {
                    PsDictionary d = target.AsDictionary;
                    if (d.Access >= PsAccess.ExecuteOnly)
                    {
                        return PsError.InvalidAccess;
                    }

                    // The entries as they are now: changes the procedure makes don't disturb the walk.
                    Charge(d.Count / 4);
                    Allocate(d.Count * 48L);
                    PsObject[] items = new PsObject[d.Count * 2];
                    int k = 0;
                    foreach ((PsObject key, PsObject value) in d.Entries)
                    {
                        items[k++] = key;
                        items[k++] = value;
                    }

                    frame = new ExecFrame { Kind = FrameKind.ForallDictionary, Items = items, Proc = proc, Target = target };
                    break;
                }

            default:
                return PsError.TypeCheck;
        }

        PsError error = PushFrame(frame);
        if (error == PsError.None)
        {
            Pop(2);
        }

        return error;
    }

    private PsError ExecStack()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        PsObject frameArray = ExecutionStackArray();
        return FillArray(frameArray.ArraySpan);
    }

    // ----- types and attributes -----

    private static readonly string[] TypeNames =
    [
        "nulltype", "booleantype", "integertype", "realtype", "nametype", "stringtype", "arraytype", "packedarraytype",
        "dicttype", "operatortype", "marktype", "filetype", "savetype", "fonttype", "gstatetype",
    ];

    private PsError TypeOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        return ReplaceOne(NameObject(TypeNames[(int)Peek().Type], executable: true));
    }

    private PsError ReduceAccess(PsAccess access)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject o = ref Peek();
        switch (o.Type)
        {
            case PsType.Dictionary:
                if (access == PsAccess.ExecuteOnly)
                {
                    return PsError.TypeCheck;
                }

                PsDictionary d = o.AsDictionary;
                if (d.Access < access)
                {
                    // noaccess of a read-only dictionary is an invalidaccess (PLRM 8.2, noaccess).
                    if (d.Access != PsAccess.Unlimited)
                    {
                        return PsError.InvalidAccess;
                    }

                    // A dictionary's access is part of it in VM, so restore brings it back.
                    BeforeWrite(d);
                    d.Access = access;
                }

                return PsError.None;
            case PsType.Array or PsType.PackedArray or PsType.String or PsType.File:
                // Access is only ever reduced (PLRM 3.3.2): readonly of an executeonly object is an error, as is executeonly
                // of a noaccess one.
                if (o.Access > access && access != PsAccess.None)
                {
                    return PsError.InvalidAccess;
                }

                o = o.WithAccess(access);
                return PsError.None;
            default:
                return PsError.TypeCheck;
        }
    }

    private PsError CheckAccess(PsAccess needed)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject o = ref Peek();
        if (o.Type is not (PsType.Array or PsType.PackedArray or PsType.String or PsType.File or PsType.Dictionary))
        {
            return PsError.TypeCheck;
        }

        bool allowed = needed == PsAccess.Unlimited
            ? o.Access == PsAccess.Unlimited && o.Type != PsType.PackedArray
            : o.Access <= PsAccess.ReadOnly;
        return ReplaceOne(PsObject.Boolean(allowed));
    }

    // ----- conversions -----

    /// <summary>A string's contents read as one number token, for <c>cvi</c> and <c>cvr</c>.</summary>
    private static PsError NumberFromString(in PsObject s, out PsObject number)
    {
        number = default;
        if (s.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        PostScriptScanner scanner = new(s.AsString.Bytes.AsMemory(s.Start, s.Length));
        PostScriptTokenKind kind = scanner.Next();
        // As token does (cvi, cvr in PLRM 8.2): the first token is the number and the rest is not looked at; no token at
        // all is a syntaxerror.
        if (kind is PostScriptTokenKind.Error or PostScriptTokenKind.EndOfData)
        {
            return kind == PostScriptTokenKind.Error && scanner.ErrorName == "limitcheck" ? PsError.LimitCheck : PsError.SyntaxError;
        }

        if (kind is not (PostScriptTokenKind.Integer or PostScriptTokenKind.Real))
        {
            return PsError.TypeCheck;
        }

        number = kind == PostScriptTokenKind.Integer ? PsObject.Integer(scanner.Integer) : PsObject.Real(scanner.Real);
        return PsError.None;
    }

    private PsError Cvi()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject o = Peek();
        if (o.Type == PsType.String)
        {
            Charge(o.Length / 16);
            PsError error = NumberFromString(Peek(), out o);
            if (error != PsError.None)
            {
                return error;
            }
        }

        switch (o.Type)
        {
            case PsType.Integer:
                return ReplaceOne(o);
            case PsType.Real:
                double truncated = Math.Truncate(o.RealValue);
                if (double.IsNaN(truncated) || truncated is < int.MinValue or > int.MaxValue)
                {
                    return PsError.RangeCheck;
                }

                return ReplaceOne(PsObject.Integer((int)truncated));
            default:
                return PsError.TypeCheck;
        }
    }

    private PsError Cvr()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject o = Peek();
        if (o.Type == PsType.String)
        {
            Charge(o.Length / 16);
            PsError error = NumberFromString(Peek(), out o);
            if (error != PsError.None)
            {
                return error;
            }
        }

        return o.IsNumber ? ReplaceOne(PsObject.Real(o.NumberValue)) : PsError.TypeCheck;
    }

    private PsError Cvn()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject o = Peek();
        if (o.Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (o.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        return ReplaceOne(NameObject(o.StringSpan, o.IsExecutable));
    }

    /// <summary>The text <c>cvs</c> and <c>=</c> give an object: its value for numbers, booleans, strings, names and operators, else <c>--nostringval--</c>.</summary>
    public static byte[] TextOf(in PsObject o)
    {
        return o.Type switch
        {
            PsType.Integer => Encoding.ASCII.GetBytes(o.IntegerValue.ToString(CultureInfo.InvariantCulture)),
            PsType.Real => Encoding.ASCII.GetBytes(PsFormat.Real(o.RealValue)),
            PsType.Boolean => Encoding.ASCII.GetBytes(o.BooleanValue ? "true" : "false"),
            PsType.String => o.StringSpan.ToArray(),
            PsType.Name => o.AsName.Bytes,
            PsType.Operator => o.AsOperator.Name.Bytes,
            _ => "--nostringval--"u8.ToArray(),
        };
    }

    private PsError Cvs()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsObject target = Peek();
        if (target.Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (target.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        PsObject o = Peek(1);
        if (o.Type == PsType.String && o.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        // A string's length is checked and counted before it is copied.
        if (o.Type == PsType.String && o.Length > target.Length)
        {
            return PsError.RangeCheck;
        }

        Charge(o.Type == PsType.String ? o.Length / 64 : 0);
        byte[] text = TextOf(o);
        if (text.Length > target.Length)
        {
            return PsError.RangeCheck;
        }

        // A name's text can be as long as a string's.
        Charge(o.Type == PsType.String ? 0 : text.Length / 64);
        text.CopyTo(target.StringSpan);
        return ReplaceTwo(target.Interval(0, text.Length));
    }

    private PsError Cvrs()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        PsObject number = Peek(2);
        PsObject radixObject = Peek(1);
        PsObject target = Peek();
        // Where the PLRM gives no order, the one other interpreters use: the radix, the number, then the string.
        if (radixObject.Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int radix = radixObject.IntegerValue;
        if (radix is < 2 or > 36)
        {
            return PsError.RangeCheck;
        }

        if (!number.IsNumber)
        {
            return PsError.TypeCheck;
        }

        if (target.Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (target.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        byte[] text;
        if (radix == 10 && number.Type == PsType.Real)
        {
            text = TextOf(number);
        }
        else
        {
            long value;
            if (number.Type == PsType.Real)
            {
                double truncated = Math.Truncate(number.RealValue);
                if (double.IsNaN(truncated) || truncated is < int.MinValue or > int.MaxValue)
                {
                    return PsError.RangeCheck;
                }

                value = (long)truncated;
            }
            else
            {
                value = number.IntegerValue;
            }

            if (radix == 10)
            {
                text = Encoding.ASCII.GetBytes(value.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                // Other radixes write the 32-bit pattern unsigned.
                uint bits = unchecked((uint)value);
                Span<byte> digits = stackalloc byte[32];
                int n = 0;
                do
                {
                    uint digit = bits % (uint)radix;
                    digits[n++] = (byte)(digit < 10 ? '0' + digit : 'A' + digit - 10);
                    bits /= (uint)radix;
                }
                while (bits != 0);

                text = new byte[n];
                for (int i = 0; i < n; i++)
                {
                    text[i] = digits[n - 1 - i];
                }
            }
        }

        if (text.Length > target.Length)
        {
            return PsError.RangeCheck;
        }

        text.CopyTo(target.StringSpan);
        Pop(2);
        Peek() = target.Interval(0, text.Length);
        return PsError.None;
    }

    /// <summary>
    /// <c>bind</c> (PLRM 8.2): every executable name in the procedure, and in the procedures inside it, whose value is an
    /// operator becomes that operator; procedures inside are made read-only. Walked with an explicit stack.
    /// </summary>
    private PsError Bind()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject top = Peek();
        if (top.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        HashSet<PsArray> seen = [];
        Stack<PsObject> pending = new();
        pending.Push(top);
        while (pending.Count > 0)
        {
            PsObject proc = pending.Pop();
            PsArray storage = proc.AsArray;
            if (!seen.Add(storage))
            {
                continue;
            }

            Charge(proc.Length / 4);
            bool writable = proc.Type == PsType.PackedArray || proc.Access == PsAccess.Unlimited;
            Span<PsObject> items = storage.Items.AsSpan(proc.Start, proc.Length);
            for (int i = 0; i < items.Length; i++)
            {
                PsObject item = items[i];
                if (item.Type == PsType.Name && item.IsExecutable)
                {
                    if (writable && TryLookup(item, out PsObject value) && value.Type == PsType.Operator)
                    {
                        BeforeWrite(storage);
                        items[i] = value;
                    }
                }
                else if (item.IsExecutable && (item.Type == PsType.PackedArray || (item.Type == PsType.Array && item.Access == PsAccess.Unlimited)))
                {
                    pending.Push(item);
                    if (writable && item.Type == PsType.Array)
                    {
                        BeforeWrite(storage);
                        items[i] = item.WithAccess(PsAccess.ReadOnly);
                    }
                }
            }
        }

        return PsError.None;
    }
}
