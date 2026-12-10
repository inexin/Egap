using System.Buffers.Binary;

using Egap.Pdf.Images;

namespace Egap.Pdf.Pages;

/// <summary>
/// What <see cref="PdfDocument.FromDjVu(string, PdfDjVuOptions?, CancellationToken)"/> needs from a DjVu page's chunks that
/// Egami's reader does not say: the size the background and foreground images are stored at, and how many colours a
/// palette holds (DjVu v3 specification, 8.3). Only the IFF structure and the chunks' first bytes are read.
/// </summary>
internal static class DjVuChunks
{
    /// <summary>
    /// Which layers a page has (<see cref="Found"/> false when its chunks could not be read), and the stored sizes of its
    /// background and foreground images: zero where it has none or the size could not be read.
    /// </summary>
    public readonly record struct Layers(bool Found, bool Mask, bool Background, bool Foreground, int BackgroundWidth, int BackgroundHeight, int ForegroundWidth, int ForegroundHeight, int PaletteColors);

    /// <summary>
    /// The layers of a document's page: <paramref name="page"/> counts the pages of a bundled document, from 0; a single-page
    /// file is its own page; for an indirect document, <paramref name="component"/> gives the page's own file by its id.
    /// </summary>
    public static Layers Read(ReadOnlySpan<byte> file, int page, string pageId, Func<string, byte[]?> component)
    {
        if (file.Length < 16 || !file[..4].SequenceEqual("AT&T"u8) || !file[4..8].SequenceEqual("FORM"u8))
        {
            return default;
        }

        ReadOnlySpan<byte> type = file[12..16];
        if (type.SequenceEqual("DJVU"u8))
        {
            return PageLayers(file, 4);
        }

        if (!type.SequenceEqual("DJVM"u8))
        {
            return default;
        }

        // The directory (8.3.2): flags (bundled in the high bit), the file count, then for a bundled document each file's
        // offset; an indirect one names its files in the compressed part, which the page's id stands in for here.
        foreach ((string id, int start, int length) in Chunks(file, 16, Form(file, 4)))
        {
            if (id != "DIRM")
            {
                continue;
            }

            ReadOnlySpan<byte> dirm = file.Slice(start, length);
            if (dirm.Length < 3)
            {
                return default;
            }

            if ((dirm[0] & 0x80) == 0)
            {
                byte[]? own = component(pageId);
                return own is null ? default : Read(own, 0, "", _ => null);
            }

            int files = BinaryPrimitives.ReadUInt16BigEndian(dirm[1..]);
            int seen = 0;
            for (int i = 0; i < files && 3 + (4 * i) + 4 <= dirm.Length; i++)
            {
                long at = BinaryPrimitives.ReadUInt32BigEndian(dirm[(3 + (4 * i))..]);
                if (at + 12 > file.Length || !file.Slice((int)at, 4).SequenceEqual("FORM"u8))
                {
                    continue;
                }

                int offset = (int)at;

                if (file.Slice(offset + 8, 4).SequenceEqual("DJVU"u8) && seen++ == page)
                {
                    return PageLayers(file, offset);
                }
            }

            return default;
        }

        return default;
    }

    /// <summary>The layers of the FORM:DJVU at <paramref name="form"/>.</summary>
    private static Layers PageLayers(ReadOnlySpan<byte> file, int form)
    {
        Layers layers = new() { Found = true };
        foreach ((string id, int start, int length) in Chunks(file, form + 12, Form(file, form)))
        {
            ReadOnlySpan<byte> data = file.Slice(start, length);
            layers = id switch
            {
                "Sjbz" or "Smmr" => layers with { Mask = true },
                "BG44" or "BGjp" or "BG2k" => layers with { Background = true },
                "FG44" or "FGjp" or "FG2k" or "FGbz" => layers with { Foreground = true },
                _ => layers,
            };
            switch (id)
            {
                case "BG44" when layers.BackgroundWidth == 0:
                    (int bw, int bh) = Iw44Size(data);
                    layers = layers with { BackgroundWidth = bw, BackgroundHeight = bh };
                    break;
                case "FG44" when layers.ForegroundWidth == 0:
                    (int fw, int fh) = Iw44Size(data);
                    layers = layers with { ForegroundWidth = fw, ForegroundHeight = fh };
                    break;
                case "BGjp" when layers.BackgroundWidth == 0:
                    (int jw, int jh, _) = ImageEncoder.JpegFrame(data);
                    layers = layers with { BackgroundWidth = jw, BackgroundHeight = jh };
                    break;
                case "FGjp" when layers.ForegroundWidth == 0:
                    (int gw, int gh, _) = ImageEncoder.JpegFrame(data);
                    layers = layers with { ForegroundWidth = gw, ForegroundHeight = gh };
                    break;
                case "BG2k" when layers.BackgroundWidth == 0:
                    (int kw, int kh) = Jpeg2000Size(data);
                    layers = layers with { BackgroundWidth = kw, BackgroundHeight = kh };
                    break;
                case "FG2k" when layers.ForegroundWidth == 0:
                    (int lw, int lh) = Jpeg2000Size(data);
                    layers = layers with { ForegroundWidth = lw, ForegroundHeight = lh };
                    break;
                case "FGbz" when data.Length >= 3:
                    layers = layers with { PaletteColors = BinaryPrimitives.ReadUInt16BigEndian(data[1..]) };
                    break;
            }
        }

        return layers;
    }

    /// <summary>The end of the FORM at <paramref name="form"/>, within the file.</summary>
    private static int Form(ReadOnlySpan<byte> file, int form)
    {
        long size = BinaryPrimitives.ReadUInt32BigEndian(file[(form + 4)..]);
        return (int)Math.Min(file.Length, form + 8 + size);
    }

    /// <summary>The chunks from <paramref name="at"/> to <paramref name="end"/>: id, data start and length; each padded to an even offset.</summary>
    private static List<(string Id, int Start, int Length)> Chunks(ReadOnlySpan<byte> file, int at, int end)
    {
        List<(string, int, int)> chunks = [];
        while (at + 8 <= end)
        {
            string id = System.Text.Encoding.ASCII.GetString(file.Slice(at, 4));
            long length = BinaryPrimitives.ReadUInt32BigEndian(file[(at + 4)..]);
            int start = at + 8;
            if (length > end - start)
            {
                break;
            }

            chunks.Add((id, start, (int)length));
            at = start + (int)length;
            at += at & 1;
        }

        return chunks;
    }

    /// <summary>An IW44 image's size from its first chunk's header (8.3.8): serial 0, slices, version, then width and height.</summary>
    private static (int Width, int Height) Iw44Size(ReadOnlySpan<byte> data)
    {
        return data.Length >= 8 && data[0] == 0
            ? (BinaryPrimitives.ReadUInt16BigEndian(data[4..]), BinaryPrimitives.ReadUInt16BigEndian(data[6..]))
            : default;
    }

    /// <summary>A JPEG 2000 codestream's size from its SIZ marker segment (ISO/IEC 15444-1, A.5.1), or a JP2 file's.</summary>
    private static (int Width, int Height) Jpeg2000Size(ReadOnlySpan<byte> data)
    {
        int siz = data.IndexOf([(byte)0xFF, (byte)0x51]);
        if (siz < 0 || siz + 20 > data.Length)
        {
            return default;
        }

        long width = BinaryPrimitives.ReadUInt32BigEndian(data[(siz + 6)..]) - (long)BinaryPrimitives.ReadUInt32BigEndian(data[(siz + 14)..]);
        long height = BinaryPrimitives.ReadUInt32BigEndian(data[(siz + 10)..]) - (long)BinaryPrimitives.ReadUInt32BigEndian(data[(siz + 18)..]);
        return width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue ? ((int)width, (int)height) : default;
    }
}
