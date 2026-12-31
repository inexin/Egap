using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>Patterns, forms and appearances that content shares, and limits on what is shared.</summary>
public sealed class SharedContentTests
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";

    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>";

    private const string Tiling = "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 300 300] /XStep 300 /YStep 300";

    [Theory]
    [InlineData("g 0 0 10 10 re f")]
    [InlineData("q 0 g Q 0 0 10 10 re f")]
    public void AFormUnderAnAreaTakesFromThePatternSetAroundIt(string form)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> /XObject << /F 6 0 R >> >> >>",
            Stream("/Pattern cs /P scn 0 0 40 40 re f /F Do"),
            Stream("BT /F1 12 Tf 100 100 Td (Cell words) Tj ET", $"{Tiling} /Resources << /Font << /F1 7 0 R >> >>"),
            Stream(form, "/Type /XObject /Subtype /Form /BBox [0 0 300 300]"),
            Helvetica);
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(90, 90, 200, 120)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Cell words"));
    }

    [Fact]
    public void WhatARemovedAnnotationsAppearanceDrawsGoesWithItsTags()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 7 0 R >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [100 100 200 120] /AP << /N 5 0 R >> >>",
            Stream("/F Do", "/Type /XObject /Subtype /Form /BBox [0 0 100 20] /Resources << /XObject << /F 6 0 R >> >>"),
            Stream("% inner words", "/Type /XObject /Subtype /Form /BBox [0 0 100 20]"),
            "<< /Type /StructTreeRoot /K 8 0 R >>",
            "<< /Type /StructElem /S /P /P 7 0 R /ActualText (Spoken words) /K << /Type /MCR /Stm 6 0 R /Pg 3 0 R /MCID 0 >> >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(90, 90, 250, 125)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "inner words"));
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Fact]
    public void AFormWhoseBoxIsTheAreaLosesTheTiledPixelsItShows()
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >> >>",
            Stream("/F Do"),
            Stream("/Pattern cs /P scn 0 0 300 300 re f", "/Type /XObject /Subtype /Form /BBox [100 100 200 200] /Resources << /Pattern << /P 6 0 R >> >>"),
            Stream("q 300 0 0 300 0 0 cm /I Do Q", $"{Tiling} /Resources << /XObject << /I 7 0 R >> >>"),
            Image("abcdefghijklmnop"));
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(100, 100, 200, 200)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "abcdefghijklmnop"));
    }

    [Fact]
    public void AnAppearanceTheTagsNameGoesWithItsAnnotation()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [100 100 200 120] /AP << /N 5 0 R >> >>",
            Stream("% stamp words", "/Type /XObject /Subtype /Form /BBox [0 0 100 20]"),
            "<< /Type /StructTreeRoot /K 7 0 R >>",
            "<< /Type /StructElem /S /P /P 6 0 R /K << /Type /MCR /Stm 5 0 R /StmOwn 4 0 R /Pg 3 0 R /MCID 0 >> >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(90, 90, 250, 125)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "stamp words"));
    }

    [Fact]
    public void APatternWithoutResourcesPaintsWhatTheContentAroundItNames()
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P 5 0 R >> /XObject << /F 6 0 R /I 7 0 R >> >> >>",
            Stream("/Pattern cs /P scn 0 0 9 9 re f /F Do"),
            Stream("/I Do", Tiling),
            Stream("/Pattern cs /P scn 0 0 9 9 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /Pattern << /P 5 0 R >> /XObject << /I 8 0 R >> >>"),
            Image("abcdefghijklmnop"),
            Image("ABCDEFGHIJKLMNOP"));

        Assert.Equal(2, pdf.Pages[0].GetImages().Count);
    }

    [Fact]
    public void AFormThatManyPatternsDrawCountsAsDrawnAgain()
    {
        const int patterns = 110;
        List<string> objects =
        [
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << "
                + string.Concat(Enumerable.Range(0, patterns).Select(i => $"/P{i} {6 + i} 0 R ")) + ">> >> >>",
            Stream("/Pattern cs " + string.Concat(Enumerable.Range(0, patterns).Select(i => $"/P{i} scn 0 0 9 9 re f "))),
            Stream(new StringBuilder().Insert(0, "q Q ", 50_000).ToString(), "/Type /XObject /Subtype /Form /BBox [0 0 9 9]"),
        ];
        objects.AddRange(Enumerable.Range(0, patterns).Select(_ => Stream("/F Do", $"{Tiling} /Resources << /XObject << /F 5 0 R >> >>")));
        using PdfDocument pdf = Build([.. objects]);

        pdf.Pages[0].GetImages();

        Assert.Contains(pdf.Warnings, w => w.Message.StartsWith("Patterns painted again and again", StringComparison.Ordinal));
    }
}
