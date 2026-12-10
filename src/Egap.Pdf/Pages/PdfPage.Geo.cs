using Egami;
using Egami.Metadata;

namespace Egap.Pdf;

public sealed partial class PdfPage
{
    /// <summary>
    /// Returns the geospatial registrations images on the page carry themselves (an image XObject's GEO <c>/Measure</c>,
    /// ISO 32000-2 12.10.2), each as a viewport over the rectangle the image is drawn in: its unit square is the image's, so
    /// <see cref="PdfGeoViewport.PageToLatLong"/> follows the image however it is placed. These are read only; the page's
    /// own viewports are <see cref="GeoViewports"/>.
    /// </summary>
    /// <returns>A viewport for each placement of an image with a GEO measure, in drawing order.</returns>
    public IReadOnlyList<PdfGeoViewport> GetImageGeoViewports()
    {
        List<PdfGeoViewport> viewports = [];
        foreach (PdfPlacedImage placed in GetImages())
        {
            if (placed.Image.Stream?.Dictionary.Get<PdfDictionary>("Measure") is { } measure && measure.GetName("Subtype")?.Value == "GEO")
            {
                PdfDictionary viewport = new()
                {
                    ["Type"] = PdfName.Get("Viewport"),
                    ["BBox"] = placed.Matrix.Transform(new PdfRectangle(0, 0, 1, 1)).ToArray(),
                    ["Measure"] = measure.Clone(),
                };
                if (placed.Name is { Length: > 0 } name)
                {
                    viewport["Name"] = PdfString.FromText(name);
                }

                viewports.Add(new PdfGeoViewport(viewport, this, placed.Matrix));
            }
        }

        return viewports;
    }

    /// <summary>
    /// Where a render of the page lies on the Earth: the reference of its one usable viewport, from <c>/VP</c> or, on a page
    /// without one, from an image's own measure; null when there is none, more than one, or
    /// <see cref="PdfRenderOptions.KeepGeoReference"/> is off.
    /// </summary>
    internal GeoReference? RenderGeoReference(PdfRenderOptions options)
    {
        if (!options.KeepGeoReference)
        {
            return null;
        }

        IReadOnlyList<PdfGeoViewport> candidates = Dictionary.ContainsKey("VP") ? [.. GeoViewports] : HasImageMeasure() ? GetImageGeoViewports() : [];
        GeoReference? found = null;
        foreach (PdfGeoViewport viewport in candidates)
        {
            if (viewport.ToGeoReference(options) is { } geo)
            {
                if (found is not null)
                {
                    return null;
                }

                found = geo;
            }
        }

        return found;
    }

    private Raster<TPixel> WithGeoReference<TPixel>(Raster<TPixel> raster, PdfRenderOptions options)
        where TPixel : unmanaged, Egami.Pixels.IPixelType<TPixel>
    {
        if (RenderGeoReference(options) is { } geo)
        {
            raster.Metadata.GeoReference = geo;
        }

        return raster;
    }

    /// <summary>Whether an image among the page's own XObjects carries a measure, read from the resource dictionaries alone.</summary>
    private bool HasImageMeasure()
    {
        if (Resources?.Get<PdfDictionary>("XObject") is not { } xobjects)
        {
            return false;
        }

        foreach ((PdfName _, PdfObject value) in xobjects.Entries)
        {
            if (value.Resolve() is PdfStream stream && stream.Dictionary.GetName("Subtype")?.Value == "Image" && stream.Dictionary.ContainsKey("Measure"))
            {
                return true;
            }
        }

        return false;
    }
}
