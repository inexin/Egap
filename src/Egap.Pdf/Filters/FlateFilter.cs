using System.Buffers;
using System.IO.Compression;

using Egami.Compression;

namespace Egap.Pdf.Filters;

/// <summary>
/// FlateDecode (ISO 32000-2, 7.4.4): decoded with .NET's zlib and encoded with Egami's Deflate encoder (libdeflate's levels 0 to 12). Data with a broken zlib header is read as raw Deflate, and data that
/// breaks off keeps what decoded before the break, with a warning, as other readers do.
/// </summary>
internal static class FlateFilter
{
    public static byte[] Decode(ReadOnlySpan<byte> input, DecodeContext context)
    {
        byte[] data = input.ToArray();
        bool header = HasZlibHeader(data);
        DecodeOutput output;
        bool damaged;
        bool broken = false;
        if (header)
        {
            using Input source = new(data, 0, slowFrom: long.MaxValue);
            (output, damaged) = Inflate(data, source, zlib: true, context);
            if (damaged)
            {
                // The same Deflate data without the wrapper: a wrong checksum does not stop it, and it is read up to the damage.
                broken = true;
                TryRaw(data, 2, context, ref output, ref damaged);
                if (output.Length == 0)
                {
                    // The header may only look like one.
                    TryRaw(data, 0, context, ref output, ref damaged);
                }
            }
        }
        else
        {
            (output, damaged) = Recover(data, 0, context);
            if (damaged || output.Length == 0)
            {
                // A header with a wrong check value or a preset dictionary bit: skip it.
                TryRaw(data, 2, context, ref output, ref damaged);
            }

            context.Warn(PdfWarningCode.DamagedFilterData, "Flate data has no valid zlib header; it was read as raw Deflate.");
        }

        if (damaged)
        {
            context.Warn(PdfWarningCode.DamagedFilterData, $"Flate data is damaged; the {output.Length} bytes decoded before the damage were kept.");
        }
        else if (broken)
        {
            context.Warn(PdfWarningCode.DamagedFilterData, $"Flate data is damaged; {output.Length} bytes were read without its checksum.");
        }

        return output.ToArray();
    }

    /// <summary>Takes what raw Deflate from <paramref name="skip"/> gives when it is more, or as much without damage.</summary>
    private static void TryRaw(byte[] data, int skip, DecodeContext context, ref DecodeOutput output, ref bool damaged)
    {
        if (data.Length <= skip)
        {
            return;
        }

        (DecodeOutput raw, bool rawDamaged) = Recover(data, skip, context);
        if (raw.Length > output.Length || (raw.Length == output.Length && damaged && !rawDamaged))
        {
            (output, damaged) = (raw, rawDamaged);
        }
    }

    /// <summary>
    /// Inflates raw Deflate from <paramref name="skip"/>. The call that meets damage gives nothing, so damaged data is read
    /// again with its last chunk of input fed a byte at a time.
    /// </summary>
    private static (DecodeOutput Output, bool Damaged) Recover(byte[] data, int skip, DecodeContext context)
    {
        using Input source = new(data, skip, slowFrom: long.MaxValue);
        (DecodeOutput output, bool damaged) = Inflate(data, source, zlib: false, context);
        if (damaged)
        {
            using Input slowly = new(data, skip, source.LastRead);
            (output, damaged) = Inflate(data, slowly, zlib: false, context);
        }

        return (output, damaged);
    }

    /// <summary>The Deflate level for <see cref="Encode(ReadOnlySpan{byte})"/>.</summary>
    public const int DefaultLevel = DeflateCompressor.DefaultLevel;

    /// <summary>The Deflate level the optimizer uses where it wants the smallest streams.</summary>
    public const int SmallestLevel = 9;

    // A compressor is not thread-safe and holds its working memory (several MB at levels 10 to 12), so each thread keeps one per level it used.
    [ThreadStatic]
    private static DeflateCompressor?[]? compressors;

    /// <summary>Compresses with zlib (Flate) at <see cref="DefaultLevel"/>.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> data)
    {
        return Encode(data, DefaultLevel);
    }

    /// <summary>Compresses with zlib (Flate) at a level; <see cref="CompressionLevel.SmallestSize"/> is <see cref="SmallestLevel"/>.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> data, CompressionLevel level)
    {
        return Encode(data, level switch
        {
            CompressionLevel.NoCompression => 0,
            CompressionLevel.Fastest => 1,
            CompressionLevel.SmallestSize => SmallestLevel,
            _ => DefaultLevel,
        });
    }

    /// <summary>Compresses with zlib (Flate) at a libdeflate level from 0 (stored) to 12 (near-optimal, slowest).</summary>
    public static byte[] Encode(ReadOnlySpan<byte> data, int level)
    {
        compressors ??= new DeflateCompressor?[DeflateCompressor.MaxLevel + 1];
        DeflateCompressor compressor = compressors[level] ??= new DeflateCompressor(level);
        int bound = DeflateCompressor.GetMaxCompressedLength(data.Length);
        byte[] rented = ArrayPool<byte>.Shared.Rent(bound);
        try
        {
            int written = compressor.Compress(data, rented, DeflateFormat.ZLib);
            return rented.AsSpan(0, written).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static bool HasZlibHeader(ReadOnlySpan<byte> data)
    {
        // RFC 1950: method 8 (deflate), a window of at most 32 KiB, and a header that is a multiple of 31; no preset dictionary.
        return data.Length >= 2 && (data[0] & 0x0F) == 8 && (data[0] >> 4) <= 7 && ((data[0] << 8) | data[1]) % 31 == 0 && (data[1] & 0x20) == 0;
    }

    private static (DecodeOutput Output, bool Damaged) Inflate(byte[] data, Input source, bool zlib, DecodeContext context)
    {
        DecodeOutput output = new(context, data.Length * 4);
        using Stream inflater = zlib ? new ZLibStream(source, CompressionMode.Decompress) : new DeflateStream(source, CompressionMode.Decompress);
        try
        {
            while (true)
            {
                Span<byte> span = output.GetAvailableSpan();
                if (span.IsEmpty)
                {
                    // At a limit: fine if the data ends here, otherwise the limit is exceeded.
                    Span<byte> one = stackalloc byte[1];
                    if (inflater.Read(one) > 0)
                    {
                        output.ThrowLimit();
                    }

                    return (output, false);
                }

                int read = inflater.Read(span);
                if (read == 0)
                {
                    return (output, false);
                }

                output.Advance(read);
            }
        }
        catch (InvalidDataException)
        {
            return (output, true);
        }
    }

    /// <summary>
    /// The compressed bytes from <c>start</c>, handed out one at a time from <c>slowFrom</c> on. It notes where the last
    /// piece handed out began.
    /// </summary>
    private sealed class Input : MemoryStream
    {
        private readonly byte[] data;
        private readonly int start;
        private readonly long slowFrom;

        public Input(byte[] data, int start, long slowFrom)
            : base(data, start, data.Length - start, writable: false)
        {
            this.data = data;
            this.start = start;
            this.slowFrom = slowFrom;
        }

        public long LastRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            long at = Position;
            int count = (int)Math.Min(buffer.Length, at >= slowFrom ? 1 : slowFrom - at);
            count = (int)Math.Min(count, Length - at);
            if (count <= 0)
            {
                return 0;
            }

            data.AsSpan(start + (int)at, count).CopyTo(buffer);
            Position = at + count;
            LastRead = at;
            return count;
        }
    }
}
