using Egami.Pixels;

namespace Egap.Documents.Html;

/// <summary>A cropped picture for a page: HTML has no crop, so the cut-off parts are left out of the image itself.</summary>
internal static class PictureCrop
{
    /// <summary>Whether part of the picture's image is cut off; a negative crop only adds space around it.</summary>
    public static bool Cuts(Picture picture) => picture.Crop is var (left, top, right, bottom) && (left > 0 || top > 0 || right > 0 || bottom > 0);

    public static bool LeavesNothing(Picture picture)
    {
        (double left, double top, double right, double bottom) = picture.Crop;
        return !(Math.Min(1, 1 - right) > Math.Max(0, left) && Math.Min(1, 1 - bottom) > Math.Max(0, top));
    }

    /// <summary>
    /// The part of <paramref name="image"/> the crop keeps, a JPEG as JPEG and anything else as PNG (a vector picture drawn
    /// first); null when the image cannot be decoded.
    /// </summary>
    public static ImageData? Cut(ImageData image, Picture picture)
    {
        if (LeavesNothing(picture))
        {
            return null;
        }

        (double left, double top, double right, double bottom) = picture.Crop;
        double u0 = Math.Max(0, left), u1 = Math.Min(1, 1 - right), v0 = Math.Max(0, top), v1 = Math.Min(1, 1 - bottom);
        try
        {
            ReadOnlyMemory<byte> source = image.Bytes;
            if (Layout.PictureDrawers.For(image.ContentType.ToLowerInvariant()) is not null)
            {
                // Drawn at the size the whole picture would have, so the kept part is as sharp as an uncropped one.
                (double, double)? size = picture is { Width: > 0, Height: > 0 } ? (picture.Width / (u1 - u0), picture.Height / (v1 - v0)) : null;
                if (EpubWriter.Png(image, picture, size) is not { } drawn)
                {
                    return null;
                }

                source = drawn;
            }

            using Egami.Raster raster = Egami.Raster.Load(source, Imaging.Context);
            int x = Math.Min(raster.Width - 1, (int)Math.Round(u0 * raster.Width)), y = Math.Min(raster.Height - 1, (int)Math.Round(v0 * raster.Height));
            int width = Math.Max(1, (int)Math.Round(u1 * raster.Width) - x), height = Math.Max(1, (int)Math.Round(v1 * raster.Height) - y);
            raster.Apply(o => o.Crop(x, y, width, height));
            bool jpeg = image.ContentType.ToLowerInvariant() is "image/jpeg" or "image/jpg";
            using MemoryStream cut = new();
            raster.Save(cut, jpeg ? "jpg" : "png");
            return new ImageData(cut.ToArray(), jpeg ? "image/jpeg" : "image/png");
        }
        catch (Exception e) when (Layout.PictureDrawers.IsDrawFailure(e) || e is FormatException or InvalidOperationException)
        {
            return null;
        }
    }
}
