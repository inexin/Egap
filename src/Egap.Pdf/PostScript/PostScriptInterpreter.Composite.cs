namespace Egap.Pdf.PostScript;

/// <summary>Array, packed array, string and dictionary operators (PLRM 8.1).</summary>
internal sealed partial class PostScriptInterpreter
{
    private void InstallCompositeOperators()
    {
        Define("array", static ip => ip.ArrayOperator());
        Define("]", static ip => ip.ArrayClose());
        Define("packedarray", static ip => ip.PackedArrayOperator());
        Define("setpacking", static ip => ip.SetPacking());
        Define("currentpacking", static ip => ip.PushChecked(PsObject.Boolean(ip.Packing)));
        Define("length", static ip => ip.LengthOperator());
        Define("get", static ip => ip.Get());
        Define("put", static ip => ip.Put());
        Define("getinterval", static ip => ip.GetInterval());
        Define("putinterval", static ip => ip.PutInterval());
        Define("aload", static ip => ip.ALoad());
        Define("astore", static ip => ip.AStore());
        Define("string", static ip => ip.StringOperator());
        Define("search", static ip => ip.Search(anchored: false));
        Define("anchorsearch", static ip => ip.Search(anchored: true));

        Define("dict", static ip => ip.DictOperator());
        Define(">>", static ip => ip.DictClose());
        Define("maxlength", static ip => ip.MaxLength());
        Define("begin", static ip => ip.BeginOperator());
        Define("end", static ip => ip.End());
        Define("def", static ip => ip.Def());
        Define("load", static ip => ip.Load());
        Define("store", static ip => ip.StoreOperator());
        Define("undef", static ip => ip.Undef());
        Define("known", static ip => ip.Known());
        Define("where", static ip => ip.WhereOperator());
        Define("currentdict", static ip => ip.PushChecked(ip.dictionaries[ip.dictionaryCount - 1]));
        Define("countdictstack", static ip => ip.PushChecked(PsObject.Integer(ip.dictionaryCount)));
        Define("dictstack", static ip => ip.DictStack());
        Define("cleardictstack", static ip =>
        {
            ip.ClearDictionaryStack();
            return PsError.None;
        });
    }

    /// <summary>Whether procedures the scanner makes are packed arrays (<c>setpacking</c>).</summary>
    public bool Packing { get; private set; }

    private PsError SetPacking()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Boolean)
        {
            return PsError.TypeCheck;
        }

        Packing = Peek().BooleanValue;
        Pop(1);
        return PsError.None;
    }

    private static PsError CheckLength(in PsObject n, out int length, int max)
    {
        length = 0;
        if (n.Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        length = n.IntegerValue;
        if (length < 0)
        {
            return PsError.RangeCheck;
        }

        return length > max ? PsError.LimitCheck : PsError.None;
    }

    private PsError ArrayOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckLength(Peek(), out int n, limits.MaxArrayLength);
        if (error != PsError.None)
        {
            return error;
        }

        Charge(n / 16);
        Peek() = NewArray(n);
        return PsError.None;
    }

    private PsError StringOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckLength(Peek(), out int n, limits.MaxStringLength);
        if (error != PsError.None)
        {
            return error;
        }

        Charge(n / 64);
        Peek() = NewString(n);
        return PsError.None;
    }

    private PsError ArrayClose()
    {
        if (!CountToMark(out int n))
        {
            return PsError.UnmatchedMark;
        }

        if (n > limits.MaxArrayLength)
        {
            return PsError.LimitCheck;
        }

        ReadOnlySpan<PsObject> items = operands.AsSpan(operandCount - n, n);
        if (GlobalAllocation)
        {
            foreach (PsObject item in items)
            {
                if (IsLocal(item))
                {
                    return PsError.InvalidAccess;
                }
            }
        }

        Charge(n / 8);
        PsObject array = MakeArray(items);
        Pop(n);
        Peek() = array;
        return PsError.None;
    }

    private PsError PackedArrayOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type == PsType.Integer && Peek().IntegerValue > operandCount - 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckLength(Peek(), out int n, limits.MaxArrayLength);
        if (error != PsError.None)
        {
            return error;
        }

        ReadOnlySpan<PsObject> items = operands.AsSpan(operandCount - 1 - n, n);
        if (GlobalAllocation)
        {
            foreach (PsObject item in items)
            {
                if (IsLocal(item))
                {
                    return PsError.InvalidAccess;
                }
            }
        }

        Charge(n / 8);
        Allocate((n * 24L) + 32);
        PsArray storage = new(items.ToArray(), GlobalAllocation, SaveLevel);
        Pop(n);
        Peek() = PsObject.PackedArray(storage, 0, n);
        return PsError.None;
    }

    private PsError LengthOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject a = ref Peek();
        switch (a.Type)
        {
            case PsType.Array or PsType.PackedArray or PsType.String:
                return a.Access >= PsAccess.ExecuteOnly ? PsError.InvalidAccess : ReplaceOne(PsObject.Integer(a.Length));
            case PsType.Dictionary:
                return a.Access >= PsAccess.ExecuteOnly ? PsError.InvalidAccess : ReplaceOne(PsObject.Integer(a.AsDictionary.Count));
            case PsType.Name:
                return ReplaceOne(PsObject.Integer(a.AsName.Bytes.Length));
            default:
                return PsError.TypeCheck;
        }
    }

    private PsError Get()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject container = ref Peek(1);
        ref PsObject key = ref Peek();
        switch (container.Type)
        {
            case PsType.Array or PsType.PackedArray or PsType.String:
                {
                    // Where the PLRM gives no order: a string's access before the index type, an array's after.
                    if (container.Type == PsType.String && container.Access >= PsAccess.ExecuteOnly)
                    {
                        return PsError.InvalidAccess;
                    }

                    if (key.Type != PsType.Integer)
                    {
                        return PsError.TypeCheck;
                    }

                    if (container.Access >= PsAccess.ExecuteOnly)
                    {
                        return PsError.InvalidAccess;
                    }

                    int i = key.IntegerValue;
                    if ((uint)i >= (uint)container.Length)
                    {
                        return PsError.RangeCheck;
                    }

                    PsObject value = container.Type == PsType.String
                        ? PsObject.Integer(container.StringSpan[i])
                        : container.ArraySpan[i];
                    return ReplaceTwo(value);
                }

            case PsType.Dictionary:
                {
                    if (container.Access >= PsAccess.ExecuteOnly)
                    {
                        return PsError.InvalidAccess;
                    }

                    return TryGetDictionaryValue(container.AsDictionary, key, out PsObject value) ? ReplaceTwo(value) : PsError.Undefined;
                }

            default:
                return PsError.TypeCheck;
        }
    }

    private PsError Put()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject container = ref Peek(2);
        ref PsObject key = ref Peek(1);
        ref PsObject value = ref Peek();
        PsError error;
        switch (container.Type)
        {
            case PsType.Array:
                {
                    if (container.Access != PsAccess.Unlimited)
                    {
                        return PsError.InvalidAccess;
                    }

                    if (key.Type != PsType.Integer)
                    {
                        return PsError.TypeCheck;
                    }

                    int i = key.IntegerValue;
                    if ((uint)i >= (uint)container.Length)
                    {
                        return PsError.RangeCheck;
                    }

                    PsArray storage = container.AsArray;
                    if (storage.Global && IsLocal(value))
                    {
                        return PsError.InvalidAccess;
                    }

                    BeforeWrite(storage);
                    storage.Items[container.Start + i] = value;
                    error = PsError.None;
                    break;
                }

            case PsType.String:
                {
                    if (container.Access != PsAccess.Unlimited)
                    {
                        return PsError.InvalidAccess;
                    }

                    if (key.Type != PsType.Integer)
                    {
                        return PsError.TypeCheck;
                    }

                    int i = key.IntegerValue;
                    if ((uint)i >= (uint)container.Length)
                    {
                        return PsError.RangeCheck;
                    }

                    if (value.Type != PsType.Integer)
                    {
                        return PsError.TypeCheck;
                    }

                    if ((uint)value.IntegerValue > 255)
                    {
                        return PsError.RangeCheck;
                    }

                    container.StringSpan[i] = (byte)value.IntegerValue;
                    error = PsError.None;
                    break;
                }

            case PsType.Dictionary:
                if (container.Access != PsAccess.Unlimited)
                {
                    return PsError.InvalidAccess;
                }

                error = Store(container.AsDictionary, key, value);
                break;
            case PsType.PackedArray:
                return PsError.InvalidAccess;
            default:
                return PsError.TypeCheck;
        }

        if (error == PsError.None)
        {
            Pop(3);
        }

        return error;
    }

    private PsError GetInterval()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject container = ref Peek(2);
        ref PsObject index = ref Peek(1);
        ref PsObject count = ref Peek();
        if (container.Type is not (PsType.Array or PsType.PackedArray or PsType.String))
        {
            return PsError.TypeCheck;
        }

        // The order of checks, where the PLRM gives none, is the one other interpreters use: index, access, count.
        if (index.Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        if (container.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        int i = index.IntegerValue;
        if (i < 0 || i > container.Length)
        {
            return PsError.RangeCheck;
        }

        if (count.Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int n = count.IntegerValue;
        if (n < 0 || (long)i + n > container.Length)
        {
            return PsError.RangeCheck;
        }

        PsObject interval = container.Interval(i, n);
        Pop(2);
        Peek() = interval;
        return PsError.None;
    }

    private PsError PutInterval()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject target = ref Peek(2);
        ref PsObject index = ref Peek(1);
        ref PsObject source = ref Peek();
        // Checked in the order other interpreters use, where the PLRM gives none: the target and its access, the index,
        // then the source.
        if (target.Type is not (PsType.Array or PsType.PackedArray or PsType.String))
        {
            return PsError.TypeCheck;
        }

        if (target.Access != PsAccess.Unlimited || target.Type == PsType.PackedArray)
        {
            return PsError.InvalidAccess;
        }

        if (index.Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        int i = index.IntegerValue;
        if (i < 0 || i > target.Length)
        {
            return PsError.RangeCheck;
        }

        bool fits = target.Type == PsType.String ? source.Type == PsType.String : source.Type is PsType.Array or PsType.PackedArray;
        if (!fits)
        {
            return PsError.TypeCheck;
        }

        if (source.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        if ((long)i + source.Length > target.Length)
        {
            return PsError.RangeCheck;
        }

        if (target.Type == PsType.Array)
        {
            PsArray storage = target.AsArray;
            if (storage.Global)
            {
                foreach (PsObject item in source.ArraySpan)
                {
                    if (IsLocal(item))
                    {
                        return PsError.InvalidAccess;
                    }
                }
            }

            Charge(source.Length / 8);
            BeforeWrite(storage);
            source.ArraySpan.CopyTo(storage.Items.AsSpan(target.Start + i, source.Length));
        }
        else
        {
            Charge(source.Length / 64);
            source.StringSpan.CopyTo(target.StringSpan[i..]);
        }

        Pop(3);
        return PsError.None;
    }

    private PsError ALoad()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject array = Peek();
        if (array.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (array.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        if (!HasRoom(array.Length))
        {
            return PsError.StackOverflow;
        }

        Charge(array.Length / 8);
        Pop(1);
        foreach (PsObject item in array.ArraySpan)
        {
            Push(item);
        }

        Push(array);
        return PsError.None;
    }

    private PsError AStore()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject array = Peek();
        if (array.Type != PsType.Array)
        {
            return array.Type == PsType.PackedArray ? PsError.InvalidAccess : PsError.TypeCheck;
        }

        if (array.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        int n = array.Length;
        if (operandCount - 1 < n)
        {
            return PsError.StackUnderflow;
        }

        ReadOnlySpan<PsObject> items = operands.AsSpan(operandCount - 1 - n, n);
        PsArray storage = array.AsArray;
        if (storage.Global)
        {
            foreach (PsObject item in items)
            {
                if (IsLocal(item))
                {
                    return PsError.InvalidAccess;
                }
            }
        }

        Charge(n / 8);
        BeforeWrite(storage);
        items.CopyTo(storage.Items.AsSpan(array.Start, n));
        Pop(n + 1);
        Push(array);
        return PsError.None;
    }

    /// <summary>The composite forms of <c>copy</c>: array, packed array, string or dictionary into another.</summary>
    private PsError CopyComposite()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject source = ref Peek(1);
        ref PsObject target = ref Peek();
        switch (target.Type)
        {
            case PsType.Array when source.Type is PsType.Array or PsType.PackedArray:
                {
                    if (target.Access != PsAccess.Unlimited || source.Access >= PsAccess.ExecuteOnly)
                    {
                        return PsError.InvalidAccess;
                    }

                    if (source.Length > target.Length)
                    {
                        return PsError.RangeCheck;
                    }

                    PsArray storage = target.AsArray;
                    if (storage.Global)
                    {
                        foreach (PsObject item in source.ArraySpan)
                        {
                            if (IsLocal(item))
                            {
                                return PsError.InvalidAccess;
                            }
                        }
                    }

                    Charge(source.Length / 8);
                    BeforeWrite(storage);
                    source.ArraySpan.CopyTo(storage.Items.AsSpan(target.Start, source.Length));
                    PsObject result = target.Interval(0, source.Length);
                    return ReplaceTwo(result);
                }

            case PsType.String when source.Type == PsType.String:
                {
                    if (target.Access != PsAccess.Unlimited || source.Access >= PsAccess.ExecuteOnly)
                    {
                        return PsError.InvalidAccess;
                    }

                    if (source.Length > target.Length)
                    {
                        return PsError.RangeCheck;
                    }

                    Charge(source.Length / 64);
                    source.StringSpan.CopyTo(target.StringSpan);
                    PsObject result = target.Interval(0, source.Length);
                    return ReplaceTwo(result);
                }

            case PsType.Dictionary when source.Type == PsType.Dictionary:
                {
                    PsDictionary from = source.AsDictionary;
                    PsDictionary to = target.AsDictionary;
                    if (to.Access != PsAccess.Unlimited || from.Access >= PsAccess.ExecuteOnly)
                    {
                        return PsError.InvalidAccess;
                    }

                    Charge(from.Count / 4);
                    foreach ((PsObject key, PsObject value) in from.Entries.ToArray())
                    {
                        PsError error = Store(to, key, value);
                        if (error != PsError.None)
                        {
                            return error;
                        }
                    }

                    PsObject result = target;
                    return ReplaceTwo(result);
                }

            case PsType.Array or PsType.String or PsType.Dictionary:
                return PsError.TypeCheck;
            case PsType.PackedArray:
                // copy takes a packed array as its source only (PLRM 8.2).
                return PsError.TypeCheck;
            default:
                return PsError.TypeCheck;
        }
    }

    private PsError Search(bool anchored)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        ref PsObject text = ref Peek(1);
        ref PsObject seek = ref Peek();
        if (text.Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (text.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        if (seek.Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (seek.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        ReadOnlySpan<byte> haystack = text.StringSpan;
        ReadOnlySpan<byte> needle = seek.StringSpan;
        Charge(anchored ? needle.Length / 64 : (haystack.Length + (long)needle.Length) / 16);
        int at = anchored ? (haystack.StartsWith(needle) ? 0 : -1) : PsSearch.IndexOf(haystack, needle);
        if (at < 0)
        {
            Pop(1);
            Push(PsObject.Boolean(false));
            return PsError.None;
        }

        if (!HasRoom(anchored ? 1 : 2))
        {
            return PsError.StackOverflow;
        }

        PsObject whole = text;
        int end = at + needle.Length;
        PsObject post = whole.Interval(end, whole.Length - end);
        PsObject match = whole.Interval(at, needle.Length);
        Pop(2);
        Push(post);
        Push(match);
        if (!anchored)
        {
            Push(whole.Interval(0, at));
        }

        Push(PsObject.Boolean(true));
        return PsError.None;
    }

    // ----- dictionaries -----

    private PsError DictOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckLength(Peek(), out int n, limits.MaxArrayLength);
        if (error != PsError.None)
        {
            return error;
        }

        Peek() = NewDictionary(n);
        return PsError.None;
    }

    private PsError DictClose()
    {
        if (!CountToMark(out int n))
        {
            return PsError.UnmatchedMark;
        }

        if (n % 2 != 0)
        {
            return PsError.RangeCheck;
        }

        ReadOnlySpan<PsObject> items = operands.AsSpan(operandCount - n, n);
        for (int i = 0; i < n; i += 2)
        {
            if (items[i].Type == PsType.Null)
            {
                return PsError.TypeCheck;
            }

            if (GlobalAllocation && (IsLocal(items[i]) || IsLocal(items[i + 1])))
            {
                return PsError.InvalidAccess;
            }
        }

        Charge(n / 4);
        PsObject dictionary = NewDictionary(n / 2);
        PsDictionary storage = dictionary.AsDictionary;
        // >> is "counttomark 2 idiv dup dict begin {def} repeat pop currentdict end" (PLRM 8.2): pairs go in from the top
        // down, so where a key repeats, the first one in the program wins.
        for (int i = n - 2; i >= 0; i -= 2)
        {
            PsError error = Store(storage, items[i], items[i + 1]);
            if (error != PsError.None)
            {
                return error;
            }
        }

        Pop(n);
        Peek() = dictionary;
        return PsError.None;
    }

    private PsError MaxLength()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary d = Peek().AsDictionary;
        if (d.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        return ReplaceOne(PsObject.Integer(Math.Max(d.Capacity, d.Count)));
    }

    private PsError BeginOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        if (Peek().Access >= PsAccess.None)
        {
            return PsError.InvalidAccess;
        }

        PsError error = Begin(Peek());
        if (error == PsError.None)
        {
            Pop(1);
        }

        return error;
    }

    private PsError Def()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError keyError = CheckKey(Peek(1));
        if (keyError != PsError.None)
        {
            return keyError;
        }

        PsDictionary current = CurrentDictionary;
        if (current.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        PsError error = Store(current, Peek(1), Peek());
        if (error == PsError.None)
        {
            Pop(2);
        }

        return error;
    }

    private PsError Load()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type == PsType.Null)
        {
            return PsError.TypeCheck;
        }

        if (!TryLookup(Peek(), out PsObject value))
        {
            return PsError.Undefined;
        }

        return ReplaceOne(value);
    }

    private PsError StoreOperator()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError keyError = CheckKey(Peek(1));
        if (keyError != PsError.None)
        {
            return keyError;
        }

        int where = Where(Peek(1));
        PsDictionary target = where >= 0 ? dictionaries[where].AsDictionary : CurrentDictionary;
        if (target.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        PsError error = Store(target, Peek(1), Peek());
        if (error == PsError.None)
        {
            Pop(2);
        }

        return error;
    }

    private PsError Undef()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek(1).Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary d = Peek(1).AsDictionary;
        if (d.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        PsError keyError = CheckKey(Peek());
        if (keyError != PsError.None)
        {
            return keyError;
        }

        Undefine(d, Peek());
        Pop(2);
        return PsError.None;
    }

    private PsError Known()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError keyError = CheckKey(Peek());
        if (keyError != PsError.None)
        {
            return keyError;
        }

        if (Peek(1).Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary d = Peek(1).AsDictionary;
        if (d.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        return ReplaceTwo(PsObject.Boolean(d.Entries.ContainsKey(Key(Peek()))));
    }

    private PsError WhereOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError keyError = CheckKey(Peek());
        if (keyError != PsError.None)
        {
            return keyError;
        }

        int where = Where(Peek());
        if (where < 0 || (where == 0 && IsFreeHandSetColor(Peek())))
        {
            return ReplaceOne(PsObject.Boolean(false));
        }

        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        Peek() = dictionaries[where];
        Push(PsObject.Boolean(true));
        return PsError.None;
    }

    /// <summary>
    /// Whether a FreeHand prolog asks for <c>setcolor</c>. FreeHand's procedure sets from before Level 2 define a
    /// <c>setcolor</c> of their own, with other operands, only if there is none, so the files fail where they find ours.
    /// </summary>
    private bool IsFreeHandSetColor(in PsObject key)
    {
        if (key.Type != PsType.Name || key.AsName.ToString() != "setcolor")
        {
            return false;
        }

        PsObject name = NameObject("FreeHandDict");
        int where = Where(name);
        return where >= 0 && dictionaries[where].AsDictionary.Entries[name] is { Type: PsType.Dictionary } own
            && ReferenceEquals(own.AsDictionary, dictionaries[dictionaryCount - 1].AsDictionary);
    }

    private PsError DictStack()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        return FillArray(dictionaries.AsSpan(0, dictionaryCount));
    }

    /// <summary>Copies <paramref name="items"/> into the array on top of the stack and replaces it with the filled part, as <c>dictstack</c> and <c>execstack</c> do.</summary>
    private PsError FillArray(ReadOnlySpan<PsObject> items)
    {
        PsObject array = Peek();
        if (array.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (items.Length > array.Length)
        {
            return PsError.RangeCheck;
        }

        if (array.Access != PsAccess.Unlimited || array.Type == PsType.PackedArray)
        {
            return PsError.InvalidAccess;
        }

        PsArray storage = array.AsArray;
        if (storage.Global)
        {
            foreach (PsObject item in items)
            {
                if (IsLocal(item))
                {
                    return PsError.InvalidAccess;
                }
            }
        }

        Charge(items.Length / 8);
        BeforeWrite(storage);
        items.CopyTo(storage.Items.AsSpan(array.Start, items.Length));
        return ReplaceOne(array.Interval(0, items.Length));
    }
}
