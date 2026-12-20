using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

using Egami;
using Egami.Drawing;

using Egap.Pdf.Filters;

namespace Egap.Pdf.Images;

/// <summary>
/// Puts a PNG's pixel data into an image XObject as the PNG stores it, with the PNG predictors (ISO 32000-2, 7.4.4.4,
/// <c>/Predictor 15</c>): nothing is decoded to pixels or filtered again. It takes PNGs that are not interlaced and have no
/// alpha or transparency (gray, RGB or palette, 1 to 8 bits), without an embedded profile or animation. Before the data is
/// used it is inflated once, which checks the zlib header, the Adler-32 checksum, that every row has a filter byte and the
/// size the image needs, and that no data follows; a PNG that fails, or was stored with no row filter, is left to the other
/// writers. The stored data is kept when our own Deflate does not make it smaller; else it is deflated again, the rows as they are.
/// </summary>
internal static class PngPassThrough
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The PNG as an image XObject over its pixel data, or <see langword="null"/> when it is not one this takes.</summary>
    public static PdfStream? TryEncode(EncodedImage image)
    {
        if (image.Info.Format.Name != "PNG" || image.Info.Orientation != Egami.Metadata.ImageOrientation.Normal)
        {
            return null;
        }

        ReadOnlySpan<byte> file = image.Data.Span;
        if (file.Length < 8 + 25 || !file[..8].SequenceEqual(Signature))
        {
            return null;
        }

        int width = 0, height = 0, depth = 0, colorType = -1;
        ReadOnlySpan<byte> palette = default;
        List<(int Start, int Length)> parts = [];
        long dataLength = 0;
        bool header = false, end = false;
        for (int at = 8; at + 12 <= file.Length && !end;)
        {
            uint declared = BinaryPrimitives.ReadUInt32BigEndian(file[at..]);
            if (declared > int.MaxValue || at + 12L + declared > file.Length)
            {
                return null;
            }

            int length = (int)declared;
            ReadOnlySpan<byte> type = file.Slice(at + 4, 4);
            ReadOnlySpan<byte> body = file.Slice(at + 8, length);
            if (type.SequenceEqual("IHDR"u8))
            {
                if (length != 13 || header)
                {
                    return null;
                }

                header = true;
                width = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(body), int.MaxValue);
                height = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(body[4..]), int.MaxValue);
                depth = body[8];
                colorType = body[9];
                if (body[10] != 0 || body[11] != 0 || body[12] != 0)
                {
                    return null;
                }
            }
            else if (!header)
            {
                return null;
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                palette = body;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                parts.Add((at + 8, length));
                dataLength += length;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                end = true;
            }
            else if (type.SequenceEqual("tRNS"u8) && !(colorType == 3 && !body.ContainsAnyExcept((byte)255)))
            {
                // A transparent colour or entry becomes a soft mask made from the pixels, which the other writers make.
                return null;
            }
            else if (type.SequenceEqual("iCCP"u8) || type.SequenceEqual("acTL"u8) || type.SequenceEqual("cICP"u8) || type.SequenceEqual("eXIf"u8))
            {
                // A profile, an animation, signalled colour or an orientation: the writers that decode these take the picture.
                return null;
            }

            at += 12 + length;
        }

        int channels = colorType switch { 0 or 3 => 1, 2 => 3, _ => 0 };
        bool depthOk = colorType switch
        {
            0 or 3 => depth is 1 or 2 or 4 or 8,
            2 => depth == 8,
            _ => false,
        };
        if (!header || !end || channels == 0 || !depthOk || width <= 0 || height <= 0 || width != image.Width || height != image.Height || dataLength < 6)
        {
            return null;
        }

        int entries = palette.Length / 3;
        if (colorType == 3 && (palette.Length % 3 != 0 || entries != 1 << depth || IsGrayRamp(palette)))
        {
            // A palette that does not fill its bit depth, or a gray one (stored smaller as gray), is the indexed writer's.
            return null;
        }

        // The compressed data, joined from its IDAT chunks.
        byte[] data = new byte[dataLength];
        int filled = 0;
        foreach ((int start, int length) in parts)
        {
            file.Slice(start, length).CopyTo(data.AsSpan(filled));
            filled += length;
        }

        int stride = (int)((((long)width * channels * depth) + 7) / 8);
        long expected = (stride + 1L) * height;
        if (expected > int.MaxValue / 2)
        {
            return null;
        }

        byte[] rows = ArrayPool<byte>.Shared.Rent((int)expected);
        try
        {
            if (!Sound(data, rows, stride, height, out bool filtered) || !filtered)
            {
                return null;
            }

            // The stored data against our Deflate over the same rows: whichever is smaller goes in.
            byte[] again = FlateFilter.Encode(rows.AsSpan(0, (int)expected));
            byte[] best = again.Length < data.Length ? again : data;
            return Stream(best, width, height, depth, channels, colorType, palette, entries);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rows);
        }
    }

    private static PdfStream Stream(byte[] data, int width, int height, int depth, int channels, int colorType, ReadOnlySpan<byte> palette, int entries)
    {
        PdfObject space = colorType switch
        {
            3 => new PdfArray { PdfName.Get("Indexed"), PdfName.Get("DeviceRGB"), new PdfInteger(entries - 1), PdfString.FromBytes(palette.ToArray()) },
            2 => PdfName.Get("DeviceRGB"),
            _ => PdfName.Get("DeviceGray"),
        };
        PdfStream stream = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(width),
            ["Height"] = new PdfInteger(height),
            ["ColorSpace"] = space,
            ["BitsPerComponent"] = new PdfInteger(depth),
            ["Filter"] = PdfName.Get("FlateDecode"),
            ["DecodeParms"] = new PdfDictionary
            {
                ["Predictor"] = new PdfInteger(15),
                ["Colors"] = new PdfInteger(channels),
                ["BitsPerComponent"] = new PdfInteger(depth),
                ["Columns"] = new PdfInteger(width),
            },
        });
        stream.SetEncodedBytes(data);
        return stream;
    }

    private static bool IsGrayRamp(ReadOnlySpan<byte> palette)
    {
        for (int i = 0; i + 2 < palette.Length; i += 3)
        {
            if (palette[i] != palette[i + 1] || palette[i] != palette[i + 2])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Inflates the zlib data into <paramref name="rows"/> and checks it: a zlib header without a preset dictionary, the size of
    /// <paramref name="height"/> rows of <paramref name="stride"/> bytes with a filter byte each (none past 4), no data after
    /// the stream's end, and the Adler-32 checksum. <paramref name="filtered"/> says whether any row has a filter.
    /// </summary>
    private static bool Sound(byte[] data, byte[] rows, int stride, int height, out bool filtered)
    {
        filtered = false;
        long expected = (stride + 1L) * height;
        int cmf = data[0], flags = data[1];
        if ((cmf & 0x0F) != 8 || (cmf >> 4) > 7 || ((cmf << 8) | flags) % 31 != 0 || (flags & 0x20) != 0)
        {
            return false;
        }

        try
        {
            using MemoryStream source = new(data, writable: false);
            using ZLibStream inflater = new(source, CompressionMode.Decompress);
            int total = 0;
            while (total < expected)
            {
                int read = inflater.Read(rows, total, (int)expected - total);
                if (read <= 0)
                {
                    return false;
                }

                total += read;
            }

            // Nothing may follow: a longer stream is not the picture the size says.
            if (inflater.ReadByte() >= 0)
            {
                return false;
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException)
        {
            return false;
        }

        // The checksum ends the data; with the stream consumed exactly, a missing or damaged one, or junk after it, does not match.
        if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(data.Length - 4)) != Adler32(rows.AsSpan(0, (int)expected)))
        {
            return false;
        }

        for (int y = 0; y < height; y++)
        {
            byte filter = rows[y * (stride + 1)];
            if (filter > 4)
            {
                return false;
            }

            filtered |= filter != 0;
        }

        return true;
    }

    /// <summary>The Adler-32 checksum of RFC 1950.</summary>
    private static uint Adler32(ReadOnlySpan<byte> bytes)
    {
        const uint Mod = 65521;
        uint a = 1, b = 0;
        for (int i = 0; i < bytes.Length;)
        {
            // 5552 bytes at most before the sums can overflow 32 bits.
            int stop = Math.Min(bytes.Length, i + 5552);
            for (; i < stop; i++)
            {
                a += bytes[i];
                b += a;
            }

            a %= Mod;
            b %= Mod;
        }

        return (b << 16) | a;
    }
}
