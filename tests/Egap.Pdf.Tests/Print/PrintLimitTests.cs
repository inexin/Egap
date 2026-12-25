using Egap.Pdf.Tests.Redaction;

namespace Egap.Pdf.Tests.Print;

/// <summary>Preflight, PDF/X conversion and separations of pages whose colours and patterns repeat.</summary>
public sealed class PrintLimitTests
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";

    [Fact]
    public void AnIccProfileIsDecodedOnceHoweverOftenItsSpaceIsUsed()
    {
        string profile = new string('\0', 16) + "CMYK" + new string('\0', 200_000);
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /ColorSpace << /C [/ICCBased 5 0 R] >> >> >>",
            RedactionRemovalTests.Stream("/C cs 0 0 0 1 sc " + string.Concat(Enumerable.Repeat("0 0 1 1 re f ", 1000))),
            RedactionRemovalTests.Stream(profile, "/N 4"));

        long before = GC.GetAllocatedBytesForCurrentThread();
        PdfPreflightReport report = PdfPreflight.Run(pdf, PdfPrintProfile.PdfX4, TestContext.Current.CancellationToken);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Contains(report.Items, i => i.ColorSpaceName == "ICCBased CMYK" && i.Count == 1000);
        Assert.InRange(allocated, 0, 50_000_000);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void APatternThatPaintsWithItselfIsWalkedOnce()
    {
        string cell = "/Pattern cs /P scn " + string.Concat(Enumerable.Repeat("0 0 1 1 re f ", 20)) + "1 0 0 rg 0 0 1 1 re f";
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> >> >>",
            RedactionRemovalTests.Stream("/Pattern cs /P scn 0 0 10 10 re f"),
            RedactionRemovalTests.Stream(cell, "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1 1] /XStep 1 /YStep 1 /Resources << /Pattern << /P 5 0 R >> >>"));

        Bounded.Ends(() =>
        {
            PdfPreflightReport report = PdfPreflight.Run(pdf, PdfPrintProfile.PdfX4);
            Assert.Contains(report.Items, i => i.ColorSpaceName == "DeviceRGB");
        });
    }

    [Fact]
    public void WhatAPatternPaintsIsCountedForEveryUse()
    {
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> >> >>",
            RedactionRemovalTests.Stream("/Pattern cs /P scn " + string.Concat(Enumerable.Repeat("0 0 10 10 re f ", 3))),
            RedactionRemovalTests.Stream("/Pattern cs /Q scn 0 0 1 1 re f 0 0 1 1 re f", "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1 1] /XStep 1 /YStep 1 /Resources << /Pattern << /Q 6 0 R >> >>"),
            RedactionRemovalTests.Stream("1 0 0 rg 0 0 1 1 re f", "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1 1] /XStep 1 /YStep 1"));

        PdfPreflightReport report = PdfPreflight.Run(pdf, PdfPrintProfile.PdfX4, TestContext.Current.CancellationToken);

        // Three fills of P, each two fills of Q, each one red fill.
        Assert.Equal(6, Assert.Single(report.Items, i => i.Kind == PdfPreflightItemKind.ColorSpace && i.ColorSpaceName == "DeviceRGB").Count);
    }

    [Fact]
    public void AColourThatCannotBeConvertedIsNotReportedAsConverted()
    {
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /XObject << /I 5 0 R >> >> >>",
            RedactionRemovalTests.Stream("q 100 0 0 100 0 0 cm /I Do Q"),
            RedactionRemovalTests.Stream("not a picture", "/Type /XObject /Subtype /Image /Width 8 /Height 8 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode"));

        PdfAReport report = PdfXConverter.Convert(pdf, PdfXConformance.PdfX1a, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(report.Succeeded, report.ToString());
        Assert.Contains(report.Issues, i => i.Clause == "ColorSpace" && !i.Fixed);
        Assert.Contains(report.Issues, i => i.Clause == "Conversion");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void TilesTooFarFromTheOriginToCountAreNotLoopedOver()
    {
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> >> >>",
            RedactionRemovalTests.Stream("/Pattern cs /P scn 100000000000000000 100000000000000000 1 1 re f"),
            RedactionRemovalTests.Stream("0 0 1 1 re f", "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1 1] /XStep 0.001 /YStep 0.001"));

        Bounded.Ends(() => pdf.Pages[0].RenderSeparations().Dispose());
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void TilesInsideTilesKeepToABudget()
    {
        static string Pattern(string content, string resources) =>
            RedactionRemovalTests.Stream(content, $"/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 50 50] /XStep 1 /YStep 1 /Resources << {resources} >>");
        const string fill = "/Pattern cs /P scn 0 0 50 50 re f";
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 50 50] /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> >> >>",
            RedactionRemovalTests.Stream(fill),
            Pattern(fill, "/Pattern << /P 6 0 R >>"),
            Pattern(fill, "/Pattern << /P 7 0 R >>"),
            Pattern("0 0 0 1 k 0 0 1 1 re f", ""));

        Bounded.Ends(() =>
        {
            List<PdfWarning> warnings = [];
            pdf.Pages[0].RenderSeparations(new PdfRenderOptions { OnWarning = warnings.Add }).Dispose();
            Assert.Contains(warnings, w => w.Message.Contains("tiles", StringComparison.Ordinal));
        });
    }
}
