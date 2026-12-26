using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Pdf.Optimizing;

namespace Egap.Pdf.Tests.Optimizing;

/// <summary>Optimizing keeps glyphs and pixels that are drawn in less common places.</summary>
public sealed class OptimizeCasesTests
{
    private static readonly string Fonts = System.IO.Path.Combine(AppContext.BaseDirectory, "files", "fonts");

    [Theory]
    [InlineData("FreeText")]
    [InlineData("Widget")]
    public void AnAppearanceWithoutResourcesKeepsItsGlyphsOfThePageFont(string subtype)
    {
        using PdfDocument pdf = PdfDocument.Create();
        byte[] ttf = File.ReadAllBytes(System.IO.Path.Combine(Fonts, "NotoSans-Latin.ttf"));
        PdfStream file = new(new PdfDictionary { ["Length1"] = new PdfInteger(ttf.Length) });
        file.SetDecodedBytes(ttf);
        PdfReference font = pdf.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("TrueType"),
            ["BaseFont"] = PdfName.Get("NotoSans"),
            ["FirstChar"] = new PdfInteger(32),
            ["LastChar"] = new PdfInteger(126),
            ["Widths"] = new PdfArray([.. Enumerable.Range(32, 95).Select(_ => (PdfObject)new PdfInteger(600))]),
            ["Encoding"] = PdfName.Get("WinAnsiEncoding"),
            ["FontDescriptor"] = new PdfDictionary { ["Type"] = PdfName.Get("FontDescriptor"), ["FontName"] = PdfName.Get("NotoSans"), ["Flags"] = new PdfInteger(32), ["FontFile2"] = pdf.Objects.Add(file) },
        });
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
        page.SetContent(PdfContent.Parse("BT /F1 24 Tf 72 700 Td (abc) Tj ET"u8));
        PdfStream appearance = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(100), new PdfInteger(40) },
        });
        appearance.SetDecodedBytes("BT /F1 30 Tf 5 10 Td (Q) Tj ET"u8);
        page.Dictionary["Annots"] = new PdfArray
        {
            pdf.Objects.Add(new PdfDictionary
            {
                ["Type"] = PdfName.Get("Annot"),
                ["Subtype"] = PdfName.Get(subtype),
                ["F"] = new PdfInteger(4),
                ["Rect"] = new PdfArray { new PdfInteger(100), new PdfInteger(100), new PdfInteger(200), new PdfInteger(140) },
                ["AP"] = new PdfDictionary { ["N"] = pdf.Objects.Add(appearance) },
            }),
        };

        FontSubsetter.Run(pdf);

        PdfFont reader = PdfFont.FromDictionary(font.Resolve() as PdfDictionary ?? throw new InvalidOperationException());
        Egami.Fonts.Typeface face = reader.GetTypeface()!;
        Outline outline = new();
        ushort glyph = reader.GetGlyphId('Q') ?? 0;
        Assert.NotEqual(0, glyph);
        face.GetGlyphOutline(glyph, outline);
        Assert.True(outline.Points > 0);
    }

    [Fact]
    public void AnImageTooTallForJpegStaysLossless()
    {
        using PdfDocument pdf = PdfDocument.Create();
        byte[] samples = new byte[8 * 70_000];
        new Random(1).NextBytes(samples);
        PdfStream image = Image(8, 70_000, "DeviceGray", samples);
        Draw(pdf, pdf.Objects.Add(image), "q 8 0 0 70000 0 0 cm /Im Do Q");

        pdf.Optimize(PdfOptimizeOptions.Ebook, TestContext.Current.CancellationToken);

        Assert.NotEqual("DCTDecode", image.Dictionary.GetName("Filter")?.Value);
    }

    [Fact]
    public void AnImageWithAMatteSoftMaskIsNotMadeIndexed()
    {
        using PdfDocument pdf = PdfDocument.Create();
        byte[] colours = new byte[60 * 60 * 3];
        for (int i = 0; i < colours.Length; i += 3)
        {
            colours[i] = (byte)(i % 2 * 200);
        }

        PdfStream mask = Image(60, 60, "DeviceGray", [.. Enumerable.Repeat((byte)128, 3600)]);
        mask.Dictionary["Matte"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(0) };
        PdfStream image = Image(60, 60, "DeviceRGB", colours);
        image.Dictionary["SMask"] = pdf.Objects.Add(mask);
        Draw(pdf, pdf.Objects.Add(image), "q 60 0 0 60 0 0 cm /Im Do Q");

        pdf.Optimize(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("DeviceRGB", image.Dictionary.GetName("ColorSpace")?.Value);
    }

    [Fact]
    public void AnImageInAPatternOfAnAppearanceIsMeasuredAtTheAppearancesSize()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference image = pdf.Objects.Add(Image(100, 100, "DeviceGray", new byte[10_000]));
        PdfStream pattern = new(new PdfDictionary
        {
            ["PatternType"] = new PdfInteger(1),
            ["PaintType"] = new PdfInteger(1),
            ["TilingType"] = new PdfInteger(1),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(100), new PdfInteger(100) },
            ["XStep"] = new PdfInteger(100),
            ["YStep"] = new PdfInteger(100),
            ["Resources"] = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = image } },
        });
        pattern.SetDecodedBytes("q 100 0 0 100 0 0 cm /Im Do Q"u8);
        PdfStream appearance = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(100), new PdfInteger(100) },
            ["Resources"] = new PdfDictionary { ["Pattern"] = new PdfDictionary { ["P1"] = pdf.Objects.Add(pattern) } },
        });
        appearance.SetDecodedBytes("/Pattern cs /P1 scn 0 0 100 100 re f"u8);
        PdfPage page = pdf.Pages.AddBlank();
        page.Dictionary["Annots"] = new PdfArray
        {
            pdf.Objects.Add(new PdfDictionary
            {
                ["Type"] = PdfName.Get("Annot"),
                ["Subtype"] = PdfName.Get("Stamp"),
                ["Rect"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(600), new PdfInteger(600) },
                ["AP"] = new PdfDictionary { ["N"] = pdf.Objects.Add(appearance) },
            }),
        };

        Assert.Equal(600, Assert.Single(ImageSurvey.Run(pdf)).PlacedWidth, 6);
    }

    [Fact]
    public void TheWidestAndTheTallestPlacementBothCount()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference image = pdf.Objects.Add(Image(100, 100, "DeviceGray", new byte[10_000]));
        Draw(pdf, image, "q 100 0 0 720 0 0 cm /Im Do Q");
        Draw(pdf, image, "q 700 0 0 72 0 0 cm /Im Do Q");

        SurveyedImage surveyed = Assert.Single(ImageSurvey.Run(pdf));

        Assert.Equal((700, 720), (surveyed.PlacedWidth, surveyed.PlacedHeight));
    }

    [Fact]
    public void AnImageEncodedAsDrawnKeepsItsWidestAndTallestPlacement()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(1200, 1200);
        Random random = new(5);
        for (int y = 0; y < 1200; y++)
        {
            foreach (ref Rgb8 p in raster.Row(y))
            {
                p = new Rgb8((byte)random.Next(256), (byte)(y / 5), 128);
            }
        }

        using MemoryStream jpeg = new();
        raster.Save(jpeg, "jpg");
        EncodedImage photo = EncodedImage.Load(jpeg.ToArray());
        using PdfDocument pdf = PdfDocument.Create();
        pdf.OptimizeAsDrawn(PdfOptimizeOptions.Ebook);
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 600, 600));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawImage(photo, new RectF(0, 0, 72, 288));
            canvas.DrawImage(photo, new RectF(0, 300, 288, 36));
        }

        PdfOptimizedImage image = Assert.Single(pdf.FinishOptimize(cancellationToken: TestContext.Current.CancellationToken).Images);

        Assert.Equal((600, 600), (image.NewWidth, image.NewHeight));
    }

    private static void Draw(PdfDocument pdf, PdfReference image, string content)
    {
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = image } };
        page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes(content)));
    }

    private static PdfStream Image(int width, int height, string space, byte[] samples)
    {
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(width),
            ["Height"] = new PdfInteger(height),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["ColorSpace"] = PdfName.Get(space),
        });
        image.SetDecodedBytes(samples);
        return image;
    }

    private sealed class Outline : Egami.Fonts.IGlyphOutlineSink
    {
        public int Points { get; private set; }

        public void MoveTo(float x, float y) => Points++;

        public void LineTo(float x, float y) => Points++;

        public void QuadTo(float cx, float cy, float x, float y) => Points++;

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Points++;

        public void Close()
        {
        }
    }
}
