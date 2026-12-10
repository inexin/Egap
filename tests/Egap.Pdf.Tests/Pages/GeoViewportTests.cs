using Egami;
using Egami.Drawing;
using Egami.Metadata;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Pages;

/// <summary>Geospatial viewports (ISO 32000-2, 12.10) written for maps: GeoTIFF pages and maps placed on a page.</summary>
public sealed class GeoViewportTests
{
    private static readonly GeoReference Utm33 = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 10, -10), GeoCrs.FromEpsg(32633));

    [Fact]
    public void AGeoTiffPageGetsAViewportOverItsImage()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(200, 100, Utm33, dpi: 72)]);

        PdfPage page = Assert.Single(pdf.Pages);
        PdfGeoViewport viewport = Assert.Single(page.GeoViewports);
        AssertRectangle(new PdfRectangle(0, 0, 200, 100), viewport.Bounds);
        Assert.Equal(32633, viewport.Epsg);
        Assert.True(viewport.IsProjected);
        Assert.StartsWith("PROJCS[\"WGS 84 / UTM zone 33N\"", viewport.Wkt, StringComparison.Ordinal);
        Assert.Contains("PARAMETER[\"central_meridian\",15]", viewport.Wkt, StringComparison.Ordinal);
        Assert.Empty(pdf.Warnings);

        // Pixel corners top left, top right, bottom right, bottom left; the unit square has y up.
        AssertCorners(viewport, Utm33, 200, 100, [(0, 1), (1, 1), (1, 0), (0, 0)]);
        PdfDictionary measure = viewport.Dictionary.Get<PdfDictionary>("Measure")!;
        Assert.Equal("GEO", measure.GetName("Subtype")!.Value);
        Assert.Equal([0.0, 0, 0, 1, 1, 1, 1, 0], Numbers(measure.Get<PdfArray>("Bounds")!));
        Assert.Equal(["M", "SQM", "DEG"], measure.Get<PdfArray>("PDU")!.Select(n => ((PdfName)n).Value));
        Assert.Equal("Viewport", viewport.Dictionary.GetName("Type")!.Value);
    }

    [Fact]
    public void TheCatalogDeclaresAdobeExtensionLevel3()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(20, 20, Utm33)]);

        PdfDictionary adbe = pdf.Catalog.Get<PdfDictionary>("Extensions")!.Get<PdfDictionary>("ADBE")!;
        Assert.Equal("1.7", adbe.GetName("BaseVersion")!.Value);
        Assert.Equal(3, adbe.GetInt("ExtensionLevel"));

        using PdfDocument again = PdfDocument.Open(Save(pdf));
        Assert.Equal(3, again.Catalog.Get<PdfDictionary>("Extensions")!.Get<PdfDictionary>("ADBE")!.GetInt("ExtensionLevel"));
        Assert.Single(again.Pages[0].GeoViewports);
    }

    [Fact]
    public void AHigherExtensionLevelAndOtherExtensionsAreKept()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Catalog["Extensions"] = new PdfDictionary
        {
            ["ADBE"] = new PdfDictionary { ["BaseVersion"] = PdfName.Get("1.7"), ["ExtensionLevel"] = 8L },
            ["XYZ"] = new PdfDictionary { ["BaseVersion"] = PdfName.Get("1.7"), ["ExtensionLevel"] = 1L },
        };
        PdfPage page = pdf.Pages.AddBlank();
        Assert.NotNull(page.GeoViewports.Add(new RectF(10, 10, 100, 100), Utm33, 10, 10));

        PdfDictionary extensions = pdf.Catalog.Get<PdfDictionary>("Extensions")!;
        Assert.Equal(8, extensions.Get<PdfDictionary>("ADBE")!.GetInt("ExtensionLevel"));
        Assert.NotNull(extensions.Get<PdfDictionary>("XYZ"));

        using PdfDocument older = PdfDocument.Create();
        older.Catalog["Extensions"] = new PdfDictionary { ["XYZ"] = new PdfDictionary { ["ExtensionLevel"] = 1L } };
        older.Pages.AddBlank().GeoViewports.Add(new RectF(10, 10, 100, 100), Utm33, 10, 10);
        Assert.Equal(3, older.Catalog.Get<PdfDictionary>("Extensions")!.Get<PdfDictionary>("ADBE")!.GetInt("ExtensionLevel"));
        Assert.NotNull(older.Catalog.Get<PdfDictionary>("Extensions")!.Get<PdfDictionary>("XYZ"));
    }

    [Fact]
    public void Pdf20DeclaresNoExtension()
    {
        using PdfDocument pdf = PdfDocument.Create(new PdfCreateOptions { Conformance = PdfAConformance.PdfA4 });
        Assert.Equal("2.0", pdf.Version);
        pdf.Pages.AddBlank().GeoViewports.Add(new RectF(0, 0, 100, 100), Utm33, 10, 10);

        Assert.Null(pdf.Catalog.Get<PdfDictionary>("Extensions"));
    }

    [Fact]
    public void KeepGeoReferenceFalseWritesNone()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(20, 20, Utm33)], new PdfImagePageOptions { KeepGeoReference = false });

        Assert.Empty(pdf.Pages[0].GeoViewports);
        Assert.False(pdf.Pages[0].Dictionary.ContainsKey("VP"));
        Assert.Null(pdf.Catalog.Get<PdfDictionary>("Extensions"));
    }

    [Fact]
    public void APlainImageGetsNoViewport()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(20, 20, new Rgb8(1, 2, 3));
        using MemoryStream tiff = new();
        raster.Save(tiff, "tif");

        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)tiff.ToArray()]);

        Assert.False(pdf.Pages[0].Dictionary.ContainsKey("VP"));
        Assert.Null(pdf.Catalog.Get<PdfDictionary>("Extensions"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void TheViewportFollowsTheRotationAndCropBox(int rotate)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 600, 800));
        page.Dictionary["CropBox"] = new PdfRectangle(50, 100, 550, 700).ToArray();
        page.Rotate = rotate;
        RectF box = new(40, 60, 200, 100);
        PdfMatrix toUser = PdfCanvas.LayoutMatrix(page);

        PdfGeoViewport viewport = page.GeoViewports.Add(box, Utm33, 200, 100, name: "Map")!;

        Assert.Equal("Map", viewport.Name);
        PdfRectangle expected = toUser.Transform(new PdfRectangle(40, 60, 240, 160)).Normalize();
        AssertRectangle(expected, viewport.Bounds);

        // Each registration point, taken back from the unit square into user space and through the canvas's own matrix to the
        // canvas, lands on the pixel corner it stands for.
        Assert.True(toUser.TryInvert(out PdfMatrix toCanvas));
        (double X, double Y)[] pixels = [(0, 0), (200, 0), (200, 100), (0, 100)];
        for (int i = 0; i < 4; i++)
        {
            PdfPoint unit = viewport.UnitPoints[i];
            PdfPoint user = new(expected.Left + (unit.X * expected.Width), expected.Bottom + (unit.Y * expected.Height));
            PdfPoint canvas = toCanvas.Transform(user);
            Assert.Equal(box.X + pixels[i].X, canvas.X, 6);
            Assert.Equal(box.Y + pixels[i].Y, canvas.Y, 6);
            GeoLatLong latLong = Utm33.ToLatLong(Utm33.PixelToModel(pixels[i].X, pixels[i].Y)!.Value)!.Value;
            Assert.Equal(latLong.Latitude, viewport.GeoPoints[i].Latitude, 9);
            Assert.Equal(latLong.Longitude, viewport.GeoPoints[i].Longitude, 9);
        }
    }

    [Fact]
    public void PixelIsPointShiftsTheCornersByHalfAPixel()
    {
        GeoReference point = Utm33.Copy();
        point.RasterSpace = GeoRasterSpace.PixelIsPoint;

        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(20, 10, point)]);

        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);
        GeoLatLong area = Utm33.ToLatLong(new GeoPoint(500000, 6650000))!.Value;
        GeoLatLong shifted = Utm33.ToLatLong(new GeoPoint(499995, 6650005))!.Value;
        Assert.Equal(shifted.Latitude, viewport.GeoPoints[0].Latitude, 9);
        Assert.Equal(shifted.Longitude, viewport.GeoPoints[0].Longitude, 9);
        Assert.NotEqual(area.Latitude, viewport.GeoPoints[0].Latitude, 7);
    }

    [Fact]
    public void ATurnedMapGetsItsEdgeMiddlesToo()
    {
        GeoReference turned = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 8, -8, 6, 6), GeoCrs.FromEpsg(32633));
        using PdfDocument pdf = PdfDocument.Create();
        PdfGeoViewport viewport = pdf.Pages.AddBlank().GeoViewports.Add(new RectF(0, 0, 100, 100), turned, 50, 50)!;

        Assert.Equal(8, viewport.GeoPoints.Count);
        Assert.Equal(8, viewport.UnitPoints.Count);
        Assert.Equal(new PdfPoint(0.5, 1), viewport.UnitPoints[1]);
    }

    [Theory]
    [InlineData(4326, false, "GEOGCS[\"WGS 84\"")]
    [InlineData(3857, true, "PROJCS[\"WGS 84 / Pseudo-Mercator\"")]
    [InlineData(32733, true, "PROJCS[\"WGS 84 / UTM zone 33S\"")]
    [InlineData(25832, true, "PROJCS[\"ETRS89 / UTM zone 32N\"")]
    public void EachBuiltInSystemGetsItsWkt(int epsg, bool projected, string start)
    {
        GeoTransform transform = epsg == 4326 ? new GeoTransform(10, 60, 0.001, -0.001) : epsg == 32733 ? new GeoTransform(500000, 7000000, 10, -10) : new GeoTransform(500000, 6650000, 10, -10);
        GeoReference geo = GeoReference.FromTransform(transform, GeoCrs.FromEpsg(epsg));
        using PdfDocument pdf = PdfDocument.Create();
        PdfGeoViewport viewport = pdf.Pages.AddBlank().GeoViewports.Add(new RectF(0, 0, 100, 100), geo, 100, 100)!;

        Assert.Equal(epsg, viewport.Epsg);
        Assert.Equal(projected, viewport.IsProjected);
        Assert.StartsWith(start, viewport.Wkt, StringComparison.Ordinal);
        Assert.EndsWith($"AUTHORITY[\"EPSG\",\"{epsg}\"]]", viewport.Wkt, StringComparison.Ordinal);
        AssertCorners(viewport, geo, 100, 100, [(0, 1), (1, 1), (1, 0), (0, 0)]);
    }

    [Fact]
    public void AnUnsupportedSystemGivesAWarningAndNoViewport()
    {
        GeoReference lambert = GeoReference.FromTransform(new GeoTransform(700000, 6600000, 10, -10), GeoCrs.FromEpsg(2154));

        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(20, 20, lambert)]);

        Assert.False(pdf.Pages[0].Dictionary.ContainsKey("VP"));
        Assert.Null(pdf.Catalog.Get<PdfDictionary>("Extensions"));
        PdfWarning warning = Assert.Single(pdf.Warnings);
        Assert.Equal(PdfWarningCode.GeoReferenceNotKept, warning.Code);
        Assert.Contains("EPSG:2154", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AConverterRegistersAnyEpsgSystem()
    {
        GeoReference lambert = GeoReference.FromTransform(new GeoTransform(700000, 6600000, 10, -10), GeoCrs.FromEpsg(2154));
        List<GeoPoint> asked = [];
        using PdfDocument pdf = PdfDocument.Create();

        PdfGeoViewport viewport = pdf.Pages.AddBlank().GeoViewports.Add(new RectF(0, 0, 100, 50), lambert, 20, 10, toLatLong: p =>
        {
            asked.Add(p);
            return new GeoLatLong(46 + ((p.Y - 6600000) / 1e5), 3 + ((p.X - 700000) / 1e5));
        })!;

        Assert.Equal([new GeoPoint(700000, 6600000), new GeoPoint(700200, 6600000), new GeoPoint(700200, 6599900), new GeoPoint(700000, 6599900)], asked);
        Assert.Equal(2154, viewport.Epsg);
        Assert.Null(viewport.Wkt);
        Assert.Equal(new GeoLatLong(46, 3), viewport.GeoPoints[0]);
        Assert.Empty(pdf.Warnings);
    }

    [Fact]
    public void ACrsWithoutAnEpsgCodeIsNotKept()
    {
        GeoReference unnamed = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), new GeoCrs(GeoModelType.Projected));
        using PdfDocument pdf = PdfDocument.Create();

        Assert.Null(pdf.Pages.AddBlank().GeoViewports.Add(new RectF(0, 0, 10, 10), unnamed, 10, 10, toLatLong: _ => new GeoLatLong(0, 0)));
        Assert.Equal(PdfWarningCode.GeoReferenceNotKept, Assert.Single(pdf.Warnings).Code);
    }

    [Fact]
    public void AUserDefinedSystemIsNotKept()
    {
        GeoReference custom = GeoReference.FromTransform(new GeoTransform(200000, 6600000, 10, -10), GeoCrs.FromEpsg(32767));
        using PdfDocument pdf = PdfDocument.Create();

        Assert.Null(pdf.Pages.AddBlank().GeoViewports.Add(new RectF(0, 0, 10, 10), custom, 10, 10, toLatLong: _ => new GeoLatLong(0, 0)));
        Assert.Contains("no EPSG code", Assert.Single(pdf.Warnings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ViewportsAreListedAndRemoved()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        PdfGeoViewport first = page.GeoViewports.Add(new RectF(0, 0, 100, 100), Utm33, 10, 10, "a")!;
        page.GeoViewports.Add(new RectF(200, 0, 100, 100), Utm33, 10, 10, "b");
        page.Dictionary.Get<PdfArray>("VP")!.Insert(1, new PdfInteger(7));    // a broken entry is skipped

        Assert.Equal(["a", "b"], page.GeoViewports.Select(v => v.Name));
        Assert.Equal(0, page.GeoViewports.IndexOf(first));
        Assert.True(page.GeoViewports.Remove(first));
        Assert.False(page.GeoViewports.Remove(first));
        Assert.Equal("b", Assert.Single(page.GeoViewports).Name);
        page.GeoViewports.RemoveAt(0);
        Assert.Empty(page.GeoViewports);
        page.GeoViewports.Clear();
        Assert.False(page.Dictionary.ContainsKey("VP"));
    }

    [Fact]
    public void ABoxWithoutAreaIsRefused()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();

        Assert.Throws<ArgumentOutOfRangeException>(() => page.GeoViewports.Add(new RectF(0, 0, 0, 10), Utm33, 10, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => page.GeoViewports.Add(new RectF(0, 0, 10, 10), Utm33, 0, 10));
        Assert.Throws<ArgumentNullException>(() => page.GeoViewports.Add(new RectF(0, 0, 10, 10), null!, 10, 10));
    }

    [Fact]
    public void ALargeMapPageIsKeptWithinAcrobatsLimit()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(30000, 10, Utm33, dpi: 72)]);

        PdfRectangle media = pdf.Pages[0].MediaBox;
        Assert.Equal(14400, media.Width, 6);
        Assert.Equal(4.8, media.Height, 6);
        Assert.Equal(PdfWarningCode.PageSizeReduced, Assert.Single(pdf.Warnings).Code);
        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);
        AssertRectangle(new PdfRectangle(0, 0, 14400, 4.8), viewport.Bounds);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA2b)]
    [InlineData(PdfAConformance.PdfA3b)]
    public void PdfAOutputWithAViewportStillPasses(PdfAConformance conformance)
    {
        using PdfDocument pdf = PdfDocument.Create(new PdfCreateOptions { Conformance = conformance });
        PdfPage page = pdf.Pages.AddBlank();
        using (Raster<Rgb8> map = Raster.Create<Rgb8>(10, 10, new Rgb8(10, 200, 30)))
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawImage(map, new RectF(50, 50, 200, 200));
        }

        Assert.NotNull(page.GeoViewports.Add(new RectF(50, 50, 200, 200), Utm33, 10, 10, "Map"));

        using PdfDocument saved = PdfDocument.Open(Save(pdf));
        Assert.Single(saved.Pages[0].GeoViewports);
        PdfAReport report = PdfAConverter.Check(saved, conformance);
        Assert.True(report.Succeeded, report.ToString());
    }

    private static void AssertCorners(PdfGeoViewport viewport, GeoReference geo, int width, int height, (double X, double Y)[] units)
    {
        (double X, double Y)[] pixels = [(0, 0), (width, 0), (width, height), (0, height)];
        Assert.Equal(4, viewport.GeoPoints.Count);
        for (int i = 0; i < 4; i++)
        {
            GeoLatLong expected = geo.ToLatLong(geo.PixelToModel(pixels[i].X, pixels[i].Y)!.Value)!.Value;
            Assert.Equal(expected.Latitude, viewport.GeoPoints[i].Latitude, 9);
            Assert.Equal(expected.Longitude, viewport.GeoPoints[i].Longitude, 9);
            Assert.Equal(units[i].X, viewport.UnitPoints[i].X, 9);
            Assert.Equal(units[i].Y, viewport.UnitPoints[i].Y, 9);
        }
    }

    private static void AssertRectangle(PdfRectangle expected, PdfRectangle actual)
    {
        Assert.Equal(expected.Left, actual.Left, 3);
        Assert.Equal(expected.Bottom, actual.Bottom, 3);
        Assert.Equal(expected.Right, actual.Right, 3);
        Assert.Equal(expected.Top, actual.Top, 3);
    }

    private static double[] Numbers(PdfArray array)
    {
        return [.. Enumerable.Range(0, array.Count).Select(i => array.GetNumber(i)!.Value)];
    }

    private static byte[] Save(PdfDocument pdf)
    {
        using MemoryStream stream = new();
        pdf.Save(stream);
        return stream.ToArray();
    }

    private static byte[] GeoTiff(int width, int height, GeoReference geo, double dpi = 0)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height, new Rgb8(30, 90, 160));
        raster.Metadata.GeoReference = geo.Copy();
        if (dpi > 0)
        {
            raster.Metadata.Resolution = new Resolution(dpi, dpi, ResolutionUnit.PerInch);
        }

        using MemoryStream tiff = new();
        raster.Save(tiff, "tif");
        return tiff.ToArray();
    }
}
