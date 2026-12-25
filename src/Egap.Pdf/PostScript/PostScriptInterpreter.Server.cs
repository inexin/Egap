using System.Buffers.Binary;
using System.Text;

namespace Egap.Pdf.PostScript;

/// <summary>
/// The operators for printers and the programs that talk to them (PLRM 8.2): jobs (<c>startjob</c>, <c>exitserver</c>), user
/// objects, cache parameters, files on a printer's disk, and objects written in the binary encoding (3.14.6). A converted
/// file has no disk and no caches, so those report none.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The deepest nesting of arrays <c>printobject</c> writes.</summary>
    private const int MaxObjectDepth = 64;

    private int pathCacheLimit;

    private void InstallServerOperators()
    {
        Define("scheck", static ip => ip.operandCount < 1 ? PsError.StackUnderflow : ip.ReplaceOne(PsObject.Boolean(ip.Peek().Composite is not { Global: false })));
        Define("startjob", static ip => ip.StartJob());
        PsObject server = PsObject.Dictionary(new PsDictionary(1, global: true, 0));
        server.AsDictionary.Entries[NameObject("exitserver")] = PsObject.Operator(new PsOperator(Names.Get("exitserver"), static ip => ip.ExitServer()));
        DefineValue("serverdict", server);

        Define("defineuserobject", static ip => ip.DefineUserObject());
        Define("execuserobject", static ip => ip.ExecUserObject());
        Define("undefineuserobject", static ip => ip.UndefineUserObject());

        Define("setcacheparams", static ip => ip.SetCacheParameters(out _));
        Define("currentcacheparams", static ip => ip.PushNumbers(400_000, 100, 12_500));
        Define("setucacheparams", static ip => ip.SetPathCacheParameters());
        Define("ucachestatus", static ip => ip.PushNumbers(0, 0, 0, 0, ip.pathCacheLimit));

        Define("deletefile", static ip => ip.DiskFile(names: 1));
        Define("renamefile", static ip => ip.DiskFile(names: 2));
        Define("filenameforall", static ip => ip.FileNameForAll());
        Define("findcolorrendering", static ip => ip.FindColorRendering());
        Define("printobject", static ip => ip.WriteObject(toFile: false));
        Define("writeobject", static ip => ip.WriteObject(toFile: true));
    }

    // ----- jobs -----

    /// <summary>
    /// <c>startjob</c>: ends the job and starts another, unless a <c>save</c> is open. The passwords are the empty ones a
    /// printer comes with, which any password fits (PLRM C.3.1).
    /// </summary>
    private PsError StartJob()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek(1).Type != PsType.Boolean || Peek().Type is not (PsType.String or PsType.Integer))
        {
            return PsError.TypeCheck;
        }

        if (SaveLevel > 0)
        {
            Pop(1);
            return ReplaceOne(PsObject.Boolean(false));
        }

        PsError error = NewJob();
        return error != PsError.None ? error : PushChecked(PsObject.Boolean(true));
    }

    private PsError ExitServer()
    {
        return operandCount < 1 ? PsError.StackUnderflow
            : Peek().Type is not (PsType.String or PsType.Integer) ? PsError.TypeCheck
            : SaveLevel > 0 ? PsError.InvalidAccess
            : NewJob();
    }

    private PsError NewJob()
    {
        Pop(operandCount);
        while (dictionaryCount > 3)
        {
            dictionaries[--dictionaryCount] = PsObject.Null;
        }

        while (graphicsStack.Count > 0)
        {
            PsError error = GRestore();
            if (error != PsError.None)
            {
                return error;
            }

            // A procedure of the device being left may have saved: a job cannot end with a save open.
            if (graphicsStack.Count > 0 && graphicsStack[^1].SaveLevel != 0)
            {
                return PsError.InvalidAccess;
            }
        }

        InitGraphics();
        return PsError.None;
    }

    // ----- user objects -----

    private PsObject? UserObjects => GetDictionaryValue(UserDict, "UserObjects") is { Type: PsType.Array } array ? array : null;

    private PsError UserObjectIndex(int at, out int index)
    {
        index = 0;
        if (operandCount < at + 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek(at).Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        index = Peek(at).IntegerValue;
        return index < 0 ? PsError.RangeCheck : PsError.None;
    }

    private PsError DefineUserObject()
    {
        PsError error = UserObjectIndex(1, out int index);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject? objects = UserObjects;
        if (objects is not { } array || index >= array.Length)
        {
            // Longer than asked for, so objects defined one after the other don't copy the array each time.
            long length = Math.Max(index + 1L, Math.Min(2L * (objects?.Length ?? 0), 65_535));
            if (length > Array.MaxLength || length * 24 > MemoryLeft)
            {
                return PsError.LimitCheck;
            }

            Allocate((length * 24) + 32, global: false);
            PsObject[] items = new PsObject[length];
            if (objects is { } old)
            {
                old.ArraySpan.CopyTo(items);
            }

            // The array is in local VM whatever the allocation mode, and in userdict as any other definition.
            array = PsObject.Array(new PsArray(items, global: false, SaveLevel), 0, items.Length);
            BeforeWrite(UserDict);
            UserDict.Entries[NameObject("UserObjects")] = array;
        }

        BeforeWrite(array.Composite!);
        array.ArraySpan[index] = Peek();
        Pop(2);
        return PsError.None;
    }

    private PsError ExecUserObject()
    {
        PsError error = UserObjectIndex(0, out int index);
        if (error != PsError.None)
        {
            return error;
        }

        if (UserObjects is not { } objects)
        {
            return PsError.Undefined;
        }

        if (index >= objects.Length)
        {
            return PsError.RangeCheck;
        }

        PsObject number = Peek();
        ReplaceOne(objects.ArraySpan[index]);
        error = Exec();
        if (error != PsError.None)
        {
            ReplaceOne(number);
        }

        return error;
    }

    private PsError UndefineUserObject()
    {
        PsError error = UserObjectIndex(0, out int index);
        if (error != PsError.None)
        {
            return error;
        }

        if (UserObjects is not { } objects)
        {
            return PsError.Undefined;
        }

        if (index >= objects.Length)
        {
            return PsError.RangeCheck;
        }

        BeforeWrite(objects.Composite!);
        objects.ArraySpan[index] = PsObject.Null;
        Pop(1);
        return PsError.None;
    }

    // ----- caches -----

    /// <summary>A mark and numbers above it.</summary>
    private PsError PushNumbers(params ReadOnlySpan<int> values)
    {
        if (!HasRoom(values.Length + 1))
        {
            return PsError.StackOverflow;
        }

        Push(PsObject.Mark);
        foreach (int value in values)
        {
            Push(PsObject.Integer(value));
        }

        return PsError.None;
    }

    /// <summary>Integers above a mark, which are taken with it; there are no caches to set.</summary>
    private PsError SetCacheParameters(out int last)
    {
        last = -1;
        if (!CountToMark(out int n))
        {
            return PsError.UnmatchedMark;
        }

        for (int i = n - 1; i >= 0; i--)
        {
            if (Peek(i).Type != PsType.Integer)
            {
                return PsError.TypeCheck;
            }

            last = Peek(i).IntegerValue;
        }

        Pop(n + 1);
        return PsError.None;
    }

    private PsError SetPathCacheParameters()
    {
        PsError error = SetCacheParameters(out int limit);
        pathCacheLimit = error == PsError.None && limit >= 0 ? limit : pathCacheLimit;
        return error;
    }

    // ----- files on a printer's disk -----

    private PsError DiskFile(int names)
    {
        if (operandCount < names)
        {
            return PsError.StackUnderflow;
        }

        for (int i = 0; i < names; i++)
        {
            if (Peek(i).Type != PsType.String)
            {
                return PsError.TypeCheck;
            }
        }

        return PsError.UndefinedFileName;
    }

    private PsError FileNameForAll()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.String || !IsProcedure(Peek(1)) || Peek(2).Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        // No file matches any template.
        Pop(3);
        return PsError.None;
    }

    /// <summary>
    /// <c>findcolorrendering</c>: the rendering dictionary the program defined for the intent, this device and the halftone,
    /// else the built-in one, which fits no intent exactly.
    /// </summary>
    private PsError FindColorRendering()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type is not (PsType.Name or PsType.String))
        {
            return PsError.TypeCheck;
        }

        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        string intent = Peek().Type == PsType.Name ? Peek().AsName.ToString() : Encoding.Latin1.GetString(Peek().StringSpan);
        PsObject wanted = NameObject($"{intent}.none.{HalftoneName().AsName}");
        bool found = Instances(false, "ColorRendering", false)?.Entries.ContainsKey(wanted) == true
            || Instances(true, "ColorRendering", false)?.Entries.ContainsKey(wanted) == true;
        ReplaceOne(found ? wanted : NameObject("DefaultColorRendering"));
        Push(PsObject.Boolean(found));
        return PsError.None;
    }

    private PsObject colorRenderingProcSet, trappingProcSet, trappingParameters;

    /// <summary>The ColorRendering procset (PLRM 7.1.3): the names <c>findcolorrendering</c> is made of.</summary>
    private PsObject ColorRenderingProcSet()
    {
        if (colorRenderingProcSet.Type != PsType.Dictionary)
        {
            colorRenderingProcSet = MakeProcSet(
            [
                ("GetHalftoneName", static ip => ip.PushChecked(ip.HalftoneName())),
                ("GetPageDeviceName", static ip => ip.PushChecked(ip.NameObject("none"))),
                ("GetSubstituteCRD", static ip => ip.operandCount < 1 ? PsError.StackUnderflow
                    : ip.Peek().Type is PsType.Name or PsType.String ? ip.ReplaceOne(ip.NameObject("DefaultColorRendering")) : PsError.TypeCheck),
            ]);
        }

        return colorRenderingProcSet;
    }

    private PsObject HalftoneName()
    {
        return graphics.Halftone.Type == PsType.Dictionary && GetDictionaryValue(graphics.Halftone.AsDictionary, "HalftoneName") is { } name
            ? name.Type == PsType.String ? NameObject(name.StringSpan) : name.Type == PsType.Name ? name : NameObject("none")
            : NameObject("none");
    }

    /// <summary>The Trapping procset (PLRM 6.3): its parameters are kept, and its zones are for a printer's plates.</summary>
    private PsObject TrappingProcSet()
    {
        if (trappingProcSet.Type != PsType.Dictionary)
        {
            trappingProcSet = MakeProcSet(
            [
                ("settrapparams", static ip => ip.SetTrappingParameters()),
                ("currenttrapparams", static ip => ip.CurrentTrappingParameters()),
                ("settrapzone", static ip => ip.NewPath()),
            ]);

            // In local VM: restore brings back what they were.
            trappingParameters = PsObject.Dictionary(new PsDictionary(16, global: false, 0));
            foreach ((string name, PsObject value) in (ReadOnlySpan<(string, PsObject)>)
            [
                ("BlackColorLimit", PsObject.Real(0.95)), ("BlackDensityLimit", PsObject.Real(1.6)), ("BlackWidth", PsObject.Real(1)),
                ("ColorantZoneDetails", PsObject.Dictionary(new PsDictionary(0, global: false, 0))), ("Enabled", PsObject.Boolean(true)),
                ("HalftoneName", PsObject.Null), ("ImageInternalTrapping", PsObject.Boolean(false)), ("ImagemaskTrapping", PsObject.Boolean(false)),
                ("ImageResolution", PsObject.Integer(300)), ("ImageToObjectTrapping", PsObject.Boolean(true)), ("ImageTrapPlacement", NameObject("Center")),
                ("SlidingTrapLimit", PsObject.Real(0.7)), ("StepLimit", PsObject.Real(0.2)), ("TrapColorScaling", PsObject.Real(0.75)),
                ("TrapSetName", PsObject.Null), ("TrapWidth", PsObject.Real(0.25)),
            ])
            {
                trappingParameters.AsDictionary.Entries[NameObject(name)] = value;
            }
        }

        return trappingProcSet;
    }

    private PsError SetTrappingParameters()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        // An entry it doesn't know is ignored; a known one must keep its type, as a number or a name that can be null.
        Dictionary<PsObject, PsObject> parameters = trappingParameters.AsDictionary.Entries;
        foreach ((PsObject key, PsObject value) in Peek().AsDictionary.Entries)
        {
            if (parameters.TryGetValue(key, out PsObject known) && value.Type != known.Type && !(value.IsNumber && known.IsNumber)
                && known.Type != PsType.Null && value.Type != PsType.Null)
            {
                return PsError.TypeCheck;
            }
        }

        BeforeWrite(trappingParameters.AsDictionary);
        foreach ((PsObject key, PsObject value) in Peek().AsDictionary.Entries)
        {
            if (parameters.ContainsKey(key))
            {
                parameters[key] = value;
            }
        }

        Pop(1);
        return PsError.None;
    }

    private PsError CurrentTrappingParameters()
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        PsObject copy = NewDictionary(trappingParameters.AsDictionary.Count);
        foreach ((PsObject key, PsObject value) in trappingParameters.AsDictionary.Entries)
        {
            copy.AsDictionary.Entries[key] = value;
        }

        Push(copy);
        return PsError.None;
    }

    // ----- objects in the binary encoding -----

    /// <summary><c>printobject</c> and <c>writeobject</c>: a binary object sequence of one object (PLRM 3.14.2, 3.14.6).</summary>
    private PsError WriteObject(bool toFile)
    {
        if (operandCount < (toFile ? 3 : 2))
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        PsError error = toFile ? CheckWriteFile(Peek(2)) : PsError.None;
        if (error != PsError.None)
        {
            return error;
        }

        if (Peek().IntegerValue is < 0 or > 255)
        {
            return PsError.RangeCheck;
        }

        if (objectFormat == 0)
        {
            return PsError.Undefined;
        }

        ObjectSequence sequence = new(this, bigEndian: objectFormat is 1 or 3);
        error = sequence.Write(Peek(1), (byte)Peek().IntegerValue, out byte[]? bytes);
        if (error == PsError.None)
        {
            error = toFile ? WriteToFile(Peek(2).AsFile, bytes) : WriteToFile(StandardOutput.AsFile, bytes);
        }

        if (error == PsError.None)
        {
            Pop(toFile ? 3 : 2);
        }

        return error;
    }

    /// <summary>Lays out a binary object sequence: the header, the objects, each array's after those before it, and the strings.</summary>
    private sealed class ObjectSequence(PostScriptInterpreter interpreter, bool bigEndian)
    {
        private readonly List<(PsObject Array, int Depth)> arrays = [];
        private long objects = 1;
        private long stringBytes;

        public PsError Write(in PsObject top, byte tag, out byte[]? bytes)
        {
            bytes = null;
            PsError error = Measure(top, 0);

            // Arrays are laid out in the order they are met, so the list grows while it is walked.
            for (int i = 0; i < arrays.Count && error == PsError.None; i++)
            {
                (PsObject array, int depth) = arrays[i];
                foreach (PsObject item in array.ArraySpan)
                {
                    error = Measure(item, depth);
                    if (error != PsError.None)
                    {
                        break;
                    }
                }
            }

            if (error != PsError.None)
            {
                return error;
            }

            long size = (objects * 8) + stringBytes;
            bool extended = size + 4 > 65_535;
            int header = extended ? 8 : 4;
            size += header;
            error = interpreter.CheckRoom(size);
            if (error != PsError.None)
            {
                return error;
            }

            bytes = new byte[size];
            bytes[0] = (byte)(127 + interpreter.objectFormat);
            if (extended)
            {
                Put16(bytes.AsSpan(2), 1);
                Put32(bytes.AsSpan(4), (int)size);
            }
            else
            {
                bytes[1] = 1;
                Put16(bytes.AsSpan(2), (int)size);
            }

            Span<byte> body = bytes.AsSpan(header);
            int at = 0, nextArray = 8, nextString = (int)(objects * 8);
            Put(body, ref at, top, tag, ref nextArray, ref nextString);
            foreach ((PsObject array, _) in arrays)
            {
                foreach (PsObject item in array.ArraySpan)
                {
                    Put(body, ref at, item, 0, ref nextArray, ref nextString);
                }
            }

            return PsError.None;
        }

        private PsError Measure(in PsObject o, int depth)
        {
            interpreter.Charge(1);
            switch (o.Type)
            {
                case PsType.Null or PsType.Integer or PsType.Real or PsType.Boolean or PsType.Mark or PsType.Operator:
                    stringBytes += o.Type == PsType.Operator ? o.AsOperator.Name.ToString().Length : 0;
                    break;
                case PsType.Name:
                    stringBytes += o.AsName.ToString().Length;
                    break;
                case PsType.String or PsType.Array when o.Access >= PsAccess.ExecuteOnly:
                    return PsError.InvalidAccess;
                case PsType.String when o.Length > ushort.MaxValue:
                    return PsError.LimitCheck;
                case PsType.String:
                    stringBytes += o.Length;
                    break;
                case PsType.Array:
                    if (depth >= MaxObjectDepth || o.Length > ushort.MaxValue)
                    {
                        return PsError.LimitCheck;
                    }

                    objects += o.Length;
                    arrays.Add((o, depth + 1));
                    break;
                default:
                    return PsError.TypeCheck;
            }

            // Arrays that hold each other many times over grow without getting deep.
            return (objects * 32) + stringBytes > Math.Min(interpreter.MemoryLeft, int.MaxValue) ? PsError.LimitCheck : PsError.None;
        }

        private void Put(Span<byte> body, ref int at, in PsObject o, byte tag, ref int nextArray, ref int nextString)
        {
            Span<byte> to = body.Slice(at, 8);
            at += 8;
            (int type, int length, int value) = o.Type switch
            {
                PsType.Integer => (1, 0, o.IntegerValue),
                PsType.Real => (2, 0, BitConverter.SingleToInt32Bits((float)o.NumberValue)),
                PsType.Boolean => (4, 0, o.BooleanValue ? 1 : 0),
                PsType.Mark => (10, 0, 0),
                PsType.Name => (3, o.AsName.ToString().Length, nextString),
                PsType.Operator => (3, o.AsOperator.Name.ToString().Length, nextString),
                PsType.String => (5, o.Length, nextString),
                PsType.Array => (9, o.Length, nextArray),
                _ => (0, 0, 0),
            };

            // Names, strings and arrays carry the attribute; an operator is written as its executable name.
            to[0] = (byte)(type | (o.IsExecutable && type is (3 or 5 or 9) ? 0x80 : 0));
            to[1] = tag;
            Put16(to[2..], length);
            Put32(to[4..], value);
            switch (o.Type)
            {
                case PsType.Name or PsType.Operator:
                    string name = o.Type == PsType.Name ? o.AsName.ToString() : o.AsOperator.Name.ToString();
                    nextString += Encoding.Latin1.GetBytes(name, body[nextString..]);
                    break;
                case PsType.String:
                    o.StringSpan.CopyTo(body[nextString..]);
                    nextString += o.Length;
                    break;
                case PsType.Array:
                    nextArray += o.Length * 8;
                    break;
            }
        }

        private void Put16(Span<byte> to, int value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt16BigEndian(to, (ushort)value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(to, (ushort)value);
            }
        }

        private void Put32(Span<byte> to, int value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteInt32BigEndian(to, value);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(to, value);
            }
        }
    }
}
