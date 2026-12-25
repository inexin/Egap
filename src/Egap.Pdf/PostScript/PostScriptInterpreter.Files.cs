using System.Globalization;
using System.Text;

namespace Egap.Pdf.PostScript;

/// <summary>
/// File, VM and miscellaneous operators (PLRM 8.1). Files are limited to the program being run and the standard output that
/// <c>print</c> and <c>=</c> write to: there is no disk access.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    private static readonly (PsError Error, string Name)[] ErrorNameList =
    [
        (PsError.ConfigurationError, "configurationerror"), (PsError.DictFull, "dictfull"),
        (PsError.DictStackOverflow, "dictstackoverflow"), (PsError.DictStackUnderflow, "dictstackunderflow"),
        (PsError.ExecStackOverflow, "execstackoverflow"), (PsError.Interrupt, "interrupt"),
        (PsError.InvalidAccess, "invalidaccess"), (PsError.InvalidExit, "invalidexit"),
        (PsError.InvalidFileAccess, "invalidfileaccess"), (PsError.InvalidFont, "invalidfont"),
        (PsError.InvalidRestore, "invalidrestore"), (PsError.IOError, "ioerror"), (PsError.LimitCheck, "limitcheck"),
        (PsError.NoCurrentPoint, "nocurrentpoint"), (PsError.RangeCheck, "rangecheck"),
        (PsError.StackOverflow, "stackoverflow"), (PsError.StackUnderflow, "stackunderflow"),
        (PsError.SyntaxError, "syntaxerror"), (PsError.Timeout, "timeout"), (PsError.TypeCheck, "typecheck"),
        (PsError.Undefined, "undefined"), (PsError.UndefinedFileName, "undefinedfilename"),
        (PsError.UndefinedResource, "undefinedresource"), (PsError.UndefinedResult, "undefinedresult"),
        (PsError.UnmatchedMark, "unmatchedmark"), (PsError.Unregistered, "unregistered"), (PsError.VMError, "VMerror"),
    ];

    private readonly long startTicks = Environment.TickCount64;

    /// <summary>The binary encoding in force (PLRM 8.2, <c>setobjectformat</c>): at first high-order byte first, IEEE reals.</summary>
    private int objectFormat = 1;

    /// <summary>Adds an operator to <c>systemdict</c>.</summary>
    private void Define(string name, Func<PostScriptInterpreter, PsError> run)
    {
        PsName n = Names.Get(name);
        SystemDict.Entries[PsObject.Name(n)] = PsObject.Operator(new PsOperator(n, run));
    }

    private void DefineValue(string name, in PsObject value)
    {
        SystemDict.Entries[NameObject(name)] = value;
    }

    private void InstallOperators()
    {
        InstallStackAndMathOperators();
        InstallCompositeOperators();
        InstallControlOperators();
        InstallFileOperators();
        InstallFilterOperators();
        InstallVmAndMiscOperators();
        InstallGraphicsOperators();
        InstallPathOperators();
        InstallColorOperators();
        InstallPaintingOperators();
        InstallFontOperators();
        InstallResourceOperators();
        InstallImageOperators();
        InstallPatternOperators();
        InstallServerOperators();

        foreach ((PsError error, string name) in ErrorNameList)
        {
            PsName errorName = Names.Get(name);
            errorNames[error] = errorName;
            ErrorDict.Entries[PsObject.Name(errorName)] = PsObject.Operator(new PsOperator(errorName, ip => ip.StandardErrorHandler(errorName)));
        }

        PsName handleError = Names.Get("handleerror");
        PsObject handleErrorOperator = PsObject.Operator(new PsOperator(handleError, static ip => ip.HandleError()));
        ErrorDict.Entries[PsObject.Name(handleError)] = handleErrorOperator;
        DefineValue("handleerror", handleErrorOperator);
        DollarError.Entries[NameObject("newerror")] = PsObject.Boolean(false);
        DollarError.Entries[NameObject("recordstacks")] = PsObject.Boolean(true);
        DollarError.Entries[NameObject("binary")] = PsObject.Boolean(false);
        DollarError.Entries[NameObject("errorname")] = PsObject.Null;
        DollarError.Entries[NameObject("command")] = PsObject.Null;
        DollarError.Entries[NameObject("errorinfo")] = PsObject.Null;

        DefineValue("systemdict", PsObject.Dictionary(SystemDict));
        DefineValue("userdict", PsObject.Dictionary(UserDict));
        DefineValue("globaldict", PsObject.Dictionary(GlobalDict));
        DefineValue("statusdict", PsObject.Dictionary(StatusDict));

        // The Display PostScript names for global VM, which Level 2 prologs still test for (PLRM 3.7.2).
        DefineValue("shareddict", PsObject.Dictionary(GlobalDict));
        DefineValue("errordict", PsObject.Dictionary(ErrorDict));
        DefineValue("$error", PsObject.Dictionary(DollarError));
    }

    private void InstallFileOperators()
    {
        Define("currentfile", static ip => ip.PushChecked(ip.CurrentFile()));
        Define("read", static ip => ip.Read());
        Define("readstring", static ip => ip.ReadString(hex: false));
        Define("readhexstring", static ip => ip.ReadString(hex: true));
        Define("readline", static ip => ip.ReadLine());
        Define("token", static ip => ip.TokenOperator());
        Define("bytesavailable", static ip => ip.BytesAvailable());
        Define("flushfile", static ip => ip.FlushFile());
        Define("closefile", static ip => ip.CloseFile());
        Define("status", static ip => ip.Status());
        Define("file", static ip => ip.FileOperator());
        Define("run", static ip => ip.operandCount < 1 ? PsError.StackUnderflow : ip.Peek().Type == PsType.String ? PsError.InvalidFileAccess : PsError.TypeCheck);
        Define("write", static ip => ip.Write());
        Define("writestring", static ip => ip.WriteString(hex: false));
        Define("writehexstring", static ip => ip.WriteString(hex: true));
        Define("flush", static ip => PsError.None);
        Define("print", static ip => ip.Print());
        Define("=", static ip => ip.PrintValue(syntax: false));
        Define("==", static ip => ip.PrintValue(syntax: true));
        Define("stack", static ip => ip.PrintStack(syntax: false));
        Define("pstack", static ip => ip.PrintStack(syntax: true));
        Define("echo", static ip => ip.PopBoolean());
        Define("prompt", static ip => PsError.None);
    }

    private void InstallVmAndMiscOperators()
    {
        Define("save", static ip => ip.SaveOperator());
        Define("restore", static ip => ip.RestoreOperator());
        Define("setglobal", static ip => ip.SetGlobal());
        Define("currentglobal", static ip => ip.PushChecked(PsObject.Boolean(ip.GlobalAllocation)));
        Define("setshared", static ip => ip.SetGlobal());
        Define("currentshared", static ip => ip.PushChecked(PsObject.Boolean(ip.GlobalAllocation)));
        Define("gcheck", static ip => ip.operandCount < 1 ? PsError.StackUnderflow : ip.ReplaceOne(PsObject.Boolean(ip.Peek().Composite is not { Global: false })));
        Define("vmstatus", static ip => ip.VmStatus());
        // vmreclaim takes -2 to 2; setvmthreshold any size, -1 for the default, and no other negative (PLRM 8.2).
        Define("vmreclaim", static ip => ip.PopInteger(-2, 2));
        Define("setvmthreshold", static ip => ip.PopInteger(-1, int.MaxValue));

        Define("version", static ip => ip.PushChecked(ip.MakeString("3010").WithAccess(PsAccess.ReadOnly)));
        // An integer, not an operator: Adobe prologs read it with "systemdict /languagelevel get 2 ge". Executed, it pushes 3 all the same.
        DefineValue("languagelevel", PsObject.Integer(3));
        Define("product", static ip => ip.PushChecked(ip.MakeString("Egap").WithAccess(PsAccess.ReadOnly)));

        Define("revision", static ip => ip.PushChecked(PsObject.Integer(1)));
        Define("serialnumber", static ip => ip.PushChecked(PsObject.Integer(0)));
        Define("realtime", static ip => ip.PushChecked(PsObject.Integer((int)(Environment.TickCount64 - ip.startTicks))));
        Define("usertime", static ip => ip.PushChecked(PsObject.Integer((int)(Environment.TickCount64 - ip.startTicks))));
        Define("setobjectformat", static ip => ip.SetObjectFormat());
        Define("currentobjectformat", static ip => ip.PushChecked(PsObject.Integer(ip.objectFormat)));
        Define("internaldict", static ip => ip.InternalDict());
        Define("currentuserparams", static ip =>
        {
            ip.TakeJobNames();
            return ip.PushChecked(ip.Parameters(ip.userParameters, UserParameterDefaults(ip.limits)));
        });
        Define("setuserparams", static ip => ip.SetUserParameters());
        Define("currentsystemparams", static ip => ip.PushChecked(ip.Parameters(ip.systemParameters, SystemParameterDefaults)));
        Define("setsystemparams", static ip => ip.SetParameters(ip.systemParameters, SystemParameterDefaults));
        // There are no devices (%disk0%, %Serial% and so on): every device name is unknown, an undefined (PLRM 8.2).
        Define("currentdevparams", static ip => ip.operandCount < 1 ? PsError.StackUnderflow : ip.Peek().Type is PsType.String or PsType.Name ? PsError.Undefined : PsError.TypeCheck);
        Define("setdevparams", static ip => ip.operandCount < 2 ? PsError.StackUnderflow
            : ip.Peek(1).Type is not (PsType.String or PsType.Name) || ip.Peek().Type != PsType.Dictionary ? PsError.TypeCheck : PsError.Undefined);
    }

    private PsError PopInteger(int min = int.MinValue, int max = int.MaxValue)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        if (Peek().IntegerValue < min || Peek().IntegerValue > max)
        {
            return PsError.RangeCheck;
        }

        Pop(1);
        return PsError.None;
    }

    private PsError PopBoolean()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Boolean)
        {
            return PsError.TypeCheck;
        }

        Pop(1);
        return PsError.None;
    }

    // User and system parameters (PLRM Appendix C): an interpreter with no device or caches reports fixed values, and
    // remembers values set for the parameters it knows. The names are those of Tables C.1 and C.2; the passwords
    // (StartJobPassword, SystemParamsPassword) can be set but never read, so they are not reported.
    private readonly Dictionary<string, PsObject> userParameters = [];
    private readonly Dictionary<string, PsObject> systemParameters = [];

    private static Dictionary<string, object> UserParameterDefaults(PostScriptLimits limits)
    {
        return new()
        {
            ["AccurateScreens"] = false,
            ["HalftoneMode"] = 0,
            ["IdiomRecognition"] = false,
            ["JobName"] = "",
            ["JobTimeout"] = 0,
            ["MaxDictStack"] = limits.MaxDictionaryStack,
            ["MaxExecStack"] = limits.MaxExecutionStack,
            ["MaxFontItem"] = 12_500,
            ["MaxFormItem"] = 100_000,
            ["MaxLocalVM"] = (int)Math.Min(int.MaxValue, limits.MaxMemory),
            ["MaxOpStack"] = limits.MaxOperandStack,
            ["MaxPatternItem"] = 20_000,
            ["MaxScreenItem"] = 48_000,
            ["MaxSuperScreen"] = 1016,
            ["MaxUPathItem"] = 0,
            ["MinFontCompress"] = 100,
            ["VMReclaim"] = 0,
            ["VMThreshold"] = 1_000_000,
            ["WaitTimeout"] = 0,
        };
    }

    private static readonly Dictionary<string, object> SystemParameterDefaults = new()
    {
        ["BuildTime"] = 0,
        ["ByteOrder"] = false,
        ["CurDisplayList"] = 0,
        ["CurFontCache"] = 0,
        ["CurFormCache"] = 0,
        ["CurOutlineCache"] = 0,
        ["CurPatternCache"] = 0,
        ["CurScreenStorage"] = 0,
        ["CurSourceList"] = 0,
        ["CurStoredScreenCache"] = 0,
        ["CurUPathCache"] = 0,
        ["FactoryDefaults"] = false,
        ["FontResourceDir"] = "",
        ["GenericResourceDir"] = "",
        ["GenericResourcePathSep"] = "/",
        ["JobTimeout"] = 0,
        ["LicenseID"] = "",
        ["MaxDisplayAndSourceList"] = 0,
        ["MaxDisplayList"] = 0,
        ["MaxFontCache"] = 400_000,
        ["MaxFormCache"] = 100_000,
        ["MaxImageBuffer"] = 524_288,
        ["MaxOutlineCache"] = 65_000,
        ["MaxPatternCache"] = 100_000,
        ["MaxScreenStorage"] = 84_000,
        ["MaxSourceList"] = 0,
        ["MaxStoredScreenCache"] = 0,
        ["MaxUPathCache"] = 0,
        ["PageCount"] = 0,
        ["PrinterName"] = "Egap",
        ["RealFormat"] = "IEEE",
        ["Revision"] = 0,
        ["StartupMode"] = 0,
        ["WaitTimeout"] = 0,
    };

    private PsObject Parameters(Dictionary<string, PsObject> set, Dictionary<string, object> defaults)
    {
        PsObject d = NewDictionary(defaults.Count);
        foreach ((string key, object value) in defaults)
        {
            PsObject v = set.TryGetValue(key, out PsObject given) ? given : value switch
            {
                bool b => PsObject.Boolean(b),
                int i => PsObject.Integer(i),
                _ => MakeString((string)value),
            };
            d.AsDictionary.Entries[NameObject(key)] = v;
        }

        return d;
    }

    private PsError SetParameters(Dictionary<string, PsObject> set, Dictionary<string, object> defaults)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        // Parameters it doesn't know are ignored (C.3); a known one must keep its type.
        foreach ((PsObject key, PsObject value) in Peek().AsDictionary.Entries)
        {
            if (key.Type == PsType.Name && defaults.TryGetValue(key.AsName.ToString(), out object? known))
            {
                bool fits = known switch
                {
                    bool => value.Type == PsType.Boolean,
                    int => value.Type == PsType.Integer,
                    _ => value.Type == PsType.String,
                };
                if (!fits)
                {
                    return PsError.TypeCheck;
                }
            }
        }

        foreach ((PsObject key, PsObject value) in Peek().AsDictionary.Entries)
        {
            if (key.Type == PsType.Name && defaults.ContainsKey(key.AsName.ToString()))
            {
                set[key.AsName.ToString()] = value;
            }
        }

        Pop(1);
        return PsError.None;
    }

    private PsError PopDictionary()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        Pop(1);
        return PsError.None;
    }

    // ----- files -----

    /// <summary>The file being executed: the innermost file on the execution stack, as a literal object.</summary>
    private PsObject CurrentFile()
    {
        for (int i = frameCount - 1; i >= 0; i--)
        {
            if (frames[i].Kind == FrameKind.File)
            {
                return frames[i].Target.WithExecutable(false);
            }
        }

        PsFile none = new(ReadOnlyMemory<byte>.Empty, isProgram: false);
        none.Close();
        return PsObject.File(none, access: PsAccess.ReadOnly);
    }

    private static PsError CheckReadFile(in PsObject o, out PsFile file)
    {
        file = null!;
        if (o.Type != PsType.File)
        {
            return PsError.TypeCheck;
        }

        file = o.AsFile;
        return file.CanRead && o.Access <= PsAccess.ReadOnly ? PsError.None : PsError.InvalidAccess;
    }

    private PsError Read()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckReadFile(Peek(), out PsFile file);
        if (error != PsError.None)
        {
            return error;
        }

        // Counted before the read: its source may be a procedure, which runs with the operands it finds.
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        int b = file.ReadByte();
        if (b < 0)
        {
            return file.Error != PsError.None ? file.Error : ReplaceOne(PsObject.Boolean(false));
        }

        file.CheckEnd();
        Peek() = PsObject.Integer(b);
        Push(PsObject.Boolean(true));
        return PsError.None;
    }

    private PsError ReadString(bool hex)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckReadFile(Peek(1), out PsFile file);
        if (error != PsError.None)
        {
            return error;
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

        if (target.Length == 0)
        {
            return PsError.RangeCheck;
        }

        Span<byte> into = target.StringSpan;
        int n = 0;
        long start = file.Offset;
        if (!hex)
        {
            while (n < into.Length && (file.Available > 0 || file.Fill(into.Length - n)))
            {
                int count = Math.Min(into.Length - n, file.Available);
                file.Buffered[..count].CopyTo(into[n..]);
                file.Position += count;
                n += count;
            }
        }
        else
        {
            int high = -1;
            while (n < into.Length)
            {
                int b = file.ReadByte();
                if (b < 0)
                {
                    break;
                }

                int nibble = PostScriptScanner.HexValue((byte)b);
                if (nibble < 0)
                {
                    // Anything that is not a hex digit is skipped.
                    continue;
                }

                if (high < 0)
                {
                    high = nibble;
                }
                else
                {
                    into[n++] = (byte)((high << 4) | nibble);
                    high = -1;
                }
            }
        }

        Charge((file.Offset - start) / 16);
        if (n < into.Length && file.Error != PsError.None)
        {
            return file.Error;
        }

        file.CheckEnd();
        Pop(1);
        Peek() = target.Interval(0, n);
        Push(PsObject.Boolean(n == into.Length));
        return PsError.None;
    }

    private PsError ReadLine()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckReadFile(Peek(1), out PsFile file);
        if (error != PsError.None)
        {
            return error;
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

        Span<byte> into = target.StringSpan;
        long start = file.Offset;
        int n = 0;
        bool endOfLine = false;
        while (true)
        {
            int b = file.ReadByte();
            if (b < 0)
            {
                break;
            }

            if (b == '\n')
            {
                endOfLine = true;
                break;
            }

            if (b == '\r')
            {
                if (file.Available == 0)
                {
                    file.Fill();
                }

                if (file.Available > 0 && file.Buffered[0] == '\n')
                {
                    file.Position++;
                }

                endOfLine = true;
                break;
            }

            if (n == into.Length)
            {
                // The line does not fit: the bytes read so far stay read, as in other interpreters.
                Charge((file.Offset - start) / 16);
                return PsError.RangeCheck;
            }

            into[n++] = (byte)b;
        }

        Charge((file.Offset - start) / 16);
        if (!endOfLine && file.Error != PsError.None)
        {
            return file.Error;
        }

        file.CheckEnd();
        Pop(1);
        Peek() = target.Interval(0, n);
        Push(PsObject.Boolean(endOfLine));
        return PsError.None;
    }

    /// <summary><c>token</c>: the first object of a string or file, with a string's rest.</summary>
    private PsError TokenOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsObject source = Peek();
        PsFile file;
        switch (source.Type)
        {
            case PsType.String:
                if (source.Access >= PsAccess.ExecuteOnly)
                {
                    return PsError.InvalidAccess;
                }

                file = new PsFile(source.AsString.Bytes.AsMemory(source.Start, source.Length), isProgram: false) { Source = source };
                break;
            case PsType.File:
                {
                    PsError error = CheckReadFile(source, out file);
                    if (error != PsError.None)
                    {
                        return error;
                    }

                    break;
                }

            default:
                return PsError.TypeCheck;
        }

        if (!HasRoom(2))
        {
            return PsError.StackOverflow;
        }

        long before = file.Offset;
        PsError scanError = ScanObject(file, out PsObject obj, out bool end);
        Charge((file.Offset - before) / 16);
        if (scanError != PsError.None)
        {
            return scanError;
        }

        file.CheckEnd();

        if (end)
        {
            return ReplaceOne(PsObject.Boolean(false));
        }

        if (source.Type == PsType.String)
        {
            Peek() = source.Interval(file.Position, source.Length - file.Position);
            Push(obj);
        }
        else
        {
            Peek() = obj;
        }

        Push(PsObject.Boolean(true));
        return PsError.None;
    }

    private PsError BytesAvailable()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.File)
        {
            return PsError.TypeCheck;
        }

        PsFile file = Peek().AsFile;
        if (file.CanRead && file.Decoder is not null && file.Available == 0)
        {
            // A filter is asked for what comes next: at its end it is closed.
            file.Fill();
            file.CheckEnd();
        }

        return ReplaceOne(PsObject.Integer(file.CanRead && !file.Closed ? file.Available : -1));
    }

    private PsError FlushFile()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.File)
        {
            return PsError.TypeCheck;
        }

        PsFile file = Peek().AsFile;
        PsError error = PsError.None;
        if (file.Sink is not null)
        {
            error = file.Closed ? PsError.IOError : FlushSink(file);
        }
        else if (file.CanRead)
        {
            // An input file is read to its end; a filter then leaves its source right after its end-of-data.
            do
            {
                file.Position = file.Data.Length;
            }
            while (file.Fill());

            error = file.Error;
            if (file.Decoder is not null)
            {
                file.Close();
            }
        }

        if (error == PsError.None)
        {
            Pop(1);
        }

        return error;
    }

    private PsError CloseFile()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.File)
        {
            return PsError.TypeCheck;
        }

        PsError error = CloseFile(Peek().AsFile);
        if (error == PsError.None)
        {
            Pop(1);
        }

        return error;
    }

    /// <summary>Closes a file: an encoding filter first writes what it holds and its end-of-data marker.</summary>
    private static PsError CloseFile(PsFile file)
    {
        PsError error = PsError.None;
        for (PsFile? f = file; f is not null && !f.Closed; f = f.ClosesWith)
        {
            if (f.Output is not null)
            {
                // The standard output stays open.
                break;
            }

            if (f.Writing)
            {
                return PsError.IOError;
            }

            // Closed first: a target procedure that writes to it while it closes gets an ioerror.
            f.CloseThis();
            PsError closing = f.Sink?.Close() ?? PsError.None;
            error = error == PsError.None ? closing : error;
        }

        return error;
    }

    private PsError Status()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        return Peek().Type switch
        {
            PsType.File => ReplaceOne(PsObject.Boolean(!Peek().AsFile.Closed)),
            PsType.String => ReplaceOne(PsObject.Boolean(false)),
            _ => PsError.TypeCheck,
        };
    }

    /// <summary><c>file</c>: only the standard files; there is no disk access.</summary>
    private PsError FileOperator()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek(1).Type != PsType.String || Peek().Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        string name = Encoding.Latin1.GetString(Peek(1).StringSpan);
        string access = Encoding.Latin1.GetString(Peek().StringSpan);
        if (access is not ("r" or "w" or "a" or "r+" or "w+" or "a+"))
        {
            return PsError.InvalidFileAccess;
        }

        switch (name)
        {
            case "%stdout" or "%stderr" when access[0] != 'r':
                return ReplaceTwo(StandardOutput);
            default:
                // No disk access: every other file is refused, as an interpreter running safely refuses it.
                return PsError.InvalidFileAccess;
        }
    }

    private static PsError CheckWriteFile(in PsObject o)
    {
        if (o.Type != PsType.File)
        {
            return PsError.TypeCheck;
        }

        return o.AsFile.CanWrite && o.Access == PsAccess.Unlimited ? PsError.None : PsError.InvalidAccess;
    }

    /// <summary>Writes to an output file: the standard output or an encoding filter.</summary>
    public PsError WriteToFile(PsFile file, ReadOnlySpan<byte> bytes)
    {
        if (file.Closed)
        {
            return PsError.IOError;
        }

        if (file.Sink is { } sink)
        {
            if (file.Writing)
            {
                return PsError.IOError;
            }

            if (FilterNesting >= MaxFilterNesting)
            {
                return PsError.LimitCheck;
            }

            Charge(bytes.Length / 16);
            file.Writing = true;
            FilterNesting++;
            PsError error = sink.Write(bytes);
            FilterNesting--;
            file.Writing = false;
            return error;
        }

        WriteOutput(bytes);
        return PsError.None;
    }

    /// <summary>Passes on what an encoding filter holds back; nothing for another file.</summary>
    public PsError FlushSink(PsFile file)
    {
        if (file.Sink is not { } sink)
        {
            return PsError.None;
        }

        if (file.Writing)
        {
            return PsError.IOError;
        }

        if (FilterNesting >= MaxFilterNesting)
        {
            return PsError.LimitCheck;
        }

        file.Writing = true;
        FilterNesting++;
        PsError error = sink.Flush();
        FilterNesting--;
        file.Writing = false;
        return error;
    }

    private PsError Write()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckWriteFile(Peek(1));
        if (error != PsError.None)
        {
            return error;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        error = WriteToFile(Peek(1).AsFile, [(byte)Peek().IntegerValue]);
        if (error == PsError.None)
        {
            Pop(2);
        }

        return error;
    }

    private PsError WriteString(bool hex)
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckWriteFile(Peek(1));
        if (error != PsError.None)
        {
            return error;
        }

        if (Peek().Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (Peek().Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        long unkept = 0;
        if (hex)
        {
            Reserve(ref unkept, Peek().Length * 2L);
        }

        error = WriteToFile(Peek(1).AsFile, hex ? Encoding.ASCII.GetBytes(Convert.ToHexStringLower(Peek().StringSpan)) : Peek().StringSpan);
        if (error == PsError.None)
        {
            Pop(2);
        }

        return error;
    }

    private void WriteOutput(ReadOnlySpan<byte> bytes)
    {
        Charge(bytes.Length / 16);
        Allocate(bytes.Length, global: true);
        Output.Append(Encoding.Latin1.GetString(bytes));
    }

    private PsError Print()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.String)
        {
            return PsError.TypeCheck;
        }

        if (Peek().Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        WriteOutput(Peek().StringSpan);
        Pop(1);
        return PsError.None;
    }

    private PsError PrintValue(bool syntax)
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        WriteObject(Peek(), syntax);
        Pop(1);
        return PsError.None;
    }

    private PsError PrintStack(bool syntax)
    {
        for (int i = operandCount - 1; i >= 0; i--)
        {
            WriteObject(operands[i], syntax);
        }

        return PsError.None;
    }

    private void WriteObject(in PsObject o, bool syntax)
    {
        if (syntax)
        {
            long memoryLeft = Math.Max(0, limits.MaxMemory - localMemory - globalMemory);
            int maxLength = (int)Math.Min(limits.MaxStringLength, memoryLeft);
            StringBuilder text = new();
            if (!WriteSyntax(text, o, 0, maxLength, this))
            {
                throw maxLength == limits.MaxStringLength
                    ? new PdfLimitException(nameof(PostScriptLimits.MaxStringLength), $"The PostScript program wrote an object longer than {limits.MaxStringLength:N0} characters.")
                    : new PdfLimitException(nameof(PostScriptLimits.MaxMemory), $"The PostScript program made more than {limits.MaxMemory:N0} bytes.");
            }

            text.Append('\n');
            WriteOutput(Encoding.Latin1.GetBytes(text.ToString()));
        }
        else
        {
            WriteOutput(TextOf(o));
            WriteOutput("\n"u8);
        }
    }

    /// <summary>
    /// Writes <paramref name="o"/> as <c>==</c> does: in the syntax that would read back as it, where there is one. Stops
    /// and returns false once <paramref name="text"/> is longer than <paramref name="maxLength"/>; when
    /// <paramref name="charge"/> is given, counts the work against its steps, which also checks for cancellation.
    /// </summary>
    private static bool WriteSyntax(StringBuilder text, in PsObject o, int depth, int maxLength, PostScriptInterpreter? charge)
    {
        if (text.Length > maxLength)
        {
            return false;
        }

        charge?.Charge(1);
        switch (o.Type)
        {
            case PsType.Null:
                text.Append("null");
                break;
            case PsType.Boolean:
                text.Append(o.BooleanValue ? "true" : "false");
                break;
            case PsType.Integer:
                text.Append(o.IntegerValue.ToString(CultureInfo.InvariantCulture));
                break;
            case PsType.Real:
                text.Append(PsFormat.Real(o.RealValue));
                break;
            case PsType.Name:
                if (!o.IsExecutable)
                {
                    text.Append('/');
                }

                text.Append(o.AsName);
                break;
            case PsType.String:
                if (o.Access >= PsAccess.ExecuteOnly)
                {
                    text.Append("-string-");
                    break;
                }

                text.Append('(');
                charge?.Charge(o.StringSpan.Length / 16);
                foreach (byte b in o.StringSpan)
                {
                    if (text.Length > maxLength)
                    {
                        return false;
                    }

                    switch (b)
                    {
                        case (byte)'(' or (byte)')' or (byte)'\\':
                            text.Append('\\').Append((char)b);
                            break;
                        case (byte)'\n':
                            text.Append("\\n");
                            break;
                        case (byte)'\r':
                            text.Append("\\r");
                            break;
                        case (byte)'\t':
                            text.Append("\\t");
                            break;
                        case < 32 or >= 127:
                            text.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
                            break;
                        default:
                            text.Append((char)b);
                            break;
                    }
                }

                text.Append(')');
                break;
            case PsType.Array or PsType.PackedArray:
                if (depth > 8 || o.Access >= PsAccess.ExecuteOnly)
                {
                    text.Append(o.Type == PsType.Array ? "-array-" : "-packedarray-");
                    break;
                }

                text.Append(o.IsExecutable ? '{' : '[');
                bool first = true;
                foreach (PsObject item in o.ArraySpan)
                {
                    if (!first)
                    {
                        text.Append(' ');
                    }

                    first = false;
                    if (!WriteSyntax(text, item, depth + 1, maxLength, charge))
                    {
                        return false;
                    }
                }

                text.Append(o.IsExecutable ? '}' : ']');
                break;
            case PsType.Dictionary:
                text.Append("-dict-");
                break;
            case PsType.Operator:
                text.Append("--").Append(o.AsOperator.Name).Append("--");
                break;
            case PsType.Mark:
                text.Append("-mark-");
                break;
            case PsType.File:
                text.Append("-file-");
                break;
            case PsType.Save:
                text.Append("-save-");
                break;
            default:
                text.Append('-').Append(o.Type.ToString().ToLowerInvariant()).Append('-');
                break;
        }

        return text.Length <= maxLength;
    }

    /// <summary>The standard <c>handleerror</c>: reports the error in <c>$error</c> to the standard output.</summary>
    private PsError HandleError()
    {
        if (GetDictionaryValue(DollarError, "newerror") is { Type: PsType.Boolean, BooleanValue: true })
        {
            string name = GetDictionaryValue(DollarError, "errorname") is { } e ? Encoding.Latin1.GetString(TextOf(e)) : "";
            string command = GetDictionaryValue(DollarError, "command") is { } c ? Describe(c) : "";
            WriteOutput(Encoding.Latin1.GetBytes($"%%[ Error: {name}; OffendingCommand: {command} ]%%\n"));
            PutDictionaryValue(DollarError, "newerror", PsObject.Boolean(false));
        }

        return PsError.None;
    }

    // ----- VM -----

    private PsError SaveOperator()
    {
        PsError error = Save(out PsObject save);
        return error == PsError.None ? PushChecked(save) : error;
    }

    private PsError RestoreOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Save)
        {
            return PsError.TypeCheck;
        }

        PsSave save = Peek().AsSave;
        Pop(1);
        PsError error = Restore(save);
        if (error != PsError.None)
        {
            Push(PsObject.Save(save));
        }

        return error;
    }

    private PsError SetGlobal()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Boolean)
        {
            return PsError.TypeCheck;
        }

        GlobalAllocation = Peek().BooleanValue;
        Pop(1);
        return PsError.None;
    }

    private PsError VmStatus()
    {
        if (!HasRoom(3))
        {
            return PsError.StackOverflow;
        }

        Push(PsObject.Integer(SaveLevel));
        Push(PsObject.Integer((int)Math.Min(MemoryUsed, int.MaxValue)));
        Push(PsObject.Integer((int)Math.Min(limits.MaxMemory, int.MaxValue)));
        return PsError.None;
    }

    private PsError SetObjectFormat()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        if (Peek().IntegerValue is < 0 or > 4)
        {
            return PsError.RangeCheck;
        }

        objectFormat = Peek().IntegerValue;
        Pop(1);
        return PsError.None;
    }

    private PsObject? internalDict;

    private PsError InternalDict()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer || Peek().IntegerValue != 1183615869)
        {
            return PsError.InvalidAccess;
        }

        if (internalDict is null)
        {
            // In local VM, as fonts keep procedures of their own in it.
            bool global = GlobalAllocation;
            GlobalAllocation = false;
            internalDict = NewDictionary(16);
            GlobalAllocation = global;
        }

        return ReplaceOne(internalDict.Value);
    }
}
