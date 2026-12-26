using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Pages;

/// <summary>That pages brought over a second time link to each other and share their fields as the first ones do.</summary>
public sealed class ImportAgainTests
{
    [Fact]
    public void ASecondImportLinksItsOwnPagesAndKeepsOneField()
    {
        using PdfDocument source = Build(
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Annots [5 0 R 6 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /Annots [8 0 R] >>",
            "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /Dest [4 0 R /Fit] >>",
            "<< /Type /Annot /Subtype /Widget /Rect [20 0 30 10] /Parent 7 0 R /P 3 0 R >>",
            "<< /FT /Tx /T (name) /Kids [6 0 R 8 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Rect [20 0 30 10] /Parent 7 0 R /P 4 0 R >>");
        using PdfDocument target = PdfDocument.Create();

        target.Pages.Import(source);
        target.Pages.Import(source);

        PdfLinkAnnotation link = Assert.IsType<PdfLinkAnnotation>(target.Pages[2].Annotations[0]);
        Assert.Equal(3, link.Destination!.GetPageIndex(target));
        Assert.Equal(["name", "name_2"], target.Form.Select(f => f.FullName));
    }
}
