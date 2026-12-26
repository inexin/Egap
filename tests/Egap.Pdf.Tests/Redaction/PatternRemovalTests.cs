using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>That what a tiling pattern draws under a redaction area leaves the file.</summary>
public sealed class PatternRemovalTests
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    private const string Pattern = "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /Resources << /Font << /F1 6 0 R >> >>";

    [Theory]
    [InlineData("/Pattern cs /P0 scn 0 0 595 842 re f")]
    [InlineData("/Pattern CS /P0 SCN 20 w 72 705 m 300 705 l S")]
    [InlineData("/Pattern cs /P0 scn BT /F1 40 Tf 72 695 Td (XXXX) Tj ET")]
    public void WhatAPatternDrawsUnderAnAreaGoes(string drawing)
    {
        using PdfDocument pdf = Tiled(drawing, "/BBox [0 0 595 842] /XStep 595 /YStep 842", "BT /F1 12 Tf 72 700 Td (Pattern words) Tj ET BT /F1 12 Tf 72 100 Td (Elsewhere) Tj ET");

        Redact(pdf);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Pattern words"));
        Assert.True(Holds(saved, "Elsewhere"));
    }

    [Fact]
    public void APatternAFormPaintsWithFromOutsideLosesWhatItDraws()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Fm0 7 0 R >> /Pattern << /P0 5 0 R >> >> >>",
            Stream("/Pattern cs /P0 scn /Fm0 Do"),
            Stream("BT /F1 12 Tf 72 700 Td (Pattern words) Tj ET", $"{Pattern} /BBox [0 0 595 842] /XStep 595 /YStep 842"),
            Helvetica,
            Stream("0 0 595 842 re f", "/Type /XObject /Subtype /Form /BBox [0 0 595 842]"));

        Redact(pdf);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Pattern words"));
    }

    [Fact]
    public void ASmallCellRepeatedUnderAnAreaLosesWhatItDraws()
    {
        using PdfDocument pdf = Tiled("/Pattern cs /P0 scn 0 0 595 842 re f", "/BBox [0 0 100 20] /XStep 100 /YStep 20", "BT /F1 8 Tf 2 5 Td (Tiled words) Tj ET");

        Redact(pdf);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Tiled words"));
    }

    [Fact]
    public void APatternPaintedAwayFromTheAreasStays()
    {
        using PdfDocument pdf = Tiled("/Pattern cs /P0 scn 0 0 200 200 re f", "/BBox [0 0 100 20] /XStep 100 /YStep 20", "BT /F1 8 Tf 2 5 Td (Tiled words) Tj ET");

        Redact(pdf);

        using PdfDocument saved = Saved(pdf);
        Assert.True(Holds(saved, "Tiled words"));
    }

    private static PdfDocument Tiled(string drawing, string cell, string content)
    {
        return Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /F1 6 0 R >> /Pattern << /P0 5 0 R >> >> >>",
            Stream(drawing),
            Stream(content, $"{Pattern} {cell}"),
            Helvetica);
    }

    private static void Redact(PdfDocument pdf)
    {
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(60, 690, 400, 720)));
        pdf.ApplyRedactions();
    }
}
