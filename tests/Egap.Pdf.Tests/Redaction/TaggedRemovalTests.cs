using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>That the structure tree of a tagged document loses what redaction and layer removal take out of its content.</summary>
public sealed class TaggedRemovalTests
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    private const string FormEntries = "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /StructParents 0 /Resources << /Font << /F1 6 0 R >> >>";

    private static readonly PdfRectangle OverText = new(60, 690, 400, 720);

    [Theory]
    [InlineData("q 100 0 0 100 100 100 cm /Im1 Do Q")]
    [InlineData("0 g q 100 0 0 100 100 100 cm /Im1 Do Q")]
    public void WordsAboutContentOfARemovedLayerGo(string drawing)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R /OCProperties << /OCGs [5 0 R] /D << >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /MC0 5 0 R >> /XObject << /Im1 7 0 R >> >> >>",
            Stream($"/P << /MCID 1 >> BDC /OC /MC0 BDC /Figure << /MCID 0 >> BDC {drawing} EMC EMC EMC /P << /MCID 2 >> BDC 0 0 1 1 re f EMC"),
            "<< /Type /OCG /Name (Secret layer) >>",
            "<< /Type /StructTreeRoot /K [8 0 R 9 0 R 10 0 R] >>",
            Image("abcdefghijklmnop"),
            "<< /Type /StructElem /S /Figure /P 6 0 R /Pg 3 0 R /K 0 /Alt (Map of the hidden site) >>",
            "<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K 1 /ActualText (Around the hidden site) >>",
            "<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K 2 /Alt (Still here) >>");

        Assert.Equal(1, pdf.Layers[0].RemoveContent());

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "hidden site"));
        Assert.True(Holds(saved, "Still here"));
    }

    [Theory]
    [InlineData("/Span << /MCID 0 /ActualText (Layer words) >> BDC /OC /L BDC 0 0 1 1 re f EMC EMC", "")]
    [InlineData("/Span << /MCID 0 /ActualText (Layer words) >> BDC /F Do EMC", "/OC /L BDC 0 0 1 1 re f EMC")]
    [InlineData("/Span << /MCID 0 /ActualText (Layer words) >> BDC /G Do EMC", "/OC /L BDC 0 0 1 1 re f EMC")]
    public void WordsAroundContentOfARemovedLayerGo(string drawing, string form)
    {
        // /F is the form with the layer's content, /G a form that draws it.
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R /OCProperties << /OCGs [5 0 R] /D << >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R >> /XObject << /F 7 0 R /G 9 0 R >> >> >>",
            Stream(drawing),
            "<< /Type /OCG /Name (A) >>",
            "<< /Type /StructTreeRoot /K 8 0 R >>",
            Stream(form, "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /Properties << /L 5 0 R >> >>"),
            "<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K 0 /ActualText (Element words) >>",
            Stream("/F Do", "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /XObject << /F 7 0 R >> >>"));

        Assert.Equal(1, pdf.Layers[0].RemoveContent());

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Layer words"));
        Assert.False(Holds(saved, "Element words"));
    }

    [Fact]
    public void AFormThatTagsNameIsLedToItsRedactedCopy()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 7 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Fm0 5 0 R >> >> >>",
            Stream("/Fm0 Do"),
            Stream("/P << /MCID 0 >> BDC BT /F1 12 Tf 72 700 Td (Form secret) Tj ET EMC", FormEntries),
            Helvetica,
            "<< /Type /StructTreeRoot /K 8 0 R >>",
            "<< /Type /StructElem /S /P /P 7 0 R /Pg 3 0 R /K << /Type /MCR /Stm 5 0 R /Pg 3 0 R /MCID 0 >> >>");

        Redact(pdf, OverText);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Form secret"));
        PdfMarkedContentReference marked = Assert.IsType<PdfMarkedContentReference>(Assert.Single(saved.Structure.Root!.Children));
        PdfDictionary drawn = saved.Pages[0].Resources!.Get<PdfDictionary>("XObject")!.Entries.Select(e => e.Value.Resolve()).OfType<PdfStream>().Single().Dictionary;
        Assert.Same(drawn, marked.Stream!.Dictionary);
    }

    [Fact]
    public void AnElementOfARedactedFormThatLostNothingKeepsItsWords()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 7 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Fm0 5 0 R >> >> >>",
            Stream("/Fm0 Do"),
            Stream("/Figure << /MCID 0 >> BDC 0 0 10 10 re f EMC /P << /MCID 1 >> BDC BT /F1 12 Tf 72 700 Td (Form secret) Tj ET EMC", FormEntries),
            Helvetica,
            "<< /Type /StructTreeRoot /K [8 0 R 9 0 R] >>",
            "<< /Type /StructElem /S /Figure /P 7 0 R /Alt (Sales chart) /K << /Type /MCR /Stm 5 0 R /Pg 3 0 R /MCID 0 >> >>",
            "<< /Type /StructElem /S /P /P 7 0 R /Alt (The secret) /K << /Type /MCR /Stm 5 0 R /Pg 3 0 R /MCID 1 >> >>");

        Redact(pdf, OverText);

        using PdfDocument saved = Saved(pdf);
        Assert.True(Holds(saved, "Sales chart"));
        Assert.False(Holds(saved, "The secret"));
    }

    [Fact]
    public void FilesAndPronunciationOfRedactedContentGo()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> /Properties << /MC0 << /MCAF [9 0 R] >> >> >> >>",
            Stream("/P << /MCID 0 >> BDC /AF /MC0 BDC BT /F1 12 Tf 72 700 Td (Formula) Tj ET EMC EMC"),
            Helvetica,
            "<< /Type /StructTreeRoot /K 7 0 R >>",
            "<< /Type /StructElem /S /Formula /P 6 0 R /Pg 3 0 R /K 0 /AF [8 0 R] /Phoneme (spoken formula) >>",
            "<< /Type /Filespec /F (element.xml) /EF << /F 10 0 R >> >>",
            "<< /Type /Filespec /F (marked.xml) /EF << /F 11 0 R >> >>",
            Stream("element formula source", "/Type /EmbeddedFile"),
            Stream("marked formula source", "/Type /EmbeddedFile"));

        Redact(pdf, OverText);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "element formula source"));
        Assert.False(Holds(saved, "marked formula source"));
        Assert.False(Holds(saved, "spoken formula"));
    }

    [Fact]
    public void FilesOfTheElementsAboveRedactedContentGo()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            Stream("/TD << /MCID 0 >> BDC BT /F1 12 Tf 72 700 Td (Cell) Tj ET EMC"),
            Helvetica,
            "<< /Type /StructTreeRoot /K 7 0 R >>",
            "<< /Type /StructElem /S /Table /P 6 0 R /K 8 0 R /AF [10 0 R] >>",
            "<< /Type /StructElem /S /TR /P 7 0 R /K 9 0 R >>",
            "<< /Type /StructElem /S /TD /P 8 0 R /Pg 3 0 R /K 0 >>",
            "<< /Type /Filespec /F (table.csv) /EF << /F 11 0 R >> >>",
            Stream("table source", "/Type /EmbeddedFile"));

        Redact(pdf, OverText);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "table source"));
    }

    [Fact]
    public void AFormAnotherPageStillDrawsKeepsItsTagThere()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 8 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 7 0 R] /Count 2 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Fm0 5 0 R >> >> >>",
            Stream("/Fm0 Do"),
            Stream("/P << /MCID 0 >> BDC BT /F1 12 Tf 72 700 Td (Both pages) Tj ET EMC", FormEntries),
            Helvetica,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Fm0 5 0 R >> >> >>",
            "<< /Type /StructTreeRoot /K [9 0 R 10 0 R] >>",
            "<< /Type /StructElem /S /P /P 8 0 R /K << /Type /MCR /Stm 5 0 R /Pg 3 0 R /MCID 0 >> >>",
            "<< /Type /StructElem /S /P /P 8 0 R /K << /Type /MCR /Stm 5 0 R /Pg 7 0 R /MCID 0 >> >>");

        Redact(pdf, OverText);

        using PdfDocument saved = Saved(pdf);
        Assert.True(Holds(saved, "Both pages"));
        List<PdfStream> streams = [.. saved.Structure.Children.Select(e => Assert.IsType<PdfMarkedContentReference>(Assert.Single(e.Children)).Stream!)];
        Assert.NotSame(streams[0], streams[1]);
        Assert.DoesNotContain("Both", System.Text.Encoding.Latin1.GetString(streams[0].GetDecodedBytes()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PdfRedactImages.Pixels)]
    [InlineData(PdfRedactImages.Remove)]
    public void AnImageThatTagsNameDoesNotStay(PdfRedactImages images)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Im0 5 0 R >> >> >>",
            Stream("q 100 0 0 100 100 100 cm /Im0 Do Q"),
            Image("secretsecretsecr"),
            "<< /Type /StructTreeRoot /K 7 0 R >>",
            "<< /Type /StructElem /S /Figure /P 6 0 R /Pg 3 0 R /K << /Type /OBJR /Obj 5 0 R >> /Alt (A secret picture) >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(100, 100, 200, 200)));

        pdf.ApplyRedactions(new PdfRedactionOptions { Images = images });

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "secretsecretsecr"));
        Assert.False(Holds(saved, "A secret picture"));
    }

    private static void Redact(PdfDocument pdf, PdfRectangle area)
    {
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(area));
        pdf.ApplyRedactions();
    }
}
