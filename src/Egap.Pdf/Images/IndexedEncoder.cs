using Egami;
using Egami.Drawing;
using Egami.Formats;
using Egami.Pixels;
using Egami.Quantization;

using Egap.Pdf.Filters;

namespace Egap.Pdf.Images;

/// <summary>
/// Writes a picture whose file stores palette indices (PNG, GIF, BMP, TIFF, TGA, ICO and CUR, PSD) as an image XObject over
/// <c>/Indexed</c> (ISO 32000-2, 8.6.6.3): the indices packed at the fewest bits the palette needs, the palette as the lookup
/// table, no expansion to RGB. A palette of exactly black and white, or a full gray ramp, is written as <c>/DeviceGray</c>
/// instead. Transparency is a soft mask made from the palette's alpha (one bit a pixel when every entry is clear or solid).
/// Only the entries the pixels use are written. A picture that does not fit these (not stored as indices, turned by its orientation, an index past
/// its palette, pixels the indices do not give) is left to the plain writer.
/// </summary>
internal static class IndexedEncoder
{
    /// <summary>Formats whose first frame can hold pixels the indices do not give (an animation's canvas, an icon's mask, a layer).</summary>
    private static readonly string[] Checked = ["GIF", "ICO", "CUR", "PSD"];

    /// <summary>The image as <c>/Indexed</c> (or gray) samples, or <see langword="null"/> when it is not a picture this writes.</summary>
    public static PdfStream? TryEncode(PdfDocument document, EncodedImage image)
    {
        RasterInfo info = image.Info;
        if (info.BitsPerIndex is not (1 or 2 or 4 or 8) || info.Layout.BitsPerChannel > 8 || info.Orientation != Egami.Metadata.ImageOrientation.Normal
            || info.Format.Name is not ("PNG" or "GIF" or "BMP" or "TIFF" or "TGA" or "ICO" or "CUR" or "PSD" or "PCX"))
        {
            return null;
        }

        IndexedImage indexed;
        try
        {
            indexed = IndexedImage.Load(image.Data, info.Format);
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException or InvalidDataException or ArgumentException)
        {
            return null;
        }

        using (indexed)
        {
            return indexed.Width == image.Width && indexed.Height == image.Height ? Write(document, image, indexed) : null;
        }
    }

    private static PdfStream? Write(PdfDocument document, EncodedImage image, IndexedImage indexed)
    {
        ReadOnlySpan<Rgba8> colors = [.. indexed.Palette.Colors];
        int count = colors.Length;
        int width = indexed.Width, height = indexed.Height;
        ReadOnlySpan<byte> indices = indexed.Indices;
        if (count == 0 || indices.Length < width * height)
        {
            return null;
        }

        // Every index must name a palette entry; the colours and alpha the PDF shows are then the palette's.
        int highest = 0;
        for (int i = 0; i < width * height; i++)
        {
            highest = Math.Max(highest, indices[i]);
        }

        if (highest >= count)
        {
            return null;
        }

        if (Array.IndexOf(Checked, image.Info.Format.Name) >= 0 && !ShowsPalette(indexed, colors))
        {
            return null;
        }

        return Build(document, colors, indices[..(width * height)], width, height, indexed.Metadata.IccProfile);
    }

    /// <summary>
    /// The picture as <c>/Indexed</c> or gray samples from a palette and one index per pixel (each below the palette's length,
    /// and showing exactly the pixels); <see langword="null"/> when the ICC profile cannot be the base colour space or the
    /// picture is too small to repay its table.
    /// </summary>
    public static PdfStream? Build(PdfDocument document, ReadOnlySpan<Rgba8> colors, ReadOnlySpan<byte> indices, int width, int height, ReadOnlyMemory<byte> icc)
    {
        int count = colors.Length;
        // Only the entries the pixels use are written, so a 256-entry palette of a dozen colours is a 4-bit picture.
        byte[] numbers = indices.ToArray();
        Span<bool> used = stackalloc bool[256];
        foreach (byte index in numbers)
        {
            used[index] = true;
        }

        int usedCount = used.Count(true);
        if (usedCount < count)
        {
            int[] renumber = new int[256];
            Rgba8[] kept = new Rgba8[usedCount];
            for (int i = 0, next = 0; i < count; i++)
            {
                if (used[i])
                {
                    renumber[i] = next;
                    kept[next++] = colors[i];
                }
            }

            for (int i = 0; i < numbers.Length; i++)
            {
                numbers[i] = (byte)renumber[numbers[i]];
            }

            colors = kept;
            count = usedCount;
        }

        bool transparent = false, partial = false;
        for (int i = 0; i < count; i++)
        {
            transparent |= colors[i].A != 255;
            partial |= colors[i].A is not (0 or 255);
        }

        // The soft mask carries the alpha, so entries that differ only in alpha share one colour in the table: a black bullet
        // with 200 levels of transparency is one colour and a mask, not 200 entries.
        byte[]? maskIndices = null;
        byte[]? entryAlpha = null;
        if (transparent)
        {
            maskIndices = numbers;
            entryAlpha = new byte[count];
            for (int i = 0; i < count; i++)
            {
                entryAlpha[i] = colors[i].A;
            }

            (colors, numbers) = MergeAlpha(colors, numbers);
            count = colors.Length;
        }

        indices = numbers;
        int bits = count <= 2 ? 1 : count <= 4 ? 2 : count <= 16 ? 4 : 8;

        PdfObject? profile = ImageEncoder.RgbProfile(document, icc, out bool unusable);
        if (unusable)
        {
            return null;
        }

        PdfStream stream;
        bool flip = false;
        if (profile is null && IsGray(colors, bits, out flip))
        {
            // Gray samples: the indices are the gray levels (or, for black and white in the other order, their complement).
            stream = ImageEncoder.PackedStream(Pack(indices, width, height, bits, flip ? (byte)((1 << bits) - 1) : (byte)0), width, height, bits, PdfName.Get("DeviceGray"));
        }
        else
        {
            // The table costs more than it saves in a picture of a few pixels.
            if ((long)width * height < 3L * count * 3)
            {
                return null;
            }

            byte[] table = new byte[count * 3];
            for (int i = 0; i < count; i++)
            {
                table[i * 3] = colors[i].R;
                table[(i * 3) + 1] = colors[i].G;
                table[(i * 3) + 2] = colors[i].B;
            }

            PdfArray space = [PdfName.Get("Indexed"), profile ?? PdfName.Get("DeviceRGB"), new PdfInteger(count - 1), PdfString.FromBytes(table)];
            stream = ImageEncoder.PackedStream(Pack(indices, width, height, bits, 0), width, height, bits, space);
        }

        if (transparent)
        {
            // Alpha as a soft mask, one bit a pixel when every entry is clear or solid. A colour key or stencil mask would show
            // the same pixels where a viewer does not smooth them, but not where it resamples the picture.
            PdfStream mask;
            if (partial)
            {
                byte[] alpha = new byte[width * height];
                for (int i = 0; i < alpha.Length; i++)
                {
                    alpha[i] = entryAlpha![maskIndices![i]];
                }

                mask = ImageEncoder.ImageStream(alpha, width, height, 1, PdfName.Get("DeviceGray"), 8);
            }
            else
            {
                byte[] solid = new byte[width * height];
                for (int i = 0; i < solid.Length; i++)
                {
                    solid[i] = (byte)(entryAlpha![maskIndices![i]] == 0 ? 0 : 1);
                }

                mask = ImageEncoder.PackedStream(Pack(solid, width, height, 1, 0), width, height, 1, PdfName.Get("DeviceGray"));
            }

            stream.Dictionary["SMask"] = document.Objects.Add(mask);
        }

        return stream;
    }

    /// <summary>
    /// The palette with entries of one colour merged whatever their alpha (a fully clear entry joins the first visible colour,
    /// as it shows nothing), and the indices renumbered to match; every entry keeps full alpha, which the soft mask takes over.
    /// The colours come out in the order of their first entry.
    /// </summary>
    private static (Rgba8[] Colors, byte[] Indices) MergeAlpha(ReadOnlySpan<Rgba8> colors, byte[] indices)
    {
        int firstVisible = -1;
        for (int i = 0; i < colors.Length && firstVisible < 0; i++)
        {
            if (colors[i].A != 0)
            {
                firstVisible = i;
            }
        }

        Dictionary<uint, int> seen = [];
        int[] map = new int[colors.Length];
        List<Rgba8> merged = [];
        for (int i = 0; i < colors.Length; i++)
        {
            Rgba8 c = colors[i].A == 0 && firstVisible >= 0 ? colors[firstVisible] : colors[i];
            uint key = ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            if (!seen.TryGetValue(key, out int at))
            {
                at = merged.Count;
                seen[key] = at;
                merged.Add(new Rgba8(c.R, c.G, c.B, 255));
            }

            map[i] = at;
        }

        byte[] mapped = new byte[indices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            mapped[i] = (byte)map[indices[i]];
        }

        return ([.. merged], mapped);
    }

    /// <summary>
    /// Whether the indices and palette show the pixels the picture decodes to: formats that can leave pixels out of the indices
    /// (a smaller first frame, an icon's mask) are compared pixel by pixel.
    /// </summary>
    private static bool ShowsPalette(IndexedImage indexed, ReadOnlySpan<Rgba8> colors)
    {
        using Raster shown = indexed.ToRaster();
        using Raster<Rgba8> pixels = shown.As<Rgba8>();
        ReadOnlySpan<byte> indices = indexed.Indices;
        for (int y = 0; y < indexed.Height; y++)
        {
            Span<Rgba8> row = pixels.Row(y);
            for (int x = 0; x < indexed.Width; x++)
            {
                Rgba8 want = colors[indices[(y * indexed.Width) + x]];
                Rgba8 got = row[x];

                // A transparent pixel shows nothing, whatever colour its entry holds.
                if (got.A != want.A || (want.A != 0 && (got.R != want.R || got.G != want.G || got.B != want.B)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Whether the palette is the gray ramp of its bit depth (black and white for one bit): the indices can then be written as
    /// gray samples, flipped (<paramref name="inverted"/>) for white first. A fully transparent entry may hold any colour.
    /// </summary>
    private static bool IsGray(ReadOnlySpan<Rgba8> colors, int bits, out bool inverted)
    {
        inverted = false;
        if (Ramp(colors, bits, flip: false))
        {
            return true;
        }

        inverted = bits == 1 && Ramp(colors, bits, flip: true);
        return inverted;
    }

    private static bool Ramp(ReadOnlySpan<Rgba8> colors, int bits, bool flip)
    {
        int max = (1 << bits) - 1;
        for (int i = 0; i < colors.Length; i++)
        {
            int sample = flip ? max - i : i;
            int level = ((sample * 255) + (max / 2)) / max;
            if (colors[i].A != 0 && (colors[i].R != level || colors[i].G != level || colors[i].B != level))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Packs one-byte indices into rows of <paramref name="bits"/> bits, most significant first, each row ending on a byte; <paramref name="flip"/> is XORed into every index.</summary>
    internal static byte[] Pack(ReadOnlySpan<byte> indices, int width, int height, int bits, byte flip)
    {
        int stride = ((width * bits) + 7) / 8;
        byte[] packed = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = indices.Slice(y * width, width);
            Span<byte> target = packed.AsSpan(y * stride, stride);
            if (bits == 8)
            {
                for (int x = 0; x < width; x++)
                {
                    target[x] = (byte)(row[x] ^ flip);
                }

                continue;
            }

            int perByte = 8 / bits;
            for (int x = 0; x < width; x++)
            {
                int shift = 8 - (bits * ((x % perByte) + 1));
                target[x / perByte] |= (byte)(((row[x] ^ flip) & ((1 << bits) - 1)) << shift);
            }
        }

        return packed;
    }
}
