using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

using Egami;
using Egami.Drawing;

namespace Egap.Pdf.Images;

/// <summary>
/// Puts a PNG's compressed pixel data into an image XObject as it is stored, with the PNG predictors (ISO 32000-2, 7.4.4.4,
/// <c>/Predictor 15</c>): nothing is decoded or compressed again. It takes PNGs that are not interlaced and have no alpha
/// channel (gray, RGB or palette, 1 to 8 bits), without an embedded profile or animation; a transparent colour or a palette
/// with one transparent entry becomes a colour key <c>/Mask</c>. Before the data is used it is inflated once, which checks the
/// zlib checksum and that every row has a filter byte and the size the image needs; a PNG that fails is left to the other writers.
/// </summary>
internal static class PngPassThrough
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The PNG as an image XObject over its stored data, or <see langword="null"/> when it is not one this takes.</summary>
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
        ReadOnlySpan<byte> palette = default, transparency = default;
        long dataLength = 0;
        int at = 8;
        bool header = false, end = false;
        while (at + 12 <= file.Length && !end)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(file[at..]);
            ReadOnlySpan<byte> type = file.Slice(at + 4, 4);
            if (length < 0 || at + 12L + length > file.Length)
            {
                return null;
            }

            ReadOnlySpan<byte> body = file.Slice(at + 8, length);
            if (type.SequenceEqual("IHDR"u8))
            {
                if (length != 13 || header)
                {
                    return null;
                }

                header = true;
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(body);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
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
            else if (type.SequenceEqual("tRNS"u8))
            {
                transparency = body;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                dataLength += length;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                end = true;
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
        if (!header || !end || channels == 0 || !depthOk || width <= 0 || height <= 0 || width != image.Width || height != image.Height || dataLength == 0)
        {
            return null;
        }

        int entries = palette.Length / 3;
        if (colorType == 3 && (palette.Length % 3 != 0 || entries != 1 << depth))
        {
            return null;
        }

        if (colorType == 3 && IsGrayRamp(palette))
        {
            // A gray palette is stored smaller as a gray picture, which the indexed writer makes.
            return null;
        }

        PdfArray? mask = Mask(colorType, depth, transparency, entries);
        if (transparency.Length > 0 && mask is null && !AllOpaque(colorType, transparency))
        {
            // Partial alpha, or several transparent entries: a mask built from the pixels, which the indexed writer makes.
            return null;
        }

        // The compressed data, joined from its IDAT chunks, and its check.
        byte[] data = new byte[dataLength];
        int filled = 0;
        at = 8;
        while (at + 12 <= file.Length)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(file[at..]);
            if (file.Slice(at + 4, 4).SequenceEqual("IDAT"u8))
            {
                file.Slice(at + 8, length).CopyTo(data.AsSpan(filled));
                filled += length;
            }

            at += 12 + length;
        }

        int stride = (int)(((long)width * channels * depth) + 7) / 8;
        if (!Sound(data, stride, height))
        {
            return null;
        }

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
        if (mask is not null)
        {
            stream.Dictionary["Mask"] = mask;
        }

        stream.SetEncodedBytes(data);
        return stream;
    }

    /// <summary>The colour key a <c>tRNS</c> chunk gives (7.4 of the PNG specification): a gray or RGB sample, or the one transparent palette entry; <see langword="null"/> for none.</summary>
    private static PdfArray? Mask(int colorType, int depth, ReadOnlySpan<byte> transparency, int entries)
    {
        if (transparency.IsEmpty)
        {
            return null;
        }

        switch (colorType)
        {
            case 0 when transparency.Length == 2:
                int gray = BinaryPrimitives.ReadUInt16BigEndian(transparency) & ((1 << depth) - 1);
                return [new PdfInteger(gray), new PdfInteger(gray)];
            case 2 when transparency.Length == 6:
                PdfArray key = [];
                for (int i = 0; i < 3; i++)
                {
                    int sample = BinaryPrimitives.ReadUInt16BigEndian(transparency[(i * 2)..]) & ((1 << depth) - 1);
                    key.Add(new PdfInteger(sample));
                    key.Add(new PdfInteger(sample));
                }

                return key;
            case 3:
                int clear = -1;
                for (int i = 0; i < Math.Min(entries, transparency.Length); i++)
                {
                    if (transparency[i] == 255)
                    {
                        continue;
                    }

                    if (transparency[i] != 0 || clear >= 0)
                    {
                        return null;
                    }

                    clear = i;
                }

                return clear < 0 ? null : [new PdfInteger(clear), new PdfInteger(clear)];
            default:
                return null;
        }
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

    /// <summary>Whether a <c>tRNS</c> chunk leaves every pixel opaque (a palette's entries all 255).</summary>
    private static bool AllOpaque(int colorType, ReadOnlySpan<byte> transparency)
    {
        return colorType == 3 && !transparency.ContainsAnyExcept((byte)255);
    }

    /// <summary>
    /// Inflates the zlib data once and checks it: the checksum, the size of <paramref name="height"/> rows of
    /// <paramref name="stride"/> bytes with a filter byte each (none past 4) and no data after.
    /// </summary>
    private static bool Sound(byte[] data, int stride, int height)
    {
        long expected = (stride + 1L) * height;
        if (expected > int.MaxValue / 2)
        {
            return false;
        }

        byte[] rows = ArrayPool<byte>.Shared.Rent((int)expected);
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

            for (int y = 0; y < height; y++)
            {
                if (rows[(y * (stride + 1))] > 4)
                {
                    return false;
                }
            }

            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rows);
        }
    }
}
