using Egami.Metadata;

namespace Egap.Pdf.Fuzz;

internal static partial class Targets
{
    /// <summary>
    /// Geospatial viewports and image measures (ISO 32000-2, 12.10) on the first 50 pages: every property read, positions
    /// converted both ways at the corners and the centre, and a render's reference worked out at two resolutions and the
    /// page's rotation; then each page's first viewport removed, which must leave one fewer.
    /// </summary>
    private static void Geo(Stream input)
    {
        PdfDocument pdf;
        try
        {
            pdf = PdfDocument.Open(ReadAll(input), new PdfReadOptions { MaxDecodedStreamBytes = 16 << 20, MaxObjects = 100_000, MaxNestingDepth = 32 });
        }
        catch (PdfException)
        {
            return;
        }

        using (pdf)
        {
            foreach (PdfPage page in pdf.Pages.Take(50))
            {
                List<PdfGeoViewport> viewports = [.. page.GeoViewports.Take(20), .. page.GetImageGeoViewports().Take(20)];
                foreach (PdfGeoViewport viewport in viewports)
                {
                    ReadViewport(viewport);
                }

                _ = page.RenderGeoReference(new PdfRenderOptions { Dpi = 72 });
                int count = page.GeoViewports.Count;
                if (count > 0)
                {
                    page.GeoViewports.RemoveAt(0);
                    Check(page.GeoViewports.Count == count - 1, "removing a viewport leaves one fewer");
                }
            }
        }
    }

    private static void ReadViewport(PdfGeoViewport viewport)
    {
        _ = (viewport.Name, viewport.Epsg, viewport.Wkt, viewport.IsProjected, viewport.GeoPoints.Count, viewport.UnitPoints.Count, viewport.UsesProjection);
        PdfRectangle box = viewport.Bounds;
        foreach ((double x, double y) in new[] { (box.Left, box.Top), (box.Right, box.Bottom), ((box.Left + box.Right) / 2, (box.Top + box.Bottom) / 2) })
        {
            if (viewport.PageToLatLong(x, y) is GeoLatLong point && double.IsFinite(point.Latitude) && double.IsFinite(point.Longitude) && Math.Abs(point.Latitude) <= 90)
            {
                _ = viewport.LatLongToPage(point.Latitude, point.Longitude);
            }
        }

        foreach (PdfRenderOptions options in new[] { new PdfRenderOptions { Dpi = 72 }, new PdfRenderOptions { Dpi = 300, Region = new Egami.Drawing.RectF(10, 10, 100, 100) } })
        {
            if (viewport.ToGeoReference(options) is GeoReference geo)
            {
                Check(geo.Transform is not null, "a render's reference has a transform");
            }
        }
    }
}
