using System.Text;

namespace Egap.Pdf.Tests.Cleanup;

/// <summary>Which pages blank page removal keeps: those with something to see.</summary>
public sealed class BlankPageTests
{
    private static PdfDocument Page(string content, string? annotation = null, int flags = 4)
    {
        PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 612, 792));
        PdfDictionary font = new() { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") };
        page.AddResource("Font", pdf.Objects.Add(font));
        string name = ((PdfDictionary)page.Resources!.Get<PdfDictionary>("Font")!).Keys.Single().Value;
        page.AddContent(Encoding.ASCII.GetBytes(content.Replace("/F ", $"/{name} ", StringComparison.Ordinal)));
        if (annotation is not null)
        {
            page.Dictionary["Annots"] = new PdfArray
            {
                pdf.Objects.Add(new PdfDictionary
                {
                    ["Type"] = PdfName.Get("Annot"),
                    ["Subtype"] = PdfName.Get(annotation),
                    ["F"] = new PdfInteger(flags),
                    ["Rect"] = new PdfArray { new PdfInteger(10), new PdfInteger(10), new PdfInteger(100), new PdfInteger(40) },
                }),
            };
        }

        pdf.Pages.AddBlank();
        return pdf;
    }

    [Theory]
    [InlineData("BT /F 12 Tf 200 400 Td (Appendix B) Tj ET", null, 4, false)]
    [InlineData("0 0 0 0 k", "Stamp", 4, false)]
    [InlineData("", "Widget", 4, false)]
    [InlineData("", "Text", 0, false)]
    [InlineData("", "Link", 4, true)]
    [InlineData("", "Square", 2, true)]
    [InlineData("BT 3 Tr /F 12 Tf 200 400 Td (Appendix B) Tj ET", null, 4, true)]
    [InlineData("1 g BT /F 12 Tf 200 400 Td (Appendix B) Tj ET", null, 4, true)]
    public void APageWithSomethingToSeeStays(string content, string? annotation, int flags, bool blank)
    {
        using PdfDocument pdf = Page(content, annotation, flags);

        IReadOnlyList<int> removed = pdf.RemoveBlankPages(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(blank ? [1, 2] : [2], removed);
    }
}
