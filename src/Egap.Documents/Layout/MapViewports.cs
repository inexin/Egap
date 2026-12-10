using Egami;
using Egami.Drawing;
using Egami.Metadata;

using Egap.Pdf;

namespace Egap.Documents.Layout;

/// <summary>
/// Keeps a map picture's coordinates in a PDF export: a raster picture that carries a georeference (a GeoTIFF) gets a
/// geospatial viewport on its page (ISO 32000-2, 12.10) over the part of it that is drawn, through the canvas's transform, so
/// a crop, scaling, turn or mirror of the picture moves its coordinates with it.
/// </summary>
internal static class MapViewports
{
    /// <summary>
    /// Registers <paramref name="image"/>'s <paramref name="source"/> pixels drawn into <paramref name="shown"/> on
    /// <paramref name="canvas"/>, when the canvas is a PDF export's page that keeps maps and the image is a georeferenced TIFF.
    /// </summary>
    public static void Add(Canvas canvas, EncodedImage image, RectF source, RectF shown)
    {
        if (canvas is not PdfCanvas pdf || PdfTargets.Of(pdf) is not { Export.KeepGeoReference: true }
            || image.Info is not { HasMetadata: true, Format.Name: "TIFF" }
            || image.Decode().Metadata?.GeoReference is not { Transform: not null } geo
            || !(source.Width > 0 && source.Height > 0 && shown.Width > 0 && shown.Height > 0))
        {
            return;
        }

        // The kept part as a raster of its own: its top left corner is the source's, and whole pixels of a size that covers
        // the part exactly, so a crop to a fraction of a pixel stays where it is drawn.
        int width = Math.Max(1, (int)Math.Round(source.Width)), height = Math.Max(1, (int)Math.Round(source.Height));
        GeoReference kept = Part(geo, source, width, height);

        // Kept pixels to the shown box, then the canvas's own transform (a turn, mirror or scale), then the page's user space.
        PdfMatrix toShown = new(shown.Width / width, 0, 0, shown.Height / height, shown.X, shown.Y);
        System.Numerics.Matrix3x2 m = canvas.Matrix;
        PdfMatrix toUser = toShown * new PdfMatrix(m.M11, m.M12, m.M21, m.M22, m.M31, m.M32) * pdf.PageMatrix;
        pdf.Page.GeoViewports.Add(toUser, kept, width, height, (PictureDrawers.Drawing as Picture)?.Title, null);
    }

    /// <summary>
    /// The reference of the part of a raster from <paramref name="source"/>'s top left corner, <paramref name="width"/> by
    /// <paramref name="height"/> pixels spanning <paramref name="source"/>: as cropping the raster moves it.
    /// </summary>
    internal static GeoReference Part(GeoReference geo, RectF source, int width, int height)
    {
        GeoTransform t = geo.Transform!.Value;
        GeoPoint origin = geo.PixelToModel(source.X, source.Y)!.Value;
        double kx = source.Width / width, ky = source.Height / height;
        GeoTransform part = new(origin.X, origin.Y, t.PixelWidth * kx, t.PixelHeight * ky, t.RowRotation * ky, t.ColumnRotation * kx);
        return GeoReference.FromTransform(part, geo.Crs);
    }
}
