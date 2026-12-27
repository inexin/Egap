namespace Egap.Pdf.Tests.Print;

/// <summary>Where PDF/X looks for actions.</summary>
public sealed class PdfXActionTests
{
    [Fact]
    public void TheActionsOfOutlineItemsAreRemoved()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfDictionary script = new() { ["S"] = PdfName.Get("JavaScript"), ["JS"] = PdfString.FromText("app.alert(1)") };
        PdfDictionary child = new() { ["Title"] = PdfString.FromText("Child"), ["A"] = script };
        PdfDictionary item = new() { ["Title"] = PdfString.FromText("Item"), ["First"] = pdf.Objects.Add(child) };
        PdfReference first = pdf.Objects.Add(item);
        item["Next"] = first;
        pdf.Catalog["Outlines"] = pdf.Objects.Add(new PdfDictionary { ["First"] = first });

        Assert.Contains(PdfXConverter.Check(pdf, PdfXConformance.PdfX4, TestContext.Current.CancellationToken).Issues, i => i.Clause == "Actions");
        PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(child.ContainsKey("A"));
    }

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
