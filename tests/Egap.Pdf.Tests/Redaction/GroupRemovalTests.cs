using System.Globalization;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>Soft mask groups under redaction areas, forms drawn many times, and pattern tiles far from the origin.</summary>
public sealed class GroupRemovalTests
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    private const string Group = "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Group << /S /Transparency /CS /DeviceGray >> /Resources << /Font << /F1 6 0 R >> >>";

    [Theory]
    [InlineData("q /GS1 gs 0 g 90 690 200 30 re f Q")]
    [InlineData("q /GS1 gs BT /F1 12 Tf 100 700 Td (Shown) Tj ET Q")]
    [InlineData("q /GS1 gs 200 0 0 30 90 690 cm /Im Do Q")]
    [InlineData("q /GS1 gs 90 690 200 30 re W n /Sh sh Q")]
    [InlineData("q /GS1 gs /Fm Do Q")]
    public void WhatASoftMaskDrawsUnderAnAreaGoes(string drawing)
    {
        using PdfDocument pdf = Masked(drawing);

        Redact(pdf);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Masked words"));
        Assert.True(Holds(saved, "Elsewhere"));
    }

    [Fact]
    public void ASoftMaskSetInAFormLosesWhatItDraws()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Fm 7 0 R >> >> >>",
            Stream("/Fm Do"),
            Stream("BT /F1 12 Tf 100 700 Td (Masked words) Tj ET", Group),
            Helvetica,
            Stream("/GS1 gs 0 g 90 690 200 30 re f", "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /ExtGState << /GS1 << /SMask << /S /Luminosity /G 5 0 R >> >> >> >>"));

        Redact(pdf);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Masked words"));
    }

    [Fact]
    public void ASoftMaskAwayFromTheAreasStays()
    {
        using PdfDocument pdf = Masked("q /GS1 gs 0 g 90 90 200 30 re f Q");

        Redact(pdf);

        using PdfDocument saved = Saved(pdf);
        Assert.True(Holds(saved, "Masked words"));
    }

    [Fact]
    public void WhatARedactedFormsFormsNameIsReadOnce()
    {
        // The second form lies off the area; each use of the first is redacted in a copy that looks at what both name.
        string draws = string.Concat(Enumerable.Range(0, 30).Select(i => string.Create(CultureInfo.InvariantCulture, $"q 1 0 0 1 {i * 0.001} 0 cm /A Do Q ")));
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /A 5 0 R >> >> >>",
            Stream(draws),
            Stream("BT /F1 12 Tf 100 700 Td (X) Tj ET /B Do", "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /Font << /F1 6 0 R >> /XObject << /B 7 0 R >> >>"),
            Helvetica,
            Stream(string.Concat(Enumerable.Repeat("q Q ", 20_000)), "/Type /XObject /Subtype /Form /BBox [0 0 1 1]"));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Redact(pdf);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 80_000_000, allocated.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ATileFarFromTheOriginStandsForItsWholeCell()
    {
        // The area lies between the rows of tiles, at column ten thousand million million and on.
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P0 5 0 R >> >> >>",
            Stream("/Pattern cs /P0 scn 0 0 595 842 re f"),
            Stream("0 0 100 10 re f", "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 100 10] /XStep 100 /YStep 1000 /Matrix [1 0 0 1 -1000000000000000000 0] /Resources << >>"));
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(100, 300, 300, 400)));

        Bounded.Ends(() => pdf.ApplyRedactions(), seconds: 30);
    }

    private static PdfDocument Masked(string drawing)
    {
        return Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /F1 6 0 R >> /ExtGState << /GS1 << /SMask << /S /Luminosity /G 5 0 R >> >> >>" +
            " /XObject << /Im 7 0 R /Fm 8 0 R >> /Shading << /Sh 9 0 R >> >> >>",
            Stream(drawing + " BT /F1 12 Tf 100 100 Td (Elsewhere) Tj ET"),
            Stream("BT /F1 12 Tf 100 700 Td (Masked words) Tj ET", Group),
            Helvetica,
            Image("abcdefghijklmnop"),
            Stream("90 690 200 30 re f", "/Type /XObject /Subtype /Form /BBox [0 0 595 842]"),
            "<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 595 0] /Function << /FunctionType 2 /Domain [0 1] /N 1 >> >>");
    }

    private static void Redact(PdfDocument pdf)
    {
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(90, 690, 290, 720)));
        pdf.ApplyRedactions();
    }
}
