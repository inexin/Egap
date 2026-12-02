using System.Xml.Linq;

using Egami;
using Egami.Pixels;

using Egap.Documents;
using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>
/// Presentation.FromPdf's drawings: figures as grouped shapes with their outlines' dashes, caps and joins, alpha, axial and
/// radial shadings as gradients, PowerPoint's preset patterns, clips, and pictures (SVG with a PNG) above the shape limit.
/// </summary>
public sealed class PdfDrawingsToPresentationTests
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace R = PptxNames.R;

    /// <summary>A chart of bars on two axes with a dashed line over them: the drawing the layout analysis takes as a figure.</summary>
    private const string Chart = "0 g 1 w 100 400 m 100 650 l 450 650 l S "
        + "0.2 0.4 0.8 rg 120 650 40 -80 re f 180 650 40 -150 re f 240 650 40 -120 re f 300 650 40 -200 re f 360 650 40 -60 re f "
        + "0.8 0 0 RG 3 w 1 J 1 j [6 4] 0 d 140 560 m 200 480 l 260 520 l 320 440 l 380 580 l S";

    /// <summary>A one-page PDF of the content stream, read back from its bytes, with shadings, patterns and states in its resources.</summary>
    private static PdfDocument Page(string content, Action<PdfDocument, PdfDictionary>? resources = null)
    {
        using PdfDocument made = PdfDocument.Create();
        PdfPage page = made.Pages.AddBlank();
        PdfDictionary dictionary = [];
        resources?.Invoke(made, dictionary);
        page.Resources = dictionary;
        page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes(content)));
        MemoryStream bytes = new();
        made.Save(bytes);
        bytes.Position = 0;
        return PdfDocument.Open(bytes);
    }

    private static PdfDictionary Function(double[] c0, double[] c1) => new()
    {
        ["FunctionType"] = new PdfInteger(2),
        ["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
        ["C0"] = Numbers(c0),
        ["C1"] = Numbers(c1),
        ["N"] = new PdfInteger(1),
    };

    private static PdfArray Numbers(params double[] values)
    {
        PdfArray array = [];
        foreach (double value in values)
        {
            array.Add(new PdfReal(value));
        }

        return array;
    }

    private static PdfDictionary Shading(int type, double[] coords) => new()
    {
        ["ShadingType"] = new PdfInteger(type),
        ["ColorSpace"] = PdfName.Get("DeviceRGB"),
        ["Coords"] = Numbers(coords),
        ["Function"] = Function([1, 0, 0], [0, 0, 1]),
        ["Extend"] = new PdfArray { PdfBoolean.True, PdfBoolean.True },
    };

    private static IEnumerable<XElement> Shapes(Slide slide) => slide.ShapeTree.Descendants(P + "sp").Where(s => s.Element(P + "txBody") is null);

    [Fact]
    public void AFigureBecomesGroupedShapesWithItsOutlines()
    {
        using PdfDocument pdf = Page(Chart);

        Slide slide = Presentation.FromPdf(pdf).Slides[0];

        XElement group = Assert.Single(slide.ShapeTree.Elements(P + "grpSp"));
        Assert.Equal(7, group.Elements(P + "sp").Count());
        Assert.Empty(slide.ShapeTree.Descendants(P + "pic"));
        XElement dashed = group.Descendants(A + "ln").Single(l => l.Element(A + "custDash") is not null);
        Assert.Equal("rnd", (string?)dashed.Attribute("cap"));
        Assert.NotNull(dashed.Element(A + "round"));
        Assert.Equal(Length(3), (long)dashed.Attribute("w")!);

        // PowerPoint draws a round cap inside the dash: the dash is a width longer, the gap a width shorter.
        XElement ds = dashed.Element(A + "custDash")!.Element(A + "ds")!;
        Assert.Equal(300000, (long)ds.Attribute("d")!);
        Assert.Equal(33333, (long)ds.Attribute("sp")!);
        Assert.Equal(5, group.Descendants(A + "prstGeom").Count(g => (string?)g.Attribute("prst") == "rect"));

        static long Length(double points) => (long)Math.Round(points * 12700);
    }

    [Fact]
    public void AboveTheLimitAFigureIsOnePictureInSvgWithAPng()
    {
        using PdfDocument pdf = Page(Chart);
        List<ConversionWarning> warnings = [];

        Presentation deck = Presentation.FromPdf(pdf, new PdfToPresentationOptions { MaxFigureShapes = 6, OnWarning = warnings.Add });

        Slide slide = deck.Slides[0];
        Assert.Empty(slide.ShapeTree.Elements(P + "grpSp"));
        XElement blip = Assert.Single(slide.ShapeTree.Descendants(A + "blip"));
        XElement svg = blip.Descendants(XName.Get("svgBlip", "http://schemas.microsoft.com/office/drawing/2016/SVG/main")).Single();
        string target = deck.Package.Relationships(slide.PartName).Single(r => r.Id == (string?)svg.Attribute(R + "embed")).Target;
        Assert.EndsWith(".svg", target, StringComparison.Ordinal);
        Assert.Contains("<svg", System.Text.Encoding.UTF8.GetString(deck.Package.Parts.Single(p => p.Name.EndsWith(target[target.LastIndexOf('/')..], StringComparison.Ordinal)).Data),
            StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Message.Contains("limit", StringComparison.Ordinal));

        MemoryStream saved = new();
        deck.Save(saved);
        saved.Position = 0;
        using Raster<Rgba8> drawn = Presentation.Load(saved).Slides[0].Render(new SlideRenderOptions { Width = 153 });
        Assert.Equal(153, drawn.Width);
    }

    [Fact]
    public void ZeroKeepsEveryDrawingAPictureAndNegativeIsRefused()
    {
        using PdfDocument pdf = Page(Chart);

        Slide slide = Presentation.FromPdf(pdf, new PdfToPresentationOptions { MaxFigureShapes = 0 }).Slides[0];

        Assert.Single(slide.ShapeTree.Elements(P + "pic"));
        Assert.Empty(slide.ShapeTree.Elements(P + "grpSp"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfToPresentationOptions { MaxFigureShapes = -1 });
    }

    [Fact]
    public void AxialAndCentredRadialShadingsAreGradientsAndOthersPictures()
    {
        using PdfDocument pdf = Page("q 50 600 200 100 re W n /S1 sh Q q 300 600 100 100 re W n /S2 sh Q q 50 300 300 150 re W n /S3 sh Q", (_, r) =>
            r["Shading"] = new PdfDictionary
            {
                ["S1"] = Shading(2, [50, 0, 250, 0]),
                ["S2"] = Shading(3, [350, 650, 0, 350, 650, 50]),
                ["S3"] = Shading(3, [80, 350, 0, 80, 350, 100]),
            });

        Slide slide = Presentation.FromPdf(pdf).Slides[0];

        List<XElement> fills = [.. slide.ShapeTree.Descendants(A + "gradFill")];
        Assert.Equal(2, fills.Count);
        XElement linear = fills.Single(f => f.Element(A + "lin") is not null);
        Assert.Equal("0", (string?)linear.Element(A + "lin")!.Attribute("ang"));
        List<XElement> stops = [.. linear.Element(A + "gsLst")!.Elements(A + "gs")];
        Assert.Equal("FF0000", (string?)stops[0].Element(A + "srgbClr")!.Attribute("val"));
        Assert.Equal("0000FF", (string?)stops[^1].Element(A + "srgbClr")!.Attribute("val"));
        Assert.Equal("100000", (string?)stops[^1].Attribute("pos"));

        XElement radial = fills.Single(f => f.Element(A + "path") is not null);
        Assert.Equal("circle", (string?)radial.Element(A + "path")!.Attribute("path"));
        Assert.Equal("50000", (string?)radial.Element(A + "path")!.Element(A + "fillToRect")!.Attribute("l"));

        // The off-centre radial shading is a picture of its region.
        Assert.Single(slide.ShapeTree.Elements(P + "pic"));
    }

    [Fact]
    public void ATileOfAPresetIsThatPresetInItsColours()
    {
        using PdfDocument pdf = Page("/Pattern cs /T1 scn 50 500 200 200 re f", (made, r) =>
        {
            // pct50, doubled to 16 by 16 as PowerPoint writes it: red on white.
            byte[] pixels = new byte[16 * 16 * 3];
            for (int y = 0; y < 16; y++)
            {
                for (int x = 0; x < 16; x++)
                {
                    bool set = (((x / 2) + (y / 2)) % 2) == 0;
                    pixels[((y * 16) + x) * 3] = 255;
                    pixels[(((y * 16) + x) * 3) + 1] = set ? (byte)0 : (byte)255;
                    pixels[(((y * 16) + x) * 3) + 2] = set ? (byte)0 : (byte)255;
                }
            }

            PdfStream image = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Image"),
                ["Width"] = new PdfInteger(16),
                ["Height"] = new PdfInteger(16),
                ["BitsPerComponent"] = new PdfInteger(8),
                ["ColorSpace"] = PdfName.Get("DeviceRGB"),
            });
            image.SetDecodedBytes(pixels);
            PdfStream tile = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("Pattern"),
                ["PatternType"] = new PdfInteger(1),
                ["PaintType"] = new PdfInteger(1),
                ["TilingType"] = new PdfInteger(2),
                ["BBox"] = Numbers(0, 0, 16, 16),
                ["XStep"] = new PdfInteger(16),
                ["YStep"] = new PdfInteger(16),
                ["Matrix"] = Numbers(0.375, 0, 0, 0.375, 50, 500),
                ["Resources"] = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = made.Objects.Add(image) } },
            });
            tile.SetDecodedBytes("q 16 0 0 16 0 0 cm /Im Do Q"u8.ToArray());
            r["Pattern"] = new PdfDictionary { ["T1"] = made.Objects.Add(tile) };
        });

        Slide slide = Presentation.FromPdf(pdf).Slides[0];

        XElement pattern = Assert.Single(slide.ShapeTree.Descendants(A + "pattFill"));
        Assert.Equal("pct50", (string?)pattern.Attribute("prst"));
        string?[] colours = [(string?)pattern.Element(A + "fgClr")!.Element(A + "srgbClr")!.Attribute("val"), (string?)pattern.Element(A + "bgClr")!.Element(A + "srgbClr")!.Attribute("val")];
        Assert.Contains("FF0000", colours);
        Assert.Contains("FFFFFF", colours);
        Assert.Empty(slide.ShapeTree.Descendants(P + "pic"));
    }

    [Fact]
    public void PresetsAreDistinctAndMatchEitherWayRound()
    {
        Assert.Equal(("pct50", false), PdfToPresentation.PresetOf(0xAA55AA55AA55AA55));
        Assert.Equal(("pct50", true), PdfToPresentation.PresetOf(0x55AA55AA55AA55AA));
        Assert.Equal(("horz", true), PdfToPresentation.PresetOf(~0xFF00000000000000UL));
        Assert.Null(PdfToPresentation.PresetOf(0x0123456789ABCDEF));
    }

    [Fact]
    public void AlphaCarriesOverAndTheNonzeroRuleOverAHoleIsAPicture()
    {
        using PdfDocument pdf = Page("/G gs 1 0 0 rg 50 600 100 100 re f "
            + "0 0 1 rg 300 600 m 450 600 l 450 750 l 300 750 l h 330 630 m 420 630 l 420 720 l 330 720 l h f", (_, r) =>
            r["ExtGState"] = new PdfDictionary { ["G"] = new PdfDictionary { ["ca"] = new PdfReal(0.5) } });

        Slide slide = Presentation.FromPdf(pdf).Slides[0];

        XElement alpha = Assert.Single(slide.ShapeTree.Descendants(A + "alpha"));
        Assert.Equal("50000", (string?)alpha.Attribute("val"));

        // Both squares turn the same way: nonzero fills the inner one, which PowerPoint would leave as a hole.
        Assert.Single(slide.ShapeTree.Elements(P + "pic"));
    }

    [Fact]
    public void ARectangleCutByAClipIsTheCutRectangle()
    {
        using PdfDocument pdf = Page("q 100 600 50 50 re W n 0 0.5 0 rg 50 550 200 200 re f Q");

        Slide slide = Presentation.FromPdf(pdf).Slides[0];

        XElement shape = Assert.Single(Shapes(slide));
        XElement ext = shape.Descendants(A + "ext").First();
        Assert.Equal(50 * 12700, (long)ext.Attribute("cx")!);
        Assert.Equal(50 * 12700, (long)ext.Attribute("cy")!);
    }

    [Fact]
    public void ASlideHoldsNoMoreThanTwoThousandShapes()
    {
        System.Text.StringBuilder content = new("0 0 1 rg ");
        for (int row = 0; row < 42; row++)
        {
            for (int column = 0; column < 55; column++)
            {
                content.Append(System.Globalization.CultureInfo.InvariantCulture, $"{20 + (column * 10)} {300 + (row * 10)} 6 6 re f ");
            }
        }

        using PdfDocument pdf = Page(content.ToString());
        List<ConversionWarning> warnings = [];

        Slide slide = Presentation.FromPdf(pdf, new PdfToPresentationOptions { OnWarning = warnings.Add }).Slides[0];

        int shapes = slide.ShapeTree.Descendants().Count(e => e.Name == P + "sp" || e.Name == P + "pic");
        Assert.InRange(shapes, 1, 2000);
        Assert.NotEmpty(slide.ShapeTree.Descendants(P + "pic"));
        Assert.Contains(warnings, w => w.Message.Contains("shapes", StringComparison.Ordinal));
    }

    [Fact]
    public void HairlinesInTheSvgAreStrokesOfTheirOwnUnits()
    {
        byte[] svg = System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M0 0 L9 9\" transform=\"matrix(4 0 0 -4 0 100)\" "
            + "stroke=\"#000000\" stroke-width=\"1\" vector-effect=\"non-scaling-stroke\"/><path d=\"M0 0 L9 9\" stroke-width=\"2\"/></svg>");

        XDocument fixedSvg = XDocument.Parse(System.Text.Encoding.UTF8.GetString(PdfToPresentation.FixedStrokes(svg)));

        XElement[] paths = [.. fixedSvg.Descendants().Where(e => e.Name.LocalName == "path")];
        Assert.Equal("0.25", (string?)paths[0].Attribute("stroke-width"));
        Assert.Null(paths[0].Attribute("vector-effect"));
        Assert.Equal("2", (string?)paths[1].Attribute("stroke-width"));
    }

    [Fact]
    public void AShadingWithShortDomainOrExtendIsReadWithTheirDefaults()
    {
        PdfDictionary shading = Shading(2, [50, 0, 250, 0]);
        shading["Domain"] = new PdfArray { new PdfInteger(0) };
        shading["Extend"] = new PdfArray { PdfBoolean.True };
        using PdfDocument pdf = Page("q 50 600 200 100 re W n /S1 sh Q", (_, r) => r["Shading"] = new PdfDictionary { ["S1"] = shading });

        Slide slide = Presentation.FromPdf(pdf).Slides[0];

        Assert.Single(slide.ShapeTree.Descendants(A + "gradFill"));
    }
}
