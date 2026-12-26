using System.Numerics;
using System.Text;

using Egami;
using Egami.Colors;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Pdf.Layers;
using Egap.Pdf.Rendering;

namespace Egap.Pdf.Tests.Rendering;

/// <summary>What a render reuses between renders, what it keeps for a recording canvas, and how objects composite.</summary>
public sealed class RenderStateTests
{
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImagesAndShadingsFollowTheOutputIntentSettingOfEachRender(bool shading)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfDictionary resources = new()
        {
            ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(GrayImage(pdf, 128, "DeviceGray")) },
            ["Shading"] = new PdfDictionary { ["Sh"] = FlatShading("DeviceGray", 0.5) },
        };
        PdfPage page = Page(pdf, shading ? "/Sh sh" : "20 0 0 20 0 0 cm /Im Do", resources);
        PdfStream profile = new(new PdfDictionary { ["N"] = new PdfInteger(1) });
        profile.SetDecodedBytes(ColorProfile.CreateGray(TransferFunction.Linear, null, "linear gray").ToIcc());
        pdf.Catalog["OutputIntents"] = new PdfArray
        {
            new PdfDictionary { ["S"] = PdfName.Get("GTS_PDFA1"), ["DestOutputProfile"] = pdf.Objects.Add(profile) },
        };

        using Raster<Rgba8> plain = page.Render(new PdfRenderOptions { UseOutputIntents = false });
        using Raster<Rgba8> managed = page.Render();

        Assert.InRange(plain.GetPixel(10, 10).R, 126, 130);
        Assert.InRange(managed.GetPixel(10, 10).R, 184, 192);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImagesAndShadingsFollowTheDefaultSpacesOfEachPage(bool shading)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream linear = new(new PdfDictionary { ["N"] = new PdfInteger(3) });
        linear.SetDecodedBytes(ColorProfile.Create(ColorPrimaries.Rec709, TransferFunction.Linear, "linear").ToIcc());
        PdfReference image = pdf.Objects.Add(RgbImage(128));
        PdfDictionary flat = FlatShading("DeviceRGB", 0.5);
        PdfReference shared = pdf.Objects.Add(flat);
        PdfDictionary Resources(bool replaced)
        {
            PdfDictionary resources = new()
            {
                ["XObject"] = new PdfDictionary { ["Im"] = image },
                ["Shading"] = new PdfDictionary { ["Sh"] = shared },
            };
            if (replaced)
            {
                resources["ColorSpace"] = new PdfDictionary { ["DefaultRGB"] = new PdfArray { PdfName.Get("ICCBased"), pdf.Objects.Add(linear) } };
            }

            return resources;
        }

        string content = shading ? "/Sh sh" : "20 0 0 20 0 0 cm /Im Do";
        PdfPage first = Page(pdf, content, Resources(false));
        PdfPage second = Page(pdf, content, Resources(true));

        using Raster<Rgba8> plain = first.Render();
        using Raster<Rgba8> replaced = second.Render();

        Assert.InRange(plain.GetPixel(10, 10).R, 126, 130);
        Assert.InRange(replaced.GetPixel(10, 10).R, 184, 192);
    }

    [Fact]
    public void ShadingsWithCoordinatesPastSingleRangeAreLeftOut()
    {
        PdfDictionary shading = FlatShading("DeviceGray", 0);
        shading["Coords"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfReal(1e40), new PdfInteger(0) };
        PdfDictionary resources = new() { ["Shading"] = new PdfDictionary { ["Sh"] = shading } };

        using Raster<Rgba8> raster = RenderCoreTests.Render("/Sh sh", resources: resources);

        Assert.Equal(White, raster.GetPixel(10, 10));
    }

    [Fact]
    public void AnnotationBoxesWithTinyNumbersClipAsNumbers()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = Page(pdf, "", []);
        PdfStream appearance = new(new PdfDictionary
        {
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = new PdfArray { new PdfReal(0.0000076294), new PdfInteger(0), new PdfInteger(20), new PdfInteger(20) },
        });
        appearance.SetDecodedBytes("0 g 0 0 20 20 re f"u8.ToArray(), compress: false);
        page.Dictionary["Annots"] = new PdfArray
        {
            new PdfDictionary
            {
                ["Type"] = PdfName.Get("Annot"),
                ["Subtype"] = PdfName.Get("Square"),
                ["Rect"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(20), new PdfInteger(20) },
                ["AP"] = new PdfDictionary { ["N"] = pdf.Objects.Add(appearance) },
            },
        };

        using Raster<Rgba8> raster = page.Render();

        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.GetPixel(10, 10));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePixelLimitHoldsForTheImageTheDataHolds(bool mask)
    {
        using PdfDocument pdf = PdfDocument.Create();
        using Raster<Rgb8> large = Raster.Create(100, 100, new Rgb8(0, 0, 0));
        using MemoryStream jpeg = new();
        large.Save(jpeg, Egami.Formats.Jpeg.JpegFormat.Info);
        PdfStream data = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(1),
            ["Height"] = new PdfInteger(1),
            ["ColorSpace"] = PdfName.Get("DeviceRGB"),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["Filter"] = PdfName.Get("DCTDecode"),
        });
        data.SetEncodedBytes(jpeg.ToArray());
        PdfStream image = data;
        if (mask)
        {
            data.Dictionary["ColorSpace"] = PdfName.Get("DeviceGray");
            using Raster<Gray8> shape = Raster.Create(100, 100, new Gray8(0));
            using MemoryStream bytes = new();
            shape.Save(bytes, Egami.Formats.Jpeg.JpegFormat.Info);
            data.SetEncodedBytes(bytes.ToArray());
            image = GrayImage(pdf, 0, "DeviceGray");
            image.Dictionary["SMask"] = pdf.Objects.Add(data);
        }

        PdfPage page = Page(pdf, "20 0 0 20 0 0 cm /Im Do", new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) } });
        List<PdfWarning> warnings = [];

        using Raster<Rgba8> limited = page.Render(new PdfRenderOptions { MaxImagePixels = 1000, OnWarning = warnings.Add });

        using Raster<Rgba8> drawn = page.Render();
        using Raster<Rgba8> again = page.Render(new PdfRenderOptions { MaxImagePixels = 1000 });

        // An image with data or a mask past the limit is left out, also once a render without the limit has decoded it.
        Assert.Equal(White, limited.GetPixel(10, 10));
        Assert.NotEmpty(warnings);
        Assert.Equal(mask ? White : new Rgba8(0, 0, 0, 255), drawn.GetPixel(10, 10));
        Assert.Equal(White, again.GetPixel(10, 10));
    }

    [Fact]
    public void ARecordedPageKeepsTheImagesItsTransferFunctionMade()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfDictionary resources = new()
        {
            ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(RgbImage(255)) },
            ["ExtGState"] = new PdfDictionary { ["T"] = new PdfDictionary { ["TR"] = pdf.Objects.Add(Invert()) } },
        };
        PdfPage page = Page(pdf, "/T gs 20 0 0 20 0 0 cm /Im Do", resources);

        Picture picture = page.ToPicture();
        using Raster<Rgba8> raster = picture.ToRaster<Rgba8>(1);

        Assert.InRange(raster.GetPixel(10, 10).R, 0, 1);
    }

    [Fact]
    public void ARecordingCanvasKeepsTheSoftProof()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = Page(pdf, "0 0 0 1 k 0 0 20 20 re f", []);
        PictureRecorder recorder = new(new RectF(0, 0, 20, 20));

        page.RenderTo(recorder, new PdfRenderOptions { SimulateOverprint = true });
        Picture picture = recorder.Finish();
        using Raster<Rgba8> raster = picture.ToRaster<Rgba8>(1);

        Assert.InRange(raster.GetPixel(10, 10).R, 0, 80);
    }

    [Fact]
    public void PatternCellsFollowTheLayersOfEachRender()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfDictionary layer = new() { ["Type"] = PdfName.Get("OCG"), ["Name"] = PdfString.FromText("Cell") };
        PdfReference group = pdf.Objects.Add(layer);
        pdf.Catalog["OCProperties"] = new PdfDictionary { ["OCGs"] = new PdfArray { group }, ["D"] = new PdfDictionary() };
        PdfStream pattern = Pattern("/OC /L BDC 0 g 0 0 10 10 re f EMC", 10);
        pattern.Dictionary["Resources"] = new PdfDictionary { ["Properties"] = new PdfDictionary { ["L"] = group } };
        PdfPage page = Page(pdf, "/Pattern cs /P scn 0 0 20 20 re f", new PdfDictionary { ["Pattern"] = new PdfDictionary { ["P"] = pdf.Objects.Add(pattern) } });
        PdfLayer cell = pdf.Layers.First(l => l.Dictionary == layer);

        using Raster<Rgba8> shown = page.Render();
        using Raster<Rgba8> hidden = page.Render(new PdfRenderOptions { Layers = new Dictionary<PdfLayer, bool> { [cell] = false } });
        using Raster<Rgba8> back = page.Render();

        Assert.Equal(new Rgba8(0, 0, 0, 255), shown.GetPixel(5, 5));
        Assert.Equal(White, hidden.GetPixel(5, 5));
        Assert.Equal(new Rgba8(0, 0, 0, 255), back.GetPixel(5, 5));
    }

    [Fact]
    public void JpegsInPatternCellsKeepTheirDetailWhenTheCellIsDrawnLarge()
    {
        using PdfDocument pdf = PdfDocument.Create();
        using Raster<Rgb8> stripes = Raster.Create(160, 160, new Rgb8(255, 255, 255));
        for (int y = 0; y < 160; y++)
        {
            Span<Rgb8> row = stripes.Row(y);
            for (int x = 0; x < 160; x++)
            {
                row[x] = x / 4 % 2 == 0 ? new Rgb8(0, 0, 0) : new Rgb8(255, 255, 255);
            }
        }

        using MemoryStream bytes = new();
        stripes.Save(bytes, Egami.Formats.Jpeg.JpegFormat.Info);
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(160),
            ["Height"] = new PdfInteger(160),
            ["ColorSpace"] = PdfName.Get("DeviceRGB"),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["Filter"] = PdfName.Get("DCTDecode"),
        });
        image.SetEncodedBytes(bytes.ToArray());
        PdfStream pattern = Pattern("q 20 0 0 20 0 0 cm /Im Do Q", 20);
        pattern.Dictionary["Resources"] = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) } };
        PdfPage page = Page(pdf, "/Pattern cs /P scn 0 0 20 20 re f", new PdfDictionary { ["Pattern"] = new PdfDictionary { ["P"] = pdf.Objects.Add(pattern) } });

        // At 576 dpi the cell is 160 pixels wide: stripes of 4 pixels, which a reduced decode would turn gray.
        using Raster<Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = 576 });

        Assert.InRange(raster.GetPixel(1, 80).R, 0, 60);
        Assert.InRange(raster.GetPixel(5, 80).R, 195, 255);
    }

    [Fact]
    public void AStrokeUnderAlphaHidesTheFillOfTheSamePath()
    {
        PdfDictionary resources = new() { ["ExtGState"] = new PdfDictionary { ["A"] = new PdfDictionary { ["ca"] = new PdfReal(0.5), ["CA"] = new PdfReal(0.5) } } };

        using Raster<Rgba8> raster = RenderCoreTests.Render("/A gs 4 w 1 0 0 RG 0 0 1 rg 5 5 10 10 re B", resources: resources);

        // Inside the stroke's inner half only the stroke shows.
        Assert.Equal(raster.GetPixel(3, 10), raster.GetPixel(6, 10));
        Assert.InRange(raster.GetPixel(6, 10).B, 126, 130);
    }

    [Fact]
    public void AShadingPatternsBackgroundTakesTheAlphaOnceWithItsGradient()
    {
        PdfDictionary shading = FlatShading("DeviceRGB", 1);
        shading["Function"] = new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(2),
            ["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
            ["C0"] = new PdfArray { new PdfInteger(1), new PdfInteger(0), new PdfInteger(0) },
            ["C1"] = new PdfArray { new PdfInteger(1), new PdfInteger(0), new PdfInteger(0) },
            ["N"] = new PdfInteger(1),
        };
        shading["Background"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(1) };
        PdfDictionary resources = new()
        {
            ["Pattern"] = new PdfDictionary { ["P"] = new PdfDictionary { ["PatternType"] = new PdfInteger(2), ["Shading"] = shading } },
            ["ExtGState"] = new PdfDictionary { ["A"] = new PdfDictionary { ["ca"] = new PdfReal(0.5) } },
        };

        using Raster<Rgba8> raster = RenderCoreTests.Render("/A gs /Pattern cs /P scn 0 0 20 20 re f", resources: resources);

        Rgba8 pixel = raster.GetPixel(10, 10);
        Assert.InRange(pixel.G, 126, 130);
        Assert.InRange(pixel.B, 126, 130);
    }

    [Fact]
    public void OverlappingPatchesUnderAlphaShowAsOneObject()
    {
        // Two identical red Coons patches over the page, one on the other.
        List<byte> data = [];
        for (int patch = 0; patch < 2; patch++)
        {
            data.Add(0);
            foreach ((int x, int y) in new[] { (0, 0), (0, 85), (0, 170), (0, 255), (85, 255), (170, 255), (255, 255), (255, 170), (255, 85), (255, 0), (170, 0), (85, 0) })
            {
                data.Add((byte)x);
                data.Add((byte)y);
            }

            for (int corner = 0; corner < 4; corner++)
            {
                data.AddRange([255, 0, 0]);
            }
        }

        PdfStream mesh = new(new PdfDictionary
        {
            ["ShadingType"] = new PdfInteger(6),
            ["ColorSpace"] = PdfName.Get("DeviceRGB"),
            ["BitsPerCoordinate"] = new PdfInteger(8),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["BitsPerFlag"] = new PdfInteger(8),
            ["Decode"] = new PdfArray { new PdfInteger(0), new PdfInteger(20), new PdfInteger(0), new PdfInteger(20), new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1) },
        });
        mesh.SetDecodedBytes([.. data]);
        PdfDictionary resources = new()
        {
            ["Shading"] = new PdfDictionary { ["Sh"] = RenderCoreTests.Add(mesh) },
            ["ExtGState"] = new PdfDictionary { ["A"] = new PdfDictionary { ["ca"] = new PdfReal(0.5) } },
        };

        using Raster<Rgba8> raster = RenderCoreTests.Render("/A gs /Sh sh", resources: resources);

        Assert.InRange(raster.GetPixel(10, 10).G, 126, 130);
    }

    private static PdfPage Page(PdfDocument pdf, string content, PdfDictionary resources)
    {
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 20, 20));
        page.Resources = resources;
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));
        return page;
    }

    private static PdfStream GrayImage(PdfDocument pdf, byte sample, string space)
    {
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(1),
            ["Height"] = new PdfInteger(1),
            ["ColorSpace"] = PdfName.Get(space),
            ["BitsPerComponent"] = new PdfInteger(8),
        });
        image.SetDecodedBytes([sample]);
        return image;
    }

    private static PdfStream RgbImage(byte sample)
    {
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(1),
            ["Height"] = new PdfInteger(1),
            ["ColorSpace"] = PdfName.Get("DeviceRGB"),
            ["BitsPerComponent"] = new PdfInteger(8),
        });
        image.SetDecodedBytes([sample, sample, sample]);
        return image;
    }

    private static PdfDictionary FlatShading(string space, double value)
    {
        int n = space == "DeviceRGB" ? 3 : 1;
        PdfArray Color() => [.. Enumerable.Range(0, n).Select(_ => (PdfObject)new PdfReal(value))];
        return new PdfDictionary
        {
            ["ShadingType"] = new PdfInteger(2),
            ["ColorSpace"] = PdfName.Get(space),
            ["Coords"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(20), new PdfInteger(0) },
            ["Function"] = new PdfDictionary
            {
                ["FunctionType"] = new PdfInteger(2),
                ["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
                ["C0"] = Color(),
                ["C1"] = Color(),
                ["N"] = new PdfInteger(1),
            },
            ["Extend"] = new PdfArray { PdfBoolean.True, PdfBoolean.True },
        };
    }

    private static PdfStream Pattern(string content, int step)
    {
        PdfStream pattern = new(new PdfDictionary
        {
            ["PatternType"] = new PdfInteger(1),
            ["PaintType"] = new PdfInteger(1),
            ["TilingType"] = new PdfInteger(1),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(step), new PdfInteger(step) },
            ["XStep"] = new PdfInteger(step),
            ["YStep"] = new PdfInteger(step),
        });
        pattern.SetDecodedBytes(Encoding.ASCII.GetBytes(content), compress: false);
        return pattern;
    }

    private static PdfStream Invert()
    {
        PdfStream function = new(new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(4),
            ["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
            ["Range"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
        });
        function.SetDecodedBytes("{ 1 exch sub }"u8.ToArray(), compress: false);
        return function;
    }
}
