using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.PdfA;

/// <summary>Conversion of forms whose values cannot be read, and PDF/X forms no /XObject entry names.</summary>
public sealed class PdfAValueTests
{
    [Fact]
    public void AValueThatCannotBeDecodedKeepsTheAppearanceTheWidgetHas()
    {
        string filters = string.Concat(Enumerable.Repeat("/ASCIIHexDecode ", 33));
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /NeedAppearances true /Fields [4 0 R] /DR << /Font << /F1 7 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>",
            "<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (a) /V 6 0 R /DA (/F1 10 Tf 0 g) /Rect [10 10 99 30] /AP << /N 5 0 R >> /P 3 0 R /F 4 >>",
            Stream("0 0 50 10 re f", "/Type /XObject /Subtype /Form /BBox [0 0 89 20] /Resources << >>"),
            Stream("61>", $"/Filter [{filters}]"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        Assert.False(pdf.Form.NeedAppearances);
    }

    [Theory]
    [InlineData("/G gs 0 0 9 9 re f", "<< /ExtGState << /G << /SMask << /S /Luminosity /G 5 0 R >> >> >> >>", "")]
    [InlineData("", "<< >>", "/Annots [<< /Type /Annot /Subtype /Link /F 4 /Rect [0 0 9 9] /AP << /N 5 0 R >> >>]")]
    public void AReferenceFormNoXObjectEntryNamesIsReported(string content, string resources, string annotations)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>",
            $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources {resources} {annotations} >>",
            Stream(content),
            Stream("0 0 5 5 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Group << /S /Transparency /CS /DeviceGray >> /Ref << /F (other.pdf) /Page 0 >>"));

        Assert.Contains(PdfXConverter.Check(pdf, PdfXConformance.PdfX4, TestContext.Current.CancellationToken).Issues, i => i.Clause == "ExternalContent");
        PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: TestContext.Current.CancellationToken);
        Assert.DoesNotContain(PdfXConverter.Check(pdf, PdfXConformance.PdfX4, TestContext.Current.CancellationToken).Issues, i => i.Clause == "ExternalContent");
    }
}
