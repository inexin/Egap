using Egami;
using Egami.Pixels;

namespace Egap.Pdf.Redaction;

/// <summary>
/// Redacts the pixels of an image (Phase 5 design Q9): every pixel whose centre falls in an area takes that area's overlay
/// colour (black without one) and the image is encoded again, as JPEG when it was JPEG and losslessly otherwise. A stencil
/// mask's covered samples stop painting instead. The result is a new image XObject; the original stays for any other use.
/// </summary>
internal static class ImageRedactor
{
    /// <summary>The redacted image, or null when no pixel centre is covered.</summary>
    public static PdfStream? Redact(PdfDocument document, PdfImage image, PdfMatrix placement, IReadOnlyList<PdfRectangle> areas, IReadOnlyList<PdfRgbColor?> fills)
    {
        CheckSize(document, image.Width, image.Height);
        if (!placement.TryInvert(out PdfMatrix inverse))
        {
            return null;
        }

        // The pixels are the decoded picture's: the data may hold another size than /Width and /Height say.
        using Raster<Rgba8> raster = image.ToRaster<Rgba8>();
        int width = raster.Width, height = raster.Height;
        CheckSize(document, width, height);
        if (width <= 0 || height <= 0)
        {
            throw new PdfException("The image's size is not known.");
        }

        int?[] cover = new int?[width * height];
        bool any = false;
        for (int a = 0; a < areas.Count; a++)
        {
            // Only the pixels inside the area's box in image space are tested.
            PdfRectangle box = inverse.Transform(areas[a]);
            int left = Math.Clamp((int)Math.Floor(box.Left * width), 0, width), right = Math.Clamp((int)Math.Ceiling(box.Right * width), 0, width);
            int top = Math.Clamp((int)Math.Floor((1 - box.Top) * height), 0, height), bottom = Math.Clamp((int)Math.Ceiling((1 - box.Bottom) * height), 0, height);
            for (int row = top; row < bottom; row++)
            {
                for (int column = left; column < right; column++)
                {
                    PdfPoint centre = placement.Transform(new PdfPoint((column + 0.5) / width, 1 - ((row + 0.5) / height)));
                    if (cover[(row * width) + column] is null && ContentRedactor.Contains(areas[a], new PdfRectangle(centre.X, centre.Y, centre.X, centre.Y)))
                    {
                        cover[(row * width) + column] = a;
                        any = true;
                    }
                }
            }
        }

        if (!any)
        {
            return null;
        }

        PdfStream redacted = image.IsStencilMask ? Stencil(image, raster, cover) : Pixels(document, image, raster, cover, fills);

        // The copy stays on the image's layer and keeps its rendering intent.
        foreach (string key in (string[])["OC", "Intent"])
        {
            if (image.Stream?.Dictionary[key] is PdfObject kept)
            {
                redacted.Dictionary[key] = kept switch { PdfDictionary direct => direct.Clone(), PdfArray direct => direct.Clone(), _ => kept };
            }
        }

        return redacted;
    }

    /// <summary>
    /// An image bigger than a decoded stream may be cannot be decoded to redact its pixels; the caller removes it whole.
    /// </summary>
    private static void CheckSize(PdfDocument document, int width, int height)
    {
        if (width > 0 && height > 0 && (long)width * height * 4 > document.Options.MaxDecodedStreamBytes)
        {
            throw new PdfLimitException(nameof(PdfReadOptions.MaxDecodedStreamBytes), $"The {width} by {height} image is too large to redact pixel by pixel.");
        }
    }

    private static PdfStream Pixels(PdfDocument document, PdfImage image, Raster<Rgba8> raster, int?[] cover, IReadOnlyList<PdfRgbColor?> fills)
    {
        int width = raster.Width;
        for (int i = 0; i < cover.Length; i++)
        {
            if (cover[i] is int area)
            {
                PdfRgbColor fill = fills[area] ?? new PdfRgbColor(0, 0, 0);
                raster.SetPixel(i % width, i / width, new Rgba8((byte)Math.Round(fill.Red * 255), (byte)Math.Round(fill.Green * 255), (byte)Math.Round(fill.Blue * 255), 255));
            }
        }

        bool jpeg = image.ImageCodec?.Value == "DCTDecode";
        PdfStream encoded = jpeg ? Images.ImageEncoder.EncodeJpeg(document, raster, 90) : Images.ImageEncoder.Encode(document, raster);
        if (image.Parameters.GetBool("Interpolate") == true)
        {
            encoded.Dictionary["Interpolate"] = PdfBoolean.True;
        }

        return encoded;
    }

    /// <summary>A stencil mask with its covered samples set so they paint nothing (8.9.6.2), stored with Flate.</summary>
    private static PdfStream Stencil(PdfImage image, Raster<Rgba8> raster, int?[] cover)
    {
        // The decoded mask is opaque where it paints, whatever its codec and /Decode; a sample of 0 paints.
        int width = raster.Width, height = raster.Height, stride = (width + 7) / 8;
        byte[] samples = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                if (row[x].A == 0 || cover[(y * width) + x] is not null)
                {
                    samples[(y * stride) + (x / 8)] |= (byte)(0x80 >> (x % 8));
                }
            }
        }

        PdfDictionary dictionary = new()
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(width),
            ["Height"] = new PdfInteger(height),
            ["ImageMask"] = PdfBoolean.True,
            ["BitsPerComponent"] = new PdfInteger(1),
        };
        if (image.Parameters.GetBool("Interpolate") == true)
        {
            dictionary["Interpolate"] = PdfBoolean.True;
        }

        PdfStream stream = new(dictionary);
        stream.SetDecodedBytes(samples);
        return stream;
    }
}
