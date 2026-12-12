using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Egami;
using Egami.Formats.Ccitt;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Pdf.Images;

namespace Egap.Pdf.PostScript;

/// <summary>A decoder that gathers all its encoded data on the first read and decodes it at once.</summary>
internal abstract class WholeDecoder(PostScriptInterpreter interpreter, PsFile source) : PsFilterDecoder(interpreter, source)
{
    private byte[]? decoded;
    private int at;

    /// <summary>The decoded data, or null when it is damaged.</summary>
    protected abstract byte[]? DecodeAll();

    protected override int DecodeSome(Span<byte> into)
    {
        decoded ??= DecodeAll();
        if (decoded is null)
        {
            return End(Source.Error != PsError.None ? Source.Error : PsError.IOError);
        }

        int n = Math.Min(into.Length, decoded.Length - at);
        if (n == 0)
        {
            return EndOfData();
        }

        decoded.AsSpan(at, n).CopyTo(into);
        at += n;
        return n;
    }

    protected override void LookForEnd(int extra)
    {
        if (decoded is not null && at >= decoded.Length)
        {
            EndOfData(extra);
        }
    }

    /// <summary>Adds to a growing buffer, each growth counted before it is made.</summary>
    protected void Append(ref byte[] buffer, ref int length, ReadOnlySpan<byte> bytes)
    {
        long needed = (long)length + bytes.Length;
        if (needed > buffer.Length)
        {
            long size = Math.Min(Math.Max(needed, Math.Max(buffer.Length * 2L, 4096)), Array.MaxLength);
            if (size < needed)
            {
                throw new PdfLimitException(nameof(PostScriptLimits.MaxMemory), "A filter's data is too long.");
            }

            Interpreter.Allocate(size - buffer.Length);
            Array.Resize(ref buffer, (int)size);
        }

        bytes.CopyTo(buffer.AsSpan(length));
        length += bytes.Length;
        Interpreter.Charge(1 + (bytes.Length / 16));
    }
}

/// <summary>DCTDecode: a JPEG's samples, 8 bits a component (PLRM 3.13.3).</summary>
internal sealed class DctDecoder(PostScriptInterpreter interpreter, PsFile source, int? colorTransform) : WholeDecoder(interpreter, source)
{
    private byte[]? gathered;

    /// <summary>
    /// The JPEG, with its colour transform given in an Adobe marker when a parameter gave one, for a PDF to hold as it is;
    /// null when the source holds none. The decoded samples can still be read afterwards.
    /// </summary>
    public byte[]? Gather()
    {
        return gathered ??= ReadJpeg();
    }

    protected override byte[]? DecodeAll()
    {
        if (Gather() is not { } jpeg)
        {
            return null;
        }

        (int width, int height, int components) = ImageEncoder.JpegFrame(jpeg);
        if (width <= 0 || height <= 0 || components is not (1 or 3 or 4))
        {
            return null;
        }

        // Room for the decoder's planes and raster besides the samples given out.
        long size = (long)width * height * components;
        if (size > Interpreter.MemoryAvailable / 4)
        {
            throw new PdfLimitException(nameof(PostScriptLimits.MaxMemory), $"A JPEG of {width} x {height} pixels takes more memory than is left.");
        }

        Interpreter.Charge(size / 16);
        Interpreter.Allocate(size);
        byte[] samples = new byte[size];
        try
        {
            switch (components)
            {
                case 1:
                    Copy(Raster.Load<Gray8>(jpeg, JpegFormat.Info), samples);
                    break;
                case 3:
                    Copy(Raster.Load<Rgb8>(jpeg, JpegFormat.Info), samples);
                    break;
                default:
                    Copy(Raster.Load<Cmyk8>(jpeg, JpegFormat.Info), samples);

                    // As stored: Egami undoes the inversion Adobe applications write, which the program's Decode array undoes here.
                    foreach (ref byte s in samples.AsSpan())
                    {
                        s = (byte)(255 - s);
                    }

                    break;
            }
        }
        catch (Exception e) when (e is EgamiException or InvalidDataException)
        {
            return null;
        }

        return samples;
    }

    private static void Copy<TPixel>(Raster<TPixel> raster, byte[] samples)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using (raster)
        {
            int stride = raster.Width * Unsafe.SizeOf<TPixel>();
            for (int y = 0; y < raster.Height; y++)
            {
                MemoryMarshal.AsBytes(raster.Row(y)).CopyTo(samples.AsSpan(y * stride));
            }
        }
    }

    /// <summary>The JPEG from its start-of-image marker to its end-of-image marker, where the source is left.</summary>
    private byte[]? ReadJpeg()
    {
        // What comes before the image, such as a line end, is skipped.
        const int MaxSkipped = 1024;
        int first = -1, second = Source.ReadByte();
        for (int skipped = 0; first != 0xFF || second != 0xD8; skipped++)
        {
            if (second < 0 || skipped > MaxSkipped)
            {
                return null;
            }

            first = second;
            second = Source.ReadByte();
        }

        byte[] jpeg = [];
        int length = 0;
        Append(ref jpeg, ref length, [0xFF, 0xD8]);
        bool adobe = false;
        while (true)
        {
            // A marker: 0xFF, any number of times, and a code.
            int b = Source.ReadByte();
            while (b >= 0 && b != 0xFF)
            {
                b = Source.ReadByte();
            }

            while (b == 0xFF)
            {
                b = Source.ReadByte();
            }

            if (b < 0)
            {
                // Data cut short still decodes as far as it goes.
                return Source.Error == PsError.None ? Finish(jpeg, length, adobe) : null;
            }

            if (b == 0)
            {
                continue;
            }

            Append(ref jpeg, ref length, [0xFF, (byte)b]);
            if (b == 0xD9)
            {
                return Finish(jpeg, length, adobe);
            }

            if (b is 0x01 or (>= 0xD0 and <= 0xD8))
            {
                continue;
            }

            int segment = length;
            int high = Source.ReadByte(), low = Source.ReadByte();
            if (high >= 0 && low >= 0)
            {
                Append(ref jpeg, ref length, [(byte)high, (byte)low]);
                Take(ref jpeg, ref length, ((high << 8) | low) - 2);
            }

            adobe |= b == 0xEE && length - segment >= 12 && jpeg.AsSpan(segment + 2, 5).SequenceEqual("Adobe"u8);
            if (b == 0xDA)
            {
                TakeScan(ref jpeg, ref length);
            }
        }
    }

    private void Take(ref byte[] jpeg, ref int length, int count)
    {
        while (count > 0 && HasInput())
        {
            int n = Math.Min(count, Source.Available);
            Append(ref jpeg, ref length, Source.Buffered[..n]);
            Source.Position += n;
            count -= n;
        }
    }

    /// <summary>Entropy-coded data, to the marker that is not a restart or a stuffed zero.</summary>
    private void TakeScan(ref byte[] jpeg, ref int length)
    {
        while (true)
        {
            Source.Ensure(2);
            ReadOnlySpan<byte> input = Source.Buffered;
            if (input.Length < 2)
            {
                return;
            }

            int at = 0;
            bool ended = false;
            while (at + 1 < input.Length)
            {
                int ff = input[at..^1].IndexOf((byte)0xFF);
                if (ff < 0)
                {
                    at = input.Length - 1;
                    break;
                }

                at += ff;
                if (input[at + 1] is not (0 or (>= 0xD0 and <= 0xD7)))
                {
                    ended = true;
                    break;
                }

                at += 2;
            }

            Append(ref jpeg, ref length, input[..at]);
            Source.Position += at;
            if (ended)
            {
                return;
            }
        }
    }

    private byte[] Finish(byte[] jpeg, int length, bool adobe)
    {
        if (jpeg.AsSpan(length - 2, 2) is not [0xFF, 0xD9])
        {
            Append(ref jpeg, ref length, [0xFF, 0xD9]);
        }

        // The transform a parameter gives counts when no Adobe marker does (PLRM table 3.22).
        Interpreter.Allocate(length + 16L);
        if (colorTransform is not { } transform || adobe)
        {
            return jpeg[..length];
        }

        (_, _, int components) = ImageEncoder.JpegFrame(jpeg.AsSpan(0, length));
        byte code = transform == 0 || components is not (3 or 4) ? (byte)0 : components == 4 ? (byte)2 : (byte)1;
        return [0xFF, 0xD8, 0xFF, 0xEE, 0, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, code, .. jpeg.AsSpan(2, length - 2)];
    }
}

/// <summary>CCITTFaxDecode (PLRM 3.13.3, table 3.21), decoded by Egami.</summary>
internal sealed class CcittDecoder(PostScriptInterpreter interpreter, PsFile source, CcittFaxParameters parameters) : WholeDecoder(interpreter, source)
{
    private long RowBytes => ((long)parameters.Columns + 7) / 8;

    protected override byte[]? DecodeAll()
    {
        if (RowBytes > Interpreter.MemoryAvailable / 4)
        {
            throw new PdfLimitException(nameof(PostScriptLimits.MaxMemory), $"CCITT rows of {parameters.Columns} pixels take more memory than is left.");
        }

        byte[] data = [];
        int length = 0;

        // Without an end-of-block the rows say where the data ends, and a program goes on there.
        if (!parameters.EndOfBlock && parameters.Rows > 0 && Source.Decoder is null)
        {
            length = RowsEnd(Source.Buffered);
            Append(ref data, ref length, []);
            data = Source.Buffered[..length].ToArray();
            Source.Position += length;
        }
        else
        {
            EndOfBlockFinder finder = new(parameters.K < 0 ? 2 : 6, parameters.K > 0);
            bool ended = false;
            while (!ended && HasInput())
            {
                ReadOnlySpan<byte> input = Source.Buffered;
                int used = finder.Find(input);
                ended = used >= 0;
                used = ended ? used : input.Length;
                Append(ref data, ref length, input[..used]);
                Source.Position += used;
            }
        }

        if (Source.Error != PsError.None)
        {
            return null;
        }

        // An end-of-block alone is an image without rows.
        return IsEndOfBlock(data.AsSpan(0, length)) ? [] : DecodeRows(data.AsSpan(0, length));
    }

    /// <summary>Whether <paramref name="data"/> is end-of-line codes and nothing before or between them.</summary>
    private bool IsEndOfBlock(ReadOnlySpan<byte> data)
    {
        int zeros = 0, tag = 0;
        for (int bit = 0; bit < data.Length * 8; bit++)
        {
            bool one = (data[bit >> 3] & (0x80 >> (bit & 7))) != 0;
            if (tag > 0)
            {
                tag--;
            }
            else if (!one)
            {
                zeros++;
            }
            else if (zeros < 11)
            {
                return false;
            }
            else
            {
                zeros = 0;
                tag = parameters.K > 0 ? 1 : 0;
            }
        }

        return true;
    }

    private byte[]? DecodeRows(ReadOnlySpan<byte> data)
    {
        long left = Math.Max(1, Interpreter.MemoryAvailable / 3);
        try
        {
            // With an end-of-block expected, Rows does not count (table 3.21).
            byte[] decoded = CcittFax.Decode(data, parameters with { Rows = 0 }, out int rows, Context(left));
            Interpreter.Charge(decoded.Length / 16);
            Interpreter.Allocate(decoded.Length);
            return !parameters.EndOfBlock && parameters.Rows > 0 && rows > parameters.Rows ? decoded[..(int)(parameters.Rows * RowBytes)] : decoded;
        }
        catch (LimitExceededException)
        {
            throw new PdfLimitException(nameof(PostScriptLimits.MaxMemory), "CCITT data decodes to more memory than is left.");
        }
        catch (EgamiException)
        {
            return null;
        }
    }

    private static EgamiContext Context(long maxBytes)
    {
        return new() { Limits = new SafetyLimits { MaxWidth = int.MaxValue, MaxHeight = int.MaxValue, MaxPixels = long.MaxValue, MaxTotalBytes = maxBytes } };
    }

    /// <summary>The fewest bytes of <paramref name="data"/> that hold all the rows the parameters name.</summary>
    private int RowsEnd(ReadOnlySpan<byte> data)
    {
        int low = 0, high = Math.Min(256, data.Length);
        while (high < data.Length && Rows(data[..high]) < parameters.Rows)
        {
            low = high;
            high = (int)Math.Min(high * 2L, data.Length);
        }

        while (low + 1 < high)
        {
            int middle = low + ((high - low) / 2);
            if (Rows(data[..middle]) >= parameters.Rows)
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }

        return high;
    }

    /// <summary>How many rows <paramref name="data"/> holds, counted to a few more than the parameters name.</summary>
    private int Rows(ReadOnlySpan<byte> data)
    {
        long most = RowBytes * (parameters.Rows + 64L);
        Interpreter.Charge(1 + (Math.Min(most, data.Length * 8L * RowBytes) / 64));
        try
        {
            CcittFax.Decode(data, parameters with { Rows = 0 }, out int rows, Context(Math.Max(1, Math.Min(most, Interpreter.MemoryAvailable / 3))));
            return rows;
        }
        catch (LimitExceededException)
        {
            return parameters.Rows;
        }
        catch (EgamiException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Looks for the end-of-block pattern in fax data: end-of-line codes (eleven zeros or more and a one) right after each
    /// other, two for Group 4 and six for Group 3. No other data holds an end-of-line code twice in a row, so fewer than six
    /// end a Group 3 block too.
    /// </summary>
    private struct EndOfBlockFinder(int needed, bool tagged)
    {
        private int zeros, codes;
        private bool data, skipTag;

        /// <summary>Where in <paramref name="bytes"/> the byte after the pattern is, or -1.</summary>
        public int Find(ReadOnlySpan<byte> bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                if (b == 0 && !skipTag)
                {
                    zeros = Math.Min(zeros + 8, 1 << 30);
                    continue;
                }

                for (int bit = 7; bit >= 0; bit--)
                {
                    if (skipTag)
                    {
                        // Mixed coding: the bit after each end-of-line says how the next row is coded.
                        skipTag = false;
                    }
                    else if (((b >> bit) & 1) == 0)
                    {
                        zeros++;
                    }
                    else if (zeros >= 11)
                    {
                        codes = data ? 1 : codes + 1;
                        data = false;
                        zeros = 0;
                        skipTag = tagged;
                        if (codes == needed)
                        {
                            return i + 1;
                        }
                    }
                    else
                    {
                        if (codes >= 2 && !data)
                        {
                            // The last code ended as many bits before this one as there are zeros between them.
                            int back = zeros + 1 - (7 - bit);
                            return Math.Max(0, i + 1 - (back <= 0 ? 0 : (back + 7) / 8));
                        }

                        data = true;
                        zeros = 0;
                    }
                }
            }

            return -1;
        }
    }
}
