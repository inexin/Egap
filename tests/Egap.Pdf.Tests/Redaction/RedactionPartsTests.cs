using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>Redaction of image entries, rasterized tagged pages and tiling patterns.</summary>
public sealed class RedactionPartsTests
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";

    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>";

    private const string Tiling = "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1";

    [Theory]
    [InlineData("/Intent [/Perceptual]", "Intent")]
    [InlineData("/OC [6 0 R]", "OC")]
    public void AnImageWithAnArrayEntryIsRedacted(string entry, string key)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /I 5 0 R >> >> >>",
            Stream("q 200 0 0 200 50 50 cm /I Do Q"),
            Stream(new string('a', 16), $"/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8 {entry}"),
            "<< /Type /OCG /Name (L) >>");

        Redact(pdf, new PdfRectangle(60, 60, 120, 120));

        var image = Assert.Single(pdf.Pages[0].GetImages());
        Assert.IsType<PdfArray>(image.Image.Stream!.Dictionary[key]);
        Assert.False(Holds(Saved(pdf), new string('a', 16)));
    }

    [Fact]
    public void ARasterizedPageLeavesNoFormForTagsToKeep()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >> >>",
            Stream("/F Do"),
            Stream(
                "/P <</MCID 0>> BDC BT /F1 20 Tf 50 200 Td (Kept words) Tj ET EMC /P <</MCID 1>> BDC BT /F1 20 Tf 50 100 Td (Gone words) Tj ET EMC",
                "/Type /XObject /Subtype /Form /BBox [0 0 300 300] /StructParents 0 /Resources << /Font << /F1 9 0 R >> >>"),
            "<< /Type /StructTreeRoot /K [7 0 R 8 0 R] >>",
            "<< /Type /StructElem /S /P /P 6 0 R /K << /Type /MCR /Stm 5 0 R /MCID 0 /Pg 3 0 R >> >>",
            "<< /Type /StructElem /S /P /P 6 0 R /K << /Type /MCR /Stm 5 0 R /MCID 1 /Pg 3 0 R >> >>",
            Helvetica);
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(40, 90, 250, 125)));

        pdf.ApplyRedactions(new PdfRedactionOptions { RasterizeDpi = 36 });

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Kept words"));
        Assert.False(Holds(saved, "Gone words"));
    }

    [Theory]
    [InlineData("/Pattern cs /P scn 0 0 300 300 re f")]
    [InlineData("q 0 0 300 300 re W n /Pattern cs /P scn 0 0 300 300 re f Q")]
    public void APictureATiledFillPaintsUnderAnAreaLosesItsPixels(string drawing)
    {
        using PdfDocument pdf = Tiled(drawing, "/BBox [0 0 10 10] /XStep 10 /YStep 10", "q 10 0 0 10 0 0 cm /I Do Q");

        Redact(pdf, new PdfRectangle(100, 100, 200, 200));

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "abcdefghijklmnop"));
    }

    [Fact]
    public void ACoveredPatternCellPastAReadLimitIsEmptied()
    {
        using PdfDocument pdf = Limited(Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> >> >>",
            Stream("/Pattern cs /P scn 0 0 200 200 re f"),
            Hex("% cell words " + new string(' ', 5000), $"{Tiling} /BBox [0 0 100 100] /XStep 100 /YStep 100 /Resources << >>")));

        Redact(pdf, new PdfRectangle(10, 10, 50, 50));

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "cell words"));
        Assert.Single(pdf.Warnings, w => w.Message.Contains("read limit", StringComparison.Ordinal));
    }

    [Fact]
    public void ACoveredImagePastAReadLimitIsRemoved()
    {
        using PdfDocument pdf = Limited(Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /I 5 0 R >> >> >>",
            Stream("q 200 0 0 200 50 50 cm /I Do Q"),
            Hex("pixels" + new string(' ', 5000), "/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8")));

        Redact(pdf, new PdfRectangle(60, 60, 120, 120));

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "pixels  "));
        Assert.Single(pdf.Warnings, w => w.Message.Contains("read limit", StringComparison.Ordinal));
    }

    [Fact]
    public void ACoveredImageTooLargeToRedactIsRemovedWithAWarning()
    {
        using PdfDocument pdf = Limited(Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /I 5 0 R >> >> >>",
            Stream("q 200 0 0 200 50 50 cm /I Do Q"),
            Stream("large pixels", "/Type /XObject /Subtype /Image /Width 100 /Height 100 /ColorSpace /DeviceGray /BitsPerComponent 8")));

        Redact(pdf, new PdfRectangle(60, 60, 120, 120));

        Assert.False(Holds(Saved(pdf), "large pixels"));
        Assert.Single(pdf.Warnings, w => w.Message.Contains("read limit", StringComparison.Ordinal));
    }

    [Fact]
    public void FormsNestedPastTheLimitAreRemovedWithAWarning()
    {
        List<string> objects =
        [
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >> >>",
            Stream("/F Do"),
        ];
        for (int i = 5; i < 9; i++)
        {
            objects.Add(Stream("/F Do", $"/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /XObject << /F {i + 1} 0 R >> >>"));
        }

        objects.Add(Stream("% deep words", "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << >>"));
        using PdfDocument built = Build([.. objects]);
        using MemoryStream file = new();
        built.Save(file);
        using PdfDocument pdf = PdfDocument.Open(file.ToArray(), new PdfReadOptions { MaxNestingDepth = 3 });

        Redact(pdf, new PdfRectangle(10, 10, 50, 50));

        Assert.False(Holds(Saved(pdf), "deep words"));
        Assert.Single(pdf.Warnings, w => w.Message.Contains("read limit", StringComparison.Ordinal));
    }

    [Fact]
    public void ACoveredFormPastAReadLimitIsRemovedWithAWarning()
    {
        using PdfDocument pdf = Limited(Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >> >>",
            Stream("/F Do"),
            Hex("% form words " + new string(' ', 5000), "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << >>")));

        Redact(pdf, new PdfRectangle(10, 10, 50, 50));

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "form words"));
        Assert.Single(pdf.Warnings, w => w.Message.Contains("read limit", StringComparison.Ordinal));
    }

    [Fact]
    public void PatternTextPaintedThroughThinStripsGoes()
    {
        string strips = string.Concat(Enumerable.Range(0, 14).Select(i => $"100 {98 + i} 80 1 re f "));
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> >> >>",
            Stream("/Pattern cs /P scn " + strips),
            Stream("BT /F1 12 Tf 100 100 Td (Strip words) Tj ET", $"{Tiling} /BBox [0 0 300 300] /XStep 300 /YStep 300 /Resources << /Font << /F1 6 0 R >> >>"),
            Helvetica);

        Redact(pdf, new PdfRectangle(90, 90, 200, 120));

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Strip words"));
    }

    /// <summary>A page that draws with a pattern of one picture.</summary>
    private static PdfDocument Tiled(string drawing, string cell, string content)
    {
        return Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> >> >>",
            Stream(drawing),
            Stream(content, $"{Tiling} {cell} /Resources << /XObject << /I 6 0 R >> >>"),
            Image("abcdefghijklmnop"));
    }

    private static string Hex(string content, string entries)
    {
        return Stream(Convert.ToHexString(Encoding.ASCII.GetBytes(content)) + ">", entries + " /Filter /ASCIIHexDecode");
    }

    /// <summary>The document, opened again with a small limit on what one stream decodes to.</summary>
    private static PdfDocument Limited(PdfDocument pdf)
    {
        using (pdf)
        {
            using MemoryStream output = new();
            pdf.Save(output);
            return PdfDocument.Open(output.ToArray(), new PdfReadOptions { MaxDecodedStreamBytes = 4000 });
        }
    }

    private static void Redact(PdfDocument pdf, PdfRectangle area)
    {
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(area));
        pdf.ApplyRedactions();
    }
}
