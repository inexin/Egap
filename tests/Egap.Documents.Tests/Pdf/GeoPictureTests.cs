using System.Numerics;

using Egami;
using Egami.Drawing;
using Egami.Metadata;
using Egami.Pixels;

using Egap.Documents.Docx;
using Egap.Documents.Layout;
using Egap.Documents.Odf;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>A GeoTIFF picture in a document keeps its coordinates in the PDF export: a geospatial viewport over the drawn picture.</summary>
public sealed class GeoPictureTests
{
    private static readonly GeoReference Utm33 = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 10, -10), GeoCrs.FromEpsg(32633));
    private static readonly PdfExportOptions Isolated = new() { Layout = new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } } };

    [Fact]
    public void APictureInADocumentKeepsItsCoordinates()
    {
        Document document = NewDocument();
        document.Sections[0].Body.AddParagraph().AddPicture(new ImageData(GeoTiff(200, 100), "image/tiff"), 300, 150);

        using PdfDocument pdf = Reopen(document.ToPdf(Isolated));
        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);
        Assert.Equal(32633, viewport.Epsg);
        AssertMap(pdf.Pages[0], viewport, 200, 100, (0, 0, 200, 100));
        AssertCorners(viewport, (0, 0, 200, 100));
        Assert.Empty(pdf.Warnings);
    }

    [Fact]
    public void ACropMovesTheCoordinatesWithIt()
    {
        Document document = NewDocument();
        Picture picture = document.Sections[0].Body.AddParagraph().AddPicture(new ImageData(GeoTiff(200, 100), "image/tiff"), 150, 90);
        picture.Crop = (0.25, 0.1, 0.25, 0.3);

        using PdfDocument pdf = Reopen(document.ToPdf(Isolated));
        PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);

        // The kept part is pixels 50 to 150 across and 10 to 70 down; its corners are the viewport's registration.
        AssertMap(pdf.Pages[0], viewport, 200, 100, (50, 10, 150, 70));
        AssertCorners(viewport, (50, 10, 150, 70));
    }

    [Fact]
    public void TheOptionOffWritesNone()
    {
        Document document = NewDocument();
        document.Sections[0].Body.AddParagraph().AddPicture(new ImageData(GeoTiff(20, 20), "image/tiff"), 100, 100);

        using PdfDocument pdf = document.ToPdf(Isolated with { KeepGeoReference = false });
        Assert.Empty(pdf.Pages[0].GeoViewports);
        Assert.Single(pdf.Pages[0].GetImages());

        using PdfDocument converted = PdfConvert.FromDocument(document, new PdfConvertOptions { Export = Isolated, KeepGeoReference = false });
        Assert.Empty(converted.Pages[0].GeoViewports);
    }

    [Fact]
    public void TwoMapsOnAPageGiveTwoViewports()
    {
        GeoReference wgs84 = GeoReference.FromTransform(new GeoTransform(10.7, 59.95, 0.001, -0.001), GeoCrs.FromEpsg(4326));
        Document document = NewDocument();
        Paragraph paragraph = document.Sections[0].Body.AddParagraph();
        paragraph.AddPicture(new ImageData(GeoTiff(200, 100), "image/tiff"), 200, 100);
        paragraph.AddPicture(new ImageData(GeoTiff(50, 50, wgs84), "image/tiff"), 100, 100);
        document.Sections[0].Body.AddParagraph().AddPicture(new ImageData(Png(), "image/png"), 50, 50);

        using PdfDocument pdf = Reopen(document.ToPdf(Isolated));
        Assert.Equal([32633, 4326], pdf.Pages[0].GeoViewports.Select(v => v.Epsg ?? 0));
    }

    [Fact]
    public void AnUnsupportedSystemWarns()
    {
        GeoReference lambert = GeoReference.FromTransform(new GeoTransform(650000, 6860000, 5, -5), GeoCrs.FromEpsg(2154));
        Document document = NewDocument();
        document.Sections[0].Body.AddParagraph().AddPicture(new ImageData(GeoTiff(20, 20, lambert), "image/tiff"), 100, 100);

        using PdfDocument pdf = document.ToPdf(Isolated);
        Assert.Empty(pdf.Pages[0].GeoViewports);
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.GeoReferenceNotKept);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("odt")]
    public void DocxAndOdtKeepTheTiffAsItIs(string format)
    {
        Document document = NewDocument();
        Picture picture = document.Sections[0].Body.AddParagraph().AddPicture(new ImageData(GeoTiff(200, 100), "image/tiff"), 300, 150);
        picture.Crop = (0.1, 0, 0, 0.2);
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "egap-geo-" + Guid.NewGuid().ToString("N") + "." + format);
        try
        {
            if (format == "docx")
            {
                DocxFormat.Save(document, path);
            }
            else
            {
                OdtFormat.Save(document, path);
            }

            Document read = Document.Load(path);
            using PdfDocument pdf = Reopen(read.ToPdf(Isolated));
            PdfGeoViewport viewport = Assert.Single(pdf.Pages[0].GeoViewports);
            AssertMap(pdf.Pages[0], viewport, 200, 100, (20, 0, 200, 80));

            // ODT keeps the crop as lengths, a little rounded: the corners are those of the crop read back.
            (double l, double t, double r, double b) = read.Descendants<Picture>().Single().Crop;
            AssertCorners(viewport, (l * 200, t * 100, (1 - r) * 200, (1 - b) * 100));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(90, false, false)]
    [InlineData(30, false, false)]
    [InlineData(0, true, false)]
    [InlineData(0, false, true)]
    [InlineData(200, true, true)]
    public void ATurnedOrMirroredPictureIsRegisteredWhereItIsDrawn(double degrees, bool flipX, bool flipY)
    {
        Document document = NewDocument();
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 600, 600));
        PdfTargets.Add(page, new PdfTargets.Export(pdf, document, PdfAConformance.None, false, PdfPictureMode.Vector, 150, null), 0);
        EncodedImage image = EncodedImage.Load(GeoTiff(200, 100));
        Matrix3x2 turn = Matrix3x2.CreateTranslation(-200, -150) * Matrix3x2.CreateScale(flipX ? -1 : 1, flipY ? -1 : 1)
            * Matrix3x2.CreateRotation((float)(degrees * Math.PI / 180)) * Matrix3x2.CreateTranslation(300, 300);
        PdfMatrix pageMatrix;
        using (PdfCanvas canvas = new(page))
        {
            // About the picture's centre, as DrawingML turns and mirrors a shape.
            canvas.SetMatrix(turn);
            RectF box = new(100, 100, 200, 100);
            canvas.DrawImage(image, box);
            MapViewports.Add(canvas, image, new RectF(0, 0, 200, 100), box);
            pageMatrix = canvas.PageMatrix;
        }

        using PdfDocument read = Reopen(pdf);
        PdfGeoViewport viewport = Assert.Single(read.Pages[0].GeoViewports);
        PdfMatrix pixelToUser = new PdfMatrix(1, 0, 0, 1, 100, 100) * new PdfMatrix(turn.M11, turn.M12, turn.M21, turn.M22, turn.M31, turn.M32) * pageMatrix;
        foreach ((double px, double py) in new[] { (0.0, 0.0), (200.0, 0.0), (200.0, 100.0), (0.0, 100.0), (100.0, 50.0) })
        {
            PdfPoint user = pixelToUser.Transform(new PdfPoint(px, py));
            GeoLatLong expected = LatLong(px, py);
            GeoLatLong actual = viewport.PageToLatLong(user.X, user.Y)!.Value;
            Assert.Equal(expected.Latitude, actual.Latitude, 1e-9);
            Assert.Equal(expected.Longitude, actual.Longitude, 1e-9);
        }

        AssertMap(read.Pages[0], viewport, 200, 100, (0, 0, 200, 100));
        if (degrees % 90 != 0)
        {
            // A turned picture covers part of its box: the bounds are its corners.
            Assert.NotEqual([0.0, 0, 0, 1, 1, 1, 1, 0], Numbers(viewport.Dictionary.Get<PdfDictionary>("Measure")!.Get<PdfArray>("Bounds")!));
        }
    }

    /// <summary>
    /// Checks a viewport against the map as the page draws it: at the corners and the middle of the image's kept pixels
    /// (<paramref name="kept"/>, left, top, right, bottom), placed by the image's matrix in the content stream, latitude and
    /// longitude within 1e-7 degrees (about a centimetre: the content stream writes the matrix to a few decimals) of Egami's.
    /// </summary>
    private static void AssertMap(PdfPage page, PdfGeoViewport viewport, int width, int height, (double Left, double Top, double Right, double Bottom) kept, double tolerance = 1e-7)
    {
        PdfPlacedImage placed = Assert.Single(page.GetImages());
        foreach ((double px, double py) in new[] { (kept.Left, kept.Top), (kept.Right, kept.Top), (kept.Right, kept.Bottom), (kept.Left, kept.Bottom), ((kept.Left + kept.Right) / 2, (kept.Top + kept.Bottom) / 2) })
        {
            PdfPoint user = placed.Matrix.Transform(new PdfPoint(px / width, 1 - (py / height)));
            GeoLatLong expected = LatLong(px, py);
            GeoLatLong actual = viewport.PageToLatLong(user.X, user.Y)!.Value;
            Assert.Equal(expected.Latitude, actual.Latitude, tolerance);
            Assert.Equal(expected.Longitude, actual.Longitude, tolerance);
        }
    }

    /// <summary>An upright map's viewport corners: latitude and longitude within 1e-9 degrees of the kept pixels' corners.</summary>
    private static void AssertCorners(PdfGeoViewport viewport, (double Left, double Top, double Right, double Bottom) kept)
    {
        PdfRectangle box = viewport.Bounds;
        (double X, double Y, double Px, double Py)[] corners =
        [
            (box.Left, box.Top, kept.Left, kept.Top), (box.Right, box.Top, kept.Right, kept.Top),
            (box.Right, box.Bottom, kept.Right, kept.Bottom), (box.Left, box.Bottom, kept.Left, kept.Bottom),
        ];
        foreach ((double x, double y, double px, double py) in corners)
        {
            GeoLatLong expected = LatLong(px, py);
            GeoLatLong actual = viewport.PageToLatLong(x, y)!.Value;
            Assert.Equal(expected.Latitude, actual.Latitude, 1e-9);
            Assert.Equal(expected.Longitude, actual.Longitude, 1e-9);
        }
    }

    private static Document NewDocument()
    {
        Document document = new();
        _ = new DocumentBuilder(document);
        return document;
    }

    private static GeoLatLong LatLong(double px, double py) => Utm33.ToLatLong(Utm33.PixelToModel(px, py)!.Value)!.Value;

    private static double[] Numbers(PdfArray array) => [.. Enumerable.Range(0, array.Count).Select(i => array.GetNumber(i)!.Value)];

    private static PdfDocument Reopen(PdfDocument pdf)
    {
        using (pdf)
        {
            using MemoryStream stream = new();
            pdf.Save(stream);
            return PdfDocument.Open(stream.ToArray());
        }
    }

    private static byte[] GeoTiff(int width, int height, GeoReference? geo = null)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height, new Rgb8(30, 90, 160));
        raster.Metadata.GeoReference = (geo ?? Utm33).Copy();
        using MemoryStream tiff = new();
        raster.Save(tiff, "tif");
        return tiff.ToArray();
    }

    private static byte[] Png()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 4, new Rgb8(200, 0, 0));
        using MemoryStream png = new();
        raster.Save(png, "png");
        return png.ToArray();
    }
}
