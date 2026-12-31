using System.Diagnostics;
using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>Words and files around removed layer content, and around forms that lost some.</summary>
public sealed class LayerUseTests
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 8 0 R /OCProperties << /OCGs [5 0 R] /D << >> >> >>";

    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>";

    private const string Layered = "/OC /L BDC 0 0 1 1 re f EMC";

    private const string Form = "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /Properties << /L 5 0 R >> >>";

    [Fact]
    public void AnElementThatNamesAFormThatLostContentNoLongerSaysIt()
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F 6 0 R >> >> >>",
            Stream("/F Do"),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered + " 0 0 2 2 re f", Form),
            "<< >>",
            "<< /Type /StructTreeRoot /K 9 0 R >>",
            "<< /Type /StructElem /S /Figure /P 8 0 R /Alt (Spoken words) /K << /Type /OBJR /Obj 6 0 R /Pg 3 0 R >> >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Theory]
    [InlineData("<< /N 6 0 R >>")]
    [InlineData("<< /N << /On 6 0 R >> >>")]
    public void AnElementThatNamesAnAnnotationWhoseAppearanceLostContentNoLongerSaysIt(string appearance)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>",
            $"<< /Type /Annot /Subtype /Stamp /Rect [0 0 9 9] /AP {appearance} >>",
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered + " 0 0 2 2 re f", Form),
            "<< >>",
            "<< /Type /StructTreeRoot /K 9 0 R >>",
            "<< /Type /StructElem /S /Figure /P 8 0 R /Alt (Spoken words) /K << /Type /OBJR /Obj 4 0 R /Pg 3 0 R >> >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Fact]
    public void WordsAroundAFormThatDrawsOneThatLostContentGo()
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F 6 0 R >> >> >>",
            Stream("/Span <</ActualText (Spoken words)>> BDC /F Do EMC"),
            "<< /Type /OCG /Name (L) >>",
            Stream("/Span <</ActualText (Drawn words)>> BDC /G Do EMC", "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << /G 7 0 R >> >>"),
            Stream(Layered, Form),
            "<< /Type /StructTreeRoot >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
        Assert.False(Holds(saved, "Drawn words"));
    }

    [Theory]
    [InlineData("/AF /File BDC 0 0 1 1 re f EMC")]
    [InlineData("/AF /File DP")]
    public void AFileNamedInsideARemovedRegionGoes(string marked)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R /File 6 0 R >> >> >>",
            Stream($"/OC /L BDC 1 0 0 rg {marked} EMC 0 0 1 1 re f"),
            "<< /Type /OCG /Name (L) >>",
            "<< /Type /Filespec /F (a.txt) /AFRelationship /Data /EF << /F 7 0 R >> >>",
            Stream("attached words", "/Type /EmbeddedFile"),
            "<< /Type /StructTreeRoot >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "attached words"));
    }

    [Fact]
    public void AFormNothingDrawsAnyMoreGoesThoughAnElementNamesIt()
    {
        using PdfDocument pdf = Build(
            Catalog, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] /Resources << /XObject << /F 6 0 R >> /Properties << /L 5 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>",
            Stream("/OC /L BDC /F Do EMC"),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered + " BT (hidden words) Tj ET", Form),
            "<< >>",
            "<< /Type /StructTreeRoot /K 9 0 R >>",
            "<< /Type /StructElem /S /Figure /P 8 0 R /Alt (Spoken words) /K << /Type /OBJR /Obj 6 0 R /Pg 3 0 R >> >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "hidden words"));
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Theory]
    [InlineData("/Span /P BDC /OC /L BDC 0 0 1 1 re f EMC EMC")]
    [InlineData("/OC /L BDC /Span /P BDC 1 0 0 rg 0 0 1 1 re f EMC EMC")]
    public void APropertyListThatNamesAnObjectLosesItsWords(string content)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R /P 6 0 R >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            "<< /ActualText (Spoken words) /MCID 0 /Lang (nb) /Extra 7 0 R >>",
            "<< >>",
            "<< /Type /StructTreeRoot >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
        Assert.Contains("/MCID 0", Encoding.Latin1.GetString(saved.Pages[0].GetContent().ToBytes()), StringComparison.Ordinal);
    }

    [Fact]
    public void AWidgetsPropertyListThatNamesAnObjectIsRedacted()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /P 5 0 R >> >> >>",
            Stream("/Span /P BDC 0 0 9 9 re f EMC"),
            "<< /ActualText (Spoken words) /Extra 6 0 R >>",
            "<< >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(0, 0, 20, 20)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Fact]
    public void ALongPropertyListIsNotWrittenOutAtEveryUse()
    {
        string content = string.Concat(Enumerable.Repeat("/Span /P BDC /OC /L BDC 0 0 1 1 re f EMC EMC ", 50));
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R /P 6 0 R >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            $"<< /ActualText (Spoken words) /Long ({new string('a', 10_000)}) >>",
            "<< /Type /StructTreeRoot >>",
            "<< >>");

        pdf.Layers[0].RemoveContent();

        byte[] written = pdf.Pages[0].GetContent().ToBytes();
        Assert.True(written.Length < 20_000);
        Assert.DoesNotContain("/P BDC", Encoding.Latin1.GetString(written), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/Span /P BDC /OC /L BDC 0 0 1 1 re f EMC EMC")]
    [InlineData("/Span <</ActualText (Spoken words) /BBox [0 0 9 9]>> BDC /OC /L BDC 0 0 1 1 re f EMC EMC")]
    public void APropertyListWithAShortArrayLosesItsWords(string content)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R /P 6 0 R >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            "<< /ActualText (Spoken words) /BBox [0 0 9 9] >>",
            "<< >>",
            "<< /Type /StructTreeRoot >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
        Assert.Contains("/BBox", Encoding.Latin1.GetString(saved.Pages[0].GetContent().ToBytes()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/Span /P BDC 0 0 9 9 re f EMC", "/Properties << /P 5 0 R >>")]
    [InlineData("/Span <</ActualText (Spoken words) /BBox [0 0 9 9]>> BDC 0 0 9 9 re f EMC", "")]
    public void APropertyListWithAShortArrayIsRedacted(string content, string resources)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>", Pages,
            $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << {resources} >> >>",
            Stream(content),
            "<< /ActualText (Spoken words) /BBox [0 0 9 9] >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(0, 0, 20, 20)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Fact]
    public void AGlyphOfAFontAGraphicsStateSetsKeepsItsPicture()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 /MediaBox [0 0 300 300] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /I 9 0 R >> >> >>",
            Stream("q 9 0 0 9 0 0 cm /I Do Q"),
            "<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Resources << /ExtGState << /G << /Font [7 0 R 12] >> >> >> >>",
            Stream("/G gs BT (a) Tj ET"),
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 9 9] /FontMatrix [0.1 0 0 0.1 0 0] /FirstChar 97 /LastChar 97 /Widths [9] /Encoding << /Differences [97 /a] >> /CharProcs << /a 8 0 R >> /Resources << /XObject << /I 9 0 R >> >> >>",
            Stream("9 0 d0 /I Do"),
            Image("abcdefghijklmnop"));
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(0, 0, 20, 20)));

        pdf.ApplyRedactions(new PdfRedactionOptions { Images = PdfRedactImages.Remove });

        using PdfDocument saved = Saved(pdf);
        PdfDictionary font = saved.Pages[1].Resources!.Get<PdfDictionary>("ExtGState")!.Get<PdfDictionary>("G")!.Get<PdfArray>("Font")!.Get<PdfDictionary>(0)!;
        Assert.NotNull(font.Get<PdfDictionary>("Resources")!.Get<PdfDictionary>("XObject")!.Get<PdfStream>("I"));
    }

    [Theory]
    [InlineData("<< /Type /MCR /Stm 6 0 R /Pg 3 0 R /MCID 0 >>")]
    [InlineData("<< /Type /OBJR /Obj 6 0 R /Pg 3 0 R >>")]
    public void AnAppearanceAnotherAnnotationStillShowsKeepsItsTags(string reference)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 7 0 R >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Annots [4 0 R 5 0 R] >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [100 100 200 120] /AP << /N 6 0 R >> >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [10 10 90 30] /AP << /N 6 0 R >> >>",
            Stream("0 0 9 9 re f", "/Type /XObject /Subtype /Form /BBox [0 0 100 20]"),
            "<< /Type /StructTreeRoot /K 8 0 R >>",
            $"<< /Type /StructElem /S /Figure /P 7 0 R /Alt (Spoken words) /K {reference} >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(90, 90, 250, 125)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.True(Holds(saved, "Spoken words"));
        Assert.True(saved.Structure.Children[0].Dictionary.ContainsKey("K"));
    }
}
