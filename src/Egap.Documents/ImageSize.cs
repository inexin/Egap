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

        return image.ContentType == "image/svg+xml" ? Svg(image.Bytes) : Intrinsic(image.Bytes);
    }

    /// <summary>The sizes of the SVG drawings read, by their bytes: a drawing shown many times is read once.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], Tuple<int, int, double, double>> Drawings = new();

    /// <summary>An SVG drawing's size in points, its user units being CSS pixels; 100 by 100 pixels when it cannot be read.</summary>
    private static (double Width, double Height) Svg(ReadOnlyMemory<byte> bytes)
    {
        if (!System.Runtime.InteropServices.MemoryMarshal.TryGetArray(bytes, out ArraySegment<byte> part) || part.Array is not { } array)
        {
            array = bytes.ToArray();
            part = new(array);
        }

        if (Drawings.TryGetValue(array, out Tuple<int, int, double, double>? read) && read.Item1 == part.Offset && read.Item2 == part.Count)
        {
            return (read.Item3, read.Item4);
        }

        (double Width, double Height) size = (100 * PointsPerPixel, 100 * PointsPerPixel);
        try
        {
            using MemoryStream stream = new(array, part.Offset, part.Count, writable: false);
            Egami.Svg.SvgDocument drawing = Egami.Svg.SvgDocument.Load(stream);
            if (float.IsFinite(drawing.Size.X) && float.IsFinite(drawing.Size.Y))
            {
                size = (Math.Clamp(drawing.Size.X, 1, ushort.MaxValue) * PointsPerPixel, Math.Clamp(drawing.Size.Y, 1, ushort.MaxValue) * PointsPerPixel);
            }
        }
        catch (Exception e) when (e is System.Xml.XmlException or EgamiException or InvalidDataException or ArgumentException or NotSupportedException or FormatException or OverflowException)
        {
            // Not a drawing that can be read: the size of a picture nothing is known about.
        }

        Drawings.AddOrUpdate(array, Tuple.Create(part.Offset, part.Count, size.Width, size.Height));
        return size;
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

        if (ImageData.GuessContentType(bytes.Span) == "image/svg+xml")
        {
            return Svg(bytes);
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
