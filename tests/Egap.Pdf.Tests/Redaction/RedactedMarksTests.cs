using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>What a redacted image and element keep, and what a run with nothing to redact leaves alone.</summary>
public sealed class RedactedMarksTests
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    [Fact]
    public void ARedactedImageStaysOnItsLayer()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /OFF [5 0 R] >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Im0 6 0 R >> >> >>",
            Stream("q 100 0 0 100 100 100 cm /Im0 Do Q"),
            "<< /Type /OCG /Name (Hidden) >>",
            Stream("abcdefghijklmnop", "/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8 /OC 5 0 R /Intent /Perceptual"));
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(100, 100, 150, 150)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        PdfDictionary image = saved.Pages[0].Resources!.Get<PdfDictionary>("XObject")!.Entries.Select(e => e.Value.Resolve()).OfType<PdfStream>().Single().Dictionary;
        Assert.Equal("Hidden", image.Get<PdfDictionary>("OC")?.GetText("Name"));
        Assert.Equal("Perceptual", image.GetName("Intent")?.Value);
    }

    [Fact]
    public void TheTitleOfARedactedElementGoes()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 6 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            Stream("/H1 << /MCID 0 >> BDC BT /F1 12 Tf 72 700 Td (Salary) Tj ET EMC /P << /MCID 1 >> BDC BT /F1 12 Tf 72 100 Td (Other) Tj ET EMC"),
            Helvetica,
            "<< /Type /StructTreeRoot /K [7 0 R 8 0 R] >>",
            "<< /Type /StructElem /S /H1 /P 6 0 R /Pg 3 0 R /K 0 /T (Salary of a person) >>",
            "<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K 1 /T (Untouched title) >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(60, 690, 400, 720)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Salary of a person"));
        Assert.True(Holds(saved, "Untouched title"));
    }

    [Fact]
    public void WithNothingToRedactAnIncrementalSaveStaysOne()
    {
        using PdfDocument built = Page("BT /F1 12 Tf 72 700 Td (Text) Tj ET");
        using MemoryStream first = new();
        built.Save(first);
        byte[] original = first.ToArray();
        using PdfDocument pdf = PdfDocument.Open(original);

        Assert.Equal(0, pdf.ApplyRedactions().Annotations);

        using MemoryStream output = new();
        pdf.Save(output, new PdfSaveOptions { Mode = PdfSaveMode.Incremental });
        Assert.True(output.ToArray().AsSpan().StartsWith(original));
    }
}
