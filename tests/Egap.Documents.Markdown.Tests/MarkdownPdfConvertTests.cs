using Egami;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Markdown.Tests;

/// <summary>Markdown to PDF through PdfConvert, once the add-on is registered.</summary>
public sealed class MarkdownPdfConvertTests : IDisposable
{
    private static readonly PdfConvertOptions Isolated = new()
    {
        Export = new PdfExportOptions { Layout = new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } } },
    };

    private static readonly PdfConvertOptions Portable = new()
    {
        Export = new PdfExportOptions { Layout = new LayoutOptions { Fonts = FontSettings.Portable } },
    };

    private readonly string folder = Directory.CreateTempSubdirectory("egap-markdown-convert-").FullName;

    public MarkdownPdfConvertTests()
    {
        MarkdownFormat.Register();
    }

    public void Dispose()
    {
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void AGeoTiffImageKeepsItsCoordinates()
    {
        File.WriteAllBytes(Path.Combine(folder, "map.tif"), GeoTiff(200, 100));
        File.WriteAllBytes(Path.Combine(folder, "other.tif"), GeoTiff(60, 60));
        string md = Path.Combine(folder, "report.md");
        File.WriteAllText(md, "# Survey\n\n![Site](map.tif)\n\n![Detail](other.tif)\n");

        using PdfDocument pdf = Reopen(PdfConvert.FromFile(md, Isolated));
        PdfGeoViewportCollection maps = pdf.Pages[0].GeoViewports;
        Assert.Equal(2, maps.Count);
        Assert.All(maps, m => Assert.Equal(32633, m.Epsg));
        AssertMapCorners(maps[0], 200, 100);
        AssertMapCorners(maps[1], 60, 60);

        using PdfDocument plain = PdfConvert.FromFile(md, Isolated with { KeepGeoReference = false });
        Assert.Empty(plain.Pages[0].GeoViewports);
    }

    [Fact]
    public void MarkdownAndFilesConvertToPdfFiles()
    {
        string md = Path.Combine(folder, "notes.md");
        File.WriteAllText(md, "# Notes\n\n| A | B |\n| - | - |\n| 1 | 2 |\n\n![logo](logo.png)\n");
        File.WriteAllBytes(Path.Combine(folder, "logo.png"), Png());
        string output = Path.Combine(folder, "notes.pdf");

        PdfConvert.FromFile(md, output, Isolated);

        using PdfDocument pdf = PdfDocument.Open(output);
        Assert.Contains("Notes", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Single(pdf.Pages[0].GetImages());

        using PdfDocument fromText = Reopen(PdfConvert.FromMarkdown("*Hello*", Isolated));
        Assert.Contains("Hello", fromText.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownTocMarkerOrTheStartTakesTheTable()
    {
        using PdfDocument marked = Reopen(PdfConvert.FromMarkdown("Intro text\n\n[TOC]\n\n# Alpha\n\nA\n\n# Beta\n\nB\n", Portable with { TableOfContents = TableOfContentsMode.WithoutPageNumbers }));
        string[] lines = [.. marked.Pages[0].GetText().Lines.Select(l => l.Text.Trim())];
        Assert.Equal("Intro text", lines[0]);
        Assert.Equal("Alpha", lines[1]);
        Assert.Equal("Beta", lines[2]);
        Assert.DoesNotContain("[TOC]", marked.Pages[0].ExtractText(), StringComparison.Ordinal);

        using PdfDocument start = Reopen(PdfConvert.FromMarkdown("Intro text\n\n# Alpha\n\nA\n", Portable with { TableOfContents = TableOfContentsMode.WithPageNumbers }));
        string[] first = [.. start.Pages[0].GetText().Lines.Select(l => l.Text.Trim())];
        Assert.StartsWith("Alpha", first[0], StringComparison.Ordinal);
        Assert.EndsWith("1", first[0], StringComparison.Ordinal);
        Assert.Equal("Intro text", first[1]);
    }

    private static PdfDocument Reopen(PdfDocument pdf)
    {
        using (pdf)
        {
            using MemoryStream saved = new();
            pdf.Save(saved);
            return PdfDocument.Open(saved.ToArray());
        }
    }

    private static byte[] Png()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8, new Rgb8(0, 128, 0));
        using MemoryStream png = new();
        raster.Save(png, "png");
        return png.ToArray();
    }

    /// <summary>A GeoTIFF of a 10 m UTM 33N grid; Egap's PDF of a document showing it must register its corners.</summary>
    private static readonly Egami.Metadata.GeoReference Utm33 = Egami.Metadata.GeoReference.FromTransform(new Egami.Metadata.GeoTransform(500000, 6650000, 10, -10), Egami.Metadata.GeoCrs.FromEpsg(32633));

    private static byte[] GeoTiff(int width, int height)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height, new Rgb8(30, 90, 160));
        raster.Metadata.GeoReference = Utm33.Copy();
        using MemoryStream tiff = new();
        raster.Save(tiff, "tif");
        return tiff.ToArray();
    }

    /// <summary>An upright map's viewport: its corners' latitude and longitude within 1e-9 degrees of the GeoTIFF's corners.</summary>
    private static void AssertMapCorners(PdfGeoViewport viewport, int width, int height)
    {
        PdfRectangle box = viewport.Bounds;
        foreach ((double x, double y, double px, double py) in new[] { (box.Left, box.Top, 0.0, 0.0), (box.Right, box.Top, width, 0.0), (box.Right, box.Bottom, width, height), (box.Left, box.Bottom, 0.0, height) })
        {
            Egami.Metadata.GeoLatLong expected = Utm33.ToLatLong(Utm33.PixelToModel(px, py)!.Value)!.Value;
            Egami.Metadata.GeoLatLong actual = viewport.PageToLatLong(x, y)!.Value;
            Assert.Equal(expected.Latitude, actual.Latitude, 1e-9);
            Assert.Equal(expected.Longitude, actual.Longitude, 1e-9);
        }
    }

    [Fact]
    public void AnImageLinkThatNamesNoFileLeavesThePictureOut()
    {
        string md = Path.Combine(folder, "report.md");
        File.WriteAllText(md, "Before\n\n![x](a%00.png)\n\nAfter\n");

        using PdfDocument pdf = Reopen(PdfConvert.FromFile(md, Isolated));

        Assert.Contains("After", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }
}
