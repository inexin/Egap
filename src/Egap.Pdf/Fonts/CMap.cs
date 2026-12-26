using System.Runtime.InteropServices;
using System.Text;

using Egap.Pdf.PostScript;

namespace Egap.Pdf.Fonts;

/// <summary>
/// A CMap (9.7.5, 9.10.3 and Adobe Technical Note 5014): codespace ranges that split byte strings into codes, and maps from
/// codes to CIDs (an encoding CMap) or to Unicode text (a ToUnicode CMap). Both kinds are read by one lenient parser; what a
/// file gets wrong is skipped, not thrown.
/// </summary>
internal sealed class CMap
{
    /// <summary>The most mappings one CMap may hold, against files that declare huge ranges.</summary>
    private const int MaxMappings = 1 << 20;

    /// <summary>
    /// The most codespace ranges one CMap may hold: each code is tried against all of them, and Adobe's own hold a handful.
    /// </summary>
    private const int MaxCodespaces = 256;

    /// <summary>The most bfranges looked through one by one; most ToUnicode maps hold fewer.</summary>
    private const int WalkedRanges = 128;

    private const int MaxCid = ushort.MaxValue;

    /// <summary>How many operands of a block are gathered before its mappings are read: a multiple of two and of three.</summary>
    private const int ReadAt = 3072;

    private readonly List<(byte[] Low, byte[] High)> codespaces = [];
    private readonly Dictionary<(int Length, int Code), int> cids = [];
    private readonly List<(int Length, int Low, int High, int Cid)> cidRanges = [];
    private readonly Dictionary<(int Length, int Code), string> unicode = [];
    private readonly List<(int Length, uint Low, uint High, string Start)> unicodeRanges = [];
    private CMap? parent;
    private (int Length, int Low, int High, int Cid)[]? sortedRanges;

    /// <summary>The bfranges of one code length (0 for every length) cut into pieces that do not overlap, made when first asked.</summary>
    private (uint Low, uint High, int Range)[]?[]? segments;

    /// <summary>The CMap's name, from <c>/CMapName</c>, when it gives one.</summary>
    public string? Name { get; private set; }

    /// <summary>Whether the CMap writes vertically (<c>/WMode 1</c>).</summary>
    public bool IsVertical { get; private set; }

    /// <summary>The name of the CMap this one builds on (<c>usecmap</c>), when there is one.</summary>
    public string? UseCMap { get; private set; }

    /// <summary>Whether the CMap maps any code to Unicode.</summary>
    public bool HasUnicode => unicode.Count > 0 || unicodeRanges.Count > 0 || parent?.HasUnicode == true;

    /// <summary>Whether the CMap maps any code to a CID.</summary>
    public bool HasCids => cids.Count > 0 || cidRanges.Count > 0 || parent?.HasCids == true;

    /// <summary>The codespaces: this CMap's own, or those of the CMap it uses when it has none.</summary>
    private List<(byte[] Low, byte[] High)> Codespaces => codespaces.Count > 0 || parent is null ? codespaces : parent.Codespaces;

    /// <summary>Reads a CMap from its PostScript-like text; never throws.</summary>
    public static CMap Parse(ReadOnlyMemory<byte> data)
    {
        CMap map = new();
        map.Read(data);
        return map;
    }

    /// <summary>Puts the CMap this one uses (<c>usecmap</c>) under it: what this one does not map, the parent does.</summary>
    public void Include(CMap parent)
    {
        if (!ReferenceEquals(parent, this))
        {
            this.parent = parent;
        }
    }

    /// <summary>Reads a CMap in the packed form of tools/pack-cmaps.py; the name of the CMap it uses comes out apart.</summary>
    public static CMap FromPacked(byte[] packed, out string? use)
    {
        CMap map = new();
        int at = 1;
        map.IsVertical = PredefinedCMaps.Varint(packed, ref at) == 1;
        int nameLength = (int)PredefinedCMaps.Varint(packed, ref at);
        use = nameLength > 0 ? Encoding.UTF8.GetString(packed, at, nameLength) : null;
        at += nameLength;
        int spaces = (int)PredefinedCMaps.Varint(packed, ref at);
        for (int i = 0; i < spaces; i++)
        {
            int n = (int)PredefinedCMaps.Varint(packed, ref at);
            map.codespaces.Add((packed[at..(at + n)], packed[(at + n)..(at + (2 * n))]));
            at += 2 * n;
        }

        int ranges = (int)PredefinedCMaps.Varint(packed, ref at);
        int previousLength = 0, previousEnd = -1, previousCidEnd = -1;
        for (int i = 0; i < ranges; i++)
        {
            int n = (int)PredefinedCMaps.Varint(packed, ref at);
            if (n != previousLength)
            {
                previousEnd = -1;
            }

            int low = previousEnd + 1 + (int)PredefinedCMaps.Varint(packed, ref at);
            int high = low + (int)PredefinedCMaps.Varint(packed, ref at);
            int cid = previousCidEnd + 1 + (int)PredefinedCMaps.Zigzag(PredefinedCMaps.Varint(packed, ref at));
            map.cidRanges.Add((n, low, high, cid));
            (previousLength, previousEnd, previousCidEnd) = (n, high, cid + (high - low));
        }

        return map;
    }

    /// <summary>
    /// The next code in <paramref name="bytes"/> from <paramref name="offset"/> and how many bytes it takes: the shortest
    /// codespace range it falls in, as 9.7.6.2 says; bytes that match none are read as one code of the shortest length that
    /// has a range starting with a matching first byte, else as one byte.
    /// </summary>
    public (int Code, int Length) Next(ReadOnlySpan<byte> bytes, int offset)
    {
        List<(byte[] Low, byte[] High)> codespaces = Codespaces;
        if (codespaces.Count == 0)
        {
            return (bytes[offset], 1);
        }

        int code = 0;
        for (int length = 1; length <= 4 && offset + length <= bytes.Length; length++)
        {
            code = (code << 8) | bytes[offset + length - 1];
            foreach ((byte[] low, byte[] high) in codespaces)
            {
                if (low.Length == length && InRange(bytes.Slice(offset, length), low, high))
                {
                    return (code, length);
                }
            }
        }

        // Not in any range (9.7.6.3): take as many bytes as the shortest range whose first byte matches.
        byte first = bytes[offset];
        int fallback = codespaces.Where(c => first >= c.Low[0] && first <= c.High[0]).Select(c => c.Low.Length).DefaultIfEmpty(1).Min();
        fallback = Math.Min(fallback, bytes.Length - offset);
        int value = 0;
        for (int i = 0; i < fallback; i++)
        {
            value = (value << 8) | bytes[offset + i];
        }

        return (value, fallback);
    }

    /// <summary>How many bytes a code takes: the shortest codespace range holding its value, else <paramref name="fallback"/>.</summary>
    public int LengthOf(int code, int fallback)
    {
        List<(byte[] Low, byte[] High)> codespaces = Codespaces;
        Span<byte> bytes = stackalloc byte[4];
        for (int length = 1; length <= 4; length++)
        {
            if (length < 4 && (uint)code >= 1u << (8 * length))
            {
                continue;
            }

            for (int i = 0; i < length; i++)
            {
                bytes[i] = (byte)(code >> (8 * (length - 1 - i)));
            }

            foreach ((byte[] low, byte[] high) in codespaces)
            {
                if (low.Length == length && InRange(bytes[..length], low, high))
                {
                    return length;
                }
            }
        }

        return fallback;
    }

    /// <summary>The CID a code maps to, or null.</summary>
    public int? ToCid(int code, int length)
    {
        if (cids.TryGetValue((length, code), out int cid))
        {
            return cid;
        }


        // Ranges sorted by length and start, searched by halves: a predefined Unicode CMap holds thousands.
        (int Length, int Low, int High, int Cid)[] ranges = sortedRanges ??= [.. cidRanges.OrderBy(r => r.Length).ThenBy(r => r.Low)];
        int lo = 0, hi = ranges.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            (int l, int low, int high, int start) = ranges[mid];
            int order = l != length ? l.CompareTo(length) : code < low ? 1 : code > high ? -1 : 0;
            if (order == 0)
            {
                long found = (long)start + code - low;
                if (found is >= 0 and <= MaxCid)
                {
                    return (int)found;
                }

                break;
            }

            if (order > 0)
            {
                hi = mid - 1;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return parent?.ToCid(code, length);
    }

    /// <summary>
    /// The text a code maps to, or null. A ToUnicode map whose codes are longer or shorter than the font's (a common
    /// producer error) is still found by the code's value.
    /// </summary>
    public string? ToUnicode(int code, int length)
    {
        return Lookup(code, length) ?? Lookup(code, 0) ?? parent?.ToUnicode(code, length);
    }

    private string? Lookup(int code, int length)
    {
        if (length > 0 && unicode.TryGetValue((length, code), out string? text))
        {
            return text;
        }

        if (length == 0)
        {
            for (int l = 1; l <= 4; l++)
            {
                if (unicode.TryGetValue((l, code), out text))
                {
                    return text;
                }
            }
        }

        // The later of two ranges over a code wins. A few are walked; many are searched by halves.
        uint value = (uint)code;
        if (unicodeRanges.Count <= WalkedRanges)
        {
            for (int i = unicodeRanges.Count - 1; i >= 0; i--)
            {
                (int l, uint low, uint high, string start) = unicodeRanges[i];
                if ((length == 0 || l == length) && value >= low && value <= high)
                {
                    return Increment(start, value - low);
                }
            }

            return null;
        }

        (uint Low, uint High, int Range)[] pieces = (segments ??= new (uint, uint, int)[]?[5])[length] ??= Segments(length);
        int lo = 0, hi = pieces.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            (uint low, uint high, int range) = pieces[mid];
            if (value < low)
            {
                hi = mid - 1;
            }
            else if (value > high)
            {
                lo = mid + 1;
            }
            else
            {
                return Increment(unicodeRanges[range].Start, value - unicodeRanges[range].Low);
            }
        }

        return null;
    }

    /// <summary>The bfranges of a code length as pieces in code order that do not overlap, each naming the last range over it.</summary>
    private (uint Low, uint High, int Range)[] Segments(int length)
    {
        int[] byStart = [.. Enumerable.Range(0, unicodeRanges.Count)
            .Where(i => length == 0 || unicodeRanges[i].Length == length)
            .OrderBy(i => unicodeRanges[i].Low)];
        List<(uint Low, uint High, int Range)> pieces = [];
        PriorityQueue<int, int> open = new();
        int next = 0;
        long at = 0;
        while (next < byStart.Length || open.Count > 0)
        {
            if (open.Count == 0)
            {
                at = Math.Max(at, unicodeRanges[byStart[next]].Low);
            }

            while (next < byStart.Length && unicodeRanges[byStart[next]].Low <= at)
            {
                open.Enqueue(byStart[next], -byStart[next]);
                next++;
            }

            // The last defined range that still reaches here holds until it ends or another begins.
            while (open.TryPeek(out int ended, out _) && unicodeRanges[ended].High < at)
            {
                open.Dequeue();
            }

            if (!open.TryPeek(out int top, out _))
            {
                continue;
            }

            long end = unicodeRanges[top].High;
            if (next < byStart.Length)
            {
                end = Math.Min(end, unicodeRanges[byStart[next]].Low - 1L);
            }

            if (pieces.Count > 0 && pieces[^1].Range == top && pieces[^1].High + 1L == at)
            {
                pieces[^1] = (pieces[^1].Low, (uint)end, top);
            }
            else
            {
                pieces.Add(((uint)at, (uint)end, top));
            }

            at = end + 1;
        }

        return [.. pieces];
    }

    /// <summary>A bfrange's text for the n-th code: the start with its last UTF-16 unit raised by n (9.10.3).</summary>
    private static string Increment(string start, uint n)
    {
        if (n == 0 || start.Length == 0)
        {
            return start;
        }

        // A start ending in a surrogate pair counts in code points, as pdf.js does.
        if (start.Length >= 2 && char.IsSurrogatePair(start[^2], start[^1]))
        {
            long cp = (long)char.ConvertToUtf32(start[^2], start[^1]) + n;
            return cp <= 0x10FFFF ? start[..^2] + char.ConvertFromUtf32((int)cp) : start;
        }

        long last = start[^1] + (long)n;
        return last <= 0xFFFF ? start[..^1] + (char)last : start;
    }

    private static bool InRange(ReadOnlySpan<byte> code, byte[] low, byte[] high)
    {
        for (int i = 0; i < code.Length; i++)
        {
            if (code[i] < low[i] || code[i] > high[i])
            {
                return false;
            }
        }

        return true;
    }

    private void Read(ReadOnlyMemory<byte> data)
    {
        PostScriptScanner scanner = new(data) { Lenient = true, DoublePrecision = true };
        Operands operands = new();
        int mappings = 0;

        // A block's mappings are read at its end, or once many are complete, so a block of any size keeps every one.
        Block block = Block.None;
        while (scanner.Next() is var kind && kind != PostScriptTokenKind.EndOfData)
        {
            switch (kind)
            {
                case PostScriptTokenKind.Integer:
                    operands.Add(new Operand(OperandKind.Number, 0, 0, scanner.Integer));
                    break;
                case PostScriptTokenKind.Real:
                    operands.Add(new Operand(OperandKind.Number, 0, 0, scanner.Real));
                    break;
                case PostScriptTokenKind.String:
                    operands.Add(OperandKind.String, scanner.Bytes);
                    break;
                case PostScriptTokenKind.LiteralName or PostScriptTokenKind.ImmediateName:
                    operands.Add(OperandKind.Name, scanner.Bytes);
                    break;
                case PostScriptTokenKind.Name:
                    ReadOnlySpan<byte> name = scanner.Bytes;
                    if (name.StartsWith("begin"u8) || name.StartsWith("end"u8))
                    {
                        Block named = BlockOf(name);
                        if (named != Block.None)
                        {
                            block = name[0] == 'b' ? named : Block.None;
                            operands.InBlock = block != Block.None;
                        }
                    }

                    Run(name, operands, ref mappings);
                    break;
            }

            int stride = block switch
            {
                Block.None => 0,
                Block.BfRange or Block.CidRange => 3,
                _ => 2,
            };
            if (stride > 0 && operands.Count >= ReadAt && operands.Count % stride == 0 && operands.OpenArrays == 0)
            {
                switch (block)
                {
                    case Block.BfChar:
                        ReadChars(operands, text: true, ref mappings);
                        break;
                    case Block.CidChar:
                        ReadChars(operands, text: false, ref mappings);
                        break;
                    case Block.BfRange:
                        ReadBfRanges(operands, ref mappings);
                        break;
                    case Block.CidRange:
                        ReadCidRanges(operands, ref mappings);
                        break;
                    default:
                        ReadCodespaces(operands);
                        break;
                }

                operands.Clear();
            }
        }
    }

    /// <summary>The block of mappings a <c>begin</c> or <c>end</c> operator names, or <see cref="Block.None"/> for any other.</summary>
    private static Block BlockOf(ReadOnlySpan<byte> name)
    {
        ReadOnlySpan<byte> block = name[(name[0] == 'e' ? 3 : 5)..];
        return block.SequenceEqual("bfchar"u8) ? Block.BfChar
            : block.SequenceEqual("cidchar"u8) ? Block.CidChar
            : block.SequenceEqual("bfrange"u8) ? Block.BfRange
            : block.SequenceEqual("cidrange"u8) ? Block.CidRange
            : block.SequenceEqual("codespacerange"u8) ? Block.Codespaces
            : Block.None;
    }

    /// <summary>Runs one operator on the operands before it. The ones a CMap does not need leave them where they are.</summary>
    private void Run(ReadOnlySpan<byte> name, Operands operands, ref int mappings)
    {
        if (name.SequenceEqual("["u8))
        {
            operands.Open();
        }
        else if (name.SequenceEqual("]"u8))
        {
            operands.Close();
        }
        else if (name.SequenceEqual("def"u8))
        {
            Define(operands);
        }
        else if (name.SequenceEqual("usecmap"u8))
        {
            if (operands.Count >= 1 && operands[^1].Kind == OperandKind.Name)
            {
                UseCMap = operands.Name(operands[^1]);
            }
        }
        else if (name.StartsWith("begin"u8) || name.StartsWith("end"u8))
        {
            bool end = name[0] == 'e';
            ReadOnlySpan<byte> block = name[(end ? 3 : 5)..];
            if (block.SequenceEqual("bfchar"u8) || block.SequenceEqual("cidchar"u8))
            {
                if (end)
                {
                    ReadChars(operands, text: block[0] == 'b', ref mappings);
                }
            }
            else if (block.SequenceEqual("bfrange"u8))
            {
                if (end)
                {
                    ReadBfRanges(operands, ref mappings);
                }
            }
            else if (block.SequenceEqual("cidrange"u8))
            {
                if (end)
                {
                    ReadCidRanges(operands, ref mappings);
                }
            }
            else if (block.SequenceEqual("codespacerange"u8))
            {
                if (end)
                {
                    ReadCodespaces(operands);
                }
            }
            else if (!block.SequenceEqual("notdefrange"u8) && !block.SequenceEqual("notdefchar"u8))
            {
                // begin, begincmap and the like.
                return;
            }

            operands.Clear();
        }
    }

    private void Define(Operands operands)
    {
        if (operands.Count < 2 || operands[^2].Kind != OperandKind.Name)
        {
            return;
        }

        ReadOnlySpan<byte> key = operands.Bytes(operands[^2]);
        Operand value = operands[^1];
        if (value.Kind == OperandKind.Name && key.SequenceEqual("CMapName"u8))
        {
            Name = operands.Name(value);
        }
        else if (value.Kind == OperandKind.Number && key.SequenceEqual("WMode"u8))
        {
            IsVertical = value.Number == 1;
        }
    }

    private void ReadCodespaces(Operands operands)
    {
        for (int i = 0; i + 1 < operands.Count && codespaces.Count < MaxCodespaces; i += 2)
        {
            if (operands[i].IsCode && operands[i + 1].Kind == OperandKind.String && operands[i + 1].Length == operands[i].Length)
            {
                codespaces.Add((operands.Bytes(operands[i]).ToArray(), operands.Bytes(operands[i + 1]).ToArray()));
            }
        }
    }

    private void ReadCidRanges(Operands operands, ref int mappings)
    {
        for (int i = 0; i + 2 < operands.Count && mappings < MaxMappings; i += 3)
        {
            if (operands[i].IsCode && operands[i + 1].Kind == OperandKind.String && operands[i + 2].Kind == OperandKind.Number)
            {
                cidRanges.Add((operands[i].Length, operands.Value(operands[i]), operands.Value(operands[i + 1]), (int)operands[i + 2].Number));
                mappings++;
            }
        }
    }

    /// <summary>The pairs of a <c>bfchar</c> block (<paramref name="text"/>) or a <c>cidchar</c> block.</summary>
    private void ReadChars(Operands operands, bool text, ref int mappings)
    {
        for (int i = 0; i + 1 < operands.Count && mappings < MaxMappings; i += 2)
        {
            Operand code = operands[i], value = operands[i + 1];
            if (!code.IsCode)
            {
                continue;
            }

            if (!text && value.Kind == OperandKind.Number)
            {
                if (value.Number is not (>= 0 and <= MaxCid))
                {
                    continue;
                }

                cids[(code.Length, operands.Value(code))] = (int)value.Number;
                mappings++;
            }
            else if (text && operands.Text(value) is string characters)
            {
                unicode[(code.Length, operands.Value(code))] = characters;
                mappings++;
            }
        }
    }

    private void ReadBfRanges(Operands operands, ref int mappings)
    {
        for (int i = 0; i + 2 < operands.Count && mappings < MaxMappings; i += 3)
        {
            Operand low = operands[i], high = operands[i + 1], to = operands[i + 2];
            if (!low.IsCode || high.Kind != OperandKind.String || high.Length != low.Length)
            {
                continue;
            }

            uint first = (uint)operands.Value(low), last = (uint)operands.Value(high);
            if (last < first)
            {
                continue;
            }

            if (to.Kind == OperandKind.Array)
            {
                for (int k = 0; k < to.Length && first + (long)k <= last && mappings < MaxMappings; k++)
                {
                    if (operands.Text(operands.ItemOf(to, k)) is string text)
                    {
                        unicode[(low.Length, (int)(first + (uint)k))] = text;
                        mappings++;
                    }
                }
            }
            else if (operands.Text(to) is string start)
            {
                unicodeRanges.Add((low.Length, first, last, start));
                mappings += (int)Math.Min(last - first + 1L, 256);
            }
        }
    }

    private enum Block : byte
    {
        None,
        BfChar,
        CidChar,
        BfRange,
        CidRange,
        Codespaces,
    }

    private enum OperandKind : byte
    {
        Number,
        Name,
        String,
        ArrayStart,
        Array,
    }

    /// <summary>An operand: a number, or where its bytes (a name, a string) or its items (an array) start and how many there are.</summary>
    private readonly record struct Operand(OperandKind Kind, int Start, int Length, double Number)
    {
        /// <summary>Whether this is a string that can be a character code: one to four bytes.</summary>
        public bool IsCode => Kind == OperandKind.String && Length is > 0 and <= 4;
    }

    /// <summary>The operands before an operator. Their bytes lie one after the other in one buffer, which each block of mappings uses again.</summary>
    private sealed class Operands
    {
        private readonly List<Operand> stack = [];
        private readonly List<Operand> items = [];
        private byte[] bytes = new byte[256];
        private int used;

        public int Count => stack.Count;

        /// <summary>How many arrays are open and not yet closed.</summary>
        public int OpenArrays { get; private set; }

        /// <summary>Whether the operands are those of a block of mappings, which is read a mapping at a time.</summary>
        public bool InBlock { get; set; }

        /// <summary>Whether no more fit: an array within a block holds no more items than a CMap holds mappings.</summary>
        private bool Full => InBlock && stack.Count > MaxMappings;

        public Operand this[Index index] => stack[index];

        public void Add(OperandKind kind, ReadOnlySpan<byte> value)
        {
            if (Full)
            {
                return;
            }

            if (value.Length > bytes.Length - used)
            {
                Array.Resize(ref bytes, (int)Math.Min(Math.Max((long)used + value.Length, bytes.Length * 2L), Array.MaxLength));
            }

            value.CopyTo(bytes.AsSpan(used));
            Add(new Operand(kind, used, value.Length, 0));
            used += value.Length;
        }

        public void Add(Operand operand)
        {
            if (Full)
            {
                return;
            }

            // Outside a block only the last few operands are ever used.
            stack.Add(operand);
            if (!InBlock && stack.Count > 4096)
            {
                stack.RemoveRange(0, 2048);
            }
        }

        public void Open()
        {
            OpenArrays++;
            Add(new Operand(OperandKind.ArrayStart, 0, 0, 0));
        }

        /// <summary>An array closes: the operands since its opening bracket become the items of one.</summary>
        public void Close()
        {
            int open = OpenArrays > 0 ? stack.FindLastIndex(o => o.Kind == OperandKind.ArrayStart) : -1;
            if (open < 0)
            {
                OpenArrays = 0;
                return;
            }

            OpenArrays--;

            int start = items.Count, count = stack.Count - open - 1;
            items.AddRange(CollectionsMarshal.AsSpan(stack)[(open + 1)..]);
            stack.RemoveRange(open, count + 1);
            stack.Add(new Operand(OperandKind.Array, start, count, 0));
        }

        public void Clear()
        {
            stack.Clear();
            items.Clear();
            used = 0;
            OpenArrays = 0;
        }

        public ReadOnlySpan<byte> Bytes(Operand operand)
        {
            return bytes.AsSpan(operand.Start, operand.Length);
        }

        public Operand ItemOf(Operand array, int index)
        {
            return items[array.Start + index];
        }

        public string Name(Operand operand)
        {
            return Encoding.Latin1.GetString(Bytes(operand));
        }

        /// <summary>A string's bytes as one number, the last four when there are more.</summary>
        public int Value(Operand operand)
        {
            int value = 0;
            foreach (byte b in Bytes(operand))
            {
                value = (value << 8) | b;
            }

            return value;
        }

        /// <summary>A destination as text: UTF-16BE bytes, or a glyph name (an old form some producers still write).</summary>
        public string? Text(Operand operand)
        {
            return operand.Kind switch
            {
                OperandKind.String when operand.Length == 1 => ((char)bytes[operand.Start]).ToString(),
                OperandKind.String => Encoding.BigEndianUnicode.GetString(bytes, operand.Start, operand.Length & ~1),
                OperandKind.Name => GlyphList.ToUnicode(Name(operand)),
                _ => null,
            };
        }
    }
}
