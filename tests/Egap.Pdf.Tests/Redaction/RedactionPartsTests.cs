using System.Text;

using Egami;
using Egami.Pixels;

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
    [InlineData("/OC [5 0 R]", "OC")]
    public void AnImageWithAnArrayEntryIsRedacted(string entry, string key)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /I 5 0 R >> >> >>",
            Stream("q 200 0 0 200 50 50 cm /I Do Q"),
            Stream(new string('a', 16), $"/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8 {entry}"));

        Redact(pdf, new PdfRectangle(60, 60, 120, 120));

        var image = Assert.Single(pdf.Pages[0].GetImages());
        Assert.IsType<PdfArray>(image.Image.Stream!.Dictionary[key]);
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
    public void ATiledBackgroundKeepsItsPictureAwayFromTheAreas(string drawing)
    {
        using PdfDocument pdf = Tiled(drawing, "/BBox [0 0 10 10] /XStep 10 /YStep 10", "q 10 0 0 10 0 0 cm /I Do Q");
        Rgba8 before = Pixel(pdf, 5, 5);

        Redact(pdf, new PdfRectangle(100, 100, 200, 200));

        using PdfDocument saved = Saved(pdf);
        Assert.Equal(before, Pixel(saved, 5, 5));
        Assert.Equal(new Rgba8(255, 255, 255, 255), Pixel(saved, 150, 150));
    }

    [Theory]
    [InlineData("/Pattern cs /P scn 0 0 300 300 re f", "/BBox [0 0 300 300] /XStep 300 /YStep 300", "q 300 0 0 300 0 0 cm /I Do Q")]
    [InlineData("q 100 100 100 100 re W n /Pattern cs /P scn 0 0 300 300 re f Q", "/BBox [0 0 10 10] /XStep 10 /YStep 10", "q 10 0 0 10 0 0 cm /I Do Q")]
    [InlineData("/Pattern cs /P scn 100 100 100 100 re f", "/BBox [0 0 10 10] /XStep 10 /YStep 10", "q 10 0 0 10 0 0 cm /I Do Q")]
    [InlineData("/Pattern CS /P SCN 40 w 150 0 m 150 300 l S /Pattern cs /P scn 0 0 300 300 re f", "/BBox [0 0 10 10] /XStep 10 /YStep 10", "q 10 0 0 10 0 0 cm /I Do Q")]
    public void APictureShownOnlyUnderAnAreaLosesItsPixels(string drawing, string cell, string content)
    {
        using PdfDocument pdf = Tiled(drawing, cell, content);

        Redact(pdf, new PdfRectangle(100, 100, 200, 200));

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "abcdefghijklmnop"));
    }

    [Theory]
    [InlineData("q 0 0 50 50 re W n 200 200 50 50 re W n /Pattern cs /P scn 0 0 300 300 re f Q")]
    [InlineData("q 0 0 m 300 0 l 300 300 l 300 0 l h W n /Pattern cs /P scn 0 0 300 300 re f Q")]
    [InlineData("q /Clear gs /Pattern cs /P scn 0 0 300 300 re f Q")]
    [InlineData("q /Blend gs /Pattern cs /P scn 0 0 300 300 re f Q")]
    [InlineData("q /Masked gs /Pattern cs /P scn 0 0 300 300 re f Q")]
    [InlineData("q BT /F1 1 Tf 7 Tr 0 0 Td (x) Tj ET /Pattern cs /P scn 0 0 300 300 re f Q")]
    [InlineData("/OC /Layer BDC /Pattern cs /P scn 0 0 300 300 re f EMC")]
    [InlineData("q 0 0 300 300 re W n 0 0 300 300 re W n 0 0 300 300 re W n 0 0 300 300 re W n 0 0 300 300 re W n 0 0 300 300 re W n 0 0 300 300 re W n 0 0 300 300 re W n 0 0 300 300 re W n /Pattern cs /P scn 0 0 300 300 re f Q")]
    [InlineData("/F Do")]
    [InlineData("1 G 1000 w /Pattern cs /P scn 0 0 300 300 re B")]
    public void APictureThatMayNotShowLosesItsPixels(string drawing)
    {
        using PdfDocument pdf = Tiled(drawing, "/BBox [0 0 10 10] /XStep 10 /YStep 10", "q 10 0 0 10 0 0 cm /I Do Q");

        Redact(pdf, new PdfRectangle(100, 100, 200, 200));

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "abcdefghijklmnop"));
    }

    [Theory]
    [InlineData("/BBox [0 0 10 10] /XStep 10 /YStep 10", "/Clear gs q 10 0 0 10 0 0 cm /I Do Q", "")]
    [InlineData("/BBox [0 0 10 10] /XStep 10 /YStep 10", "q 20 0 0 20 0 0 cm /I Do Q", "")]
    [InlineData("/BBox [0 0 10 10] /XStep 10 /YStep 10", "q 10 0 0 10 0 0 cm /I Do Q 1 g 0 0 10 10 re f", "")]
    [InlineData("/BBox [0 0 10 10] /XStep 5 /YStep 5", "q 10 0 0 10 0 0 cm /I Do Q", "")]
    [InlineData("/BBox [0 0 10 10] /XStep 10 /YStep 10", "q 10 0 0 10 0 0 cm /I Do Q", "/SMask 8 0 R")]
    public void APictureInACellThatDoesMoreLosesItsPixels(string cell, string content, string image)
    {
        using PdfDocument pdf = Tiled("/Pattern cs /P scn 0 0 300 300 re f", cell, content, image);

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

    /// <summary>A page that draws with a pattern of one picture, and has what a fill may be hidden by.</summary>
    private static PdfDocument Tiled(string drawing, string cell, string content, string image = "")
    {
        const string clear = "/ExtGState << /Clear << /ca 0 >> /Blend << /BM /Multiply >> /Masked << /SMask << /S /Luminosity /G 7 0 R >> >> >>";
        return Build(
            Catalog, Pages,
            $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> /XObject << /F 9 0 R >> {clear} /Font << /F1 10 0 R >> /Properties << /Layer 11 0 R >> >> >>",
            Stream(drawing),
            Stream(content, $"{Tiling} {cell} /Resources << /XObject << /I 6 0 R >> {clear} >>"),
            Stream("abcdefghijklmnop", $"/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8 {image}"),
            Stream("", "/Type /XObject /Subtype /Form /BBox [0 0 300 300] /Group << /S /Transparency /CS /DeviceGray >>"),
            Image("ABCDEFGHIJKLMNOP"),
            Stream("/Pattern cs /P scn 0 0 300 300 re f", "/Type /XObject /Subtype /Form /BBox [0 0 300 300] /Resources << /Pattern << /P 5 0 R >> >>"),
            Helvetica,
            "<< /Type /OCG /Name (Layer) >>");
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

    private static Rgba8 Pixel(PdfDocument pdf, int x, int fromBottom)
    {
        using Raster<Rgba8> raster = pdf.Pages[0].Render();
        return raster.Row(raster.Height - 1 - fromBottom)[x];
    }

    private static void Redact(PdfDocument pdf, PdfRectangle area)
    {
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(area));
        pdf.ApplyRedactions();
    }
}
