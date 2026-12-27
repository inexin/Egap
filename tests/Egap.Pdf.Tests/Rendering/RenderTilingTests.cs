using Egami;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Rendering;

/// <summary>Tiling patterns (Phase 4 task 14): coloured and uncoloured cells repeated by their steps, and recursion limits.</summary>
public sealed class RenderTilingTests
{
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    [Fact]
    public void ColouredPatternsRepeatTheirCellByTheSteps()
    {
        // A 10 by 10 cell with a red 5 by 5 square in its lower left corner.
        PdfDictionary resources = Pattern("1 0 0 rg 0 0 5 5 re f", paintType: 1, step: 10);
        using Raster<Rgba8> raster = RenderCoreTests.Render("/Pattern cs /P scn 0 0 20 20 re f", resources: resources);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(2, 17));
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(12, 7));
        Assert.Equal(White, raster.GetPixel(7, 17));
        Assert.Equal(White, raster.GetPixel(2, 12));
    }

    [Fact]
    public void CellsLargerThanTheirStepReachIntoTheirNeighbours()
    {
        // veraPDF 6-2-4-3-t02: a 20 by 20 box stepped by 10, its square drawn past the first step, at (12, 12).
        PdfDictionary resources = Pattern("1 0 0 rg 12 12 5 5 re f", paintType: 1, step: 10, box: 20);
        using Raster<Rgba8> raster = RenderCoreTests.Render("/Pattern cs /P scn 0 0 20 20 re f", resources: resources);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(4, 15));
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(14, 5));
        Assert.Equal(White, raster.GetPixel(9, 10));
    }

    [Fact]
    public void UncolouredPatternsPaintInTheGivenColour()
    {
        PdfDictionary resources = Pattern("1 0 0 rg 0 0 5 5 re f", paintType: 2, step: 10);
        resources["ColorSpace"] = new PdfDictionary { ["U"] = new PdfArray { PdfName.Get("Pattern"), PdfName.Get("DeviceRGB") } };
        using Raster<Rgba8> raster = RenderCoreTests.Render("/U cs 0 0 1 /P scn 0 0 20 20 re f", resources: resources);

        Assert.Equal(new Rgba8(0, 0, 255, 255), raster.GetPixel(2, 17));
        Assert.Equal(White, raster.GetPixel(7, 17));
    }

    [Fact]
    public void PatternsStayInPatternSpaceUnderTheCtm()
    {
        PdfDictionary resources = Pattern("1 0 0 rg 0 0 5 5 re f", paintType: 1, step: 10);
        using Raster<Rgba8> raster = RenderCoreTests.Render("/Pattern cs /P scn q 2 0 0 2 0 0 cm 0 0 10 10 re f Q", resources: resources);

        // The CTM scales the shape, not the pattern: the cell is still 10 wide.
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(12, 17));
        Assert.Equal(White, raster.GetPixel(7, 17));
    }

    [Fact]
    public void PatternsThatDrawThemselvesStop()
    {
        PdfDictionary resources = Pattern("/Pattern cs /P scn 0 0 10 10 re f", paintType: 1, step: 10);
        PdfStream pattern = (PdfStream)resources.Get<PdfDictionary>("Pattern")!.Get("P")!.Resolve();
        pattern.Dictionary["Resources"] = resources.Clone();

        using Raster<Rgba8> raster = RenderCoreTests.Render("/Pattern cs /P scn 0 0 20 20 re f", resources: resources);

        Assert.All(RenderCoreTests.Pixels(raster), p => Assert.Equal(White, p));
    }

    /// <summary>
    /// A step near zero under a 60 high box: it overflowed the count of copies, which were then drawn until memory ran out.
    /// The copies run together into stripes, as they do at any small step: red from x 4 to 12, blue to 16, white to 20.
    /// </summary>
    [Theory]
    [InlineData(1e-300)]
    [InlineData(1.175e-38)]
    [InlineData(-1.175e-38)]
    [InlineData(1e-9)]
    [InlineData(0.01)]
    [InlineData(1)]
    public async Task TinyStepsRunTheirCopiesTogether(double step)
    {
        PdfDictionary resources = Pattern("1 0 0 rg 4 30 8 8 re f 0 0 1 rg 12 10 4 4 re f", paintType: 1, step: 20, box: 20);
        PdfDictionary cell = ((PdfStream)resources.Get<PdfDictionary>("Pattern")!.Get("P")!.Resolve()).Dictionary;
        cell["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(20), new PdfInteger(60) };
        cell["YStep"] = new PdfReal(step);

        using Raster<Rgba8> raster = await Bounded(() => RenderCoreTests.Render("/Pattern cs /P scn 0 0 40 40 re f", 40, 40, resources));

        for (int y = 0; y < 40; y++)
        {
            Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(8, y));
            Assert.Equal(new Rgba8(0, 0, 255, 255), raster.GetPixel(34, y));
            Assert.Equal(White, raster.GetPixel(38, y));
        }
    }

    [Theory]
    [InlineData(1e-300, 1e-300)]
    [InlineData(1e-3, -1e-38)]
    [InlineData(1e-38, 20)]
    public async Task TinyStepsBothWaysCoverThePath(double xStep, double yStep)
    {
        PdfDictionary resources = Pattern("1 0 0 rg 0 0 20 20 re f", paintType: 1, step: 20);
        PdfDictionary cell = ((PdfStream)resources.Get<PdfDictionary>("Pattern")!.Get("P")!.Resolve()).Dictionary;
        cell["XStep"] = new PdfReal(xStep);
        cell["YStep"] = new PdfReal(yStep);

        using Raster<Rgba8> raster = await Bounded(() => RenderCoreTests.Render("/Pattern cs /P scn 0 0 20 20 re f", resources: resources));

        Assert.All(RenderCoreTests.Pixels(raster), p => Assert.Equal(new Rgba8(255, 0, 0, 255), p));
    }

    [Theory]
    [InlineData(1e300, 20)]
    [InlineData(20, 1e39)]
    [InlineData(0, 20)]
    public void StepsOutOfRangePaintNothing(double xStep, double yStep)
    {
        PdfDictionary resources = Pattern("1 0 0 rg 0 0 20 20 re f", paintType: 1, step: 20);
        PdfDictionary cell = ((PdfStream)resources.Get<PdfDictionary>("Pattern")!.Get("P")!.Resolve()).Dictionary;
        cell["XStep"] = new PdfReal(xStep);
        cell["YStep"] = new PdfReal(yStep);

        using Raster<Rgba8> raster = RenderCoreTests.Render("/Pattern cs /P scn 0 0 20 20 re f", resources: resources);

        Assert.All(RenderCoreTests.Pixels(raster), p => Assert.Equal(White, p));
    }

    [Theory]
    [InlineData("0.00000000000000000000000000000000000001175")]
    [InlineData("-0.00000000000000000000000000000000000001175")]
    [InlineData("0.001")]
    public async Task TinyStepsEndOnPages(string step)
    {
        byte[] file = Print.PrintSamples.PlateGaps(step);
        List<PdfWarning> warnings = [];
        using PdfDocument pdf = PdfDocument.Open(file);
        using Raster<Rgba8> page = await Bounded(() => pdf.Pages[0].Render<Rgba8>(new PdfRenderOptions { Dpi = 36, OnWarning = warnings.Add }));
        using PdfSeparations plates = await Bounded(() => pdf.Pages[0].RenderSeparations(new PdfRenderOptions { Dpi = 36 }));

        Assert.NotEqual(White, page.GetPixel(75, 196));
        Assert.Contains(warnings, w => w.Message.Contains("steps too small", StringComparison.Ordinal));
    }

    [Fact]
    public void TilesRecordedInsidePatternCellsAreLimitedForTheWholeRender()
    {
        // The cell of P fills itself 110 times with a pattern of 1 by 1 steps: over a million tiles to hold.
        PdfDictionary resources = Pattern("/Pattern cs /Q scn " + string.Concat(Enumerable.Repeat("0 0 100 100 re f ", 110)), paintType: 1, step: 1000, box: 100);
        PdfDictionary inner = Pattern("", paintType: 1, step: 1);
        PdfStream outer = (PdfStream)resources.Get<PdfDictionary>("Pattern")!.Get("P")!.Resolve();
        outer.Dictionary["Resources"] = new PdfDictionary { ["Pattern"] = new PdfDictionary { ["Q"] = inner.Get<PdfDictionary>("Pattern")!["P"] } };

        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 20, 20));
        page.Resources = resources;
        page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes("/Pattern cs /P scn 0 0 20 20 re f")));
        List<PdfWarning> warnings = [];

        using PdfSeparations plates = page.RenderSeparations(new PdfRenderOptions { Dpi = 72, OnWarning = warnings.Add }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains(warnings, w => w.Message.Contains("operators in their tiles", StringComparison.Ordinal));
    }

    [Fact]
    public void ThinLinesInACellAreDrawnAtTheirWidthAtTheResolutionAskedFor()
    {
        PdfDictionary resources = Pattern("0.72 w 0 5 m 10 5 l S", paintType: 1, step: 10);
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 10, 10));
        page.Resources = resources;
        page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes("/Pattern cs /P scn 0 0 10 10 re f")));

        // 0.72 points are 6 pixels at 600 dpi, and less than one at 72, where the line is a pixel wide.
        foreach (int dpi in (int[])[600, 72, 600])
        {
            using Raster<Rgba8> raster = page.Render(new PdfRenderOptions { Dpi = dpi }, TestContext.Current.CancellationToken);
            int dark = Enumerable.Range(0, raster.Height).Count(y => raster.GetPixel(raster.Width / 2, y).R < 128);
            Assert.InRange(dark, dpi == 600 ? 5 : 0, dpi == 600 ? 7 : 2);
        }
    }

    [Fact]
    public void CancellingAfterARenderLeavesLaterRendersOfSoftMaskedCellsAlone()
    {
        PdfReference mask = RenderCoreTests.Form("1 g 0 0 10 10 re f", 0, 0, 10, 10, new PdfDictionary { ["Group"] = new PdfDictionary { ["S"] = PdfName.Get("Transparency"), ["CS"] = PdfName.Get("DeviceGray") } });
        PdfDictionary resources = Pattern("/M gs 1 0 0 rg 0 0 10 10 re f", paintType: 1, step: 10);
        ((PdfStream)resources.Get<PdfDictionary>("Pattern")!.Get("P")!.Resolve()).Dictionary["Resources"] = new PdfDictionary
        {
            ["ExtGState"] = new PdfDictionary { ["M"] = new PdfDictionary { ["SMask"] = new PdfDictionary { ["S"] = PdfName.Get("Luminosity"), ["G"] = mask } } },
        };
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 20, 20));
        page.Resources = resources;
        page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes("/Pattern cs /P scn 0 0 20 20 re f")));
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using (page.Render(cancellationToken: source.Token))
        {
        }

        source.Cancel();

        // At another resolution the cell is drawn again.
        using Raster<Rgba8> later = page.Render(new PdfRenderOptions { Dpi = 150 }, TestContext.Current.CancellationToken);
        Assert.Equal(new Rgba8(255, 0, 0, 255), later.GetPixel(5, 5));
    }

    [Fact]
    public void APatternStrokeThatAlsoClipsIsPaintedOnPlates()
    {
        PdfDictionary resources = Pattern("0 1 0 0 k 0 0 2 2 re f", paintType: 1, step: 2);
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 20, 20));
        page.Resources = resources;
        page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes("/Pattern CS /P SCN 8 w 0 10 m 20 10 l W S")));

        using PdfSeparations plates = page.RenderSeparations(new PdfRenderOptions { Dpi = 72 }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.InRange(plates.CoveragePerPlate["Magenta"], 39, 41);
    }

    /// <summary>Runs a render that must end soon and allocate little: at most 64 MB, where one without a limit took gigabytes.</summary>
    private static async Task<T> Bounded<T>(Func<T> render)
    {
        (T result, long allocated) = await Task.Run(() =>
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            T drawn = render();
            return (drawn, GC.GetAllocatedBytesForCurrentThread() - before);
        }, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.InRange(allocated, 0, 64 << 20);
        return result;
    }

    private static PdfDictionary Pattern(string content, int paintType, double step, double? box = null)
    {
        PdfStream cell = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Pattern"),
            ["PatternType"] = new PdfInteger(1),
            ["PaintType"] = new PdfInteger(paintType),
            ["TilingType"] = new PdfInteger(1),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfReal(box ?? step), new PdfReal(box ?? step) },
            ["XStep"] = new PdfReal(step),
            ["YStep"] = new PdfReal(step),
        });
        cell.SetDecodedBytes(System.Text.Encoding.ASCII.GetBytes(content), compress: false);
        return new PdfDictionary { ["Pattern"] = new PdfDictionary { ["P"] = RenderCoreTests.Add(cell) } };
    }
}
