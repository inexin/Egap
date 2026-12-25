using System.Buffers.Binary;
using System.IO.Compression;

namespace Egap.Pdf.PostScript;

/// <summary>
/// A decoding filter's algorithm (PLRM 3.13): gives decoded bytes as they are asked for, reading its source no further than
/// it needs, so the source can go on after the end-of-data marker.
/// </summary>
internal abstract class PsDecoder(PostScriptInterpreter interpreter)
{
    public PostScriptInterpreter Interpreter { get; } = interpreter;

    /// <summary>How many filters read one another down from this one.</summary>
    public virtual int Depth => 1;

    /// <summary>Ends the data with an error found outside the decoder.</summary>
    public void Fail(PsError error) => End(error);

    /// <summary>Whether the end of the data was reached, by its marker, the end of the source or an <see cref="Error"/>.</summary>
    public bool Ended { get; private set; }

    /// <summary>The error the data ended with: <c>ioerror</c> for damaged data, or what a source procedure raised.</summary>
    public PsError Error { get; private set; }

    /// <summary>Whether the decoder is decoding now.</summary>
    public bool Running { get; private set; }

    /// <summary>Whether <see cref="Decode"/> goes on until the span is full; false for data that comes in pieces.</summary>
    protected virtual bool FillsWhole => true;

    /// <summary>Puts up to <paramref name="into"/>'s length in decoded bytes into it; 0 only when the data ended.</summary>
    public int Decode(Span<byte> into)
    {
        Running = true;
        try
        {
            int n = 0;
            while (n < into.Length && !Ended)
            {
                int read = DecodeSome(into[n..]);
                if (read == 0 && !Ended)
                {
                    End();
                }

                n += read;
                if (n > 0 && !FillsWhole)
                {
                    break;
                }
            }

            return n;
        }
        finally
        {
            Running = false;
        }
    }

    /// <summary>
    /// Whether the data is at its end after the last decoded byte, taking an end-of-data marker from the source. Up to
    /// <paramref name="extra"/> characters of text-encoded data before the marker are dropped.
    /// </summary>
    public bool AtEnd(int extra = 0)
    {
        if (!Ended && !Running)
        {
            Running = true;
            try
            {
                LookForEnd(extra);
            }
            finally
            {
                Running = false;
            }
        }

        return Ended;
    }

    /// <summary>Ends the data when nothing but its end-of-data marker is left.</summary>
    protected virtual void LookForEnd(int extra)
    {
    }

    protected abstract int DecodeSome(Span<byte> into);

    protected int End(PsError error = PsError.None)
    {
        Ended = true;
        Error = error;
        return 0;
    }
}

/// <summary>A decoder that reads a file.</summary>
internal abstract class PsFilterDecoder(PostScriptInterpreter interpreter, PsFile source) : PsDecoder(interpreter)
{
    public PsFile Source { get; } = source;

    public override int Depth => Source.Depth + 1;

    /// <summary>The end of the data at its marker: a source that is itself at its end is closed, its own marker taken.</summary>
    protected int EndOfData(int extra = 0)
    {
        Source.CheckEnd(extra);
        return End();
    }

    /// <summary>Ends the data because the source has no more: with its error, when it has one.</summary>
    protected int EndOfSource()
    {
        return End(Source.Error);
    }

    /// <summary>Whether bytes of the source are in memory, decoding more of them when there are none.</summary>
    protected bool HasInput()
    {
        return Source.Available > 0 || Source.Fill();
    }

    /// <summary>
    /// Whether the end marker of text-encoded data comes next in the source, with nothing but whitespace and at most
    /// <paramref name="extra"/> characters of data before it; the source is then read past it.
    /// </summary>
    protected bool TakeMarker(ReadOnlySpan<byte> marker, int extra)
    {
        if (!HasInput())
        {
            return false;
        }

        ReadOnlySpan<byte> next = Source.Buffered;
        for (int i = 0; i < next.Length; i++)
        {
            if (next[i] == marker[0])
            {
                if (!next[i..].StartsWith(marker))
                {
                    return false;
                }

                Source.Position += i + marker.Length;
                return true;
            }

            if (!PostScriptScanner.IsWhitespace(next[i]) && --extra < 0)
            {
                return false;
            }
        }

        return false;
    }
}

/// <summary>The bytes a procedure gives, one string each time it runs, to an empty string (PLRM 3.13.1).</summary>
internal sealed class ProcedureDecoder(PostScriptInterpreter interpreter, PsObject procedure) : PsDecoder(interpreter)
{
    private PsObject text;
    private int at;

    protected override bool FillsWhole => false;

    protected override int DecodeSome(Span<byte> into)
    {
        if (text.Type != PsType.String || at >= text.Length)
        {
            PsError error = Interpreter.CallForString(procedure, out text);
            at = 0;
            if (error != PsError.None || text.Type != PsType.String || text.Length == 0)
            {
                return End(error);
            }
        }

        int n = Math.Min(into.Length, text.Length - at);
        text.StringSpan.Slice(at, n).CopyTo(into);
        at += n;
        return n;
    }
}

/// <summary>ASCIIHexDecode: pairs of hexadecimal digits to <c>&gt;</c>.</summary>
internal sealed class HexDecoder(PostScriptInterpreter interpreter, PsFile source) : PsFilterDecoder(interpreter, source)
{
    private int high = -1;

    protected override int DecodeSome(Span<byte> into)
    {
        int n = 0;
        while (n < into.Length)
        {
            if (!HasInput())
            {
                EndOfSource();
                return n + LastDigit(into[n..]);
            }

            ReadOnlySpan<byte> input = Source.Buffered;
            int i = 0;
            while (i < input.Length && n < into.Length)
            {
                byte b = input[i++];
                int digit = PostScriptScanner.HexValue(b);
                if (digit >= 0)
                {
                    if (high < 0)
                    {
                        high = digit;
                    }
                    else
                    {
                        into[n++] = (byte)((high << 4) | digit);
                        high = -1;
                    }
                }
                else if (b == '>')
                {
                    Source.Position += i;
                    EndOfData();
                    return n + LastDigit(into[n..]);
                }
                else if (!PostScriptScanner.IsWhitespace(b))
                {
                    Source.Position += i;
                    End(PsError.IOError);
                    return n;
                }
            }

            Source.Position += i;
        }

        return n;
    }

    /// <summary>An odd digit at the end counts as if a 0 followed it.</summary>
    private int LastDigit(Span<byte> into)
    {
        if (high < 0)
        {
            return 0;
        }

        into[0] = (byte)(high << 4);
        high = -1;
        return 1;
    }

    protected override void LookForEnd(int extra)
    {
        if ((high < 0 || extra > 0) && TakeMarker(">"u8, extra))
        {
            EndOfData();
        }
    }
}

/// <summary>ASCII85Decode: groups of five characters <c>!</c> to <c>u</c> for four bytes, <c>z</c> for four zeros, to <c>~&gt;</c>.</summary>
internal sealed class Ascii85Decoder(PostScriptInterpreter interpreter, PsFile source) : PsFilterDecoder(interpreter, source)
{
    private readonly byte[] ready = new byte[4];
    private int readyAt, readyCount;
    private uint group;
    private int digits;
    private bool last;
    private PsError lastError;

    protected override int DecodeSome(Span<byte> into)
    {
        int n = 0;
        while (n < into.Length)
        {
            if (readyAt < readyCount)
            {
                into[n++] = ready[readyAt++];
                continue;
            }

            if (last)
            {
                End(lastError);
                return n;
            }

            if (!HasInput())
            {
                LastGroup(Source.Error);
                continue;
            }

            ReadOnlySpan<byte> input = Source.Buffered;
            int i = 0;

            // Whole groups, straight into the output.
            while (digits == 0 && input.Length - i >= 5 && into.Length - n >= 4)
            {
                uint a = input[i] - 33u, b = input[i + 1] - 33u, c = input[i + 2] - 33u, d = input[i + 3] - 33u, e = input[i + 4] - 33u;
                if (a > 84 || b > 84 || c > 84 || d > 84 || e > 84)
                {
                    break;
                }

                ulong value = (((((((ulong)a * 85) + b) * 85) + c) * 85) + d) * 85;
                value += e;
                if (value > uint.MaxValue)
                {
                    break;
                }

                BinaryPrimitives.WriteUInt32BigEndian(into[n..], (uint)value);
                n += 4;
                i += 5;
            }

            if (i == input.Length || n == into.Length)
            {
                Source.Position += i;
                continue;
            }

            byte ch = input[i++];
            Source.Position += i;
            if (ch is >= (byte)'!' and <= (byte)'u')
            {
                ulong value = ((ulong)group * 85) + (uint)(ch - 33);
                if (value > uint.MaxValue)
                {
                    End(PsError.IOError);
                    return n;
                }

                group = (uint)value;
                if (++digits == 5)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(ready, group);
                    (readyAt, readyCount, group, digits) = (0, 4, 0, 0);
                }
            }
            else if (ch == 'z' && digits == 0)
            {
                ready.AsSpan().Clear();
                (readyAt, readyCount) = (0, 4);
            }
            else if (ch == '~')
            {
                int next;
                do
                {
                    next = Source.ReadByte();
                }
                while (next >= 0 && PostScriptScanner.IsWhitespace((byte)next));

                if (next == '>')
                {
                    Source.CheckEnd();
                }

                LastGroup(next == '>' ? PsError.None : PsError.IOError);
            }
            else if (!PostScriptScanner.IsWhitespace(ch))
            {
                End(PsError.IOError);
                return n;
            }
        }

        return n;
    }

    /// <summary>The end of the data: a last group of 2 to 4 characters is 1 to 3 bytes, one character alone is damage.</summary>
    private void LastGroup(PsError error)
    {
        last = true;
        lastError = error;
        if (digits == 0 || error != PsError.None)
        {
            return;
        }

        ulong value = group;
        for (int k = digits; k < 5; k++)
        {
            value = (value * 85) + 84;
        }

        if (digits == 1 || value > uint.MaxValue)
        {
            lastError = PsError.IOError;
            return;
        }

        BinaryPrimitives.WriteUInt32BigEndian(ready, (uint)value);
        (readyAt, readyCount, digits) = (0, digits - 1, 0);
    }

    protected override void LookForEnd(int extra)
    {
        if (readyAt < readyCount && extra == 0)
        {
            return;
        }

        if (last)
        {
            End(lastError);
        }
        else if ((digits == 0 || extra > 0) && TakeMarker("~>"u8, extra))
        {
            EndOfData();
        }
    }
}

/// <summary>RunLengthDecode: runs of a length byte and data, to the length byte 128.</summary>
internal sealed class RunLengthDecoder(PostScriptInterpreter interpreter, PsFile source) : PsFilterDecoder(interpreter, source)
{
    private int literal, repeat;
    private byte value;

    protected override int DecodeSome(Span<byte> into)
    {
        int n = 0;
        while (n < into.Length)
        {
            if (repeat > 0)
            {
                int take = Math.Min(repeat, into.Length - n);
                into.Slice(n, take).Fill(value);
                repeat -= take;
                n += take;
            }
            else if (literal > 0)
            {
                if (!HasInput())
                {
                    EndOfSource();
                    return n;
                }

                int take = Math.Min(Math.Min(literal, into.Length - n), Source.Available);
                Source.Buffered[..take].CopyTo(into[n..]);
                Source.Position += take;
                literal -= take;
                n += take;
            }
            else
            {
                int length = Source.ReadByte();
                if (length == 128)
                {
                    EndOfData();
                    return n;
                }

                if (length is >= 0 and < 128)
                {
                    literal = length + 1;
                    continue;
                }

                int repeated = length < 0 ? -1 : Source.ReadByte();
                if (repeated < 0)
                {
                    EndOfSource();
                    return n;
                }

                value = (byte)repeated;
                repeat = 257 - length;
            }
        }

        return n;
    }

    protected override void LookForEnd(int extra)
    {
        if (literal == 0 && repeat == 0 && HasInput() && Source.Buffered[0] == 128)
        {
            Source.Position++;
            EndOfData();
        }
    }
}

/// <summary>
/// LZWDecode: codes of UnitLength + 1 to 12 bits (PLRM 3.13.3), the high or the low bit first, longer one code early or on time.
/// </summary>
internal sealed class LzwDecoder : PsFilterDecoder
{
    private const int MaxCodes = 4096;

    private readonly short[] prefix = new short[MaxCodes];
    private readonly byte[] suffix = new byte[MaxCodes];
    private readonly short[] lengths = new short[MaxCodes];
    private readonly byte[] sequence = new byte[MaxCodes + 1];
    private readonly int earlyChange, unit;
    private readonly bool lowBitFirst;
    private int sequenceAt, sequenceLength;
    private int next, width, previous = -1;
    private uint bits;
    private int bitCount;

    public LzwDecoder(PostScriptInterpreter interpreter, PsFile source, int earlyChange, int unit, bool lowBitFirst)
        : base(interpreter, source)
    {
        this.earlyChange = earlyChange;
        this.unit = unit;
        this.lowBitFirst = lowBitFirst;
        for (int i = 0; i < 1 << unit; i++)
        {
            prefix[i] = -1;
            suffix[i] = (byte)i;
            lengths[i] = 1;
        }

        Clear();
    }

    private void Clear()
    {
        next = (1 << unit) + 2;
        width = unit + 1;
        previous = -1;
    }

    protected override int DecodeSome(Span<byte> into)
    {
        int n = 0;
        while (n < into.Length)
        {
            if (sequenceAt < sequenceLength)
            {
                int take = Math.Min(sequenceLength - sequenceAt, into.Length - n);
                sequence.AsSpan(sequenceAt, take).CopyTo(into[n..]);
                sequenceAt += take;
                n += take;
            }
            else if (!NextSequence())
            {
                break;
            }
        }

        return n;
    }

    /// <summary>Reads codes to the next one that stands for data; false at the end.</summary>
    private bool NextSequence()
    {
        int clear = 1 << unit;
        while (true)
        {
            while (bitCount < width)
            {
                int b = Source.ReadByte();
                if (b < 0)
                {
                    EndOfSource();
                    return false;
                }

                bits = lowBitFirst ? bits | ((uint)b << bitCount) : (bits << 8) | (uint)b;
                bitCount += 8;
            }

            int code;
            bitCount -= width;
            if (lowBitFirst)
            {
                code = (int)(bits & ((1u << width) - 1));
                bits >>= width;
            }
            else
            {
                code = (int)((bits >> bitCount) & ((1u << width) - 1));
            }

            if (code == clear)
            {
                Clear();
                continue;
            }

            if (code == clear + 1)
            {
                EndOfData();
                return false;
            }

            int length;
            if (code < next)
            {
                length = Expand(code);
            }
            else if (code == next && previous >= 0 && next < MaxCodes)
            {
                // The code being defined: the previous sequence and its first byte again.
                length = Expand(previous);
                sequence[length++] = sequence[0];
            }
            else
            {
                End(PsError.IOError);
                return false;
            }

            if (previous >= 0 && next < MaxCodes)
            {
                prefix[next] = (short)previous;
                suffix[next] = sequence[0];
                lengths[next] = (short)(lengths[previous] + 1);
                next++;
                if (next + earlyChange >= 1 << width && width < 12)
                {
                    width++;
                }
            }

            previous = code;
            (sequenceAt, sequenceLength) = (0, length);
            return true;
        }
    }

    private int Expand(int code)
    {
        int length = lengths[code];
        for (int i = length - 1; i >= 0; i--)
        {
            sequence[i] = suffix[code];
            code = prefix[code];
        }

        return length;
    }

    protected override void LookForEnd(int extra)
    {
        if (sequenceAt >= sequenceLength)
        {
            NextSequence();
        }
    }
}

#pragma warning disable CA1001 // A program may never read a filter to its end: the runtime frees the inflater when the file is dropped.
/// <summary>FlateDecode: zlib data (RFC 1950), inflated by the runtime; the source is left right after its check value.</summary>
internal sealed class FlateDecoder : PsFilterDecoder
{
    private readonly Feed feed;
    private readonly ZLibStream inflater;
    private readonly byte[] peeked = new byte[1];
    private bool hasPeeked;
    private uint a = 1, b;

    public FlateDecoder(PostScriptInterpreter interpreter, PsFile source)
        : base(interpreter, source)
    {
        feed = new Feed(source);
        inflater = new ZLibStream(feed, CompressionMode.Decompress);
    }

    protected override int DecodeSome(Span<byte> into)
    {
        if (hasPeeked)
        {
            into[0] = peeked[0];
            hasPeeked = false;
            return 1;
        }

        int n;
        try
        {
            n = inflater.Read(into);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            // IOException: data that asks for a preset dictionary, which there is none of.
            inflater.Dispose();
            return feed.SourceEnded ? EndOfSource() : End(PsError.IOError);
        }

        if (n == 0)
        {
            inflater.Dispose();
            if (feed.SourceEnded)
            {
                return EndOfSource();
            }

            Source.Unread(feed.Last.Length - UsedOfLast());
            return EndOfData();
        }

        Check(into[..n]);
        return n;
    }

    /// <summary>The Adler-32 of the output so far (RFC 1950), which follows the data.</summary>
    private void Check(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            // 5552 bytes are the most that keep the sums within 32 bits.
            int block = Math.Min(data.Length, 5552);
            uint x = a, y = b;
            foreach (byte v in data[..block])
            {
                x += v;
                y += x;
            }

            a = x % 65521;
            b = y % 65521;
            data = data[block..];
        }
    }

    /// <summary>
    /// How many of the last bytes given to the inflater belong to the data: it does not say. Short data is inflated again a
    /// byte at a time, and the check value is looked for in the last bytes of long data.
    /// </summary>
    private int UsedOfLast()
    {
        ReadOnlySpan<byte> last = feed.Last;
        if (feed.Total > last.Length)
        {
            Span<byte> check = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(check, (b << 16) | a);

            // The value may start in the bytes before the last ones.
            Span<byte> window = new byte[3 + last.Length];
            feed.Before.CopyTo(window);
            last.CopyTo(window[3..]);
            int found = window.IndexOf(check);
            return found < 0 ? last.Length : Math.Min(found + 1, last.Length);
        }

        ByteFeed bytes = new(last.ToArray());
        try
        {
            using ZLibStream second = new(bytes, CompressionMode.Decompress);
            byte[] sink = new byte[4096];
            while (second.Read(sink) > 0)
            {
            }

            return bytes.Given;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return last.Length;
        }
    }

    protected override void LookForEnd(int extra)
    {
        if (!hasPeeked && DecodeSome(peeked) > 0)
        {
            hasPeeked = true;
        }
    }

    /// <summary>Gives the inflater the source's bytes as they are in memory, remembering the last ones given.</summary>
    private sealed class Feed(PsFile source) : ReadStream
    {
        private readonly byte[] last = new byte[PsFile.Unreadable];
        private int lastLength;

        public bool SourceEnded { get; private set; }

        public long Total { get; private set; }

        public byte[] Before { get; } = new byte[3];

        public ReadOnlySpan<byte> Last => last.AsSpan(0, lastLength);

        public override int Read(Span<byte> buffer)
        {
            if (source.Available == 0 && !source.Fill())
            {
                SourceEnded = true;
                return 0;
            }

            for (int i = 0; i < 3 && lastLength > 0; i++)
            {
                // The last three bytes of the earlier ones and these together.
                int at = lastLength - 3 + i;
                Before[i] = at >= 0 ? last[at] : Before[i + lastLength];
            }

            int n = Math.Min(Math.Min(buffer.Length, last.Length), source.Available);
            source.Buffered[..n].CopyTo(last);
            last.AsSpan(0, n).CopyTo(buffer);
            source.Position += n;
            lastLength = n;
            Total += n;
            return n;
        }
    }

    private sealed class ByteFeed(byte[] bytes) : ReadStream
    {
        public int Given { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            if (Given >= bytes.Length || buffer.Length == 0)
            {
                return 0;
            }

            buffer[0] = bytes[Given++];
            return 1;
        }
    }

    private abstract class ReadStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
#pragma warning restore CA1001

/// <summary>Undoes the TIFF or PNG predictor of LZWDecode and FlateDecode, a row at a time (PLRM table 3.20).</summary>
internal sealed class PredictorDecoder : PsDecoder
{
    private readonly PsDecoder inner;
    private readonly bool png;
    private readonly int colors, bits, pixelBytes;
    private readonly byte[] tag = new byte[1];
    private byte[] row, previous;
    private int at, count;

    public PredictorDecoder(PsDecoder inner, bool png, int colors, int bits, int rowLength)
        : base(inner.Interpreter)
    {
        this.inner = inner;
        this.png = png;
        this.colors = colors;
        this.bits = bits;
        pixelBytes = (int)Math.Max(1, (((long)colors * bits) + 7) / 8);
        row = new byte[rowLength];
        previous = new byte[rowLength];
    }

    protected override int DecodeSome(Span<byte> into)
    {
        if (at >= count && !NextRow())
        {
            return End(inner.Error);
        }

        int n = Math.Min(count - at, into.Length);
        row.AsSpan(at, n).CopyTo(into);
        at += n;
        return n;
    }

    public override int Depth => inner.Depth;

    private bool NextRow()
    {
        (row, previous) = (previous, row);
        at = count = 0;
        int type = 0;
        if (png)
        {
            if (inner.Decode(tag) == 0)
            {
                return false;
            }

            type = tag[0];
        }

        int read;
        while (count < row.Length && (read = inner.Decode(row.AsSpan(count))) > 0)
        {
            count += read;
        }

        // A short last row: what it lacks counts as 0.
        row.AsSpan(count).Clear();
        Span<byte> current = row.AsSpan(0, count);
        if (!png)
        {
            Tiff(current);
            return count > 0;
        }

        ReadOnlySpan<byte> above = previous;
        switch (type)
        {
            case 1:
                for (int i = pixelBytes; i < current.Length; i++)
                {
                    current[i] += current[i - pixelBytes];
                }

                break;
            case 2:
                for (int i = 0; i < current.Length; i++)
                {
                    current[i] += above[i];
                }

                break;
            case 3:
                for (int i = 0; i < current.Length; i++)
                {
                    current[i] += (byte)(((i >= pixelBytes ? current[i - pixelBytes] : 0) + above[i]) / 2);
                }

                break;
            case 4:
                for (int i = 0; i < current.Length; i++)
                {
                    int left = i >= pixelBytes ? current[i - pixelBytes] : 0, up = above[i], corner = i >= pixelBytes ? above[i - pixelBytes] : 0;
                    int guess = left + up - corner;
                    int toLeft = Math.Abs(guess - left), toUp = Math.Abs(guess - up), toCorner = Math.Abs(guess - corner);
                    current[i] += (byte)(toLeft <= toUp && toLeft <= toCorner ? left : toUp <= toCorner ? up : corner);
                }

                break;
        }

        return count > 0;
    }

    private void Tiff(Span<byte> data)
    {
        if (bits == 8)
        {
            for (int i = colors; i < data.Length; i++)
            {
                data[i] += data[i - colors];
            }

            return;
        }

        int mask = (1 << bits) - 1;
        long samples = data.Length * 8L / bits;
        for (long s = colors; s < samples; s++)
        {
            int value = (Sample(data, s) + Sample(data, s - colors)) & mask;
            int index = (int)(s * bits / 8), shift = (int)(8 - bits - (s * bits % 8));
            data[index] = (byte)((data[index] & ~(mask << shift)) | (value << shift));
        }
    }

    private int Sample(ReadOnlySpan<byte> data, long s)
    {
        return (data[(int)(s * bits / 8)] >> (int)(8 - bits - (s * bits % 8))) & ((1 << bits) - 1);
    }

    protected override void LookForEnd(int extra)
    {
        if (at >= count && inner.AtEnd(extra))
        {
            End(inner.Error);
        }
    }
}

/// <summary>
/// SubFileDecode: the source's bytes as they are, to the end a marker string or a count gives (PLRM 3.13.3), or all of them.
/// </summary>
internal sealed class SubFileDecoder(PostScriptInterpreter interpreter, PsFile source, int eodCount, byte[] eod) : PsFilterDecoder(interpreter, source)
{
    private readonly bool counted = eod.Length == 0 && eodCount > 0;
    private readonly bool passMarkers = eodCount > 0;
    private int remaining = eodCount;
    private int pass;
    private bool endAfter;

    protected override bool FillsWhole => false;

    protected override int DecodeSome(Span<byte> into)
    {
        if ((counted && remaining == 0) || (pass == 0 && endAfter))
        {
            return EndOfData();
        }

        if (eod.Length > 0)
        {
            if (pass == 0 && !FindMarker(into.Length))
            {
                return 0;
            }
        }
        else if (Source.Available == 0 && !Source.Fill(counted ? Math.Min(remaining, into.Length) : into.Length))
        {
            return EndOfSource();
        }

        int n = Math.Min(into.Length, Source.Available);
        if (eod.Length > 0)
        {
            n = Math.Min(n, pass);
            pass -= n;
        }
        else if (counted)
        {
            n = Math.Min(n, remaining);
            remaining -= n;
        }

        Source.Buffered[..n].CopyTo(into);
        Source.Position += n;
        return n;
    }

    /// <summary>
    /// Finds how many of the next bytes come before the marker (or with it, when it is to be counted), looking no further
    /// than <paramref name="wanted"/> bytes and a marker; false at the end of the data.
    /// </summary>
    private bool FindMarker(int wanted)
    {
        Source.Ensure(eod.Length);
        ReadOnlySpan<byte> input = Source.Buffered;
        if (input.Length == 0)
        {
            EndOfSource();
            return false;
        }

        ReadOnlySpan<byte> window = input[..(int)Math.Min(input.Length, (long)wanted + eod.Length)];
        Interpreter.Charge(eod.Length / 64);
        int found = PsSearch.IndexOf(window, eod);
        if (found < 0)
        {
            pass = window.Length < eod.Length ? window.Length : window.Length - eod.Length + 1;
        }
        else if (passMarkers)
        {
            pass = found + eod.Length;
            endAfter = --remaining == 0;
        }
        else if (found > 0)
        {
            pass = found;
        }
        else
        {
            Source.Position += eod.Length;
            EndOfData();
            return false;
        }

        return true;
    }

    protected override void LookForEnd(int extra)
    {
        if (pass > 0)
        {
            return;
        }

        if (endAfter || (counted && remaining == 0))
        {
            EndOfData();
        }
        else if (eod.Length > 0 && !passMarkers)
        {
            Source.Ensure(eod.Length);
            if (Source.Buffered.StartsWith(eod))
            {
                Source.Position += eod.Length;
                EndOfData();
            }
        }
        else if (Source.Complete && Source.Available == 0)
        {
            EndOfSource();
        }
    }
}
