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
        if (figure.Images.Count == 1 && figure.Paths.Count == 0 && figure.Lines.Count == 0 && Upright(figure.Images[0]) && !figure.Images[0].Changed
            && Fills(figure.Images[0].Bounds, figure.Box)
            && Stored(PdfLayoutAnalyzer.Match(figure.Images[0], PdfLayoutAnalyzer.Placed(pdf.Pages[page.Content.Index]), page.Content)) is ImageData stored)
        {
            return stored;
        }

        return Drawn(pdf, page.Content.Index, figure.Box, dpi);
    }

    /// <summary>A scanned page's picture: the scan's own bytes or pixels when it is drawn upright and whole on the page, else the page drawn over what it shows.</summary>
    public static ImageData Scan(PdfDocument pdf, PageDraft page, PageImage scan, double dpi)
    {
        PageBox all = scan.Bounds;
        if (Upright(scan) && all.Left >= -1 && all.Top >= -1 && all.Right <= page.Content.Width + 1 && all.Bottom <= page.Content.Height + 1
            && AsStored(page.Content, scan)
            && Stored(PdfLayoutAnalyzer.Match(scan, PdfLayoutAnalyzer.Placed(pdf.Pages[page.Content.Index]), page.Content)) is ImageData stored)
        {
            return stored;
        }

        return Drawn(pdf, page.Content.Index, scan.Shown.Intersect(page.Content.Bounds), dpi);
    }

    /// <summary>
    /// Whether a scan's stored pixels are what the page shows of it: nothing cuts or fades it, and nothing painted after it
    /// (a mask of the writing over its paper, a drawing, a stamp) lies on it.
    /// </summary>
    internal static bool AsStored(PageContent content, PageImage scan)
    {
        if (scan.Changed)
        {
            return false;
        }

        // A point in from its edges, so that what only borders it does not count.
        PageBox inner = new(scan.Shown.Left + 1, scan.Shown.Top + 1, scan.Shown.Right - 1, scan.Shown.Bottom - 1);
        bool later = false;
        foreach (PageImage image in content.Images)
        {
            if (later && !inner.Intersect(image.Shown).IsEmpty)
            {
                return false;
            }

            later |= ReferenceEquals(image, scan);
        }

        for (int i = scan.PathsBefore; i < content.Paths.Count; i++)
        {
            if (!inner.Intersect(content.Paths[i].Bounds).IsEmpty)
            {
                return false;
            }
        }

        for (int i = scan.ShadingsBefore; i < content.Shadings.Count; i++)
        {
            if (!inner.Intersect(content.Shadings[i].Bounds).IsEmpty)
            {
                return false;
            }
        }

        // Only artifacts can be among a scan's text; where they lie in the paint order is not known.
        return !content.Glyphs.Any(g => !g.IsSpace && g.RenderMode != 3 && !inner.Intersect(g.Box).IsEmpty);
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

            if (image.Filters.Count == 1 && image.Filters[0].Value == "DCTDecode" && image.ColorSpace is PdfName { Value: "DeviceRGB" or "DeviceGray" }
                && DefaultDecode(image.Parameters.Get("Decode")?.Resolve()) && ColoursAsStored(image))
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

    /// <summary>Whether an image's box is the box to fill, give or take a point on every side.</summary>
    internal static bool Fills(PageBox image, PageBox box)
    {
        return Math.Abs(image.Left - box.Left) <= 1 && Math.Abs(image.Top - box.Top) <= 1
            && Math.Abs(image.Right - box.Right) <= 1 && Math.Abs(image.Bottom - box.Bottom) <= 1;
    }

    /// <summary>Whether a <c>/Decode</c> array leaves samples as they are: none, or 0 to 1 for every component.</summary>
    private static bool DefaultDecode(PdfObject? decode)
    {
        if (decode is not PdfArray array)
        {
            return true;
        }

        for (int i = 0; i < array.Count; i++)
        {
            if (array.GetNumber(i) != i % 2)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether a JPEG's <c>/ColorTransform</c> leaves its components to be read as a JPEG's usually are; otherwise the file
    /// alone would show other colours.
    /// </summary>
    private static bool ColoursAsStored(PdfImage image)
    {
        PdfObject? parameters = (image.Parameters.Get("DecodeParms") ?? image.Parameters.Get("DP"))?.Resolve();
        if (parameters is PdfArray { Count: > 0 } array)
        {
            parameters = array[0].Resolve();
        }

        return parameters is not PdfDictionary dictionary || dictionary.Get("ColorTransform")?.Resolve() is not PdfInteger transform || transform.Value == 1;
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
