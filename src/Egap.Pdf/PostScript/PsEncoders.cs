using System.Buffers.Binary;
using System.IO.Compression;

using Egami;
using Egami.Formats.Ccitt;
using Egami.Formats.Jpeg;
using Egami.Pixels;

namespace Egap.Pdf.PostScript;

/// <summary>Where an output file's bytes go: a data target (PLRM 3.13.1), or an encoding filter that writes to one.</summary>
internal abstract class PsSink(PostScriptInterpreter interpreter)
{
    public PostScriptInterpreter Interpreter { get; } = interpreter;

    public abstract PsError Write(ReadOnlySpan<byte> bytes);

    /// <summary><c>flushfile</c>: passes on what is held back, as far as the encoding allows.</summary>
    public virtual PsError Flush() => PsError.None;

    /// <summary><c>closefile</c>: writes the rest and the end-of-data marker.</summary>
    public virtual PsError Close() => PsError.None;
}

/// <summary>A file as data target, which is left open.</summary>
internal sealed class FileSink(PostScriptInterpreter interpreter, PsFile target) : PsSink(interpreter)
{
    public override PsError Write(ReadOnlySpan<byte> bytes) => Interpreter.WriteToFile(target, bytes);

    public override PsError Flush() => target.Closed ? PsError.IOError : target.Sink?.Flush() ?? PsError.None;
}

/// <summary>A string as data target: an <c>ioerror</c> when it is full.</summary>
internal sealed class StringSink(PostScriptInterpreter interpreter, PsObject target) : PsSink(interpreter)
{
    private int at;

    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        int n = Math.Min(bytes.Length, target.Length - at);
        bytes[..n].CopyTo(target.StringSpan[at..]);
        at += n;
        return n < bytes.Length ? PsError.IOError : PsError.None;
    }
}

/// <summary>
/// A procedure as data target: it is given the data of the string it returned the time before, and true, or false the last
/// time, and returns the string to fill next.
/// </summary>
internal sealed class ProcedureSink(PostScriptInterpreter interpreter, PsObject procedure) : PsSink(interpreter)
{
    private PsObject text;
    private int at;
    private bool started;

    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        if (!started)
        {
            started = true;
            PsError error = Next(Interpreter.EmptyString(), more: true);
            if (error != PsError.None)
            {
                return error;
            }
        }

        while (bytes.Length > 0)
        {
            if (at == text.Length)
            {
                PsError error = Next(text, more: true);
                if (error != PsError.None)
                {
                    return error;
                }
            }

            int n = Math.Min(bytes.Length, text.Length - at);
            bytes[..n].CopyTo(text.StringSpan[at..]);
            at += n;
            bytes = bytes[n..];
        }

        return PsError.None;
    }

    private PsError Next(PsObject full, bool more)
    {
        PsError error = Interpreter.CallForString(procedure, out text, full, PsObject.Boolean(more));
        at = 0;
        if (error != PsError.None || !more)
        {
            return error;
        }

        return text.Type != PsType.String || text.Length == 0 || text.Access != PsAccess.Unlimited ? PsError.IOError : PsError.None;
    }

    public override PsError Flush()
    {
        return at == 0 ? PsError.None : Next(text.Interval(0, at), more: true);
    }

    public override PsError Close()
    {
        return Next(started && text.Type == PsType.String ? text.Interval(0, Math.Min(at, text.Length)) : Interpreter.EmptyString(), more: false);
    }
}

/// <summary>An encoding filter: what it writes goes to <see cref="Target"/>.</summary>
internal abstract class PsEncoder(PostScriptInterpreter interpreter, PsSink target) : PsSink(interpreter)
{
    protected PsSink Target { get; } = target;

    public override PsError Flush() => Target.Flush();

    public override PsError Close()
    {
        PsError error = Finish();
        PsError closed = Target.Close();
        return error != PsError.None ? error : closed;
    }

    /// <summary>Writes what is left and the end-of-data marker.</summary>
    protected virtual PsError Finish() => PsError.None;
}

/// <summary>NullEncode: the bytes as they are.</summary>
internal sealed class NullEncoder(PostScriptInterpreter interpreter, PsSink target) : PsEncoder(interpreter, target)
{
    public override PsError Write(ReadOnlySpan<byte> bytes) => Target.Write(bytes);
}

/// <summary>ASCIIHexEncode: two digits a byte in lines of 64, then <c>&gt;</c>.</summary>
internal sealed class HexEncoder(PostScriptInterpreter interpreter, PsSink target) : PsEncoder(interpreter, target)
{
    private int column;

    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        Span<byte> line = stackalloc byte[65];
        while (bytes.Length > 0)
        {
            int n = Math.Min(bytes.Length, 32 - column), length = n * 2;
            for (int i = 0; i < n; i++)
            {
                line[i * 2] = "0123456789abcdef"u8[bytes[i] >> 4];
                line[(i * 2) + 1] = "0123456789abcdef"u8[bytes[i] & 15];
            }

            column += n;
            if (column == 32)
            {
                line[length++] = (byte)'\n';
                column = 0;
            }

            PsError error = Target.Write(line[..length]);
            if (error != PsError.None)
            {
                return error;
            }

            bytes = bytes[n..];
        }

        return PsError.None;
    }

    protected override PsError Finish() => Target.Write(">"u8);
}

/// <summary>ASCII85Encode: five characters for four bytes, <c>z</c> for four zeros, in lines of at most 75, then <c>~&gt;</c>.</summary>
internal sealed class Ascii85Encoder(PostScriptInterpreter interpreter, PsSink target) : PsEncoder(interpreter, target)
{
    private readonly byte[] held = new byte[4];
    private int count, column;

    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            held[count++] = b;
            if (count == 4)
            {
                PsError error = Group(4);
                if (error != PsError.None)
                {
                    return error;
                }
            }
        }

        return PsError.None;
    }

    private PsError Group(int n)
    {
        uint value = BinaryPrimitives.ReadUInt32BigEndian(held);
        count = 0;
        Span<byte> text = stackalloc byte[6];
        int length;
        if (value == 0 && n == 4)
        {
            text[0] = (byte)'z';
            length = 1;
        }
        else
        {
            for (int i = 4; i >= 0; i--)
            {
                text[i] = (byte)('!' + (value % 85));
                value /= 85;
            }

            length = n + 1;
        }

        column += length;
        if (column >= 71)
        {
            text[length++] = (byte)'\n';
            column = 0;
        }

        return Target.Write(text[..length]);
    }

    protected override PsError Finish()
    {
        if (count > 0)
        {
            int n = count;
            held.AsSpan(n).Clear();
            PsError error = Group(n);
            if (error != PsError.None)
            {
                return error;
            }
        }

        return Target.Write("~>"u8);
    }
}

/// <summary>RunLengthEncode: runs of at most 128 bytes, none across the records of <paramref name="recordSize"/> bytes, then 128.</summary>
internal sealed class RunLengthEncoder(PostScriptInterpreter interpreter, PsSink target, int recordSize) : PsEncoder(interpreter, target)
{
    private readonly byte[] held = new byte[128];
    private int count;
    private bool same;
    private int recordAt;

    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        PsError error = PsError.None;
        foreach (byte b in bytes)
        {
            // Three alike start a repeated run: two in the middle of literal data cost as much either way.
            if (same && b != held[0])
            {
                error = Run();
            }
            else if (!same && count >= 2 && held[count - 1] == b && held[count - 2] == b)
            {
                count -= 2;
                error = Run();
                held[0] = b;
                count = 2;
                same = true;
            }

            held[same ? 0 : count] = b;
            count++;
            bool recordEnd = recordSize > 0 && ++recordAt == recordSize;
            if (recordEnd)
            {
                recordAt = 0;
            }

            if (error == PsError.None && (recordEnd || count == 128))
            {
                error = Run();
            }

            if (error != PsError.None)
            {
                return error;
            }
        }

        return PsError.None;
    }

    private PsError Run()
    {
        if (count == 0)
        {
            return PsError.None;
        }

        Span<byte> run = stackalloc byte[129];
        int length;
        if (same)
        {
            run[0] = (byte)(257 - count);
            run[1] = held[0];
            length = 2;
        }
        else
        {
            run[0] = (byte)(count - 1);
            held.AsSpan(0, count).CopyTo(run[1..]);
            length = count + 1;
        }

        count = 0;
        same = false;
        return Target.Write(run[..length]);
    }

    protected override PsError Finish()
    {
        PsError error = Run();
        return error != PsError.None ? error : Target.Write([128]);
    }
}

/// <summary>LZWEncode (PLRM 3.13.3): codes of 9 to 12 bits, high bit first, with a clear code at the start and when the table is full.</summary>
internal sealed class LzwEncoder(PostScriptInterpreter interpreter, PsSink target, int earlyChange) : PsEncoder(interpreter, target)
{
    private const int Clear = 256, EndOfData = 257, MaxCodes = 4096;

    private readonly Dictionary<int, int> table = [];
    private readonly byte[] output = new byte[512];
    private int outputLength;
    private int next = 258, width = 9, current = -1;
    private uint bits;
    private int bitCount;
    private bool started;

    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        Start();
        foreach (byte b in bytes)
        {
            if (current < 0)
            {
                current = b;
                continue;
            }

            int key = (current << 8) | b;
            if (table.TryGetValue(key, out int code))
            {
                current = code;
                continue;
            }

            Put(current);
            table[key] = next++;
            if (next + earlyChange > MaxCodes - 1)
            {
                Put(Clear);
                Reset();
            }
            else if (next - 1 + earlyChange >= 1 << width)
            {
                // The decoder's table is one entry behind this one.
                width++;
            }

            current = b;
            if (outputLength > output.Length - 8)
            {
                PsError error = Pass();
                if (error != PsError.None)
                {
                    return error;
                }
            }
        }

        return PsError.None;
    }

    private void Start()
    {
        if (!started)
        {
            started = true;
            Put(Clear);
        }
    }

    private void Reset()
    {
        table.Clear();
        next = 258;
        width = 9;
    }

    private void Put(int code)
    {
        bits = (bits << width) | (uint)code;
        bitCount += width;
        while (bitCount >= 8)
        {
            bitCount -= 8;
            output[outputLength++] = (byte)(bits >> bitCount);
        }
    }

    private PsError Pass()
    {
        int n = outputLength;
        outputLength = 0;
        return Target.Write(output.AsSpan(0, n));
    }

    protected override PsError Finish()
    {
        Start();
        if (current >= 0)
        {
            Put(current);

            // The decoder adds an entry for this code too, which may widen the next one.
            if (next + earlyChange >= 1 << width && width < 12)
            {
                width++;
            }
        }

        Put(EndOfData);
        if (bitCount > 0)
        {
            output[outputLength++] = (byte)(bits << (8 - bitCount));
        }

        return Pass();
    }
}

#pragma warning disable CA1001 // A program may never close a filter: the runtime frees the deflater when the file is dropped.
/// <summary>FlateEncode: zlib data, deflated by the runtime.</summary>
internal sealed class FlateEncoder : PsEncoder
{
    private readonly MemoryStream held = new();
    private readonly ZLibStream deflater;
    private bool wrote;

    public FlateEncoder(PostScriptInterpreter interpreter, PsSink target, CompressionLevel level)
        : base(interpreter, target)
    {
        deflater = new ZLibStream(held, level, leaveOpen: true);
    }

    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        wrote |= bytes.Length > 0;
        deflater.Write(bytes);
        return Pass();
    }

    private PsError Pass()
    {
        if (held.Length == 0)
        {
            return PsError.None;
        }

        PsError error = Target.Write(held.GetBuffer().AsSpan(0, (int)held.Length));
        held.SetLength(0);
        return error;
    }

    public override PsError Flush()
    {
        deflater.Flush();
        PsError error = Pass();
        return error != PsError.None ? error : Target.Flush();
    }

    protected override PsError Finish()
    {
        // With no data at all the runtime writes nothing, not even the empty stream's header and check value.
        deflater.Dispose();
        if (held.Length == 0 && !wrote)
        {
            return Target.Write([0x78, 0x9C, 0x03, 0, 0, 0, 0, 1]);
        }

        return Pass();
    }

}
#pragma warning restore CA1001

/// <summary>The TIFF or a PNG predictor before LZWEncode and FlateEncode, a row at a time (PLRM table 3.20).</summary>
internal sealed class PredictorEncoder : PsEncoder
{
    private readonly int predictor, colors, bits, pixelBytes;
    private readonly byte[] coded, best;
    private byte[] row, previous;
    private int count;

    public PredictorEncoder(PostScriptInterpreter interpreter, PsSink target, int predictor, int colors, int bits, int rowLength)
        : base(interpreter, target)
    {
        this.predictor = predictor;
        this.colors = colors;
        this.bits = bits;
        pixelBytes = (int)Math.Max(1, (((long)colors * bits) + 7) / 8);
        row = new byte[rowLength];
        previous = new byte[rowLength];
        coded = new byte[rowLength + 1];
        best = new byte[rowLength + 1];
    }

    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length > 0)
        {
            int n = Math.Min(bytes.Length, row.Length - count);
            bytes[..n].CopyTo(row.AsSpan(count));
            count += n;
            bytes = bytes[n..];
            if (count == row.Length)
            {
                PsError error = Row();
                if (error != PsError.None)
                {
                    return error;
                }
            }
        }

        return PsError.None;
    }

    private PsError Row()
    {
        int length = count;
        count = 0;
        PsError error;
        if (predictor == 2)
        {
            Tiff(row.AsSpan(0, length));
            error = Target.Write(coded.AsSpan(0, length));
        }
        else if (predictor < 15)
        {
            Png(predictor - 10, row.AsSpan(0, length));
            error = Target.Write(coded.AsSpan(0, length + 1));
        }
        else
        {
            // The type whose bytes, taken as signed, sum to the least (the PNG specification's suggestion).
            long least = long.MaxValue;
            for (int type = 0; type <= 4; type++)
            {
                Png(type, row.AsSpan(0, length));
                long sum = 0;
                foreach (byte b in coded.AsSpan(1, length))
                {
                    sum += Math.Abs((int)(sbyte)b);
                }

                if (sum < least)
                {
                    least = sum;
                    coded.CopyTo(best, 0);
                }
            }

            error = Target.Write(best.AsSpan(0, length + 1));
        }

        (row, previous) = (previous, row);
        return error;
    }

    private void Png(int type, ReadOnlySpan<byte> data)
    {
        coded[0] = (byte)type;
        for (int i = 0; i < data.Length; i++)
        {
            int left = i >= pixelBytes ? data[i - pixelBytes] : 0, up = previous[i], corner = i >= pixelBytes ? previous[i - pixelBytes] : 0;
            int guess = left + up - corner;
            int toLeft = Math.Abs(guess - left), toUp = Math.Abs(guess - up), toCorner = Math.Abs(guess - corner);
            coded[i + 1] = (byte)(data[i] - type switch
            {
                1 => left,
                2 => up,
                3 => (left + up) / 2,
                4 => toLeft <= toUp && toLeft <= toCorner ? left : toUp <= toCorner ? up : corner,
                _ => 0,
            });
        }
    }

    private void Tiff(ReadOnlySpan<byte> data)
    {
        Span<byte> to = coded.AsSpan(0, data.Length);
        to.Clear();
        int mask = (1 << bits) - 1;
        long samples = data.Length * 8L / bits;
        for (long s = 0; s < samples; s++)
        {
            int value = (Sample(data, s) - (s >= colors ? Sample(data, s - colors) : 0)) & mask;
            to[(int)(s * bits / 8)] |= (byte)(value << (int)(8 - bits - (s * bits % 8)));
        }
    }

    private int Sample(ReadOnlySpan<byte> data, long s)
    {
        return (data[(int)(s * bits / 8)] >> (int)(8 - bits - (s * bits % 8))) & ((1 << bits) - 1);
    }

    protected override PsError Finish() => count > 0 ? Row() : PsError.None;
}

/// <summary>An encoder that keeps the data until it is closed and encodes it at once.</summary>
internal abstract class WholeEncoder(PostScriptInterpreter interpreter, PsSink target) : PsEncoder(interpreter, target)
{
    private byte[] held = [];
    private int length;

    protected ReadOnlySpan<byte> Held => held.AsSpan(0, length);

    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        long needed = (long)length + bytes.Length;
        if (needed > held.Length)
        {
            long size = Math.Min(Math.Max(needed, Math.Max(held.Length * 2L, 1024)), Array.MaxLength);
            if (size < needed)
            {
                return PsError.LimitCheck;
            }

            Interpreter.Allocate(size - held.Length);
            Array.Resize(ref held, (int)size);
        }

        bytes.CopyTo(held.AsSpan(length));
        length += bytes.Length;
        return PsError.None;
    }
}

/// <summary>CCITTFaxEncode: Group 4, or Group 3 with one-dimensional rows, encoded by Egami.</summary>
internal sealed class CcittEncoder(PostScriptInterpreter interpreter, PsSink target, CcittFaxParameters parameters) : WholeEncoder(interpreter, target)
{
    protected override PsError Finish()
    {
        long row = ((long)parameters.Columns + 7) / 8;
        long rows = (Held.Length + row - 1) / row;
        if (rows * row > Array.MaxLength)
        {
            return PsError.LimitCheck;
        }

        // A last row cut short is filled with white.
        Interpreter.Allocate(rows * row);
        byte[] data = new byte[rows * row];
        data.AsSpan().Fill(parameters.BlackIs1 ? (byte)0 : (byte)0xFF);
        Held.CopyTo(data);
        Interpreter.Charge(data.Length / 8);
        try
        {
            return Target.Write(CcittFax.Encode(data, parameters with { Rows = (int)rows }));
        }
        catch (Exception e) when (e is EgamiException or ArgumentException)
        {
            return PsError.IOError;
        }
    }
}

/// <summary>DCTEncode: a baseline JPEG of exactly Columns x Rows samples, encoded by Egami.</summary>
internal sealed class DctEncoder(PostScriptInterpreter interpreter, PsSink target, int width, int height, int colors, JpegWriterOptions options) : WholeEncoder(interpreter, target)
{
    public override PsError Write(ReadOnlySpan<byte> bytes)
    {
        // It takes the samples its parameters give and no more (PLRM 3.13.2).
        return Held.Length + (long)bytes.Length > (long)width * height * colors ? PsError.IOError : base.Write(bytes);
    }

    protected override PsError Finish()
    {
        long size = (long)width * height * colors;
        if (Held.Length < size)
        {
            return PsError.IOError;
        }

        Interpreter.Charge(size / 4);
        Interpreter.Allocate(size);
        using MemoryStream jpeg = new();
        ReadOnlySpan<byte> data = Held;
        switch (colors)
        {
            case 1:
                {
                    using Raster<Gray8> raster = Raster.Create<Gray8>(width, height);
                    for (int y = 0; y < height; y++)
                    {
                        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Gray8>(data.Slice(y * width, width)).CopyTo(raster.Row(y));
                    }

                    raster.Save(jpeg, JpegFormat.Info, options);
                    break;
                }

            case 3:
                {
                    using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
                    for (int y = 0; y < height; y++)
                    {
                        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Rgb8>(data.Slice(y * width * 3, width * 3)).CopyTo(raster.Row(y));
                    }

                    raster.Save(jpeg, JpegFormat.Info, options);
                    break;
                }

            default:
                {
                    // Egami stores CMYK inverted, as Adobe applications do; the filter stores it as given.
                    using Raster<Cmyk8> raster = Raster.Create<Cmyk8>(width, height);
                    for (int y = 0; y < height; y++)
                    {
                        ReadOnlySpan<byte> row = data.Slice(y * width * 4, width * 4);
                        Span<Cmyk8> to = raster.Row(y);
                        for (int x = 0; x < width; x++)
                        {
                            to[x] = new Cmyk8((byte)(255 - row[x * 4]), (byte)(255 - row[(x * 4) + 1]), (byte)(255 - row[(x * 4) + 2]), (byte)(255 - row[(x * 4) + 3]));
                        }
                    }

                    raster.Save(jpeg, JpegFormat.Info, options);
                    break;
                }
        }

        return Target.Write(jpeg.GetBuffer().AsSpan(0, (int)jpeg.Length));
    }
}
