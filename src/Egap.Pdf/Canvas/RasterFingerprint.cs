using System.Runtime.InteropServices;
using System.Security.Cryptography;

using Egami;

using Egami.Pixels;

namespace Egap.Pdf;

/// <summary>
/// What a raster's image XObject is written from: its pixel type, size, pixels and ICC profile, the pixels and the profile as
/// SHA-256 digests, so that a picture changed between two draws is not taken for the one already written.
/// </summary>
internal readonly record struct RasterFingerprint(Type PixelType, int Width, int Height, (UInt128, UInt128) Pixels, (UInt128, UInt128) Profile)
{
    public static RasterFingerprint Of(Raster image)
    {
        (UInt128, UInt128) pixels = image switch
        {
            Raster<Rgba8> r => Digest(r),
            Raster<Rgb8> r => Digest(r),
            Raster<Gray8> r => Digest(r),
            Raster<Bgra8> r => Digest(r),
            Raster<Bgr8> r => Digest(r),
            Raster<Argb8> r => Digest(r),
            Raster<Abgr8> r => Digest(r),
            Raster<PremulRgba8> r => Digest(r),
            Raster<PremulBgra8> r => Digest(r),
            Raster<Alpha8> r => Digest(r),
            Raster<GrayAlpha8> r => Digest(r),
            Raster<Bgr565> r => Digest(r),
            Raster<Bgra4444> r => Digest(r),
            Raster<Cmyk8> r => Digest(r),
            Raster<Rgb10A2> r => Digest(r),
            Raster<Gray16> r => Digest(r),
            Raster<GrayAlpha16> r => Digest(r),
            Raster<Rgb16> r => Digest(r),
            Raster<Rgba16> r => Digest(r),
            Raster<Cmyk16> r => Digest(r),
            Raster<RgbaF16> r => Digest(r),
            Raster<GrayF32> r => Digest(r),
            Raster<RgbF32> r => Digest(r),
            Raster<RgbaF32> r => Digest(r),
            Raster<PremulRgbaF32> r => Digest(r),
            _ => Converted(image),
        };
        ReadOnlyMemory<byte> icc = image.Metadata.IccProfile;
        return new RasterFingerprint(image.GetType(), image.Width, image.Height, pixels, icc.IsEmpty ? default : Digest(icc.Span));
    }

    /// <summary>A pixel type Egami adds later: its digest is of the pixels in the widest type.</summary>
    private static (UInt128, UInt128) Converted(Raster image)
    {
        using Raster<RgbaF32> wide = image.As<RgbaF32>();
        return Digest(wide);
    }

    private static (UInt128, UInt128) Digest<TPixel>(Raster<TPixel> image)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (image.TryGetContiguous(out Span<TPixel> all))
        {
            return Digest(MemoryMarshal.AsBytes(all));
        }

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int y = 0; y < image.Height; y++)
        {
            hash.AppendData(MemoryMarshal.AsBytes(image.Row(y)));
        }

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        hash.GetHashAndReset(digest);
        return Halves(digest);
    }

    private static (UInt128, UInt128) Digest(ReadOnlySpan<byte> bytes)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes, digest);
        return Halves(digest);
    }

    private static (UInt128, UInt128) Halves(ReadOnlySpan<byte> digest)
    {
        return (MemoryMarshal.Read<UInt128>(digest), MemoryMarshal.Read<UInt128>(digest[16..]));
    }
}
