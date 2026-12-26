using System.Runtime.CompilerServices;
using System.Text;

namespace Egap.Pdf.PostScript;

/// <summary>How much one PostScript job may do.</summary>
internal sealed record PostScriptLimits
{
    public static PostScriptLimits Default { get; } = new();

    /// <summary>
    /// The most steps: one per object executed, plus the work operators do in proportion to their operands (elements copied
    /// or searched, bytes read). Going past it ends the job with a <see cref="PdfLimitException"/>.
    /// </summary>
    public long MaxSteps { get; init; } = 200_000_000;

    /// <summary>
    /// The most bytes the job may make: every string, array and dictionary, copies and snapshots for <c>save</c> included,
    /// and what is kept for it, such as page content, colour spaces and fonts. Local VM made since a <c>save</c> is given
    /// back by its <c>restore</c>. Going past it ends the job with a <see cref="PdfLimitException"/>.
    /// </summary>
    public long MaxMemory { get; init; } = 1L << 30;

    /// <summary>The most objects on the operand stack; more is a <c>stackoverflow</c> error.</summary>
    public int MaxOperandStack { get; init; } = 100_000;

    /// <summary>The most dictionaries on the dictionary stack; more is a <c>dictstackoverflow</c> error.</summary>
    public int MaxDictionaryStack { get; init; } = 1_000;

    /// <summary>The most frames on the execution stack; more is an <c>execstackoverflow</c> error.</summary>
    public int MaxExecutionStack { get; init; } = 100_000;

    /// <summary>The deepest nesting of procedures in the program text, and of <c>save</c>; more is a <c>limitcheck</c> error.</summary>
    public int MaxNesting { get; init; } = 1_000;

    /// <summary>The longest string; a longer one is a <c>limitcheck</c> error.</summary>
    public int MaxStringLength { get; init; } = 64 << 20;

    /// <summary>The longest array or dictionary; a longer one is a <c>limitcheck</c> error.</summary>
    public int MaxArrayLength { get; init; } = 16 << 20;

    /// <summary>Gets the most points one path may hold.</summary>
    public int MaxPathPoints { get; init; } = 1 << 21;
}

/// <summary>How a PostScript job ended.</summary>
/// <param name="ErrorName">The PostScript error that ended it, such as <c>typecheck</c>, or null when it ran to the end or quit.</param>
/// <param name="Command">The object that was executing when the error happened, as <c>==</c> writes it.</param>
internal sealed record PostScriptJobResult(string? ErrorName, string? Command)
{
    public bool Succeeded => ErrorName is null;
}

/// <summary>
/// A PostScript interpreter (PostScript Language Reference, third edition): the operand, dictionary and execution stacks,
/// local and global VM with <c>save</c> and <c>restore</c>, and the language operators. Control flow runs on an explicit
/// execution stack, never on the C# stack, so deeply recursive programs end with an <c>execstackoverflow</c> error rather
/// than a crash. Every step and every byte made is counted against <see cref="PostScriptLimits"/>.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    private const int CancelCheckInterval = 1024;

    private readonly PostScriptLimits limits;
    private readonly CancellationToken cancellationToken;
    private readonly List<SaveRecord> saves = [];
    private readonly List<List<PsObject>> procedureBuilders = [];
    private readonly Dictionary<PsError, PsName> errorNames = [];

    private PsObject[] operands = new PsObject[64];
    private int operandCount;
    private PsObject[] dictionaries = new PsObject[16];
    private int dictionaryCount;
    private ExecFrame[] frames = new ExecFrame[64];
    private int frameCount;
    private long steps;
    private long nextCancelCheck = CancelCheckInterval;
    private long localMemory;
    private long globalMemory;
    private long nextSaveId;
    private bool quit;
    private bool jobStopped;
    private PsObject currentCommand;
    private PsObject? savedOperandStack;
    private int callDepth;

    /// <summary>Whether a data procedure may take operands from the stack: true where no operator holds its operands there.</summary>
    private bool dataTakesOperands;

    public PostScriptInterpreter(PostScriptLimits? limits = null, CancellationToken cancellationToken = default)
    {
        this.limits = limits ?? PostScriptLimits.Default;
        this.cancellationToken = cancellationToken;
        GlobalAllocation = true;
        SystemDict = NewDictionaryStorage(400);
        GlobalDict = NewDictionaryStorage(64);
        GlobalAllocation = false;
        UserDict = NewDictionaryStorage(200);
        ErrorDict = NewDictionaryStorage(40);
        DollarError = NewDictionaryStorage(16);
        StatusDict = NewDictionaryStorage(32);
        StandardOutput = PsObject.File(new PsFile(Output), access: PsAccess.Unlimited);
        InstallOperators();
        ResetGraphics();
        SystemDict.Access = PsAccess.ReadOnly;
        dictionaries[0] = PsObject.Dictionary(SystemDict);
        dictionaries[1] = PsObject.Dictionary(GlobalDict);
        dictionaries[2] = PsObject.Dictionary(UserDict);
        dictionaryCount = 3;
    }

    private enum FrameKind : byte
    {
        /// <summary>A procedure running: <see cref="ExecFrame.Target"/>, at <see cref="ExecFrame.Index"/>.</summary>
        Procedure,

        /// <summary>A file (the program or an executable string) being scanned and run.</summary>
        File,

        /// <summary>One object to execute next, as <c>exec</c> does.</summary>
        Single,

        For,
        Repeat,
        Loop,
        ForallArray,
        ForallString,
        ForallDictionary,

        /// <summary>The mark <c>stopped</c> leaves: reached normally it pushes false.</summary>
        Stopped,

        /// <summary>The floor of a nested run (<see cref="Call"/>).</summary>
        Barrier,
    }

    public PsNameTable Names { get; } = new();

    public PsDictionary SystemDict { get; }

    public PsDictionary GlobalDict { get; }

    public PsDictionary UserDict { get; }

    public PsDictionary ErrorDict { get; }

    public PsDictionary DollarError { get; }

    public PsDictionary StatusDict { get; }

    /// <summary>What the program wrote with <c>print</c>, <c>=</c>, <c>==</c>, <c>stack</c> and <c>pstack</c>.</summary>
    public StringBuilder Output { get; } = new();

    /// <summary>The <c>%stdout</c> file.</summary>
    public PsObject StandardOutput { get; }

    /// <summary>Whether new composite objects go into global VM (<c>setglobal</c>).</summary>
    public bool GlobalAllocation { get; set; }

    /// <summary>The number of <c>save</c>s not yet restored.</summary>
    public int SaveLevel { get; private set; }

    public long Steps => steps;

    /// <summary>The bytes made in local and global VM that are still counted.</summary>
    public long MemoryUsed => localMemory + globalMemory;

    public int OperandCount => operandCount;

    public int DictionaryCount => dictionaryCount;

    public int FrameCount => frameCount;

    /// <summary>Runs <paramref name="program"/> as a job to its end, a <c>quit</c>, or an error no <c>stopped</c> catches.</summary>
    /// <exception cref="PdfLimitException">The job went past one of the <see cref="PostScriptLimits"/>.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    public PostScriptJobResult Run(ReadOnlyMemory<byte> program)
    {
        quit = false;
        jobStopped = false;
        DollarError.Entries[PsObject.Name(Names.Get("newerror"))] = PsObject.Boolean(false);
        PsFile file = new(TrimJob(program), isProgram: true);
        PushFrame(new ExecFrame { Kind = FrameKind.File, Target = PsObject.File(file, executable: true, access: PsAccess.ReadOnly) });
        RunTo(0);
        frameCount = 0;
        if (quit)
        {
            return new PostScriptJobResult(null, null);
        }

        if (jobStopped)
        {
            if (GetDictionaryValue(DollarError, "newerror") is not { Type: PsType.Boolean, BooleanValue: true })
            {
                return new PostScriptJobResult("stop", null);
            }

            string error = GetDictionaryValue(DollarError, "errorname") is { Type: PsType.Name } name ? name.AsName.ToString() : "unknown";
            string? command = GetDictionaryValue(DollarError, "command") is { } c ? Describe(c) : null;
            return new PostScriptJobResult(error, command);
        }

        return new PostScriptJobResult(null, null);
    }

    /// <summary>
    /// The program without the Control-D characters around it: Windows drivers write the end-of-file character of a serial
    /// line (PLRM 3.8.3) before and after a job, for a printer's job server to take.
    /// </summary>
    private static ReadOnlyMemory<byte> TrimJob(ReadOnlyMemory<byte> program)
    {
        const byte EndOfFile = 4;
        while (program.Length > 0 && program.Span[0] == EndOfFile)
        {
            program = program[1..];
        }

        int end = program.Span.LastIndexOfAnyExcept((ReadOnlySpan<byte>)[EndOfFile, 0, (byte)' ', (byte)'\t', (byte)'\r', (byte)'\n', (byte)'\f']) + 1;
        int first = program.Span[end..].IndexOf(EndOfFile);
        return first < 0 ? program : program[..(end + first)];
    }

    /// <summary>
    /// Runs <paramref name="procedure"/> to its end and returns, for operators that need what it leaves on the stack. An
    /// error it does not catch comes back as the error; the frames it left are dropped.
    /// </summary>
    public PsError Call(in PsObject procedure)
    {
        if (callDepth >= 64)
        {
            return PsError.LimitCheck;
        }

        callDepth++;
        bool takes = dataTakesOperands;
        dataTakesOperands = false;
        int floor = frameCount;
        PushFrame(new ExecFrame { Kind = FrameKind.Barrier });
        PsError error = ExecuteValue(procedure, procedure);
        if (error == PsError.None)
        {
            RunTo(floor + 1);
            if (frameCount > floor && frames[frameCount - 1].Kind == FrameKind.Barrier && frames[frameCount - 1].Index != 0)
            {
                error = (PsError)frames[frameCount - 1].Index;
            }
        }

        frameCount = floor;
        callDepth--;
        dataTakesOperands = takes;
        return error;
    }

    /// <summary>
    /// Runs a data source or target procedure (PLRM 3.13.1) with <paramref name="operands"/> pushed, and gives the string it
    /// leaves. Null without an error when the program quit in it.
    /// </summary>
    public PsError CallForString(in PsObject procedure, out PsObject text, params ReadOnlySpan<PsObject> operands)
    {
        if (dataTakesOperands)
        {
            return CallForStringUnheld(procedure, out text, operands);
        }

        // The operator that asked for the data still has its operands on the stack: a procedure may not take them.
        int held = operandCount;
        TopOperands saved = default;
        SaveTop(ref saved);
        PsError error = CallForStringUnheld(procedure, out text, operands);
        if (RestoreIfTaken(held, saved) && error == PsError.None && !quit)
        {
            text = PsObject.Null;
            return PsError.StackUnderflow;
        }

        return error;
    }

    private PsError CallForStringUnheld(in PsObject procedure, out PsObject text, scoped ReadOnlySpan<PsObject> operands)
    {
        text = PsObject.Null;
        if (!HasRoom(operands.Length))
        {
            return PsError.StackOverflow;
        }

        foreach (PsObject o in operands)
        {
            Push(o);
        }

        PsError error = Call(procedure);
        if (error != PsError.None || quit)
        {
            return error;
        }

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

        text = Peek();
        Pop(1);
        return PsError.None;
    }

    /// <summary>The topmost operands, more than any operator that runs a procedure has.</summary>
    [InlineArray(8)]
    private struct TopOperands
    {
        private PsObject first;
    }

    private void SaveTop(ref TopOperands saved)
    {
        int n = Math.Min(operandCount, 8);
        operands.AsSpan(operandCount - n, n).CopyTo(saved);
    }

    /// <summary>Puts the operands back when a procedure left fewer than the <paramref name="count"/> there were.</summary>
    private bool RestoreIfTaken(int count, in TopOperands saved)
    {
        if (operandCount >= count)
        {
            return false;
        }

        int n = Math.Min(count, 8);
        ((ReadOnlySpan<PsObject>)saved)[..n].CopyTo(operands.AsSpan(count - n, n));
        operandCount = count;
        return true;
    }

    /// <summary>An empty string object.</summary>
    public PsObject EmptyString() => MakeString([]);

    // ----- the execution loop -----

    private void RunTo(int floor)
    {
        while (frameCount > floor && !quit)
        {
            ref ExecFrame top = ref frames[frameCount - 1];
            if (top.Kind == FrameKind.Barrier && frameCount == floor + 1)
            {
                return;
            }

            if (++steps > limits.MaxSteps)
            {
                throw new PdfLimitException(nameof(PostScriptLimits.MaxSteps), $"The PostScript program ran more than {limits.MaxSteps:N0} steps.");
            }

            if (steps >= nextCancelCheck)
            {
                nextCancelCheck = steps + CancelCheckInterval;
                cancellationToken.ThrowIfCancellationRequested();
            }

            PsError error = Step(ref top);
            if (error != PsError.None)
            {
                RaiseError(error, currentCommand);
            }
        }
    }

    private PsError Step(ref ExecFrame frame)
    {
        switch (frame.Kind)
        {
            case FrameKind.Procedure:
                {
                    PsObject proc = frame.Target;
                    int i = frame.Index;
                    PsObject o = proc.AsArray.Items[proc.Start + i];
                    if (i + 1 >= proc.Length)
                    {
                        // The last element: drop the frame first, so tail calls don't grow the stack.
                        frameCount--;
                    }
                    else
                    {
                        frame.Index = i + 1;
                    }

                    currentCommand = o;
                    return ExecuteDirect(o);
                }

            case FrameKind.File:
                return StepFile(ref frame);

            case FrameKind.Single:
                {
                    PsObject o = frame.Target;
                    frameCount--;
                    currentCommand = o;
                    return o.Type == PsType.Name && o.IsExecutable ? ExecuteName(o) : ExecuteValue(o, o);
                }

            case FrameKind.For:
                {
                    double current = frame.Current;
                    bool done = frame.Increment >= 0 ? current > frame.Limit : current < frame.Limit;
                    if (done || double.IsNaN(current))
                    {
                        frameCount--;
                        return PsError.None;
                    }

                    PsObject control = frame.Index != 0 ? PsObject.Integer((int)current) : PsObject.Real(current);
                    frame.Current = frame.Index != 0 ? current + frame.Increment : (float)(current + frame.Increment);
                    PsObject body = frame.Proc;
                    currentCommand = body;
                    return PushThenExecute(control, body);
                }

            case FrameKind.Repeat:
                {
                    if (frame.Count <= 0)
                    {
                        frameCount--;
                        return PsError.None;
                    }

                    frame.Count--;
                    PsObject body = frame.Proc;
                    currentCommand = body;
                    return ExecuteValue(body, body);
                }

            case FrameKind.Loop:
                {
                    PsObject body = frame.Proc;
                    currentCommand = body;
                    return ExecuteValue(body, body);
                }

            case FrameKind.ForallArray:
                {
                    PsObject target = frame.Target;
                    if (frame.Index >= target.Length)
                    {
                        frameCount--;
                        return PsError.None;
                    }

                    PsObject element = target.AsArray.Items[target.Start + frame.Index++];
                    PsObject body = frame.Proc;
                    currentCommand = body;
                    return PushThenExecute(element, body);
                }

            case FrameKind.ForallString:
                {
                    PsObject target = frame.Target;
                    if (frame.Index >= target.Length)
                    {
                        frameCount--;
                        return PsError.None;
                    }

                    int b = target.AsString.Bytes[target.Start + frame.Index++];
                    PsObject body = frame.Proc;
                    currentCommand = body;
                    return PushThenExecute(PsObject.Integer(b), body);
                }

            case FrameKind.ForallDictionary:
                {
                    PsObject[] items = frame.Items!;
                    if (frame.Index >= items.Length)
                    {
                        frameCount--;
                        return PsError.None;
                    }

                    PsObject key = items[frame.Index];
                    PsObject value = items[frame.Index + 1];
                    frame.Index += 2;
                    PsObject body = frame.Proc;
                    currentCommand = body;
                    if (!HasRoom(2))
                    {
                        return PsError.StackOverflow;
                    }

                    Push(key);
                    Push(value);
                    return ExecuteValue(body, body);
                }

            case FrameKind.Stopped:
                frameCount--;
                return PushChecked(PsObject.Boolean(false));

            default:
                // A barrier below the floor of the running loop: nothing to do.
                frameCount--;
                return PsError.None;
        }
    }

    private PsError PushThenExecute(in PsObject value, in PsObject body)
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        Push(value);
        return ExecuteValue(body, body);
    }

    private PsError StepFile(ref ExecFrame frame)
    {
        PsFile file = frame.Target.AsFile;
        currentCommand = frame.Target;
        if (file.Closed)
        {
            frameCount--;
            FinishEexec(file);
            return PsError.None;
        }

        long before = file.Offset;
        dataTakesOperands = true;
        PsError error = ScanObject(file, out PsObject obj, out bool end);
        dataTakesOperands = false;
        Charge((file.Offset - before) / 16);
        if (error != PsError.None)
        {
            if (error == PsError.Undefined)
            {
                currentCommand = obj;
            }

            return error;
        }

        if (end)
        {
            frameCount--;
            FinishEexec(file);
            file.CheckEnd();
            return file.Error;
        }

        currentCommand = obj;
        return scannedSequence ? ExecuteValue(obj, obj) : ExecuteDirect(obj);
    }

    /// <summary>
    /// Reads the next object from <paramref name="file"/>: a whole procedure for <c>{</c>, with <c>//name</c> replaced by its
    /// value. <paramref name="end"/> is set at the end of the file.
    /// </summary>
    private PsError ScanObject(PsFile file, out PsObject result, out bool end)
    {
        while (true)
        {
            int before = file.Available;
            PsError error = ScanBuffered(file, out result, out end);

            // A filter's buffer may end in the middle of the object: it is read again with more of the data.
            if (file.Complete || file.Closed || file.Available > 0)
            {
                return error;
            }

            file.Unread(before);
            if (!file.Fill(Math.Max(before, 512)))
            {
                file.Position = file.Data.Length;
                return error;
            }
        }
    }

    private PsError ScanBuffered(PsFile file, out PsObject result, out bool end)
    {
        result = default;
        end = false;
        PostScriptScanner scanner = file.Scanner(limits.MaxStringLength);
        scanner.BinaryTokens = objectFormat != 0;
        scannedSequence = false;
        int depth = 0;
        try
        {
            while (true)
            {
                PostScriptTokenKind kind = scanner.Next();
                PsObject obj;
                switch (kind)
                {
                    case PostScriptTokenKind.EndOfData:
                        if (depth > 0)
                        {
                            result = MakeString(scanner.Data.Span[scanner.TokenStart..]);
                            return PsError.SyntaxError;
                        }

                        end = true;
                        return PsError.None;
                    case PostScriptTokenKind.Error:
                        return scanner.ErrorName == "limitcheck" ? PsError.LimitCheck : PsError.SyntaxError;
                    case PostScriptTokenKind.Comment:
                        continue;
                    case PostScriptTokenKind.Binary:
                        PsError binary = BinaryToken(scanner, out obj);
                        if (binary != PsError.None)
                        {
                            result = obj;
                            return binary;
                        }

                        // Within a procedure it is an element like any other.
                        scannedSequence &= depth == 0;
                        break;
                    case PostScriptTokenKind.ProcedureBegin:
                        if (depth >= limits.MaxNesting)
                        {
                            return PsError.LimitCheck;
                        }

                        if (procedureBuilders.Count <= depth)
                        {
                            procedureBuilders.Add([]);
                        }

                        procedureBuilders[depth++].Clear();
                        continue;
                    case PostScriptTokenKind.ProcedureEnd:
                        if (depth == 0)
                        {
                            return PsError.SyntaxError;
                        }

                        List<PsObject> body = procedureBuilders[--depth];
                        Allocate(((long)body.Count * 24) + 32);
                        PsArray storage = new([.. body], GlobalAllocation, SaveLevel);
                        obj = Packing
                            ? PsObject.PackedArray(storage, 0, body.Count, executable: true)
                            : PsObject.Array(storage, 0, body.Count, executable: true);
                        break;
                    case PostScriptTokenKind.ImmediateName:
                        {
                            PsObject name = NameObject(scanner.Bytes);
                            if (!TryLookup(name, out obj))
                            {
                                result = name.WithExecutable(true);
                                return PsError.Undefined;
                            }

                            break;
                        }

                    default:
                        obj = TokenObject(scanner);
                        break;
                }

                if (depth == 0)
                {
                    result = obj;
                    return PsError.None;
                }

                procedureBuilders[depth - 1].Add(obj);
            }
        }
        finally
        {
            file.Position = scanner.Position;
        }
    }

    /// <summary>The object a simple token stands for: a number, a name or a new string.</summary>
    private PsObject TokenObject(PostScriptScanner scanner)
    {
        return scanner.Kind switch
        {
            PostScriptTokenKind.Integer => PsObject.Integer(scanner.Integer),
            PostScriptTokenKind.Real => PsObject.Real(scanner.Real),
            PostScriptTokenKind.Name => NameObject(scanner.Bytes, executable: true),
            PostScriptTokenKind.LiteralName => NameObject(scanner.Bytes),
            _ => MakeString(scanner.Bytes),
        };
    }

    /// <summary>Executes an object met directly in a procedure or a file: procedures are pushed, everything else executable runs.</summary>
    private PsError ExecuteDirect(in PsObject o)
    {
        if (!o.IsExecutable || o.Type is PsType.Array or PsType.PackedArray)
        {
            return PushChecked(o);
        }

        return o.Type switch
        {
            PsType.Name => ExecuteName(o),
            PsType.Operator => o.AsOperator.Run(this),
            _ => ExecuteValue(o, o),
        };
    }

    /// <summary>Executes an object as <c>exec</c> does (PLRM 3.5.5): procedures run, names are looked up, strings and files are scanned.</summary>
    private PsError ExecuteValue(in PsObject o, in PsObject command)
    {
        if (!o.IsExecutable)
        {
            return PushChecked(o);
        }

        switch (o.Type)
        {
            case PsType.Array or PsType.PackedArray:
                if (o.Access >= PsAccess.None)
                {
                    return PsError.InvalidAccess;
                }

                return o.Length == 0 ? PsError.None : PushFrame(new ExecFrame { Kind = FrameKind.Procedure, Target = o });
            case PsType.Name:
                return PushFrame(new ExecFrame { Kind = FrameKind.Single, Target = o });
            case PsType.Operator:
                currentCommand = command;
                return o.AsOperator.Run(this);
            case PsType.String:
                if (o.Access >= PsAccess.None)
                {
                    return PsError.InvalidAccess;
                }

                PsFile stringFile = new(o.AsString.Bytes.AsMemory(o.Start, o.Length), isProgram: false) { Source = o };
                return PushFrame(new ExecFrame { Kind = FrameKind.File, Target = PsObject.File(stringFile, executable: true, access: PsAccess.ReadOnly) });
            case PsType.File:
                return o.AsFile.CanRead ? PushFrame(new ExecFrame { Kind = FrameKind.File, Target = o }) : PsError.InvalidAccess;
            case PsType.Null:
                // An executable null does nothing.
                return PsError.None;
            default:
                return PushChecked(o);
        }
    }

    private PsError ExecuteName(in PsObject name)
    {
        if (!TryLookup(name, out PsObject value))
        {
            return PsError.Undefined;
        }

        if (!value.IsExecutable)
        {
            return PushChecked(value);
        }

        if (value.Type == PsType.Operator)
        {
            currentCommand = value;
            return value.AsOperator.Run(this);
        }

        return ExecuteValue(value, name);
    }

    /// <summary>
    /// Handles a PostScript error (PLRM 3.11): the operand stack is as it was before the failing operator, the offending object
    /// is pushed and the error's procedure in <c>errordict</c> runs. The standard procedures record the error in
    /// <c>$error</c> and execute <c>stop</c>.
    /// </summary>
    private void RaiseError(PsError error, PsObject command)
    {
        PsName name = ErrorName(error);
        if (error == PsError.StackOverflow || !HasRoom(1))
        {
            // Make room: the full stack goes into $error /ostack instead.
            savedOperandStack = MakeArray(operands.AsSpan(0, operandCount));
            operandCount = 0;
        }

        Push(command);
        if (!TryGetDictionaryValue(ErrorDict, PsObject.Name(name), out PsObject handler))
        {
            Pop(1);
            RecordError(name, command);
            Stop();
            return;
        }

        PsError again = ExecuteValue(handler, handler);
        if (again != PsError.None)
        {
            // The handler itself failed to start: give up on the job rather than loop.
            RecordError(ErrorName(again), handler);
            Stop();
        }
    }

    /// <summary>The standard error procedure for <paramref name="name"/>: pops the offending object, records the error in <c>$error</c> and stops.</summary>
    private PsError StandardErrorHandler(PsName name)
    {
        PsObject command = operandCount > 0 ? operands[--operandCount] : PsObject.Null;
        RecordError(name, command);
        Stop();
        return PsError.None;
    }

    private void RecordError(PsName name, in PsObject command)
    {
        bool global = GlobalAllocation;
        GlobalAllocation = false;
        PutDictionaryValue(DollarError, "newerror", PsObject.Boolean(true));
        PutDictionaryValue(DollarError, "errorname", PsObject.Name(name));
        PutDictionaryValue(DollarError, "command", command);
        PutDictionaryValue(DollarError, "errorinfo", pendingErrorInfo);
        pendingErrorInfo = PsObject.Null;
        if (GetDictionaryValue(DollarError, "recordstacks") is not { Type: PsType.Boolean, BooleanValue: false })
        {
            PutDictionaryValue(DollarError, "ostack", savedOperandStack ?? MakeArray(operands.AsSpan(0, operandCount)));
            PutDictionaryValue(DollarError, "dstack", MakeArray(dictionaries.AsSpan(0, dictionaryCount)));
            PutDictionaryValue(DollarError, "estack", ExecutionStackArray());
        }

        savedOperandStack = null;
        GlobalAllocation = global;
    }

    /// <summary>
    /// Unwinds to the innermost <c>stopped</c> and pushes true. With none above the running loop's floor, the job (or the
    /// nested run) ends.
    /// </summary>
    private void Stop()
    {
        for (int i = frameCount - 1; i >= 0; i--)
        {
            if (frames[i].Kind == FrameKind.Stopped)
            {
                frameCount = i;
                Push(PsObject.Boolean(true));
                return;
            }

            if (frames[i].Kind == FrameKind.Barrier)
            {
                // A nested run ends with the error; Call reports it.
                frameCount = i + 1;
                frames[i].Index = (int)PsError.Interrupt;
                if (GetDictionaryValue(DollarError, "errorname") is { Type: PsType.Name } errorName)
                {
                    foreach ((PsError e, PsName n) in errorNames)
                    {
                        if (ReferenceEquals(n, errorName.AsName))
                        {
                            frames[i].Index = (int)e;
                        }
                    }
                }

                return;
            }
        }

        frameCount = 0;
        jobStopped = true;
    }

    private PsName ErrorName(PsError error)
    {
        return errorNames[error];
    }

    // ----- frames -----

    private PsError PushFrame(in ExecFrame frame)
    {
        if (frameCount >= limits.MaxExecutionStack)
        {
            return PsError.ExecStackOverflow;
        }

        if (frameCount == frames.Length)
        {
            Array.Resize(ref frames, frames.Length * 2);
        }

        frames[frameCount++] = frame;
        return PsError.None;
    }

    /// <summary>The execution stack as an array, bottom first, as <c>execstack</c> gives it.</summary>
    private PsObject ExecutionStackArray()
    {
        PsObject[] items = new PsObject[frameCount];
        for (int i = 0; i < frameCount; i++)
        {
            ref ExecFrame f = ref frames[i];
            items[i] = f.Kind switch
            {
                FrameKind.Procedure => f.Target.Interval(f.Index, f.Target.Length - f.Index),
                FrameKind.File or FrameKind.Single => f.Target,
                FrameKind.Stopped => SystemOperator("stopped"),
                FrameKind.For => SystemOperator("for"),
                FrameKind.Repeat => SystemOperator("repeat"),
                FrameKind.Loop => SystemOperator("loop"),
                FrameKind.ForallArray or FrameKind.ForallString or FrameKind.ForallDictionary => SystemOperator("forall"),
                _ => PsObject.Null,
            };
        }

        return MakeArray(items);
    }

    private PsObject SystemOperator(string name)
    {
        return TryGetDictionaryValue(SystemDict, NameObject(name), out PsObject value) ? value : PsObject.Null;
    }

    // ----- operand stack -----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasRoom(int n)
    {
        return operandCount + n <= limits.MaxOperandStack;
    }

    /// <summary>Pushes <paramref name="o"/>; the caller has checked <see cref="HasRoom"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(in PsObject o)
    {
        if (operandCount == operands.Length)
        {
            Array.Resize(ref operands, operands.Length * 2);
        }

        operands[operandCount++] = o;
    }

    public PsError PushChecked(in PsObject o)
    {
        if (operandCount >= limits.MaxOperandStack)
        {
            return PsError.StackOverflow;
        }

        Push(o);
        return PsError.None;
    }

    /// <summary>The object <paramref name="depth"/> below the top (0 is the top); the caller has checked there are enough.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref PsObject Peek(int depth = 0)
    {
        return ref operands[operandCount - 1 - depth];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Pop(int n)
    {
        operandCount -= n;
    }

    /// <summary>The operand stack, bottom first.</summary>
    public ReadOnlySpan<PsObject> OperandStack => operands.AsSpan(0, operandCount);

    // ----- dictionaries -----

    public bool TryLookup(in PsObject key, out PsObject value)
    {
        PsObject k = key.Type == PsType.String ? NameObject(key.StringSpan) : key;
        for (int i = dictionaryCount - 1; i >= 0; i--)
        {
            if (dictionaries[i].AsDictionary.Entries.TryGetValue(k, out value))
            {
                ChargeSearch(dictionaryCount - i);
                return true;
            }
        }

        ChargeSearch(dictionaryCount);
        value = default;
        return false;
    }

    /// <summary>Counts a search through many dictionaries: a step for every sixteen.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ChargeSearch(int searched)
    {
        if (searched >= 16)
        {
            Charge(searched / 16);
        }
    }

    /// <summary>The dictionary on the stack that holds <paramref name="key"/>, from the top, or -1.</summary>
    public int Where(in PsObject key)
    {
        PsObject k = key.Type == PsType.String ? NameObject(key.StringSpan) : key;
        for (int i = dictionaryCount - 1; i >= 0; i--)
        {
            if (dictionaries[i].AsDictionary.Entries.ContainsKey(k))
            {
                ChargeSearch(dictionaryCount - i);
                return i;
            }
        }

        ChargeSearch(dictionaryCount);
        return -1;
    }

    public ref PsObject DictionaryAt(int index)
    {
        return ref dictionaries[index];
    }

    public PsDictionary CurrentDictionary => dictionaries[dictionaryCount - 1].AsDictionary;

    public PsError Begin(in PsObject dictionary)
    {
        if (dictionaryCount >= limits.MaxDictionaryStack)
        {
            return PsError.DictStackOverflow;
        }

        if (dictionaryCount == dictionaries.Length)
        {
            Array.Resize(ref dictionaries, dictionaries.Length * 2);
        }

        dictionaries[dictionaryCount++] = dictionary;
        return PsError.None;
    }

    /// <summary>Pops the top dictionary; the three permanent ones stay.</summary>
    public PsError End()
    {
        if (dictionaryCount <= 3)
        {
            return PsError.DictStackUnderflow;
        }

        dictionaries[--dictionaryCount] = default;
        return PsError.None;
    }

    /// <summary>Pops every dictionary above the three permanent ones.</summary>
    public void ClearDictionaryStack()
    {
        while (dictionaryCount > 3)
        {
            dictionaries[--dictionaryCount] = default;
        }
    }

    /// <summary>
    /// Whether <paramref name="key"/> can be a dictionary key (PLRM 3.3.9): null cannot (<c>typecheck</c>), and a string
    /// must be readable to be made a name (<c>invalidaccess</c>).
    /// </summary>
    public static PsError CheckKey(in PsObject key)
    {
        return key.Type switch
        {
            PsType.Null => PsError.TypeCheck,
            PsType.String when key.Access >= PsAccess.ExecuteOnly => PsError.InvalidAccess,
            _ => PsError.None,
        };
    }

    /// <summary>A dictionary key: strings become names (PLRM 3.3.9).</summary>
    public PsObject Key(in PsObject key)
    {
        return key.Type == PsType.String ? NameObject(key.StringSpan) : key;
    }

    /// <summary>
    /// Puts <paramref name="key"/> and <paramref name="value"/> into <paramref name="dictionary"/>, as <c>def</c> and <c>put</c> do:
    /// a snapshot is taken first when a <c>save</c> needs one, and a local value may not go into a global dictionary.
    /// </summary>
    public PsError Store(PsDictionary dictionary, in PsObject key, in PsObject value)
    {
        PsError keyError = CheckKey(key);
        if (keyError != PsError.None)
        {
            return keyError;
        }

        if (dictionary.Global && (IsLocal(key) || IsLocal(value)))
        {
            return PsError.InvalidAccess;
        }

        PsObject k = Key(key);
        if (k.Type == PsType.Real && double.IsNaN(k.RealValue))
        {
            return PsError.UndefinedResult;
        }

        BeforeWrite(dictionary);
        if (dictionary.Entries.TryAdd(k, value))
        {
            Allocate(64, dictionary.Global);
        }
        else
        {
            dictionary.Entries[k] = value;
        }

        return PsError.None;
    }

    public PsError Undefine(PsDictionary dictionary, in PsObject key)
    {
        PsObject k = Key(key);
        if (dictionary.Entries.ContainsKey(k))
        {
            BeforeWrite(dictionary);
            dictionary.Entries.Remove(k);
        }

        return PsError.None;
    }

    private static bool IsLocal(in PsObject o)
    {
        return o.Composite is { Global: false } || (o.Type == PsType.Save);
    }

    public PsObject? GetDictionaryValue(PsDictionary dictionary, string key)
    {
        return dictionary.Entries.TryGetValue(NameObject(key), out PsObject value) ? value : null;
    }

    public bool TryGetDictionaryValue(PsDictionary dictionary, in PsObject key, out PsObject value)
    {
        return dictionary.Entries.TryGetValue(Key(key), out value);
    }

    private void PutDictionaryValue(PsDictionary dictionary, string key, in PsObject value)
    {
        BeforeWrite(dictionary);
        dictionary.Entries[NameObject(key)] = value;
    }

    // ----- objects and memory -----

    public PsObject NameObject(string text, bool executable = false)
    {
        return PsObject.Name(Names.Get(text), executable);
    }

    public PsObject NameObject(ReadOnlySpan<byte> bytes, bool executable = false)
    {
        // Looking a name up reads all of it.
        if (bytes.Length > 64)
        {
            Charge(bytes.Length / 16);
        }

        int before = Names.Count;
        PsName name = Names.Get(bytes);
        if (Names.Count != before)
        {
            Allocate(bytes.Length + 48, global: true);
        }

        return PsObject.Name(name, executable);
    }

    /// <summary>A new string of <paramref name="length"/> zero bytes in the current VM.</summary>
    public PsObject NewString(int length)
    {
        Allocate(length + 32L);
        return PsObject.String(new PsString(new byte[length], GlobalAllocation, SaveLevel), 0, length);
    }

    public PsObject MakeString(ReadOnlySpan<byte> bytes)
    {
        Allocate(bytes.Length + 32L);
        return PsObject.String(new PsString(bytes.ToArray(), GlobalAllocation, SaveLevel), 0, bytes.Length);
    }

    public PsObject MakeString(string text)
    {
        return MakeString(Encoding.Latin1.GetBytes(text));
    }

    /// <summary>A new array of <paramref name="length"/> nulls in the current VM.</summary>
    public PsObject NewArray(int length)
    {
        Allocate((length * 24L) + 32);
        return PsObject.Array(new PsArray(new PsObject[length], GlobalAllocation, SaveLevel), 0, length);
    }

    public PsObject MakeArray(ReadOnlySpan<PsObject> items)
    {
        Allocate((items.Length * 24L) + 32);
        return PsObject.Array(new PsArray(items.ToArray(), GlobalAllocation, SaveLevel), 0, items.Length);
    }

    public PsObject NewDictionary(int capacity)
    {
        return PsObject.Dictionary(NewDictionaryStorage(capacity));
    }

    private PsDictionary NewDictionaryStorage(int capacity)
    {
        // About what a preallocated entry takes: its key, value and bucket.
        Allocate(64 + (Math.Min(capacity, 1024) * 64L));
        return new PsDictionary(capacity, GlobalAllocation, SaveLevel);
    }

    /// <summary>Counts <paramref name="bytes"/> made in the current VM against <see cref="PostScriptLimits.MaxMemory"/>.</summary>
    public void Allocate(long bytes)
    {
        Allocate(bytes, GlobalAllocation);
    }

    public void Allocate(long bytes, bool global)
    {
        if (global)
        {
            globalMemory += bytes;
        }
        else
        {
            localMemory += bytes;
        }

        if (localMemory + globalMemory > limits.MaxMemory)
        {
            throw new PdfLimitException(nameof(PostScriptLimits.MaxMemory), $"The PostScript program made more than {limits.MaxMemory:N0} bytes.");
        }
    }

    /// <summary>Gives back bytes of global VM that are no longer held.</summary>
    public void Release(long bytes)
    {
        globalMemory -= bytes;
    }

    /// <summary>Counts <paramref name="units"/> steps of work against <see cref="PostScriptLimits.MaxSteps"/>.</summary>
    public void Charge(long units)
    {
        // Compared before adding, so a job without a limit (long.MaxValue) does not wrap around; unsigned, so that a negative
        // amount, which only an overflow could give, ends the job rather than giving steps back.
        bool tooMany = (ulong)units > (ulong)Math.Max(0, limits.MaxSteps - steps);
        steps = tooMany ? limits.MaxSteps : steps + units;
        if (tooMany)
        {
            throw new PdfLimitException(nameof(PostScriptLimits.MaxSteps), $"The PostScript program ran more than {limits.MaxSteps:N0} steps.");
        }

        if (steps >= nextCancelCheck)
        {
            nextCancelCheck = steps + CancelCheckInterval;
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>The bytes <see cref="PostScriptLimits.MaxMemory"/> leaves for data made outside the VM for a while.</summary>
    private long MemoryLeft => Math.Min(limits.MaxMemory - localMemory - globalMemory, Array.MaxLength);

    /// <inheritdoc cref="MemoryLeft"/>
    public long MemoryAvailable => MemoryLeft;

    /// <summary>
    /// Before <paramref name="bytes"/> are copied for work that keeps them until it ends (a font being converted): counts
    /// the work, and stops the job when the copies so far, <paramref name="total"/>, would pass the memory left. Objects of a
    /// program share their strings, so a small program can ask for many copies of a large one.
    /// </summary>
    private void Reserve(ref long total, long bytes)
    {
        Charge(1 + (bytes / 16));
        total += bytes;
        if (total > MemoryLeft)
        {
            throw new PdfLimitException(nameof(PostScriptLimits.MaxMemory), $"The PostScript program made more than {limits.MaxMemory:N0} bytes.");
        }
    }

    public PostScriptLimits Limits => limits;

    /// <summary>
    /// Before an array's or dictionary's contents change: when a <c>save</c> made since the object was made (or last saved)
    /// is open, the contents are copied once into that save's record, so <c>restore</c> can put them back. Global VM and
    /// strings are never restored (PLRM 3.7.3).
    /// </summary>
    public void BeforeWrite(PsComposite composite)
    {
        composite.Version++;
        if (composite.Global || composite.SnapshotLevel >= SaveLevel)
        {
            return;
        }

        SaveRecord record = saves[^1];
        object contents;
        long size;
        switch (composite)
        {
            case PsArray array:
                contents = array.Items.Clone();
                size = (array.Items.Length * 24L) + 32;
                break;
            case PsDictionary dictionary:
                contents = new Dictionary<PsObject, PsObject>(dictionary.Entries, PsKeyComparer.Instance);
                size = (dictionary.Count * 64L) + 64;
                break;
            case PsGState gstate:
                contents = gstate.State;
                size = 512;
                break;
            default:
                return;
        }

        Charge(size / 64);
        Allocate(size, global: false);
        record.Snapshots.Add(new Snapshot(composite, contents, composite.SnapshotLevel, (composite as PsDictionary)?.Access ?? PsAccess.Unlimited));
        composite.SnapshotLevel = SaveLevel;
    }

    // ----- save and restore -----

    public PsError Save(out PsObject save)
    {
        save = default;
        if (SaveLevel >= limits.MaxNesting)
        {
            return PsError.LimitCheck;
        }

        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        SaveLevel++;
        PsSave saveObject = new(SaveLevel, ++nextSaveId);
        saves.Add(new SaveRecord(saveObject, localMemory, GlobalAllocation));
        SaveGraphics(SaveLevel);
        save = PsObject.Save(saveObject);
        return PsError.None;
    }

    /// <summary>
    /// Restores local VM to the state of <paramref name="save"/>: arrays and dictionaries get their contents back, objects made
    /// since are dropped (their memory given back) and the allocation mode is as it was. Fails with <c>invalidrestore</c>
    /// when the save is no longer valid or a stack still holds a local object made since (PLRM 3.7.3, restore in 8.2): the
    /// execution stack included, with strings being run, files reading strings and the entries a dictionary forall walks.
    /// </summary>
    public PsError Restore(PsSave save)
    {
        PsError error = CanRestore(save);
        if (error != PsError.None)
        {
            return error;
        }

        PsLeftDevice? left = null;
        if (graphicsStack.FindLastIndex(e => e.SaveLevel == save.Level) is >= 0 and int kept)
        {
            error = LeaveDevice(graphicsStack[kept].State, out left);
            if (error == PsError.None && left is not null)
            {
                // Its EndPage procedure is the program's, and may have restored this save itself or left something new.
                error = CanRestore(save);
            }

            if (error != PsError.None)
            {
                return error;
            }
        }

        for (int i = saves.Count - 1; i >= save.Level - 1; i--)
        {
            SaveRecord record = saves[i];
            for (int k = record.Snapshots.Count - 1; k >= 0; k--)
            {
                Snapshot snapshot = record.Snapshots[k];
                switch (snapshot.Composite)
                {
                    case PsArray array:
                        ((PsObject[])snapshot.Contents).CopyTo(array.Items, 0);
                        break;
                    case PsDictionary dictionary:
                        dictionary.Reset((Dictionary<PsObject, PsObject>)snapshot.Contents);
                        dictionary.Access = snapshot.Access;
                        break;
                    case PsGState gstate:
                        gstate.State = (PsGraphicsState)snapshot.Contents;
                        break;
                }

                snapshot.Composite.SnapshotLevel = snapshot.PreviousLevel;
                snapshot.Composite.Version++;
            }

            record.Save.Valid = false;
            if (i == save.Level - 1)
            {
                localMemory = record.LocalMemory;
                GlobalAllocation = record.GlobalAllocation;
            }

            saves.RemoveAt(i);
        }

        CloseNewFilters(save.Level);
        DropBitmapFonts(save.Level);
        DropDerivedFonts(save.Level);
        SaveLevel = save.Level - 1;
        RestoreGraphics(save.Level);
        return ReturnToDevice(left);
    }

    private PsError CanRestore(PsSave save)
    {
        if (!save.Valid || save.Level > SaveLevel || saves[save.Level - 1].Save != save)
        {
            return PsError.InvalidRestore;
        }

        // Everything the stacks hold is looked at, which a loop of saves over a deep stack would do without end.
        // Frames are large, so each counts for more than an operand does.
        Charge(((operandCount + dictionaryCount) / 64) + (frameCount / 8));
        if (HoldsNewer(operands.AsSpan(0, operandCount), save.Level) || HoldsNewer(dictionaries.AsSpan(0, dictionaryCount), save.Level))
        {
            return PsError.InvalidRestore;
        }

        for (int i = 0; i < frameCount; i++)
        {
            ref ExecFrame f = ref frames[i];
            Charge((f.Items?.Length ?? 0) / 64);
            if (IsNewer(f.Target, save.Level) || IsNewer(f.Proc, save.Level) || (f.Items is not null && HoldsNewer(f.Items, save.Level)))
            {
                return PsError.InvalidRestore;
            }
        }

        return PsError.None;
    }

    private static bool HoldsNewer(ReadOnlySpan<PsObject> objects, int level)
    {
        foreach (PsObject o in objects)
        {
            if (IsNewer(o, level))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="o"/> is a local composite object (save objects included, PLRM 3.3.1) made at or after save level <paramref name="level"/>.</summary>
    private static bool IsNewer(in PsObject o, int level)
    {
        if (o.Type == PsType.Save)
        {
            return o.AsSave.Level >= level;
        }

        // A file reading a string holds on to the string (an executed string runs as such a file).
        if (o.Type == PsType.File)
        {
            if (o.AsFile.Source.Type != PsType.Null && IsNewer(o.AsFile.Source, level))
            {
                return true;
            }
        }

        return o.Composite is { Global: false } c && c.SaveLevel >= level;
    }

    // ----- text -----

    /// <summary>The most characters <see cref="Describe"/> gives, "..." included.</summary>
    public const int MaxDescriptionLength = 200;

    /// <summary>
    /// An object as <c>==</c> writes it, for error messages: cut to <see cref="MaxDescriptionLength"/> characters, ending
    /// with "...", when it is longer.
    /// </summary>
    public static string Describe(in PsObject o)
    {
        StringBuilder text = new();
        if (!WriteSyntax(text, o, 0, MaxDescriptionLength, null) || text.Length > MaxDescriptionLength)
        {
            text.Length = MaxDescriptionLength - 3;
            text.Append("...");
        }

        return text.ToString();
    }

    /// <summary>The operand stack as <c>==</c> would write each object, bottom first, separated by spaces.</summary>
    public string DescribeStack()
    {
        StringBuilder text = new();
        for (int i = 0; i < operandCount; i++)
        {
            if (i > 0)
            {
                text.Append(' ');
            }

            if (!WriteSyntax(text, operands[i], 0, limits.MaxStringLength, this))
            {
                throw new PdfLimitException(nameof(PostScriptLimits.MaxStringLength), $"The operand stack is longer than {limits.MaxStringLength:N0} characters as text.");
            }
        }

        return text.ToString();
    }

    private record struct Snapshot(PsComposite Composite, object Contents, int PreviousLevel, PsAccess Access);

    private sealed record SaveRecord(PsSave Save, long LocalMemory, bool GlobalAllocation)
    {
        public List<Snapshot> Snapshots { get; } = [];
    }

    private struct ExecFrame
    {
        public FrameKind Kind;
        public PsObject Target;
        public PsObject Proc;
        public int Index;
        public long Count;
        public double Current;
        public double Increment;
        public double Limit;
        public PsObject[]? Items;
    }
}
