using System.Collections;

using Egami.Metadata;

namespace Egap.Pdf;

/// <summary>
/// A geospatial viewport on a page (ISO 32000-2, 12.10): a rectangle whose GEO measure dictionary ties points in it to
/// latitude and longitude, so a map viewer shows the coordinates under the cursor. It reads the page's <c>/VP</c> entry as
/// it is stored.
/// </summary>
public sealed class PdfGeoViewport
{
    internal PdfGeoViewport(PdfDictionary dictionary)
    {
        Dictionary = dictionary;
    }

    /// <summary>Gets the viewport dictionary, an entry of the page's <c>/VP</c> array.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>Gets the viewport's rectangle in the page's default user space, its <c>/BBox</c>.</summary>
    public PdfRectangle Bounds => PdfRectangle.FromArray(Dictionary.Get<PdfArray>("BBox"))?.Normalize() ?? default;

    /// <summary>Gets the viewport's name, or null when it has none.</summary>
    public string? Name => Dictionary.GetText("Name");

    /// <summary>Gets the EPSG code of the coordinate reference system the viewport is registered in, or null when it names none.</summary>
    public int? Epsg => Crs?.GetInt("EPSG") is long code and > 0 and <= int.MaxValue ? (int)code : null;

    /// <summary>Gets the well-known text (WKT) of the coordinate reference system, or null when the viewport has none.</summary>
    public string? Wkt => Crs?.GetText("WKT");

    /// <summary>Gets whether the coordinate reference system is projected (<c>/PROJCS</c>) rather than geographic (<c>/GEOGCS</c>).</summary>
    public bool IsProjected => Crs?.GetName("Type")?.Value == "PROJCS";

    /// <summary>Gets the registration points as latitude and longitude in degrees, the measure's <c>/GPTS</c>.</summary>
    public IReadOnlyList<GeoLatLong> GeoPoints
    {
        get
        {
            List<GeoLatLong> points = [];
            if (Measure?.Get<PdfArray>("GPTS") is { } array)
            {
                for (int i = 0; i + 1 < array.Count; i += 2)
                {
                    if (array.GetNumber(i) is double latitude && array.GetNumber(i + 1) is double longitude)
                    {
                        points.Add(new GeoLatLong(latitude, longitude));
                    }
                }
            }

            return points;
        }
    }

    /// <summary>
    /// Gets the registration points within the viewport, the measure's <c>/LPTS</c>: (0, 0) is the lower-left corner of
    /// <see cref="Bounds"/> and (1, 1) the upper right, in the same order as <see cref="GeoPoints"/>.
    /// </summary>
    public IReadOnlyList<PdfPoint> UnitPoints => PdfPoint.FromArray(Measure?.Get<PdfArray>("LPTS"));

    private PdfDictionary? Measure => Dictionary.Get<PdfDictionary>("Measure") is { } measure && measure.GetName("Subtype")?.Value == "GEO" ? measure : null;

    private PdfDictionary? Crs => Measure?.Get<PdfDictionary>("GCS");
}

/// <summary>
/// A page's geospatial viewports, its <c>/VP</c> array (ISO 32000-2, 12.10). Adding one registers a map drawn on the page,
/// such as a GeoTIFF placed with <see cref="PdfCanvas"/>, so map viewers show latitude and longitude over it.
/// </summary>
public sealed class PdfGeoViewportCollection : IReadOnlyList<PdfGeoViewport>
{
    private static readonly PdfName VpKey = "VP";

    private readonly PdfPage page;

    internal PdfGeoViewportCollection(PdfPage page)
    {
        this.page = page;
    }

    /// <summary>Gets the number of viewports.</summary>
    public int Count => List().Count;

    /// <summary>Gets the viewport at an index, in <c>/VP</c> order.</summary>
    /// <param name="index">The index.</param>
    public PdfGeoViewport this[int index] => List()[index];

    /// <summary>
    /// Registers a map drawn on the page: a viewport over <paramref name="box"/> whose corners are tied to the latitude and
    /// longitude of the raster's corners. Below PDF 2.0 the catalog also gets Adobe's extension level 3 entry, which
    /// Acrobat 9 and later look for.
    /// </summary>
    /// <param name="box">
    /// Where the raster is drawn, in a default <see cref="PdfCanvas"/>'s coordinates (points, y down from the displayed
    /// page's top left), as given to the canvas's <c>DrawImage</c>; the page's
    /// rotation and crop box are taken into account.
    /// </param>
    /// <param name="geo">Where the raster lies on the Earth, such as <c>raster.Metadata.GeoReference</c>.</param>
    /// <param name="pixelWidth">The raster's width in pixels.</param>
    /// <param name="pixelHeight">The raster's height in pixels.</param>
    /// <param name="name">The viewport's name, shown by some viewers; null for none.</param>
    /// <param name="toLatLong">
    /// Turns a model position of <paramref name="geo"/>'s coordinate reference system into latitude and longitude, for a
    /// system Egami does not convert itself (see <see cref="GeoReference.SupportsLatLong"/>); null to use Egami's.
    /// </param>
    /// <returns>
    /// The viewport; or null when it cannot be registered (no transform, a coordinate reference system Egami does not
    /// convert and no <paramref name="toLatLong"/>, or none named by an EPSG code), with a
    /// <see cref="PdfWarningCode.GeoReferenceNotKept"/> warning in <see cref="PdfDocument.Warnings"/>.
    /// </returns>
    /// <example>
    /// <code>
    /// using Raster&lt;Rgba8&gt; map = Raster.Load&lt;Rgba8&gt;("oslo-utm32.tif");
    /// RectF box = new(40, 120, 515, 600);
    /// using (PdfCanvas canvas = new(page))
    /// {
    ///     canvas.DrawImage(map, box);
    /// }
    ///
    /// page.GeoViewports.Add(box, map.Metadata!.GeoReference!, map.Width, map.Height);
    /// </code>
    /// </example>
    /// <exception cref="ArgumentNullException"><paramref name="geo"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="pixelWidth"/> or <paramref name="pixelHeight"/> is not positive, or <paramref name="box"/> has no area.
    /// </exception>
    public PdfGeoViewport? Add(Egami.Drawing.RectF box, GeoReference geo, int pixelWidth, int pixelHeight, string? name = null, Func<GeoPoint, GeoLatLong>? toLatLong = null)
    {
        if (!(box.Width > 0 && box.Height > 0) || !float.IsFinite(box.X) || !float.IsFinite(box.Y) || !float.IsFinite(box.Width) || !float.IsFinite(box.Height))
        {
            throw new ArgumentOutOfRangeException(nameof(box), "The box must have an area.");
        }

        return Add(box.X, box.Y, box.Width, box.Height, geo, pixelWidth, pixelHeight, name, toLatLong);
    }

    /// <summary>Removes a viewport from the page.</summary>
    /// <param name="viewport">The viewport.</param>
    /// <returns>Whether it was on the page.</returns>
    public bool Remove(PdfGeoViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        int index = IndexOf(viewport);
        if (index < 0)
        {
            return false;
        }

        RemoveAt(index);
        return true;
    }

    /// <summary>Removes the viewport at an index.</summary>
    /// <param name="index">The index, in <c>/VP</c> order.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the list.</exception>
    public void RemoveAt(int index)
    {
        List<(PdfGeoViewport Viewport, int Slot)> list = Entries();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, list.Count);
        PdfArray array = page.Dictionary.Get<PdfArray>(VpKey)!;
        array.RemoveAt(list[index].Slot);
        if (array.Count == 0)
        {
            page.Dictionary.Remove(VpKey);
        }
    }

    /// <summary>Removes every viewport, the page's whole <c>/VP</c> entry.</summary>
    public void Clear()
    {
        page.Dictionary.Remove(VpKey);
    }

    /// <summary>Returns the index of a viewport, or -1 when it is not on the page.</summary>
    /// <param name="viewport">The viewport.</param>
    /// <returns>The index.</returns>
    public int IndexOf(PdfGeoViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        List<PdfGeoViewport> list = List();
        return list.FindIndex(v => ReferenceEquals(v.Dictionary, viewport.Dictionary));
    }

    /// <inheritdoc/>
    public IEnumerator<PdfGeoViewport> GetEnumerator()
    {
        return List().GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    /// <summary>
    /// Adds a viewport over a box given in double precision, in default canvas coordinates; null with a warning when the
    /// reference cannot be registered.
    /// </summary>
    internal PdfGeoViewport? Add(double x, double y, double width, double height, GeoReference geo, int pixelWidth, int pixelHeight, string? name, Func<GeoPoint, GeoLatLong>? toLatLong)
    {
        ArgumentNullException.ThrowIfNull(geo);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelHeight);
        if (GeoRegistration.Build(geo, pixelWidth, pixelHeight, toLatLong, out string? problem) is not { } registration)
        {
            page.Document.Log.Add(PdfWarningCode.GeoReferenceNotKept, $"The map's coordinates were not kept: {problem}");
            return null;
        }

        PdfMatrix toUser = PdfCanvas.LayoutMatrix(page);
        int count = registration.Pixels.Length;
        PdfPoint[] user = new PdfPoint[count];
        for (int i = 0; i < count; i++)
        {
            (double px, double py) = registration.Pixels[i];
            user[i] = toUser.Transform(new PdfPoint(x + (px / pixelWidth * width), y + (py / pixelHeight * height)));
        }

        // The box's own corners give the BBox, so it holds the drawn image exactly whatever the rotation.
        PdfRectangle bbox = toUser.Transform(new PdfRectangle(x, y, x + width, y + height)).Normalize();
        PdfArray lpts = [];
        PdfArray gpts = [];
        for (int i = 0; i < count; i++)
        {
            lpts.Add(Unit((user[i].X - bbox.Left) / bbox.Width));
            lpts.Add(Unit((user[i].Y - bbox.Bottom) / bbox.Height));
            gpts.Add(registration.LatLongs[i].Latitude);
            gpts.Add(registration.LatLongs[i].Longitude);
        }

        PdfDictionary measure = new()
        {
            ["Type"] = PdfName.Get("Measure"),
            ["Subtype"] = PdfName.Get("GEO"),
            ["Bounds"] = new PdfArray { 0L, 0L, 0L, 1L, 1L, 1L, 1L, 0L },
            ["GCS"] = registration.Crs,
            ["GPTS"] = gpts,
            ["LPTS"] = lpts,
            ["PDU"] = new PdfArray { PdfName.Get(registration.LinearUnit), PdfName.Get(registration.AreaUnit), PdfName.Get("DEG") },
        };
        PdfDictionary viewport = new()
        {
            ["Type"] = PdfName.Get("Viewport"),
            ["BBox"] = bbox.ToArray(),
        };
        if (!string.IsNullOrEmpty(name))
        {
            viewport["Name"] = PdfString.FromText(name);
        }

        viewport["Measure"] = measure;
        if (page.Dictionary.Get<PdfArray>(VpKey) is { } array)
        {
            array.Add(viewport);
        }
        else
        {
            page.Dictionary[VpKey] = new PdfArray { viewport };
        }

        DeclareExtension(page.Document);
        return new PdfGeoViewport(viewport);
    }

    /// <summary>
    /// Declares Adobe's extension level 3 (geospatial features) in the catalog of a document below PDF 2.0, where they are
    /// part of the standard; a level already declared at or above it is kept.
    /// </summary>
    internal static void DeclareExtension(PdfDocument document)
    {
        if (string.CompareOrdinal(document.Version, "2.0") >= 0)
        {
            return;
        }

        PdfDictionary catalog = document.Catalog;
        PdfDictionary? extensions = catalog.Get<PdfDictionary>("Extensions");
        if (extensions?.Get<PdfDictionary>("ADBE")?.GetInt("ExtensionLevel") >= 3)
        {
            return;
        }

        if (extensions is null)
        {
            extensions = [];
            catalog["Extensions"] = extensions;
        }

        extensions["ADBE"] = new PdfDictionary { ["BaseVersion"] = PdfName.Get("1.7"), ["ExtensionLevel"] = 3L };
    }

    /// <summary>A unit-square coordinate, with rounding noise at the edges snapped to 0 or 1.</summary>
    private static double Unit(double value)
    {
        return Math.Abs(value) < 1e-12 ? 0 : Math.Abs(value - 1) < 1e-12 ? 1 : value;
    }

    private List<PdfGeoViewport> List()
    {
        return [.. Entries().Select(e => e.Viewport)];
    }

    private List<(PdfGeoViewport Viewport, int Slot)> Entries()
    {
        List<(PdfGeoViewport, int)> list = [];
        if (page.Dictionary.Get<PdfArray>(VpKey) is { } array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                if (array.Get<PdfDictionary>(i) is { } viewport)
                {
                    list.Add((new PdfGeoViewport(viewport), i));
                }
            }
        }

        return list;
    }
}
