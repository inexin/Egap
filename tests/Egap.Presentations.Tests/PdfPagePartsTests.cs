using System.Text;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents;
using Egap.Pdf;
using Egap.Pdf.Content;
using Egap.Presentations.Pptx;

using Path = System.IO.Path;

namespace Egap.Presentations.Tests;

/// <summary>Presentation.FromPdf's pages of many parts, its page fills and the images it stores.</summary>
public sealed class PdfPagePartsTests
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace R = PptxNames.R;

    private static PdfDocument Page(string content, Action<PdfDocument, PdfDictionary>? resources = null)
    {
        using PdfDocument made = PdfDocument.Create();
        PdfPage page = made.Pages.AddBlank();
        PdfDictionary dictionary = [];
        resources?.Invoke(made, dictionary);
        page.Resources = dictionary;
        page.SetContent(PdfContent.Parse(Encoding.Latin1.GetBytes(content)));
        MemoryStream bytes = new();
        made.Save(bytes);
        bytes.Position = 0;
        return PdfDocument.Open(bytes);
    }

    /// <summary>An image XObject of <paramref name="data"/>, with the further entries given.</summary>
    private static void Image(PdfDocument made, PdfDictionary resources, string name, byte[] data, int width, int height, Action<PdfDictionary> entries)
    {
        PdfStream stream = new();
        stream.SetDecodedBytes(data, compress: false);
        stream.Dictionary["Type"] = PdfName.Get("XObject");
        stream.Dictionary["Subtype"] = PdfName.Get("Image");
        stream.Dictionary["Width"] = new PdfInteger(width);
        stream.Dictionary["Height"] = new PdfInteger(height);
        entries(stream.Dictionary);
        if (resources.Get<PdfDictionary>("XObject") is not { } objects)
        {
            resources["XObject"] = objects = [];
        }

        objects[name] = made.Objects.Add(stream);
    }

    private static void Gray(PdfDocument made, PdfDictionary resources) =>
        Image(made, resources, "Im", [0, 85, 170, 255], 2, 2, d =>
        {
            d["ColorSpace"] = PdfName.Get("DeviceGray");
            d["BitsPerComponent"] = new PdfInteger(8);
        });

    private static List<XElement> Pictures(Slide slide) => [.. slide.ShapeTree.Descendants(P + "pic")];

    private static int Media(Presentation deck) => deck.Package.Parts.Count(p => p.Name.StartsWith("/ppt/media/", StringComparison.Ordinal));

    [Theory]
    [InlineData(60, 60)]
    [InlineData(70, 1)]
    public void APageOfManyStencilMasksIsDrawnAsOnePicture(int count, int pictures)
    {
        StringBuilder content = new("0 g\n");
        for (int i = 0; i < count; i++)
        {
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"q 5 0 0 5 {20 + (i % 9 * 65)} {700 - (i / 9 * 80)} cm /Im Do Q\n");
        }

        using PdfDocument pdf = Page(content.ToString(), (made, resources) => Image(made, resources, "Im", [0x55], 2, 2, d =>
        {
            d["ImageMask"] = PdfBoolean.True;
            d["BitsPerComponent"] = new PdfInteger(1);
        }));

        Presentation deck = Presentation.FromPdf(pdf);

        Assert.Equal(pictures, Pictures(deck.Slides[0]).Count);

        // Nothing is left of the pictures drawn before the page was taken as one.
        Assert.True(Media(deck) <= pictures);
        Assert.Equal(pictures, deck.Package.Relationships(deck.Slides[0].PartName).Count(r => r.Type == PptxNames.ImageRelationship));
    }

    [Fact]
    public void OnADrawingKeptAsOnePictureASeeThroughImageIsNotPlacedAgain()
    {
        // Two images clear of 100 triangle-clipped squares, one of them half see-through.
        StringBuilder content = new("q /Half gs 100 0 0 100 100 100 cm /Im Do Q\nq 100 0 0 100 400 100 cm /Im Do Q\n");
        for (int i = 0; i < 100; i++)
        {
            int x = 40 + (i % 10 * 55), y = 310 + (i / 10 * 45);
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"q {x} {y} m {x + 10} {y} l {x} {y + 10} l h W n 1 0 0 rg {x} {y} 10 10 re f Q\n");
        }

        using PdfDocument pdf = Page(content.ToString(), (made, resources) =>
        {
            Gray(made, resources);
            resources["ExtGState"] = new PdfDictionary { ["Half"] = new PdfDictionary { ["ca"] = new PdfReal(0.5) } };
        });

        Presentation deck = Presentation.FromPdf(pdf);

        List<XElement> pictures = Pictures(deck.Slides[0]);
        Assert.StartsWith("Drawing", Name(pictures[0]), StringComparison.Ordinal);
        XElement placed = Assert.Single(pictures, p => Name(p).StartsWith("Picture", StringComparison.Ordinal));
        Assert.True((long)placed.Descendants(A + "off").Single().Attribute("x")! > deck.SlideSize.Width / 2);

        static string Name(XElement picture) => (string)picture.Descendants(P + "cNvPr").Single().Attribute("name")!;
    }

    [Theory]
    [InlineData("/Pattern cs /P1 scn 0 0 612 792 re f")]
    [InlineData("0 0 1 rg 1 0 0 RG 0 0 612 792 re B")]
    public void APageFillUnderAnImageOfPartOfThePageStays(string fill)
    {
        using PdfDocument pdf = Page(fill + " q 500 0 0 700 50 50 cm /Im Do Q", (made, resources) =>
        {
            Gray(made, resources);
            PdfDictionary shading = new()
            {
                ["ShadingType"] = new PdfInteger(2),
                ["ColorSpace"] = PdfName.Get("DeviceRGB"),
                ["Coords"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(612), new PdfInteger(0) },
                ["Function"] = new PdfDictionary
                {
                    ["FunctionType"] = new PdfInteger(2),
                    ["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
                    ["C0"] = new PdfArray { new PdfInteger(1), new PdfInteger(0), new PdfInteger(0) },
                    ["C1"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(1) },
                    ["N"] = new PdfInteger(1),
                },
            };
            resources["Pattern"] = new PdfDictionary { ["P1"] = new PdfDictionary { ["Type"] = PdfName.Get("Pattern"), ["PatternType"] = new PdfInteger(2), ["Shading"] = shading } };
        });

        Slide slide = Presentation.FromPdf(pdf).Slides[0];

        Assert.Empty(slide.Xml.Root!.Descendants(P + "bg").Descendants(A + "blip"));
        Assert.True(slide.ShapeTree.Elements(P + "sp").Any() || Pictures(slide).Count > 1);
    }

    [Fact]
    public void AJpegWhoseColorTransformIsOffIsDecoded()
    {
        byte[] jpeg;
        using (Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8, new Rgb8(200, 40, 40)))
        {
            using MemoryStream stream = new();
            raster.Save(stream, JpegFormat.Info);
            jpeg = stream.ToArray();
        }

        foreach ((int? transform, string extension) in new (int?, string)[] { (null, ".jpeg"), (1, ".jpeg"), (0, ".png") })
        {
            using PdfDocument pdf = Page("q 100 0 0 100 100 100 cm /Im Do Q", (made, resources) => Image(made, resources, "Im", jpeg, 8, 8, d =>
            {
                d["ColorSpace"] = PdfName.Get("DeviceRGB");
                d["BitsPerComponent"] = new PdfInteger(8);
                d["Filter"] = PdfName.Get("DCTDecode");
                if (transform is int value)
                {
                    d["DecodeParms"] = new PdfDictionary { ["ColorTransform"] = new PdfInteger(value) };
                }
            }));

            Presentation deck = Presentation.FromPdf(pdf);

            Assert.EndsWith(extension, deck.Package.Parts.Single(p => p.Name.StartsWith("/ppt/media/", StringComparison.Ordinal)).Name, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InlineImagesOfOneSizeAreToldApartByWhatTheyHold()
    {
        PdfContent content = PdfContent.Parse(Encoding.ASCII.GetBytes("BI /W 4 /H 1 /CS /G /BPC 8 ID abcd EI BI /W 4 /H 1 /CS /G /BPC 8 ID abce EI"));
        List<PdfInlineImage> images = [.. content.OfType<PdfInlineImage>()];
        PdfToPresentation.SameImage same = new();

        Assert.Equal(2, images.Count);
        Assert.NotEqual(same.GetHashCode((images[0], null)), same.GetHashCode((images[1], null)));
    }

    [Fact]
    public void AFontProgramThatCannotBeReadCountsAsNotLoaded()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"));
        byte[] half = font[..200];

        Assert.Null(PdfToPresentation.Covered(half, ['a']));
        Assert.Null(PdfToPresentation.Eot(half));
        Assert.Equal(1, PdfToPresentation.Covered(font, ['a']));
    }
}
