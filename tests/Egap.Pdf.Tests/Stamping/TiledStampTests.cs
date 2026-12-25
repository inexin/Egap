using Egami;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Stamping;

/// <summary>Tiled stamps (PdfStamp.Tile): the grid over the shown page, one form per page, one stamp to remove.</summary>
public sealed class TiledStampTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "files", "fonts");

    /// <summary>A 20 by 20 point red square, centred, 20 points apart: a 40 point pitch through the shown page's centre.</summary>
    private static PdfStamp Squares => PdfStamp.Image(Raster.Create<Rgba8>(4, 4, new Rgba8(255, 0, 0, 255)), 20, 20) with
    {
        Anchor = StampAnchor.Center,
        Tile = new PdfPoint(20, 20),
    };

    [Theory]
    [InlineData(612, 792, 0)]
    [InlineData(612, 792, 90)]
    [InlineData(612, 792, 180)]
    [InlineData(612, 792, 270)]
    [InlineData(792, 612, 0)]
    public void CopiesFillTheShownPageInAGridThroughItsCentre(int width, int height, int rotate)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, width, height));
        page.Rotate = rotate;

        Assert.Equal(1, pdf.Stamp(Squares).Pages);

        // Shown, the page is w by h; the copies' centres are w/2 + 40i and h/2 + 40j, kept while their 20 point box
        // overlaps the page.
        bool turned = rotate % 180 != 0;
        double shownWidth = turned ? height : width, shownHeight = turned ? width : height;
        int columns = Overlapping(shownWidth), rows = Overlapping(shownHeight);
        Assert.Equal(columns * rows, page.GetContent().Count(o => o.Operator == "Do"));
        Assert.Single(page.GetContent(), o => o.Operator == "BDC");

        using Raster<Rgba8> shown = page.Render(new PdfRenderOptions { Dpi = 72 }, TestContext.Current.CancellationToken);
        Assert.Equal(((int)shownWidth, (int)shownHeight), (shown.Width, shown.Height));
        for (int j = -2; j <= 2; j++)
        {
            for (int i = -2; i <= 2; i++)
            {
                int x = (int)(shownWidth / 2) + (40 * i), y = (int)(shownHeight / 2) - (40 * j);
                Assert.True(IsRed(shown.GetPixel(x, y)), $"copy {i},{j} at {x},{y}");
                Assert.True(IsWhite(shown.GetPixel(x + 20, y)), $"gap right of {i},{j}");
                Assert.True(IsWhite(shown.GetPixel(x, y + 20)), $"gap below {i},{j}");
            }
        }
    }

    [Fact]
    public void AnchorAndOffsetShiftTheGrid()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 400, 400));
        pdf.Stamp(Squares with { Anchor = StampAnchor.BottomLeft, Offset = new PdfPoint(5, 5) });

        // One copy's box sits at 5,5 to 25,25 (y up), so its centre is at 15,15 and the next at 55,15.
        using Raster<Rgba8> shown = page.Render(new PdfRenderOptions { Dpi = 72 }, TestContext.Current.CancellationToken);
        Assert.True(IsRed(shown.GetPixel(15, 400 - 15)));
        Assert.True(IsRed(shown.GetPixel(55, 400 - 55)));
        Assert.True(IsWhite(shown.GetPixel(2, 400 - 2)));
        Assert.True(IsWhite(shown.GetPixel(35, 400 - 15)));
    }

    [Fact]
    public void TurnedCopiesKeepTheirTurnedBoxesApart()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 612, 792));
        pdf.Stamp(PdfStamp.Watermark("DRAFT") with { FontSize = 24, Tile = new PdfPoint(36, 36) });

        // A 45 degree copy's bounds are (w + h) / sqrt 2 square, and one form holds the text, placed once per copy.
        PdfOperation[] draws = [.. page.GetContent().Where(o => o.Operator == "Do")];
        Assert.True(draws.Length is > 10 and < 200, $"{draws.Length} copies");
        PdfDictionary forms = page.Resources!.Get<PdfDictionary>("XObject")!;
        Assert.Single(forms.Entries);
        Assert.All(draws, d => Assert.Equal(forms.Entries.Single().Key, ((PdfName)d.Operands[0]).Value));
        Assert.Contains("DRAFT", page.ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACopyWhollyOffThePageIsLeftOut()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));

        // Squares 20 apart at a 40 point pitch through 50,50: centres at 10, 50 and 90 overlap the page, -30 and 130 miss it.
        pdf.Stamp(Squares);

        Assert.Equal(9, page.GetContent().Count(o => o.Operator == "Do"));
    }

    [Fact]
    public void RemoveStampsTakesEveryCopyOff()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        pdf.Pages.AddBlank();
        using Raster<Rgba8> before = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 36 }, TestContext.Current.CancellationToken);
        pdf.Stamp(Squares with { Layer = "Grid", Opacity = 0.5, Under = true });
        Assert.Contains(pdf.Pages[0].GetContent(), o => o.Operator == "gs");

        Assert.Equal(2, pdf.RemoveStamps());

        Assert.DoesNotContain(pdf.Pages[0].GetContent(), o => o.Operator == "Do");
        using Raster<Rgba8> after = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 36 }, TestContext.Current.CancellationToken);
        for (int y = 0; y < before.Height; y++)
        {
            Assert.True(before.Row(y).SequenceEqual(after.Row(y)), $"row {y}");
        }
    }

    [Fact]
    public void APdfAFileStaysValid()
    {
        Egami.Fonts.Typeface noto = Egami.Fonts.Typeface.FromFile(Path.Combine(Fonts, "NotoSans-Latin.ttf"));
        using PdfDocument archive = PdfDocument.Create(new PdfCreateOptions { Conformance = PdfAConformance.PdfA2b });
        archive.Pages.AddBlank();
        archive.Stamp(PdfStamp.Watermark("COPY {page}") with { Font = noto, FontSize = 30, Tile = new PdfPoint(48, 48) });

        using MemoryStream saved = new();
        archive.Save(saved);
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());
        PdfAReport report = PdfAConverter.Check(reopened, PdfAConformance.PdfA2b);
        Assert.True(report.Succeeded, report.ToString());
        Assert.Contains("COPY 1", reopened.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void TilingAddsLittleToTheFile()
    {
        static long Size(PdfPoint? tile)
        {
            using PdfDocument pdf = PdfDocument.Create();
            pdf.Pages.AddBlank();
            pdf.Stamp(PdfStamp.Watermark("CONFIDENTIAL") with { FontSize = 20, Tile = tile });
            using MemoryStream saved = new();
            pdf.Save(saved);
            return saved.Length;
        }

        long one = Size(null), tiled = Size(new PdfPoint(24, 24));
        Assert.True(tiled - one < 3000, $"one {one} bytes, tiled {tiled}");
    }

    [Fact]
    public void RefusesBadGapsAndTooManyCopies()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        Assert.Throws<ArgumentOutOfRangeException>(() => pdf.Stamp(Squares with { Tile = new PdfPoint(-1, 0) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => pdf.Stamp(Squares with { Tile = new PdfPoint(double.NaN, 0) }));
        PdfStamp dot = PdfStamp.Image(Raster.Create<Rgba8>(1, 1, new Rgba8(0, 0, 0, 255)), 0.5, 0.5) with { Tile = new PdfPoint(0, 0) };
        Assert.Throws<InvalidOperationException>(() => pdf.Stamp(dot));
    }

    [Theory]
    [InlineData(200_000_000_000, 0)]
    [InlineData(612, 1e20)]
    [InlineData(612, -1e20)]
    public void TooManyCopiesAreRefusedWhenTheirCountIsBeyondAnInteger(double width, double offset)
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank(new PdfRectangle(0, 0, width, 792));
        PdfStamp stamp = Squares with { Tile = new PdfPoint(50, 50), Offset = new PdfPoint(offset, 0) };

        // A page too wide asks for billions of copies; a stamp moved that far has the same number on the page as any other.
        if (offset == 0)
        {
            Assert.Throws<InvalidOperationException>(() => pdf.Stamp(stamp));
        }
        else
        {
            Assert.Equal(1, pdf.Stamp(stamp).Pages);
        }
    }

    /// <summary>How many 20 point boxes at a 40 point pitch through the middle of a side overlap it.</summary>
    private static int Overlapping(double side)
    {
        int count = 0;
        for (int i = -100; i <= 100; i++)
        {
            double centre = (side / 2) + (40 * i);
            count += centre + 10 > 0 && centre - 10 < side ? 1 : 0;
        }

        return count;
    }

    private static bool IsRed(Rgba8 p) => p.R > 200 && p.G < 60 && p.B < 60;

    private static bool IsWhite(Rgba8 p) => p.R > 240 && p.G > 240 && p.B > 240;
}
