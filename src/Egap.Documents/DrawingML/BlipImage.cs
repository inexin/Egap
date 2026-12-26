using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Layout;

namespace Egap.Documents.DrawingML;

/// <summary>
/// A picture a DrawingML blip names (<c>a:blip r:embed</c>): its bytes, decoded once, drawn as it is or with the blip's colour
/// changes (ECMA-376 Part 1, 20.1.8: grayscale, bi-level, duotone, colour change and replace, luminance, HSL, tint and the alpha
/// changes) worked out on its pixels and kept for the next draw with the same changes.
/// </summary>
internal sealed class BlipImage
{
    private static readonly XNamespace A = DrawingNs.A;

    private readonly string contentType;
    private readonly byte[] data;
    private readonly object? owner;
    private readonly Dictionary<string, Raster<Rgba8>?> adjusted = new(StringComparer.Ordinal);
    private readonly Queue<string> oldest = new();
    private readonly long keptLimit;
    private readonly Lock decoding = new();
    private EncodedImage? image;
    private Raster<Rgba8>? pixels;
    private bool triedImage;
    private bool triedPixels;

    /// <summary>The most pixels of changed copies kept for one picture (192 MB); the newest copy is kept whatever its size.</summary>
    private const long MostKeptPixels = 48_000_000;

    /// <summary>A picture of the media type <paramref name="contentType"/>; <paramref name="owner"/> is the document or deck it is in.</summary>
    public BlipImage(string contentType, byte[] data, object? owner = null, long keptPixels = MostKeptPixels)
    {
        keptLimit = keptPixels;
        this.owner = owner;
        this.contentType = contentType;
        this.data = data;
    }

    /// <summary>The pixels of the changed copies kept.</summary>
    internal long KeptPixels { get; private set; }

    /// <summary>The picture's size in pixels, or null when it cannot be decoded or draws as vectors.</summary>
    public (int Width, int Height)? PixelSize => Image() is { } decoded ? (decoded.Width, decoded.Height) : null;

    /// <summary>The picture's pixels with the blip's changes, or null when it cannot be decoded.</summary>
    internal Raster<Rgba8>? Samples(XElement blip, Theme theme) => BlipAdjustments.Has(blip) ? Adjusted(blip, theme) : Pixels();

    /// <summary>Whether the picture draws as vectors (a metafile or EPS), which takes no pixel changes.</summary>
    public bool IsVector => PictureDrawers.For(contentType) is not null;

    /// <summary>
    /// Draws the picture stretched over <paramref name="rect"/>, with the colour changes <paramref name="blip"/> holds; a picture that
    /// cannot be read leaves it empty. The blip's fixed transparency (<c>alphaModFix</c>) is the caller's.
    /// </summary>
    public void Draw(Canvas canvas, RectF rect, XElement? blip, Theme theme)
    {
        try
        {
            if (PictureDrawers.For(contentType) is { } drawer)
            {
                object? outer = PictureDrawers.Owner;
                PictureDrawers.Owner = owner ?? outer;
                try
                {
                    drawer.Draw(data, canvas, rect);
                }
                finally
                {
                    PictureDrawers.Owner = outer;
                }

                return;
            }

            if (blip is not null && BlipAdjustments.Has(blip))
            {
                if (Adjusted(blip, theme) is { } changed)
                {
                    canvas.DrawImage(changed, rect);
                }

                return;
            }

            if (Image() is { } decoded)
            {
                canvas.DrawImage(decoded, rect);
            }
        }
        catch (Exception e) when (PictureDrawers.IsDrawFailure(e))
        {
            // A damaged picture, or one in a format Egami has no decoder for: its box stays empty.
        }
    }

    /// <summary>
    /// The picture with the blip's changes, worked out once for each set of changes while the copies fit the budget; past it the
    /// oldest go and are worked out again when asked for.
    /// </summary>
    private Raster<Rgba8>? Adjusted(XElement blip, Theme theme)
    {
        string key = BlipAdjustments.Key(blip, theme);
        lock (adjusted)
        {
            if (adjusted.TryGetValue(key, out Raster<Rgba8>? kept))
            {
                return kept;
            }
        }

        Raster<Rgba8>? changed = Pixels() is { } source ? BlipAdjustments.Apply(source, blip, theme) : null;
        lock (adjusted)
        {
            if (adjusted.TryGetValue(key, out Raster<Rgba8>? first))
            {
                return first;
            }

            if (changed is not null)
            {
                long size = (long)changed.Width * changed.Height;
                while (KeptPixels + size > keptLimit && oldest.TryDequeue(out string? old) && adjusted.Remove(old, out Raster<Rgba8>? gone))
                {
                    KeptPixels -= (long)gone!.Width * gone.Height;
                }

                KeptPixels += size;
                oldest.Enqueue(key);
            }

            adjusted[key] = changed;
            return changed;
        }
    }

    private Raster<Rgba8>? Pixels()
    {
        // Flagged only once the picture is there, so another thread drawing it waits for it instead of finding none.
        lock (decoding)
        {
            if (!triedPixels)
            {
                try
                {
                    pixels = Raster.Load<Rgba8>(data, Imaging.Context);
                }
                catch (Exception e) when (PictureDrawers.IsDrawFailure(e))
                {
                    pixels = null;
                }

                triedPixels = true;
            }

            return pixels;
        }
    }

    private EncodedImage? Image()
    {
        lock (decoding)
        {
            if (!triedImage)
            {
                if (PictureDrawers.For(contentType) is null)
                {
                    try
                    {
                        image = EncodedImage.Load(data, Imaging.Context);
                    }
                    catch (Exception e) when (PictureDrawers.IsDrawFailure(e))
                    {
                        image = null;
                    }
                }

                triedImage = true;
            }

            return image;
        }
    }
}
