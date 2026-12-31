using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>Words and files around what uses something a removed layer changed.</summary>
public sealed class LayerUseTests
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 8 0 R /OCProperties << /OCGs [5 0 R] /D << >> >> >>";

    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>";

    private const string Layered = "/OC /L BDC 0 0 1 1 re f EMC";

    private const string Form = "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /Properties << /L 5 0 R >> >>";

    [Theory]
    [InlineData("/Pattern cs /P scn /Span <</ActualText (Spoken words)>> BDC 0 0 9 9 re f EMC")]
    [InlineData("q /Masked gs /Span <</ActualText (Spoken words)>> BDC 0 0 9 9 re f EMC Q")]
    [InlineData("BT /T 12 Tf /Span <</ActualText (Spoken words)>> BDC (a) Tj EMC ET")]
    public void WordsAroundWhatPaintsWithSomethingChangedGo(string content)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P 6 0 R >> /ExtGState << /Masked << /SMask << /S /Alpha /G 7 0 R >> >> >> /Font << /T 9 0 R >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered, "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /Resources << /Properties << /L 5 0 R >> >>"),
            Stream(Layered, Form),
            "<< /Type /StructTreeRoot >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 9 9] /FontMatrix [0.1 0 0 0.1 0 0] /FirstChar 97 /LastChar 97 /Widths [9] /Encoding << /Differences [97 /a] >> /CharProcs << /a 10 0 R >> /Resources << /Properties << /L 5 0 R >> >> >>",
            Stream("9 0 d0 " + Layered));

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Theory]
    [InlineData("<< /Type /OBJR /Obj 6 0 R /Pg 3 0 R >>")]
    [InlineData("<< /Type /OBJR /Obj 7 0 R /Pg 3 0 R >>")]
    public void AnElementThatNamesWhatLostContentNoLongerSaysIt(string reference)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Annots [7 0 R] /Resources << /XObject << /F 6 0 R >> >> >>",
            Stream("/F Do"),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered + " 0 0 2 2 re f", Form),
            "<< /Type /Annot /Subtype /Stamp /Rect [0 0 9 9] /AP << /N 6 0 R >> >>",
            "<< /Type /StructTreeRoot /K 9 0 R >>",
            $"<< /Type /StructElem /S /Figure /P 8 0 R /Alt (Spoken words) /K {reference} >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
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
    public void FormsThatShareResourcesAreListedOnce()
    {
        const int forms = 1500;
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << >> >> >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R >> /XObject << "
                + string.Concat(Enumerable.Range(0, forms).Select(i => $"/F{i} {6 + i} 0 R ")) + ">> >> >>",
            Stream("/F0 Do"),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered, "/Type /XObject /Subtype /Form /BBox [0 0 9 9]"),
        ];
        objects.AddRange(Enumerable.Range(1, forms - 1).Select(_ => Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9]")));
        using PdfDocument pdf = Build([.. objects]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        pdf.Layers[0].RemoveContent();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Listed again for every form, the shared resources alone take over 100 MB.
        Assert.True(allocated < 60_000_000, $"{allocated} bytes allocated");
    }
}
