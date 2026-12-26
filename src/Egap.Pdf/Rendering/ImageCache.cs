using System.Runtime.CompilerServices;

using Egami;
using Egami.Colors;

namespace Egap.Pdf.Rendering;

/// <summary>
/// Decoded images a document's renders share (design Q14), under a byte budget with the least recently used dropped first.
/// An image is kept for its reduction and for what its colours were made with (<see cref="ColorUse"/>). A dropped raster is
/// left to the garbage collector rather than disposed, as another render on another thread may still be drawing it.
/// </summary>
internal sealed class ImageCache
{
    private readonly Lock gate = new();
    private readonly Dictionary<Key, LinkedListNode<Entry>> entries = [];
    private readonly LinkedList<Entry> order = [];
    private long bytes;

    /// <summary>The cached raster, or one decoded now and kept while it fits in <paramref name="budget"/>.</summary>
    public Raster GetOrDecode(PdfStream image, int reduction, ColorUse colors, long budget, Func<Raster> decode)
    {
        Key key = new(image, reduction, colors);
        lock (gate)
        {
            if (entries.TryGetValue(key, out LinkedListNode<Entry>? hit))
            {
                order.Remove(hit);
                order.AddFirst(hit);
                return hit.Value.Raster;
            }
        }

        Raster raster = decode();
        long size = (long)raster.Width * raster.Height * raster.Layout.BytesPerPixel;
        if (size > budget)
        {
            return raster;
        }

        lock (gate)
        {
            if (entries.TryGetValue(key, out LinkedListNode<Entry>? raced))
            {
                return raced.Value.Raster;
            }

            while (bytes + size > budget && order.Last is LinkedListNode<Entry> oldest)
            {
                order.RemoveLast();
                entries.Remove(oldest.Value.Key);
                bytes -= oldest.Value.Bytes;
            }

            entries[key] = order.AddFirst(new Entry(key, raster, size));
            bytes += size;
        }

        return raster;
    }

    /// <summary>Streams by identity: two equal streams in a file are still two images to cache.</summary>
    private readonly record struct Key(PdfStream Image, int Reduction, ColorUse Colors)
    {
        public bool Equals(Key other)
        {
            return ReferenceEquals(Image, other.Image) && Reduction == other.Reduction && Colors.Equals(other.Colors);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(RuntimeHelpers.GetHashCode(Image), Reduction, Colors);
        }
    }

    private sealed record Entry(Key Key, Raster Raster, long Bytes);
}

/// <summary>
/// What decides the colours an image or shading is made with, besides its own object: the colour spaces of the render (its
/// output intent and CMYK profile), the rendering intent, and the resource entry its colour space reads by name. Stencil
/// masks have no colours of their own and use the default value.
/// </summary>
internal readonly record struct ColorUse(ColorCache? Colors, RenderingIntent Intent, PdfObject? Named)
{
    public bool Equals(ColorUse other)
    {
        return ReferenceEquals(Colors, other.Colors) && Intent == other.Intent && ReferenceEquals(Named, other.Named);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(RuntimeHelpers.GetHashCode(Colors), Intent, RuntimeHelpers.GetHashCode(Named));
    }

    /// <summary>
    /// The resource entry a colour space reads by name: the Default space standing for a device space (8.6.5.6), or the
    /// named space itself, also as the base or alternate of an array space. Null when the resources decide nothing.
    /// </summary>
    public static PdfObject? NamedSpace(PdfObject? space, PdfDictionary? resources, int depth = 0)
    {
        if (depth > 8)
        {
            return null;
        }

        switch (space?.Resolve())
        {
            case PdfName name:
                string? defaultKey = name.Value switch
                {
                    "DeviceGray" or "G" => "DefaultGray",
                    "DeviceRGB" or "RGB" => "DefaultRGB",
                    "DeviceCMYK" or "CMYK" => "DefaultCMYK",
                    _ => null,
                };
                if (defaultKey is not null)
                {
                    // Only a device space named at the top is replaced.
                    return depth == 0 ? resources?.Get<PdfDictionary>("ColorSpace")?.Get(defaultKey)?.Resolve() : null;
                }

                return resources?.Get<PdfDictionary>("ColorSpace")?.Get(name.Value)?.Resolve();
            case PdfArray { Count: > 1 } array:
                return array.GetName(0)?.Value switch
                {
                    "Indexed" or "I" => NamedSpace(array.Get(1), resources, depth + 1),
                    "Separation" or "DeviceN" when array.Count > 2 => NamedSpace(array.Get(2), resources, depth + 1),
                    _ => null,
                };
            default:
                return null;
        }
    }
}
