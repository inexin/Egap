using System.Collections;

using Egami.Metadata;

namespace Egap.Pdf;

/// <summary>
/// A geospatial viewport on a page (ISO 32000-2, 12.10): a rectangle whose GEO measure dictionary ties points in it to
/// latitude and longitude, so a map viewer shows the coordinates under the cursor. It reads the page's <c>/VP</c> entry, or
/// an image's own <c>/Measure</c> (see <see cref="PdfPage.GetImageGeoViewports"/>), as it is stored, and tolerates what map
/// tools write: a coordinate reference system named by EPSG code or by WKT only, the default <c>/Bounds</c>, no
/// <c>/LPTS</c>, and a display system (<c>/DCS</c>), which is ignored.
/// </summary>
public sealed class PdfGeoViewport
{
    private static readonly IReadOnlyList<PdfPoint> UnitCorners = [new(0, 0), new(0, 1), new(1, 1), new(1, 0)];

    private readonly PdfPage? page;
    private readonly PdfMatrix? imageMatrix;
    private GeoFit? fit;
    private bool fitted;

    internal PdfGeoViewport(PdfDictionary dictionary, PdfPage? page = null, PdfMatrix? imageMatrix = null)
    {
        Dictionary = dictionary;
        this.page = page;
        this.imageMatrix = imageMatrix;
    }

    /// <summary>
    /// Gets the viewport dictionary, an entry of the page's <c>/VP</c> array; for an image's measure, a dictionary made for it
    /// with the image's placed rectangle as <c>/BBox</c> and a copy of the image's own <c>/Measure</c>, one for all its placements.
    /// </summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>Gets the viewport's rectangle in the page's default user space, its <c>/BBox</c>.</summary>
    public PdfRectangle Bounds => PdfRectangle.FromArray(Dictionary.Get<PdfArray>("BBox"))?.Normalize() ?? default;

    /// <summary>Gets the viewport's name, or null when it has none.</summary>
    public string? Name => Dictionary.GetText("Name");

    /// <summary>
    /// Gets the EPSG code of the coordinate reference system the viewport is registered in: the <c>/EPSG</c> entry, or the
    /// top-level <c>AUTHORITY["EPSG", ...]</c> (or WKT2 <c>ID</c>) of its WKT; null when it names none.
    /// </summary>
    public int? Epsg => Crs?.GetInt("EPSG") is long code and > 0 and <= int.MaxValue ? (int)code : GeoWkt.Epsg(Wkt);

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
    /// <see cref="Bounds"/> and (1, 1) the upper right, in the same order as <see cref="GeoPoints"/>. Without <c>/LPTS</c>
    /// they are the points of <c>/Bounds</c>, whose default is the unit square's corners.
    /// </summary>
    public IReadOnlyList<PdfPoint> UnitPoints
    {
        get
        {
            if (Measure is not { } measure)
            {
                return [];
            }

            IReadOnlyList<PdfPoint> points = PdfPoint.FromArray(measure.Get<PdfArray>("LPTS"));
            if (points.Count == 0)
            {
                points = PdfPoint.FromArray(measure.Get<PdfArray>("Bounds"));
            }

            return points.Count == 0 ? UnitCorners : points;
        }
    }

    /// <summary>
    /// Gets whether positions convert through the coordinate reference system: its EPSG code is one Egami projects (see
    /// <see cref="GeoReference.SupportsLatLong"/>). When false, <see cref="PageToLatLong"/> and <see cref="LatLongToPage"/>
    /// fit the registration in latitude and longitude directly, which is close for a small map and less so for a large one,
    /// and <see cref="ToGeoReference"/> gives null.
    /// </summary>
    public bool UsesProjection => Fit is { Projection: not null };

    private PdfDictionary? Measure => Dictionary.Get<PdfDictionary>("Measure") is { } measure && measure.GetName("Subtype")?.Value == "GEO" ? measure : null;

    private PdfDictionary? Crs => Measure?.Get<PdfDictionary>("GCS");

    private GeoFit? Fit
    {
        get
        {
            if (!fitted)
            {
                fit = GeoFit.Build(UserPoints(), GeoPoints, Epsg);
                fitted = true;
            }

            return fit;
        }
    }

    /// <summary>
    /// Returns the latitude and longitude of a point on the page, in default user space (points, y up, as <see cref="Bounds"/>):
    /// the registration points are projected into the coordinate reference system and fitted to their positions by least
    /// squares, so an affine map reads back exactly. A point outside the viewport is extrapolated.
    /// </summary>
    /// <param name="x">The horizontal position in user space.</param>
    /// <param name="y">The vertical position in user space.</param>
    /// <returns>The latitude and longitude in degrees, or null when the viewport has fewer than three usable registration points.</returns>
    public GeoLatLong? PageToLatLong(double x, double y)
    {
        return Fit?.ToLatLong(x, y);
    }

    /// <summary>Returns the point on the page, in default user space, that shows a latitude and longitude: the inverse of <see cref="PageToLatLong"/>.</summary>
    /// <param name="latitude">Degrees north, −90 to 90.</param>
    /// <param name="longitude">Degrees east.</param>
    /// <returns>The point, or null when the viewport has fewer than three usable registration points.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="latitude"/> is outside −90 to 90, or either value is not finite.</exception>
    public PdfPoint? LatLongToPage(double latitude, double longitude)
    {
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude) || Math.Abs(latitude) > 90)
        {
            throw new ArgumentOutOfRangeException(nameof(latitude), "Latitude must be −90 to 90 and both values finite.");
        }

        return Fit?.ToPage(latitude, longitude);
    }

    /// <summary>
    /// Returns where a render of the page lies on the Earth, for saving it as a GeoTIFF: a transform from the render's pixels
    /// to the coordinate reference system, and that system by its EPSG code. The render is the one
    /// <see cref="PdfPage.Render(PdfRenderOptions?, CancellationToken)"/> makes with the same options: its box, resolution,
    /// rotation (the page's <c>/Rotate</c> included) and region are taken into account.
    /// </summary>
    /// <param name="options">The render's options; <see cref="PdfRenderOptions.Default"/> when null.</param>
    /// <returns>
    /// The reference, or null when the viewport is not on a page, has fewer than three usable registration points, or its
    /// coordinate reference system is not one Egami projects (see <see cref="UsesProjection"/>).
    /// </returns>
    public GeoReference? ToGeoReference(PdfRenderOptions? options = null)
    {
        if (page is null || Fit is not { Projection: { } projection } registration || Epsg is not int epsg)
        {
            return null;
        }

        PdfMatrix toDevice = Rendering.RenderGeometry.ExactPageToDevice(page, options ?? PdfRenderOptions.Default);
        if (!toDevice.TryInvert(out PdfMatrix toUser))
        {
            return null;
        }

        PdfMatrix toModel = toUser * registration.UserToModel;
        GeoTransform transform = new(toModel.E, toModel.F, toModel.A, toModel.D, toModel.C, toModel.B);
        return GeoReference.FromTransform(transform, projection.Crs);
    }

    /// <summary>The registration points in user space: <see cref="UnitPoints"/> placed in the bounding box, or through the image's matrix.</summary>
    private List<PdfPoint> UserPoints()
    {
        List<PdfPoint> points = [];
        PdfRectangle box = Bounds;
        foreach (PdfPoint unit in UnitPoints)
        {
            points.Add(imageMatrix is PdfMatrix matrix
                ? matrix.Transform(unit)
                : new PdfPoint(box.Left + (unit.X * box.Width), box.Bottom + (unit.Y * box.Height)));
        }

        return points;
    }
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
        PdfMatrix pixelToCanvas = new(width / pixelWidth, 0, 0, height / pixelHeight, x, y);
        return Add(pixelToCanvas * PdfCanvas.LayoutMatrix(page), geo, pixelWidth, pixelHeight, name, toLatLong);
    }

    /// <summary>
    /// Registers a map drawn through any transform, such as one turned, mirrored or sheared: <paramref name="pixelToUser"/>
    /// takes the raster's pixel positions ((0, 0) its top left corner, (<paramref name="pixelWidth"/>,
    /// <paramref name="pixelHeight"/>) its bottom right) to the page's default user space (points, y up). The viewport's box
    /// holds the drawn raster and, when it is turned, its <c>/Bounds</c> are the raster's own corners.
    /// </summary>
    /// <param name="pixelToUser">Where each pixel position is drawn on the page, in default user space.</param>
    /// <param name="geo">Where the raster lies on the Earth.</param>
    /// <param name="pixelWidth">The raster's width in pixels.</param>
    /// <param name="pixelHeight">The raster's height in pixels.</param>
    /// <param name="name">The viewport's name, shown by some viewers; null for none.</param>
    /// <param name="toLatLong">
    /// Turns a model position of <paramref name="geo"/>'s coordinate reference system into latitude and longitude, for a
    /// system Egami does not convert itself; null to use Egami's.
    /// </param>
    /// <returns>
    /// The viewport; or null when it cannot be registered (as <see cref="Add(Egami.Drawing.RectF, GeoReference, int, int, string?, Func{GeoPoint, GeoLatLong}?)"/>
    /// says, or a transform that draws the raster with no area), with a <see cref="PdfWarningCode.GeoReferenceNotKept"/> warning.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="geo"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pixelWidth"/> or <paramref name="pixelHeight"/> is not positive.</exception>
    public PdfGeoViewport? Add(PdfMatrix pixelToUser, GeoReference geo, int pixelWidth, int pixelHeight, string? name = null, Func<GeoPoint, GeoLatLong>? toLatLong = null)
    {
        ArgumentNullException.ThrowIfNull(geo);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelHeight);
        if (GeoRegistration.Build(geo, pixelWidth, pixelHeight, toLatLong, out string? problem) is not { } registration)
        {
            page.Document.Log.Add(PdfWarningCode.GeoReferenceNotKept, $"The map's coordinates were not kept: {problem}");
            return null;
        }

        int count = registration.Pixels.Length;
        PdfPoint[] user = new PdfPoint[count];
        for (int i = 0; i < count; i++)
        {
            (double px, double py) = registration.Pixels[i];
            user[i] = pixelToUser.Transform(new PdfPoint(px, py));
        }

        // The picture's corners, bottom left, top left, top right, bottom right as drawn upright, give the box that holds it.
        PdfPoint[] corners =
        [
            pixelToUser.Transform(new PdfPoint(0, pixelHeight)), pixelToUser.Transform(new PdfPoint(0, 0)),
            pixelToUser.Transform(new PdfPoint(pixelWidth, 0)), pixelToUser.Transform(new PdfPoint(pixelWidth, pixelHeight)),
        ];
        PdfRectangle bbox = new PdfRectangle(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y));
        if (!(bbox.Width > 0 && bbox.Height > 0) || !double.IsFinite(bbox.Width + bbox.Height + bbox.Left + bbox.Bottom))
        {
            page.Document.Log.Add(PdfWarningCode.GeoReferenceNotKept, "The map's coordinates were not kept: it is drawn with no area.");
            return null;
        }

        PdfArray lpts = [];
        PdfArray gpts = [];
        for (int i = 0; i < count; i++)
        {
            lpts.Add(Unit((user[i].X - bbox.Left) / bbox.Width));
            lpts.Add(Unit((user[i].Y - bbox.Bottom) / bbox.Height));
            gpts.Add(registration.LatLongs[i].Latitude);
            gpts.Add(registration.LatLongs[i].Longitude);
        }

        // A picture upright in its box covers it: the default bounds. A turned one covers the quadrilateral of its corners.
        (double X, double Y)[] unit = [.. corners.Select(c => (Unit((c.X - bbox.Left) / bbox.Width), Unit((c.Y - bbox.Bottom) / bbox.Height)))];
        bool upright = unit.All(u => u.X is 0 or 1 && u.Y is 0 or 1) && unit.Distinct().Count() == 4;
        PdfArray bounds = upright ? [0L, 0L, 0L, 1L, 1L, 1L, 1L, 0L] : [];
        if (!upright)
        {
            foreach ((double ux, double uy) in unit)
            {
                bounds.Add(ux);
                bounds.Add(uy);
            }
        }

        PdfDictionary measure = new()
        {
            ["Type"] = PdfName.Get("Measure"),
            ["Subtype"] = PdfName.Get("GEO"),
            ["Bounds"] = bounds,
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
        return new PdfGeoViewport(viewport, page);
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
                    list.Add((new PdfGeoViewport(viewport, page), i));
                }
            }
        }

        return list;
    }
}
