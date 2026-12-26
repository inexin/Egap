using Egami.Pixels;

using Egap.Pdf.Images;

namespace Egap.Pdf.Optimizing;

/// <summary>
/// The optimizer's palette pass: an 8-bit gray or RGB image with no image codec (Flate, LZW or uncompressed) that shows at
/// most 256 colours (16 for gray, where fewer bits are the only gain) is rewritten over <c>/Indexed</c> at the fewest bits its
/// colours need, as Egap writes such pictures when it draws them. Every pixel stays exactly as it was, so this runs in every
/// preset and with lossless options; the result is kept only when it is at least as much smaller as the image pass asks of
/// any change. The image keeps its object, its soft mask and every other entry.
/// </summary>
internal static class IndexedPass
{
    /// <summary>The image rewritten over <c>/Indexed</c>, or <see langword="null"/> when it is not one this takes or the saving is too small.</summary>
    public static ImageChange? Optimize(PdfDocument document, SurveyedImage surveyed, ImageSettings settings, ImageColorSpace space)
    {
        PdfImage image = surveyed.Image;
        if (image.Stream is not PdfStream stream || image.BitsPerComponent != 8 || space.Family is not (ColorFamily.Gray or ColorFamily.Rgb)
            || stream.Dictionary.Get("Decode") is not null || stream.Dictionary.Get("Mask") is not null || stream.Dictionary.Get("SMaskInData") is not null)
        {
            return null;
        }

        // A soft mask's /Matte is in the image's colour space, which an index could not stand in for (11.6.5.3).
        if (surveyed.SoftMask?.Dictionary.ContainsKey("Matte") == true)
        {
            return null;
        }

        // The colour space becomes the base of the Indexed one, so it must be one that can stand there on its own.
        PdfObject? original = stream.Dictionary.Get("ColorSpace");
        if (original is PdfName name ? name.Value is not ("DeviceGray" or "DeviceRGB") : original is not PdfArray)
        {
            return null;
        }

        ImageDecoder.StoredSamples? stored;
        try
        {
            stored = ImageDecoder.ReadStored(image);
        }
        catch (PdfException)
        {
            return null;
        }

        int components = space.Components;
        if (stored is null || stored.Components != components || stored.Width != image.Width || stored.Height != image.Height
            || stored.Data.Length < image.Width * image.Height * components)
        {
            return null;
        }

        int limit = components == 1 ? 16 : 256;
        if (ColourCensus.Of(stored.Data, components, limit) is not { } census)
        {
            return null;
        }

        int count = census.Colours.Count;
        int bits = count <= 2 ? 1 : count <= 4 ? 2 : count <= 16 ? 4 : 8;
        byte[] table = new byte[count * components];
        for (int i = 0; i < count; i++)
        {
            uint key = census.Colours[i];
            if (components == 1)
            {
                table[i] = (byte)key;
            }
            else
            {
                (table[i * 3], table[(i * 3) + 1], table[(i * 3) + 2]) = ((byte)(key >> 16), (byte)(key >> 8), (byte)key);
            }
        }

        // An array of the image's own already has its place: a reference goes in as it is, an array as a copy.
        PdfObject colours = stream.Dictionary["ColorSpace"] is PdfReference reference ? reference : original is PdfArray array ? array.Clone() : original;
        PdfArray indexed = [PdfName.Get("Indexed"), colours, new PdfInteger(count - 1), PdfString.FromBytes(table)];
        byte[] numbers = census.Numbers(stored.Data, components);
        PdfStream encoded = ImageEncoder.PackedStream(IndexedEncoder.Pack(numbers, image.Width, image.Height, bits, 0), image.Width, image.Height, bits, indexed);

        PdfStream? mask = surveyed.SoftMask;
        long before = stream.EncodedLength + (mask?.EncodedLength ?? 0);
        // The table is part of the colour space entry, not of the stream: counted at what a hex string takes.
        long after = encoded.EncodedLength + (mask?.EncodedLength ?? 0) + (table.Length * 2L);
        if (after > before * (1 - settings.MinSaving))
        {
            return null;
        }

        ImageChange change = new(stream, image.Width, image.Height, image.Width, image.Height, before, after,
            surveyed.EffectiveResolution, surveyed.EffectiveResolution, "Indexed");
        ImageRecompressor.Apply(document, stream, encoded, null);
        return change;
    }
}
