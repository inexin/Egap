using Egami;
using Egami.Drawing;
using Egami.Formats.Png;
using Egami.Pixels;

using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// The pictures the converters from PDF put in place of a figure or a scanned page (design Q7): a lone image drawn upright
/// keeps its stored bytes when they are a JPEG and its pixels as a PNG otherwise; anything else (drawings, several images,
/// text over them) is drawn from the page over its area.
/// </summary>
internal static class ScenePictures
{
    /// <summary>The figure's picture: a lone upright image's own bytes or pixels, else the page drawn over the figure's area at <paramref name="dpi"/>.</summary>
    public static ImageData Of(PdfDocument pdf, FigureDraft figure, PageDraft page, double dpi)
    {
        if (figure.Images.Count == 1 && figure.Paths.Count == 0 && figure.Lines.Count == 0 && Upright(figure.Images[0])
            && figure.Images[0].Bounds.Width >= figure.Box.Width - 1 && figure.Images[0].Bounds.Height >= figure.Box.Height - 1
            && Stored(PdfLayoutAnalyzer.Match(figure.Images[0], PdfLayoutAnalyzer.Placed(pdf.Pages[page.Content.Index]), page.Content)) is ImageData stored)
        {
            return stored;
        }

        return Drawn(pdf, page.Content.Index, figure.Box, dpi);
    }

    /// <summary>A scanned page's picture: the scan's own bytes or pixels when it is drawn upright, else the page drawn whole.</summary>
    public static ImageData Scan(PdfDocument pdf, PageDraft page, PageImage scan, double dpi)
    {
        if (Upright(scan) && Stored(PdfLayoutAnalyzer.Match(scan, PdfLayoutAnalyzer.Placed(pdf.Pages[page.Content.Index]), page.Content)) is ImageData stored)
        {
            return stored;
        }

        return Drawn(pdf, page.Content.Index, scan.Bounds.Intersect(page.Content.Bounds), dpi);
    }

    /// <summary>The page drawn over <paramref name="box"/> (displayed page points) at <paramref name="dpi"/>, without annotations, as a PNG.</summary>
    public static ImageData Drawn(PdfDocument pdf, int pageIndex, PageBox box, double dpi)
    {
        double scale = dpi / 72;
        using Raster<Rgba8> raster = pdf.Pages[pageIndex].Render(new PdfRenderOptions
        {
            Dpi = dpi,
            Region = new RectF((float)(box.Left * scale), (float)(box.Top * scale), (float)(box.Width * scale), (float)(box.Height * scale)),
            Annotations = PdfAnnotationRendering.None,
        });
        return Png(raster);
    }

    /// <summary>A stored image as it is: a JPEG's bytes, other images' pixels as a PNG; null for one that will not decode or carries a mask.</summary>
    internal static ImageData? Stored(PdfImage? image)
    {
        if (image is null)
        {
            return null;
        }

        try
        {
            if (image.IsStencilMask || image.Stream?.Dictionary.Get("SMask") is not null || image.Stream?.Dictionary.Get("Mask") is not null)
            {
                return null;
            }

            if (image.Filters.Count == 1 && image.Filters[0].Value == "DCTDecode" && image.ColorSpace is PdfName { Value: "DeviceRGB" or "DeviceGray" })
            {
                return new ImageData(image.GetRawBytes(), "image/jpeg");
            }

            using Raster raster = image.ToRaster();
            return Png(raster);
        }
        catch (Exception e) when (e is PdfException or NotSupportedException or InvalidDataException)
        {
            return null;
        }
    }

    internal static ImageData Png(Raster raster)
    {
        using MemoryStream png = new();
        raster.Save(png, PngFormat.Info);
        return new ImageData(png.ToArray(), "image/png");
    }

    /// <summary>Whether an image is drawn unturned and unflipped: its top edge level and above its bottom.</summary>
    internal static bool Upright(PageImage image)
    {
        IReadOnlyList<PdfPoint> c = image.Corners;
        return Math.Abs(c[0].Y - c[1].Y) < 0.5 && Math.Abs(c[0].X - c[3].X) < 0.5 && c[0].X < c[1].X && c[0].Y < c[3].Y;
    }
}
