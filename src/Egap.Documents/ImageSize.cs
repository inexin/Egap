using Egami;
using Egami.Formats;

namespace Egap.Documents;

/// <summary>Picture sizes from an image's header, shared by the readers that place pictures without a stated size.</summary>
internal static class ImageSize
{
    /// <summary>Points per CSS pixel: 96 pixels an inch.</summary>
    public const double PointsPerPixel = 0.75;

    /// <summary>
    /// The size page <paramref name="pageNumber"/> (from 1) of <paramref name="pdf"/> is shown at by <paramref name="box"/>, in
    /// points, after the page's rotation and user unit; checked, for the helpers that place a PDF page.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The file has no such page.</exception>
    /// <exception cref="InvalidDataException">The file cannot be read as a PDF.</exception>
    public static (double Width, double Height) PdfPage(ReadOnlyMemory<byte> pdf, int pageNumber, Egap.Pdf.PdfPageBox box)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageNumber, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageNumber, Layout.PictureDrawers.PdfPageCount(pdf));
        return Layout.PictureDrawers.PdfPageSize(pdf, pageNumber - 1, box);
    }

    /// <summary>
    /// The size a picture is shown at: both sides when both are given, one given side with the other kept in proportion to
    /// <paramref name="natural"/>, else <paramref name="natural"/> itself.
    /// </summary>
    public static (double Width, double Height) Shown((double Width, double Height) natural, double? width, double? height)
    {
        double ratio = natural.Width > 0 && natural.Height > 0 ? natural.Height / natural.Width : 1;
        return (width, height) switch
        {
            (double given, double tall) => (given, tall),
            (double given, null) => (given, given * ratio),
            (null, double tall) => (tall / ratio, tall),
            _ => natural,
        };
    }

    /// <summary>
    /// A picture's size in points: a PDF picture's page size, from the page and box its media type names; any other image's
    /// size at 96 pixels an inch, from its header; 100 by 100 pixels when neither can be told.
    /// </summary>
    public static (double Width, double Height) Intrinsic(ImageData image)
    {
        if (Layout.PictureDrawers.IsPdf(image.ContentType))
        {
            return Layout.PictureDrawers.PdfPageSize(image) ?? (100 * PointsPerPixel, 100 * PointsPerPixel);
        }

        return Intrinsic(image.Bytes);
    }

    /// <summary>
    /// A picture's size in points at 96 pixels an inch, from its header; the first page's size for a PDF file and the bounding
    /// box for an EPS file that gives it; 100 by 100 pixels when Egami cannot tell.
    /// </summary>
    public static (double Width, double Height) Intrinsic(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Span.StartsWith("%PDF-"u8))
        {
            return Layout.PictureDrawers.PdfPageSize(new ImageData(bytes, "application/pdf")) ?? (100 * PointsPerPixel, 100 * PointsPerPixel);
        }

        if (ImageData.GuessContentType(bytes.Span) == "application/postscript" && Layout.EpsPictures.Size(bytes) is { } box)
        {
            return box;
        }

        try
        {
            RasterInfo info = Raster.Probe(bytes, Imaging.Context);
            return (info.Width * PointsPerPixel, info.Height * PointsPerPixel);
        }
        catch (Exception e) when (e is EgamiException or ArgumentException or InvalidDataException or NotSupportedException)
        {
            return (100 * PointsPerPixel, 100 * PointsPerPixel);
        }
    }
}
