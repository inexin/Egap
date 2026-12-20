using Egami;
using Egami.Pixels;

namespace Egap.Pdf.Images;

/// <summary>
/// Counts the distinct colours of a picture up to a limit, in order of first appearance, and numbers the pixels by them: the
/// step before a picture of few colours is written as <c>/Indexed</c>. A colour is a packed 32-bit key (alpha, red, green, blue
/// for RGBA pixels; red, green, blue or the gray level for stored samples). Counting stops at the first colour past the limit,
/// so a photograph costs the pixels up to its first few new colours.
/// </summary>
internal sealed class ColourCensus
{
    /// <summary>The colours that have a number below this are found by comparing; the others through the dictionary.</summary>
    private const int Linear = 16;

    private readonly Dictionary<uint, byte> numbers = [];
    private readonly uint[] first = new uint[Linear];
    private readonly List<uint> colours = [];
    private readonly int limit;

    private ColourCensus(int limit)
    {
        this.limit = limit;
    }

    /// <summary>The colours found, in order of first appearance; each one's number is its position.</summary>
    public IReadOnlyList<uint> Colours => colours;

    /// <summary>The colours of the pixels when there are at most <paramref name="limit"/> (up to 256) of them; else <see langword="null"/>.</summary>
    public static ColourCensus? Of(Raster<Rgba8> pixels, int limit)
    {
        ColourCensus census = new(limit);
        uint last = 0;
        bool any = false;
        for (int y = 0; y < pixels.Height; y++)
        {
            foreach (Rgba8 p in pixels.Row(y))
            {
                uint key = Key(p);
                if (any && key == last)
                {
                    continue;
                }

                if (!census.Add(key))
                {
                    return null;
                }

                (last, any) = (key, true);
            }
        }

        return census;
    }

    /// <summary>The colours of 8-bit samples (<paramref name="components"/> 1 or 3 per pixel) when there are at most <paramref name="limit"/> of them.</summary>
    public static ColourCensus? Of(ReadOnlySpan<byte> samples, int components, int limit)
    {
        ColourCensus census = new(limit);
        uint last = 0;
        bool any = false;
        for (int i = 0; i + components <= samples.Length; i += components)
        {
            uint key = Key(samples, i, components);
            if (any && key == last)
            {
                continue;
            }

            if (!census.Add(key))
            {
                return null;
            }

            (last, any) = (key, true);
        }

        return census;
    }

    /// <summary>One byte per pixel: the number of the pixel's colour.</summary>
    public byte[] Numbers(Raster<Rgba8> pixels)
    {
        byte[] result = new byte[pixels.Width * pixels.Height];
        uint last = 0;
        byte lastNumber = 0;
        bool any = false;
        int at = 0;
        for (int y = 0; y < pixels.Height; y++)
        {
            foreach (Rgba8 p in pixels.Row(y))
            {
                uint key = Key(p);
                if (!any || key != last)
                {
                    lastNumber = Number(key);
                    (last, any) = (key, true);
                }

                result[at++] = lastNumber;
            }
        }

        return result;
    }

    /// <summary>One byte per pixel: the number of the colour of each pixel of 8-bit samples.</summary>
    public byte[] Numbers(ReadOnlySpan<byte> samples, int components)
    {
        byte[] result = new byte[samples.Length / components];
        uint last = 0;
        byte lastNumber = 0;
        bool any = false;
        for (int i = 0, at = 0; i + components <= samples.Length; i += components, at++)
        {
            uint key = Key(samples, i, components);
            if (!any || key != last)
            {
                lastNumber = Number(key);
                (last, any) = (key, true);
            }

            result[at] = lastNumber;
        }

        return result;
    }

    private static uint Key(Rgba8 p) => ((uint)p.A << 24) | ((uint)p.R << 16) | ((uint)p.G << 8) | p.B;

    private static uint Key(ReadOnlySpan<byte> samples, int at, int components)
    {
        return components == 1 ? samples[at] : ((uint)samples[at] << 16) | ((uint)samples[at + 1] << 8) | samples[at + 2];
    }

    /// <summary>The number of a colour the census has seen: a few comparisons for the first colours, else a lookup.</summary>
    private byte Number(uint key)
    {
        int n = Math.Min(colours.Count, Linear);
        uint[] known = first;
        for (int i = 0; i < n; i++)
        {
            if (known[i] == key)
            {
                return (byte)i;
            }
        }

        return numbers[key];
    }

    private bool Add(uint key)
    {
        int n = Math.Min(colours.Count, Linear);
        uint[] known = first;
        for (int i = 0; i < n; i++)
        {
            if (known[i] == key)
            {
                return true;
            }
        }

        if (colours.Count > Linear && numbers.ContainsKey(key))
        {
            return true;
        }

        if (colours.Count >= limit)
        {
            return false;
        }

        if (colours.Count < Linear)
        {
            first[colours.Count] = key;
        }
        else
        {
            numbers[key] = (byte)colours.Count;
        }

        colours.Add(key);
        return true;
    }
}
