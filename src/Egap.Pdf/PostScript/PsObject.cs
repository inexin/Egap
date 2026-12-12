using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Egap.Pdf.PostScript;

/// <summary>The type of a PostScript object (PLRM 3.3), as <c>type</c> names it.</summary>
internal enum PsType : byte
{
    Null,
    Boolean,
    Integer,
    Real,
    Name,
    String,
    Array,
    PackedArray,
    Dictionary,
    Operator,
    Mark,
    File,
    Save,
    FontId,
    GState,
}

/// <summary>The access of an array, packed array, string, dictionary or file (PLRM 3.3.2), from most to least allowed.</summary>
internal enum PsAccess : byte
{
    Unlimited,
    ReadOnly,
    ExecuteOnly,
    None,
}

/// <summary>
/// A PostScript object: its type, literal or executable attribute, access (for arrays, packed arrays, strings and files) and
/// value. Simple objects hold their value; composite objects refer to shared storage, with arrays and strings a window
/// (start and length) onto it, so <c>dup</c> and <c>getinterval</c> share values as the language requires.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct PsObject
{
    private const byte ExecutableBit = 1;
    private const int AccessShift = 1;

    private readonly object? reference;
    private readonly long value;
    private readonly byte flags;

    private PsObject(PsType type, byte flags, long value, object? reference)
    {
        Type = type;
        this.flags = flags;
        this.value = value;
        this.reference = reference;
    }

    /// <summary>The null object.</summary>
    public static PsObject Null => default;

    /// <summary>The mark object.</summary>
    public static PsObject Mark => new(PsType.Mark, 0, 0, null);

    public PsType Type { get; }

    public bool IsExecutable => (flags & ExecutableBit) != 0;

    /// <summary>The access of an array, packed array, string or file; a dictionary keeps its own in <see cref="PsDictionary.Access"/>.</summary>
    public PsAccess Access => Type == PsType.Dictionary ? AsDictionary.Access : (PsAccess)(flags >> AccessShift);

    public bool IsNumber => Type is PsType.Integer or PsType.Real;

    public bool BooleanValue => value != 0;

    public int IntegerValue => (int)value;

    public double RealValue => BitConverter.Int64BitsToDouble(value);

    /// <summary>An integer's or a real's value as a double.</summary>
    public double NumberValue => Type == PsType.Integer ? (int)value : BitConverter.Int64BitsToDouble(value);

    /// <summary>Where an array's or string's window starts in its storage.</summary>
    public int Start => (int)value;

    /// <summary>The length of an array's or string's window.</summary>
    public int Length => (int)(value >> 32);

    public PsName AsName => Unsafe.As<PsName>(reference!);

    public PsString AsString => Unsafe.As<PsString>(reference!);

    public PsArray AsArray => Unsafe.As<PsArray>(reference!);

    public PsDictionary AsDictionary => Unsafe.As<PsDictionary>(reference!);

    public PsOperator AsOperator => Unsafe.As<PsOperator>(reference!);

    public PsFile AsFile => Unsafe.As<PsFile>(reference!);

    public PsSave AsSave => Unsafe.As<PsSave>(reference!);

    /// <summary>The storage of a composite object (string, array, packed array or dictionary), or null.</summary>
    public PsComposite? Composite => reference as PsComposite;

    /// <summary>The referenced object, for identity comparisons.</summary>
    public object? Reference => reference;

    /// <summary>A string's bytes in view.</summary>
    public Span<byte> StringSpan => AsString.Bytes.AsSpan(Start, Length);

    /// <summary>An array's or packed array's elements in view.</summary>
    public Span<PsObject> ArraySpan => AsArray.Items.AsSpan(Start, Length);

    public static PsObject Boolean(bool b)
    {
        return new(PsType.Boolean, 0, b ? 1 : 0, null);
    }

    public static PsObject Integer(int i)
    {
        return new(PsType.Integer, 0, i, null);
    }

    /// <summary>A font identifier, the value of a font's FID entry.</summary>
    public static PsObject FontId(int id)
    {
        return new(PsType.FontId, 0, id, null);
    }

    /// <summary>A real, rounded to single precision as PostScript reals are.</summary>
    public static PsObject Real(double r)
    {
        return new(PsType.Real, 0, BitConverter.DoubleToInt64Bits((float)r), null);
    }

    public static PsObject Name(PsName name, bool executable = false)
    {
        return new(PsType.Name, executable ? ExecutableBit : (byte)0, 0, name);
    }

    public static PsObject String(PsString storage, int start, int length, bool executable = false, PsAccess access = PsAccess.Unlimited)
    {
        return new(PsType.String, Flags(executable, access), Window(start, length), storage);
    }

    public static PsObject Array(PsArray storage, int start, int length, bool executable = false, PsAccess access = PsAccess.Unlimited)
    {
        return new(PsType.Array, Flags(executable, access), Window(start, length), storage);
    }

    public static PsObject PackedArray(PsArray storage, int start, int length, bool executable = false)
    {
        return new(PsType.PackedArray, Flags(executable, PsAccess.ReadOnly), Window(start, length), storage);
    }

    public static PsObject Dictionary(PsDictionary dictionary)
    {
        return new(PsType.Dictionary, 0, 0, dictionary);
    }

    public static PsObject Operator(PsOperator op)
    {
        return new(PsType.Operator, ExecutableBit, 0, op);
    }

    public static PsObject File(PsFile file, bool executable = false, PsAccess access = PsAccess.Unlimited)
    {
        return new(PsType.File, Flags(executable, access), 0, file);
    }

    public static PsObject Save(PsSave save)
    {
        return new(PsType.Save, 0, 0, save);
    }

    public static PsObject GState(PsGState gstate)
    {
        return new(PsType.GState, 0, 0, gstate);
    }

    /// <summary>A copy with the executable attribute set or cleared.</summary>
    public PsObject WithExecutable(bool executable)
    {
        return new(Type, (byte)((flags & ~ExecutableBit) | (executable ? ExecutableBit : 0)), value, reference);
    }

    /// <summary>A copy of an array, packed array, string or file object with another access.</summary>
    public PsObject WithAccess(PsAccess access)
    {
        return new(Type, (byte)((flags & ExecutableBit) | ((int)access << AccessShift)), value, reference);
    }

    /// <summary>A copy of an array, packed array or string object viewing <paramref name="length"/> elements from <paramref name="index"/> of this one.</summary>
    public PsObject Interval(int index, int length)
    {
        return new(Type, flags, Window(Start + index, length), reference);
    }

    /// <summary>
    /// Equality as <c>eq</c> sees it (PLRM 8.2, <c>eq</c>): numbers by value, strings by contents, names and strings
    /// interchangeably by their text, other composite objects by identity.
    /// </summary>
    public bool PsEquals(in PsObject other)
    {
        if (IsNumber && other.IsNumber)
        {
            return Type == PsType.Integer && other.Type == PsType.Integer ? IntegerValue == other.IntegerValue : NumberValue == other.NumberValue;
        }

        switch (Type)
        {
            case PsType.String when other.Type == PsType.String:
                return StringSpan.SequenceEqual(other.StringSpan);
            case PsType.String when other.Type == PsType.Name:
                return StringSpan.SequenceEqual(other.AsName.Bytes);
            case PsType.Name when other.Type == PsType.String:
                return AsName.Bytes.AsSpan().SequenceEqual(other.StringSpan);
        }

        if (Type != other.Type)
        {
            return false;
        }

        return Type switch
        {
            PsType.Null or PsType.Mark => true,
            PsType.Boolean or PsType.FontId => value == other.value,
            PsType.Array or PsType.PackedArray => ReferenceEquals(reference, other.reference) && value == other.value,
            _ => ReferenceEquals(reference, other.reference),
        };
    }

    public override string ToString()
    {
        return Type switch
        {
            PsType.Integer => IntegerValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
            PsType.Real => PsFormat.Real(RealValue),
            PsType.Name => (IsExecutable ? "" : "/") + AsName,
            PsType.String => "(" + Encoding.Latin1.GetString(StringSpan) + ")",
            _ => Type.ToString(),
        };
    }

    private static byte Flags(bool executable, PsAccess access)
    {
        return (byte)((executable ? ExecutableBit : 0) | ((int)access << AccessShift));
    }

    private static long Window(int start, int length)
    {
        return (uint)start | ((long)length << 32);
    }
}

/// <summary>The storage of a composite object: which VM it is in, and the save level it was made at.</summary>
internal abstract class PsComposite
{
    protected PsComposite(bool global, int saveLevel)
    {
        Global = global;
        SaveLevel = saveLevel;
        SnapshotLevel = saveLevel;
    }

    /// <summary>Whether the object is in global VM, which <c>restore</c> leaves alone.</summary>
    public bool Global { get; }

    /// <summary>The save level when the object was made; <c>restore</c> to that level or below discards it.</summary>
    public int SaveLevel { get; }

    /// <summary>The save level of the newest snapshot of the contents, so a later change at that level needs no other.</summary>
    public int SnapshotLevel { get; set; }
}

/// <summary>A string's bytes.</summary>
internal sealed class PsString(byte[] bytes, bool global, int saveLevel) : PsComposite(global, saveLevel)
{
    public byte[] Bytes { get; } = bytes;
}

/// <summary>An array's or packed array's elements.</summary>
internal sealed class PsArray(PsObject[] items, bool global, int saveLevel) : PsComposite(global, saveLevel)
{
    public PsObject[] Items { get; } = items;
}

/// <summary>A dictionary: its entries, by key as <see cref="PsKeyComparer"/> compares them, and its access.</summary>
internal sealed class PsDictionary : PsComposite
{
    public PsDictionary(int capacity, bool global, int saveLevel)
        : base(global, saveLevel)
    {
        Capacity = Math.Max(capacity, 0);
        Entries = new Dictionary<PsObject, PsObject>(Math.Min(Capacity, 1024), PsKeyComparer.Instance);
    }

    public Dictionary<PsObject, PsObject> Entries { get; private set; }

    /// <summary>The capacity <c>dict</c> asked for; Level 2 and later dictionaries grow past it.</summary>
    public int Capacity { get; set; }

    public PsAccess Access { get; set; }

    public int Count => Entries.Count;

    /// <summary>Replaces every entry, for <c>restore</c>.</summary>
    public void Reset(Dictionary<PsObject, PsObject> entries)
    {
        Entries = entries;
    }
}

/// <summary>
/// Dictionary keys (PLRM 3.3.9): names by identity, strings already turned into names by the caller, integers and reals by
/// value with an integral real the same key as the integer, other objects by identity.
/// </summary>
internal sealed class PsKeyComparer : IEqualityComparer<PsObject>
{
    public static PsKeyComparer Instance { get; } = new();

    public bool Equals(PsObject x, PsObject y)
    {
        if (x.Type == PsType.Name && y.Type == PsType.Name)
        {
            return ReferenceEquals(x.Reference, y.Reference);
        }

        if (x.IsNumber && y.IsNumber)
        {
            return x.NumberValue.Equals(y.NumberValue);
        }

        return x.Type == y.Type && x.PsEquals(y);
    }

    public int GetHashCode(PsObject obj)
    {
        return obj.Type switch
        {
            PsType.Name => obj.AsName.Hash,
            PsType.Integer or PsType.Real => obj.NumberValue.GetHashCode(),
            PsType.Boolean => obj.BooleanValue ? 1 : 2,
            PsType.Null => 3,
            PsType.Mark => 4,
            PsType.FontId => obj.IntegerValue,
            PsType.String => HashBytes(obj.StringSpan),
            _ => obj.Reference is null ? 0 : RuntimeHelpers.GetHashCode(obj.Reference) ^ obj.Start,
        };
    }

    private static int HashBytes(ReadOnlySpan<byte> bytes)
    {
        HashCode hash = default;
        hash.AddBytes(bytes);
        return hash.ToHashCode();
    }
}

/// <summary>A name: its bytes, interned by <see cref="PsNameTable"/> so equal names are the same object.</summary>
internal sealed class PsName
{
    public PsName(byte[] bytes, int hash)
    {
        Bytes = bytes;
        Hash = hash;
    }

    public byte[] Bytes { get; }

    /// <summary>The hash of the bytes, worked out once, for dictionary lookups.</summary>
    public int Hash { get; }

    public override string ToString()
    {
        return Encoding.Latin1.GetString(Bytes);
    }
}

/// <summary>The interned names of one interpreter.</summary>
internal sealed class PsNameTable
{
    private PsName?[] slots = new PsName?[1024];
    private int count;

    public int Count => count;

    public PsName Get(string text)
    {
        return Get(Encoding.Latin1.GetBytes(text));
    }

    public PsName Get(ReadOnlySpan<byte> bytes)
    {
        int mask = slots.Length - 1;
        int hash = Hash(bytes);
        int i = hash & mask;
        while (slots[i] is { } name)
        {
            if (name.Hash == hash && name.Bytes.AsSpan().SequenceEqual(bytes))
            {
                return name;
            }

            i = (i + 1) & mask;
        }

        PsName made = new(bytes.ToArray(), hash);
        slots[i] = made;
        if (++count * 2 > slots.Length)
        {
            Grow();
        }

        return made;
    }

    private void Grow()
    {
        PsName?[] old = slots;
        slots = new PsName?[old.Length * 2];
        int mask = slots.Length - 1;
        foreach (PsName? name in old)
        {
            if (name is null)
            {
                continue;
            }

            int i = name.Hash & mask;
            while (slots[i] is not null)
            {
                i = (i + 1) & mask;
            }

            slots[i] = name;
        }
    }

    private static int Hash(ReadOnlySpan<byte> bytes)
    {
        uint h = 2166136261;
        foreach (byte b in bytes)
        {
            h = (h ^ b) * 16777619;
        }

        return (int)(h & 0x7fffffff);
    }
}

/// <summary>What an operator returns: <see cref="None"/> when it succeeded, else the PostScript error it raises.</summary>
internal enum PsError : byte
{
    None,
    ConfigurationError,
    DictFull,
    DictStackOverflow,
    DictStackUnderflow,
    ExecStackOverflow,
    Interrupt,
    InvalidAccess,
    InvalidExit,
    InvalidFileAccess,
    InvalidFont,
    InvalidRestore,
    IOError,
    LimitCheck,
    NoCurrentPoint,
    RangeCheck,
    StackOverflow,
    StackUnderflow,
    SyntaxError,
    Timeout,
    TypeCheck,
    Undefined,
    UndefinedFileName,
    UndefinedResource,
    UndefinedResult,
    UnmatchedMark,
    Unregistered,
    VMError,
}

/// <summary>An operator: its name and what it does.</summary>
internal sealed class PsOperator(PsName name, Func<PostScriptInterpreter, PsError> run)
{
    public PsName Name { get; } = name;

    public Func<PostScriptInterpreter, PsError> Run { get; } = run;

    public override string ToString()
    {
        return "--" + Name + "--";
    }
}

/// <summary>
/// A file: the program, a string being executed, or the standard output that <c>print</c> and <c>=</c> write to. Files read
/// only bytes in memory; there is no disk access.
/// </summary>
internal sealed class PsFile
{
    private PostScriptScanner? scanner;

    /// <summary>A file reading <paramref name="data"/>.</summary>
    public PsFile(ReadOnlyMemory<byte> data, bool isProgram)
    {
        Data = data;
        IsProgram = isProgram;
        CanRead = true;
    }

    /// <summary>A file writing to <paramref name="output"/>.</summary>
    public PsFile(StringBuilder output)
    {
        Output = output;
        CanWrite = true;
    }

    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>The string whose bytes the file reads, when it reads one: a restore must not drop it while the file is in use.</summary>
    public PsObject Source { get; init; }

    /// <summary>Where the next byte is read from.</summary>
    public int Position { get; set; }

    /// <summary>Whether this is the job's program, which <c>exit</c> may not leave.</summary>
    public bool IsProgram { get; }

    public bool CanRead { get; }

    public bool CanWrite { get; }

    public bool Closed { get; set; }

    public StringBuilder? Output { get; }

    public int Available => Closed ? 0 : Data.Length - Position;

    /// <summary>For the file <c>eexec</c> decrypts: the file the ciphertext is read from.</summary>
    public PsFile? EexecSource { get; init; }

    /// <summary>For the file <c>eexec</c> decrypts: where in the source each decrypted byte's ciphertext ends.</summary>
    public int[]? EexecMap { get; init; }

    /// <summary>For the file <c>eexec</c> decrypts: the dictionary stack depth below the <c>systemdict</c> it began.</summary>
    public int EexecDictionaries { get; init; }

    /// <summary>Whether the end of an <c>eexec</c> section was dealt with.</summary>
    public bool EexecFinished { get; set; }

    /// <summary>The scanner reading tokens from this file, sharing its position.</summary>
    public PostScriptScanner Scanner(int maxString)
    {
        scanner ??= new PostScriptScanner(Data) { MaxStringLength = maxString };
        scanner.Position = Position;
        return scanner;
    }

    /// <summary>The next byte, or -1 at the end.</summary>
    public int ReadByte()
    {
        if (Closed || Position >= Data.Length)
        {
            return -1;
        }

        return Data.Span[Position++];
    }
}

/// <summary>A <c>save</c> snapshot: its level and whether it is still valid.</summary>
internal sealed class PsSave(int level, long id)
{
    public int Level { get; } = level;

    public long Id { get; } = id;

    public bool Valid { get; set; } = true;
}

/// <summary>Number formatting as <c>cvs</c> and <c>=</c> write it.</summary>
internal static class PsFormat
{
    /// <summary>
    /// A real the way <c>cvs</c> and <c>=</c> write one. The PLRM leaves the form to the implementation; this is the one printers
    /// and other interpreters use, six significant digits as C's <c>%g</c> gives them, with ".0" added to a whole number so
    /// it still reads as a real: 0.333333, 1.5e-05, 1e+30, 3.0.
    /// </summary>
    public static string Real(double value)
    {
        float f = (float)value;
        if (float.IsNaN(f))
        {
            return "nan";
        }

        if (float.IsInfinity(f))
        {
            return f > 0 ? "inf" : "-inf";
        }

        if (f == 0)
        {
            return "0.0";
        }

        double v = f;
        string scientific = v.ToString("E5", System.Globalization.CultureInfo.InvariantCulture);
        int exponent = int.Parse(scientific.AsSpan(scientific.IndexOf('E', StringComparison.Ordinal) + 1), System.Globalization.CultureInfo.InvariantCulture);
        if (exponent is < -4 or >= 6)
        {
            string mantissa = scientific[..scientific.IndexOf('E', StringComparison.Ordinal)].TrimEnd('0').TrimEnd('.');
            return mantissa + "e" + (exponent < 0 ? "-" : "+") + Math.Abs(exponent).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        }

        string text = v.ToString("F" + (5 - exponent).ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
        if (text.Contains('.', StringComparison.Ordinal))
        {
            text = text.TrimEnd('0');
        }

        return text.EndsWith('.') ? text + "0" : text.Contains('.', StringComparison.Ordinal) ? text : text + ".0";
    }
}
