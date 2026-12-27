namespace Egap.Pdf.Tests.Print;

/// <summary>Where PDF/X looks for actions.</summary>
public sealed class PdfXActionTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ANextArrayThatHoldsItselfEnds(int times)
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfArray chained = [];
        PdfReference reference = pdf.Objects.Add(chained);
        for (int i = 0; i < times; i++)
        {
            chained.Add(reference);
        }

        pdf.Catalog["OpenAction"] = new PdfDictionary { ["S"] = PdfName.Get("GoTo"), ["Next"] = reference };

        Bounded.Ends(() => PdfXConverter.Check(pdf, PdfXConformance.PdfX4));
    }
}
