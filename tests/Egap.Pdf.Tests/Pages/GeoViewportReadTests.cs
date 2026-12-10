using Egami;
using Egami.Drawing;
using Egami.Metadata;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Pages;

/// <summary>Reading geospatial viewports (ISO 32000-2, 12.10) back: positions, renders as GeoTIFF, and keeping them through page edits.</summary>
public sealed class GeoViewportReadTests
{
    private static readonly GeoReference Utm33 = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 10, -10), GeoCrs.FromEpsg(32633));

    [Fact]
    public void AWrittenMapReadsBackWithin1e9Degrees()
    {
        using PdfDocument written = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(200, 100, Utm33, dpi: 72)]);
        using PdfDocument pdf = PdfDocument.Open(Save(written));
        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);
        Assert.True(viewport.UsesProjection);

        // Pixel (px, py) of a 72 dpi map is at user (px, 100 − py).
        foreach ((double px, double py) in new[] { (0.0, 0.0), (200.0, 0.0), (200.0, 100.0), (0.0, 100.0), (37.5, 81.25) })
        {
            GeoLatLong expected = Utm33.ToLatLong(Utm33.PixelToModel(px, py)!.Value)!.Value;
            GeoLatLong actual = viewport.PageToLatLong(px, 100 - py)!.Value;
            Assert.Equal(expected.Latitude, actual.Latitude, 1e-9);
            Assert.Equal(expected.Longitude, actual.Longitude, 1e-9);

            PdfPoint back = viewport.LatLongToPage(expected.Latitude, expected.Longitude)!.Value;
            Assert.Equal(px, back.X, 1e-6);
            Assert.Equal(100 - py, back.Y, 1e-6);
        }
    }

    [Theory]
    [InlineData(72)]
    [InlineData(150)]
    public void ARenderCarriesTheMapsTransform(double dpi)
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(200, 100, Utm33, dpi: 72)]);
        using Raster<Rgba8> render = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = dpi });

        GeoReference geo = render.Metadata.GeoReference!;
        Assert.Equal(32633, geo.Crs.ProjectedCrs);
        double scale = 72 / dpi;
        AssertTransform(new GeoTransform(500000, 6650000, 10 * scale, -10 * scale), geo.Transform!.Value, 10 * scale);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void ARotatedPageRendersWithTheMapUpright(int rotate)
    {
        using PdfDocument pdf = PdfDocument.Create();
        bool turned = rotate % 180 != 0;
        PdfPage page = pdf.Pages.AddBlank(turned ? new PdfRectangle(0, 0, 100, 200) : new PdfRectangle(0, 0, 200, 100));
        page.Rotate = rotate;
        Assert.NotNull(page.GeoViewports.Add(new RectF(0, 0, 200, 100), Utm33, 200, 100));

        using PdfDocument read = PdfDocument.Open(Save(pdf));
        using Raster<Rgba8> render = read.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        Assert.Equal((200, 100), (render.Width, render.Height));
        AssertTransform(Utm33.Transform!.Value, render.Metadata.GeoReference!.Transform!.Value, 10);

        PdfGeoViewport viewport = Assert.Single(read.Pages[0].GeoViewports);
        GeoLatLong topLeft = Utm33.ToLatLong(Utm33.PixelToModel(0, 0)!.Value)!.Value;
        PdfPoint user = viewport.LatLongToPage(topLeft.Latitude, topLeft.Longitude)!.Value;
        PdfPoint expected = rotate switch { 0 => new(0, 100), 90 => new(0, 0), 180 => new(200, 0), _ => new(100, 200) };
        Assert.Equal(expected.X, user.X, 1e-6);
        Assert.Equal(expected.Y, user.Y, 1e-6);
    }

    [Fact]
    public void ACropBoxAndARegionMoveTheTransform()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(200, 100, Utm33, dpi: 72)]);
        PdfPage page = pdf.Pages[0];
        page.CropBox = new PdfRectangle(20, 10, 180, 90);

        using Raster<Rgba8> cropped = page.Render(new PdfRenderOptions { Dpi = 72 });
        AssertTransform(new GeoTransform(500200, 6649900, 10, -10), cropped.Metadata.GeoReference!.Transform!.Value, 10);

        using Raster<Rgba8> region = page.Render(new PdfRenderOptions { Dpi = 72, Region = new RectF(30, 5, 50, 40) });
        AssertTransform(new GeoTransform(500500, 6649850, 10, -10), region.Metadata.GeoReference!.Transform!.Value, 10);
    }

    [Fact]
    public void KeepGeoReferenceOffAndTwoMapsLeaveTheRenderPlain()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(200, 100, Utm33, dpi: 72)]);
        PdfPage page = pdf.Pages[0];
        using (Raster<Rgba8> plain = page.Render(new PdfRenderOptions { Dpi = 72, KeepGeoReference = false }))
        {
            Assert.Null(plain.Metadata.GeoReference);
        }

        page.GeoViewports.Add(new RectF(0, 0, 50, 50), Utm33, 10, 10);
        using Raster<Rgba8> two = page.Render(new PdfRenderOptions { Dpi = 72 });
        Assert.Null(two.Metadata.GeoReference);
    }

    [Fact]
    public void RenderPagesToFilesWritesAGeoTiff()
    {
        string folder = Directory.CreateTempSubdirectory("egap-geo-").FullName;
        try
        {
            using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(200, 100, Utm33, dpi: 72)]);
            string file = Assert.Single(pdf.RenderPagesToFiles(System.IO.Path.Combine(folder, "map.tif"), new PdfRenderOptions { Dpi = 72 }));

            using Raster<Rgba8> map = Raster.Load<Rgba8>(file);
            GeoReference geo = map.Metadata.GeoReference!;
            Assert.Equal(32633, geo.Crs.ProjectedCrs);
            AssertTransform(Utm33.Transform!.Value, geo.Transform!.Value, 10);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnEpsgCodeAloneNamesTheSystem()
    {
        using PdfDocument pdf = MapPage(new PdfDictionary { ["Type"] = PdfName.Get("PROJCS"), ["EPSG"] = 32633L });
        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);

        Assert.Equal(32633, viewport.Epsg);
        Assert.Null(viewport.Wkt);
        Assert.True(viewport.UsesProjection);
        AssertReadsBack(viewport);
        Assert.NotNull(viewport.ToGeoReference());
    }

    [Fact]
    public void AWktAuthorityNamesTheSystem()
    {
        const string Wkt = "PROJCS[\"WGS 84 / UTM zone 33N\",GEOGCS[\"WGS 84\",DATUM[\"WGS_1984\",SPHEROID[\"WGS 84\",6378137,298.257223563,AUTHORITY[\"EPSG\",\"7030\"]],AUTHORITY[\"EPSG\",\"6326\"]],"
            + "AUTHORITY[\"EPSG\",\"4326\"]],PROJECTION[\"Transverse_Mercator\"],PARAMETER[\"central_meridian\",15],UNIT[\"metre\",1],AUTHORITY[\"EPSG\",\"32633\"]]";
        using PdfDocument pdf = MapPage(new PdfDictionary { ["Type"] = PdfName.Get("PROJCS"), ["WKT"] = PdfString.FromText(Wkt) });
        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);

        Assert.Equal(32633, viewport.Epsg);
        Assert.True(viewport.UsesProjection);
        AssertReadsBack(viewport);
    }

    [Theory]
    [InlineData("PROJCRS[\"x\",BASEGEOGCRS[\"WGS 84\",ID[\"EPSG\",4326]],ID[\"EPSG\",32633]]", 32633)]
    [InlineData("PROJCS[\"a \"\"AUTHORITY[\"\"EPSG\"\",\"\"1\"\"]\"\"\",AUTHORITY[\"EPSG\",\"32633\"]]", 32633)]
    [InlineData("PROJCS[\"x\",GEOGCS[\"y\",AUTHORITY[\"EPSG\",\"4326\"]]]", null)]
    [InlineData("PROJCS[\"x\",AUTHORITY[\"ESRI\",\"102100\"]]", null)]
    [InlineData("PROJCS[\"x\",AUTHORITY[\"EPSG\",\"0\"]]", null)]
    [InlineData("", null)]
    public void TheWktsOwnAuthorityIsTheCode(string wkt, int? epsg)
    {
        using PdfDocument pdf = MapPage(new PdfDictionary { ["Type"] = PdfName.Get("PROJCS"), ["WKT"] = PdfString.FromText(wkt) });
        Assert.Equal(epsg, pdf.Pages[0].GeoViewports[0].Epsg);
    }

    [Fact]
    public void AnUnknownSystemFitsInLatitudeAndLongitude()
    {
        using PdfDocument pdf = MapPage(new PdfDictionary { ["Type"] = PdfName.Get("PROJCS"), ["WKT"] = PdfString.FromText("PROJCS[\"Local grid\",PROJECTION[\"Unknown\"]]") });
        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);

        Assert.Null(viewport.Epsg);
        Assert.False(viewport.UsesProjection);
        Assert.Null(viewport.ToGeoReference());
        using Raster<Rgba8> render = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        Assert.Null(render.Metadata.GeoReference);

        // An affine fit in degrees is close for a small map: here 2 km across, within 1e-5 degree (about a metre).
        AssertReadsBack(viewport, tolerance: 1e-5);
    }

    [Theory]
    [InlineData(432633L)]
    [InlineData(32767L)]
    public void AnEpsgCodeOutsideTheRegistryFitsInLatitudeAndLongitude(long code)
    {
        using PdfDocument pdf = MapPage(new PdfDictionary { ["Type"] = PdfName.Get("PROJCS"), ["EPSG"] = code });
        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);

        Assert.False(viewport.UsesProjection);
        Assert.Null(viewport.ToGeoReference());
        AssertReadsBack(viewport, tolerance: 1e-5);
    }

    [Fact]
    public void WithoutLptsTheBoundsOrTheUnitSquareAreUsed()
    {
        // GDAL's order: Bounds [0 1 0 0 1 0 1 1] and GPTS in the same order, no LPTS.
        using PdfDocument gdal = MapPage(Epsg32633(), order: [(0, 1), (0, 0), (1, 0), (1, 1)], lpts: false, bounds: true);
        AssertReadsBack(Assert.Single(gdal.Pages[0].GeoViewports));

        // No Bounds either: the default unit square, (0 0) (0 1) (1 1) (1 0).
        using PdfDocument bare = MapPage(Epsg32633(), order: [(0, 0), (0, 1), (1, 1), (1, 0)], lpts: false, bounds: false);
        PdfGeoViewport viewport = Assert.Single(bare.Pages[0].GeoViewports);
        Assert.Equal(4, viewport.UnitPoints.Count);
        AssertReadsBack(viewport);
    }

    [Fact]
    public void ADisplaySystemIsIgnored()
    {
        using PdfDocument pdf = MapPage(Epsg32633(), dcs: true);
        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);
        Assert.Equal(32633, viewport.Epsg);
        AssertReadsBack(viewport);
    }

    [Fact]
    public void TooFewPointsOrAnotherMeasureGiveNoPositions()
    {
        using PdfDocument pdf = MapPage(Epsg32633());
        PdfGeoViewport viewport = pdf.Pages[0].GeoViewports[0];
        PdfDictionary measure = viewport.Dictionary.Get<PdfDictionary>("Measure")!;
        measure["GPTS"] = new PdfArray { 60.0, 15.0, 60.1, 15.0 };
        Assert.Null(pdf.Pages[0].GeoViewports[0].PageToLatLong(10, 10));

        measure["Subtype"] = PdfName.Get("RL");
        PdfGeoViewport other = pdf.Pages[0].GeoViewports[0];
        Assert.Null(other.PageToLatLong(10, 10));
        Assert.Null(other.Epsg);
        Assert.Empty(other.UnitPoints);
        Assert.Throws<ArgumentOutOfRangeException>(() => other.LatLongToPage(91, 0));
    }

    [Fact]
    public void AnImagesOwnMeasureIsAViewportOverItsPlacement()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(200, 100, Utm33, dpi: 72)]);
        PdfPage page = pdf.Pages[0];
        PdfDictionary measure = page.GeoViewports[0].Dictionary.Get<PdfDictionary>("Measure")!;
        page.GeoViewports.Clear();
        PdfStream image = page.Resources!.Get<PdfDictionary>("XObject")!.Entries.Select(e => e.Value.Resolve()).OfType<PdfStream>().Single();
        image.Dictionary["Measure"] = measure.Clone();

        using PdfDocument read = PdfDocument.Open(Save(pdf));
        Assert.Empty(read.Pages[0].GeoViewports);
        PdfGeoViewport viewport = Assert.Single(read.Pages[0].GetImageGeoViewports());
        GeoLatLong expected = Utm33.ToLatLong(Utm33.PixelToModel(50, 25)!.Value)!.Value;
        GeoLatLong actual = viewport.PageToLatLong(50, 75)!.Value;
        Assert.Equal(expected.Latitude, actual.Latitude, 1e-9);
        Assert.Equal(expected.Longitude, actual.Longitude, 1e-9);

        using Raster<Rgba8> render = read.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        AssertTransform(Utm33.Transform!.Value, render.Metadata.GeoReference!.Transform!.Value, 10);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(30, 1)]
    [InlineData(90, -1)]
    [InlineData(225, -1)]
    public void AMapDrawnThroughATransformIsRegisteredWhereItIsDrawn(double degrees, double mirror)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 600, 600));
        double angle = degrees * Math.PI / 180;
        PdfMatrix pixelToUser = new PdfMatrix(mirror, 0, 0, -1, 0, 0) * new PdfMatrix(Math.Cos(angle), Math.Sin(angle), -Math.Sin(angle), Math.Cos(angle), 300, 300);
        Assert.NotNull(page.GeoViewports.Add(pixelToUser, Utm33, 200, 100, "Turned"));

        using PdfDocument read = PdfDocument.Open(Save(pdf));
        PdfGeoViewport viewport = Assert.Single(read.Pages[0].GeoViewports);
        foreach ((double px, double py) in new[] { (0.0, 0.0), (200.0, 0.0), (200.0, 100.0), (0.0, 100.0), (120.0, 30.0) })
        {
            PdfPoint user = pixelToUser.Transform(new PdfPoint(px, py));
            GeoLatLong expected = Utm33.ToLatLong(Utm33.PixelToModel(px, py)!.Value)!.Value;
            GeoLatLong actual = viewport.PageToLatLong(user.X, user.Y)!.Value;
            Assert.Equal(expected.Latitude, actual.Latitude, 1e-9);
            Assert.Equal(expected.Longitude, actual.Longitude, 1e-9);
        }

        double[] bounds = [.. Enumerable.Range(0, 8).Select(i => viewport.Dictionary.Get<PdfDictionary>("Measure")!.Get<PdfArray>("Bounds")!.GetNumber(i)!.Value)];
        Assert.Equal(degrees % 90 == 0, bounds.SequenceEqual([0.0, 0, 0, 1, 1, 1, 1, 0]));
    }

    [Fact]
    public void AMapDrawnWithNoAreaIsNotRegistered()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        Assert.Null(page.GeoViewports.Add(new PdfMatrix(1, 0, 0, 0, 10, 10), Utm33, 200, 100));
        Assert.Empty(page.GeoViewports);
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.GeoReferenceNotKept);
    }

    [Fact]
    public void ViewportsSurviveMergeSplitAndImport()
    {
        using PdfDocument map = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(200, 100, Utm33, dpi: 72)]);
        using PdfDocument blank = PdfDocument.Create();
        blank.Pages.AddBlank();

        using PdfDocument merged = PdfDocument.Merge(blank, map);
        AssertMapPage(merged, 1);

        using PdfDocument split = merged.ExtractPages([1]);
        AssertMapPage(split, 0);

        using PdfDocument target = PdfDocument.Create();
        target.Pages.AddBlank();
        target.Pages.Import(map, at: 0);
        AssertMapPage(target, 0);

        target.Pages.RemoveAt(0);
        using PdfDocument after = PdfDocument.Open(Save(target));
        Assert.DoesNotContain(after.Pages, p => p.Dictionary.ContainsKey("VP"));
    }

    [Fact]
    public void ViewportsSurviveOptimizeRedactionAndFlattening()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)GeoTiff(200, 100, Utm33, dpi: 72)]);
        PdfPage page = pdf.Pages[0];
        page.Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(10, 10, 30, 30)));
        pdf.ApplyRedactions();
        AssertMapPage(pdf, 0);

        page.Annotations.Add(new PdfSquareAnnotation(new PdfRectangle(40, 40, 60, 60)));
        page.Annotations.Flatten();
        AssertMapPage(pdf, 0);

        pdf.Optimize(PdfOptimizeOptions.Lossless);
        AssertMapPage(pdf, 0);
    }

    private static void AssertMapPage(PdfDocument pdf, int index)
    {
        using PdfDocument read = PdfDocument.Open(Save(pdf));
        PdfGeoViewport viewport = Assert.Single(read.Pages[index].GeoViewports);
        Assert.Equal(32633, viewport.Epsg);
        GeoLatLong expected = Utm33.ToLatLong(Utm33.PixelToModel(0, 0)!.Value)!.Value;
        GeoLatLong actual = viewport.PageToLatLong(0, 100)!.Value;
        Assert.Equal(expected.Latitude, actual.Latitude, 1e-9);
        Assert.Equal(expected.Longitude, actual.Longitude, 1e-9);
        Assert.True(read.Catalog.Get<PdfDictionary>("Extensions")?.Get<PdfDictionary>("ADBE")?.GetInt("ExtensionLevel") >= 3);
    }

    /// <summary>Checks a <see cref="MapPage"/> viewport against <see cref="Utm33"/> at three corners and the middle.</summary>
    private static void AssertReadsBack(PdfGeoViewport viewport, double tolerance = 1e-9)
    {
        foreach ((double px, double py) in new[] { (0.0, 0.0), (200.0, 100.0), (200.0, 0.0), (100.0, 50.0) })
        {
            GeoLatLong expected = Utm33.ToLatLong(Utm33.PixelToModel(px, py)!.Value)!.Value;
            GeoLatLong actual = viewport.PageToLatLong(100 + px, 300 - py)!.Value;
            Assert.Equal(expected.Latitude, actual.Latitude, tolerance);
            Assert.Equal(expected.Longitude, actual.Longitude, tolerance);
        }
    }

    private static PdfDictionary Epsg32633()
    {
        return new PdfDictionary { ["Type"] = PdfName.Get("PROJCS"), ["EPSG"] = 32633L };
    }

    /// <summary>A page with a 200 × 100 map of <see cref="Utm33"/> at (100, 200)–(300, 300), its viewport built by hand.</summary>
    private static PdfDocument MapPage(PdfDictionary gcs, (double X, double Y)[]? order = null, bool lpts = true, bool bounds = true, bool dcs = false)
    {
        order ??= [(0, 1), (1, 1), (1, 0), (0, 0)];
        PdfArray gpts = [];
        PdfArray units = [];
        foreach ((double ux, double uy) in order)
        {
            GeoLatLong point = Utm33.ToLatLong(Utm33.PixelToModel(ux * 200, (1 - uy) * 100)!.Value)!.Value;
            gpts.Add(point.Latitude);
            gpts.Add(point.Longitude);
            units.Add(ux);
            units.Add(uy);
        }

        PdfDictionary measure = new()
        {
            ["Type"] = PdfName.Get("Measure"),
            ["Subtype"] = PdfName.Get("GEO"),
            ["GCS"] = gcs,
            ["GPTS"] = gpts,
        };
        if (bounds)
        {
            measure["Bounds"] = units;
        }

        if (lpts)
        {
            measure["LPTS"] = units.Clone();
        }

        if (dcs)
        {
            measure["DCS"] = new PdfDictionary { ["Type"] = PdfName.Get("GEOGCS"), ["EPSG"] = 4326L };
        }

        PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 400, 400));
        page.Dictionary["VP"] = new PdfArray
        {
            new PdfDictionary
            {
                ["Type"] = PdfName.Get("Viewport"),
                ["BBox"] = new PdfRectangle(100, 200, 300, 300).ToArray(),
                ["Measure"] = measure,
            },
        };
        return pdf;
    }

    /// <summary>Asserts two transforms agree within 0.01 pixel at the corners of a 1000-pixel square.</summary>
    private static void AssertTransform(GeoTransform expected, GeoTransform actual, double pixelSize)
    {
        double tolerance = 0.01 * pixelSize;
        foreach ((double x, double y) in new[] { (0.0, 0.0), (1000.0, 0.0), (0.0, 1000.0), (1000.0, 1000.0) })
        {
            Assert.Equal(Model(expected, x, y).X, Model(actual, x, y).X, tolerance);
            Assert.Equal(Model(expected, x, y).Y, Model(actual, x, y).Y, tolerance);
        }
    }

    private static (double X, double Y) Model(GeoTransform t, double x, double y)
    {
        return (t.OriginX + (x * t.PixelWidth) + (y * t.RowRotation), t.OriginY + (x * t.ColumnRotation) + (y * t.PixelHeight));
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
