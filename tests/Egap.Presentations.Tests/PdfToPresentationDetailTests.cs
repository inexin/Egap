using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>
/// What Presentation.FromPdf keeps of shadings and their clips, clipped backgrounds, see-through shapes and text, JPEG
/// images with a Decode array and fonts in several subsets.
/// </summary>
public sealed class PdfToPresentationDetailTests
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;

    private const string Circle = "300 200 m 300 255 255 300 200 300 c 145 300 100 255 100 200 c 100 145 145 100 200 100 c 255 100 300 145 300 200 c h ";

    private static PdfDictionary Shading(int type, PdfArray coords, bool extendStart) => new()
    {
        ["ShadingType"] = new PdfInteger(type),
        ["ColorSpace"] = PdfName.Get("DeviceRGB"),
        ["Coords"] = coords,
        ["Extend"] = new PdfArray { PdfBoolean.Get(extendStart), PdfBoolean.Get(true) },
        ["Function"] = new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(2),
            ["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
            ["N"] = new PdfInteger(1),
            ["C0"] = new PdfArray { new PdfInteger(1), new PdfInteger(0), new PdfInteger(0) },
            ["C1"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(1) },
        },
    };

    private static PdfArray Numbers(params int[] values) => [.. values.Select(v => new PdfInteger(v))];

    /// <summary>A 720 by 540 page: a JPEG (Jpg), a red image (Im), an axial (Sh1) and a ring shading (P1), a see-through state (Faint).</summary>
    private static PdfDocument Page(string content, int[]? decode = null)
    {
        using PdfDocument made = PdfDocument.Create();
        PdfPage page = made.Pages.AddBlank(new PdfRectangle(0, 0, 720, 540));
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(4),
            ["Height"] = new PdfInteger(4),
            ["ColorSpace"] = PdfName.Get("DeviceRGB"),
            ["BitsPerComponent"] = new PdfInteger(8),
        });
        image.SetDecodedBytes([.. Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 200, 0, 0 })]);
        using MemoryStream jpeg = new();
        using (Raster<Gray8> black = Raster.Create(8, 8, new Gray8(0)))
        {
            black.Save(jpeg, JpegFormat.Info);
        }

        PdfStream photo = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(8),
            ["Height"] = new PdfInteger(8),
            ["ColorSpace"] = PdfName.Get("DeviceGray"),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["Filter"] = PdfName.Get("DCTDecode"),
        });
        photo.SetEncodedBytes(jpeg.ToArray());
        if (decode is not null)
        {
            photo.Dictionary["Decode"] = Numbers(decode);
        }

        page.Resources = new PdfDictionary
        {
            ["XObject"] = new PdfDictionary { ["Im"] = made.Objects.Add(image), ["Jpg"] = made.Objects.Add(photo) },
            ["Shading"] = new PdfDictionary { ["Sh1"] = Shading(2, Numbers(100, 100, 300, 100), true) },
            ["Pattern"] = new PdfDictionary
            {
                ["P1"] = new PdfDictionary { ["PatternType"] = new PdfInteger(2), ["Shading"] = Shading(3, Numbers(200, 200, 30, 200, 200, 90), false) },
            },
            ["ExtGState"] = new PdfDictionary { ["Faint"] = new PdfDictionary { ["ca"] = new PdfReal(0.15), ["CA"] = new PdfReal(0.5) } },
            ["Font"] = new PdfDictionary
            {
                ["F"] = new PdfDictionary { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") },
            },
        };
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));
        MemoryStream bytes = new();
        made.Save(bytes);
        bytes.Position = 0;
        return PdfDocument.Open(bytes);
    }

    private static Presentation Convert(string content, int[]? decode = null)
    {
        using PdfDocument pdf = Page(content, decode);
        return Presentation.FromPdf(pdf);
    }

    private static List<XElement> Painted(string content) =>
        [.. Convert(content).Slides[0].ShapeTree.Elements().Where(e => e.Name == P + "sp" || e.Name == P + "pic" || e.Name == P + "grpSp")];

    [Theory]
    [InlineData("100 100 200 200 re W n " + Circle + "W n")]
    [InlineData(Circle + "W n 100 100 200 200 re W n")]
    public void AShadingClippedByAShapeAndARectangleRoundItTakesTheShape(string clips)
    {
        XElement shape = Assert.Single(Painted("q " + clips + " /Sh1 sh Q"));

        Assert.NotEmpty(shape.Descendants(A + "cubicBezTo"));
        Assert.NotEmpty(shape.Descendants(A + "gradFill"));
    }

    [Fact]
    public void AShadingClippedByAShapeAndASmallerRectangleThatCutsItIsAPicture()
    {
        XElement shape = Assert.Single(Painted("q 100 100 m 300 100 l 200 300 l h W n 150 120 100 100 re W n /Sh1 sh Q"));

        Assert.Equal(P + "pic", shape.Name);
    }

    [Fact]
    public void ARingShadingLeavesItsHoleUnpainted()
    {
        List<XElement> shapes = Painted("/Pattern cs /P1 scn 150 150 100 100 re f");

        Assert.DoesNotContain(shapes, s => s.Descendants(A + "gradFill").Any());
    }

    [Fact]
    public void AnImageClippedToABandIsNotTheSlideBackground()
    {
        Slide slide = Convert("q 0 450 720 90 re W n 800 0 0 800 -40 -50 cm /Im Do Q BT /F 20 Tf 100 100 Td (Text) Tj ET").Slides[0];

        Assert.Empty(slide.ShapeTree.Parent!.Elements(P + "bg"));
        Assert.Single(slide.ShapeTree.Elements(P + "pic"));
    }

    [Fact]
    public void ASeeThroughRoundedRectangleKeepsItsAlphaAndDashes()
    {
        const string Rounded = "120 100 m 380 100 l 391 100 400 109 400 120 c 400 180 l 400 191 391 200 380 200 c 120 200 l "
            + "109 200 100 191 100 180 c 100 120 l 100 109 109 100 120 100 c h ";
        XElement shape = Assert.Single(Painted("q /Faint gs [6 3] 0 d 0 0 1 rg " + Rounded + "B Q "
            + "BT /F 14 Tf 115 170 Td (A callout with a long first line of text) Tj 0 -20 Td (and a second line of about that width) Tj 0 -20 Td (then a third line that is as wide) Tj ET"),
            s => s.Descendants(A + "prstGeom").Any(g => (string?)g.Attribute("prst") != "rect"));

        Assert.Equal("roundRect", (string?)shape.Descendants(A + "prstGeom").Single().Attribute("prst"));
        Assert.Equal(["15000", "50000"], shape.Descendants(A + "alpha").Select(a => (string?)a.Attribute("val")));
        Assert.NotEmpty(shape.Descendants(A + "custDash"));
    }

    [Theory]
    [InlineData("/Faint gs", "15000")]
    [InlineData("/Faint gs 1 Tr", "50000")]
    public void SeeThroughTextKeepsItsAlpha(string state, string alpha)
    {
        Slide slide = Convert("q " + state + " BT /F 60 Tf 100 300 Td (DRAFT) Tj ET Q BT /F 20 Tf 100 100 Td (Solid) Tj ET").Slides[0];

        XElement[] runs = [.. slide.ShapeTree.Descendants(A + "r")];
        XElement faint = runs.Single(r => r.Element(A + "t")!.Value == "DRAFT");
        XElement solid = runs.Single(r => r.Element(A + "t")!.Value == "Solid");
        Assert.Equal(alpha, (string?)faint.Descendants(A + "alpha").Single().Attribute("val"));
        Assert.Empty(solid.Descendants(A + "alpha"));
    }

    [Theory]
    [InlineData(null, "image/jpeg")]
    [InlineData(new[] { 0, 1 }, "image/jpeg")]
    [InlineData(new[] { 1, 0 }, "image/png")]
    public void AJpegWhoseDecodeArrayChangesItsSamplesIsDecoded(int[]? decode, string type)
    {
        Presentation deck = Convert("q 100 0 0 100 100 100 cm /Jpg Do Q", decode);

        PictureShape picture = Assert.Single(deck.Slides[0].Shapes.OfType<PictureShape>());
        Assert.Equal(type, picture.ImagePart!.ContentType);
    }

    /// <summary>A page for each text, each with its own subset of Carlito under the same name.</summary>
    private static PdfDocument Subsets(params string[] texts)
    {
        PdfDocument merged = PdfDocument.Create();
        foreach (string text in texts)
        {
            Document document = new();
            document.AddSection().Body.AddParagraph(text);
            using PdfDocument made = document.ToPdf(new PdfExportOptions { Layout = new LayoutOptions { Fonts = FontSettings.Portable } });
            MemoryStream bytes = new();
            made.Save(bytes);
            bytes.Position = 0;
            using PdfDocument read = PdfDocument.Open(bytes);
            merged.Pages.Import(read);
        }

        MemoryStream all = new();
        merged.Save(all);
        merged.Dispose();
        all.Position = 0;
        return PdfDocument.Open(all);
    }

    private static (byte[] Font, List<ConversionWarning> Warnings) Embedded(params string[] texts)
    {
        List<ConversionWarning> warnings = [];
        using PdfDocument pdf = Subsets(texts);
        Presentation deck = Presentation.FromPdf(pdf, new PdfToPresentationOptions { EmbedFonts = true, OnWarning = warnings.Add });
        XElement regular = deck.Main.Root.Element(P + "embeddedFontLst")!.Element(P + "embeddedFont")!.Element(P + "regular")!;
        return (deck.Package.Target(deck.Main.Part.Name, (string)regular.Attribute(PptxNames.R + "id")!)!.Data, warnings);
    }

    [Fact]
    public void OfSeveralSubsetsTheOneWithAllTheCharactersIsEmbedded()
    {
        (byte[] alone, _) = Embedded("abcdefg hijk");
        (byte[] font, List<ConversionWarning> warnings) = Embedded("abc", "abcdefg hijk");

        Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(alone), BinaryPrimitives.ReadUInt32LittleEndian(font));
        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Fact]
    public void SubsetsNoneOfWhichHasAllTheCharactersAreWarnedOf()
    {
        (_, List<ConversionWarning> warnings) = Embedded("abc", "xyz");

        Assert.Single(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }
}
