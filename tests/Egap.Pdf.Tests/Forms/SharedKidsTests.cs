using System.Globalization;

using Egap.Pdf.Forms;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Forms;

/// <summary>Many fields that list one long /Kids array of widgets.</summary>
public sealed class SharedKidsTests
{
    [Theory]
    [InlineData("reset")]
    [InlineData("flatten")]
    [InlineData("pdfa")]
    [InlineData("pdfx")]
    public void SharedWidgetsAreDrawnOnce(string pass)
    {
        const int fields = 30;
        const int widgets = 40;
        List<string> objects =
        [
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /NeedAppearances true /Fields [{Refs(5, fields)}] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            $"<< /Type /Page /Parent 2 0 R /Annots [{Refs(5 + fields, widgets)}] >>",
            $"[{Refs(5 + fields, widgets)}]",
        ];
        objects.AddRange(Enumerable.Range(0, fields).Select(i => $"<< /FT /Tx /T (f{i}) /V (value) /DV (other) /DA (/Helv 10 Tf 0 g) /Kids 4 0 R >>"));
        objects.AddRange(Enumerable.Repeat("<< /Type /Annot /Subtype /Widget /Rect [10 10 90 30] >>", widgets));
        using PdfDocument pdf = Build([.. objects]);
        int before = pdf.Objects.Count;

        switch (pass)
        {
            case "reset":
                pdf.Form.Reset();
                break;
            case "flatten":
                pdf.Form.Flatten();
                break;
            case "pdfa":
                PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);
                break;
            default:
                PdfXConverter.Convert(pdf, PdfXConformance.PdfX4);
                break;
        }

        // A conversion adds objects of its own; drawing each field's copy of the widgets would add over a thousand.
        Assert.InRange(pdf.Objects.Count - before, 1, 10 * widgets);
    }

    [Fact]
    public void FieldsThatAreWidgetsListTheSharedArrayOnce()
    {
        const int count = 500;
        string kids = string.Concat(Enumerable.Repeat("<< /Subtype /Widget /Rect [0 0 1 1] >> ", 2_000));
        List<string> objects =
        [
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{Refs(4, count)}] >> >>",
            "<< /Type /Pages /Kids [] /Count 0 >>",
            $"[{kids}]",
        ];
        objects.AddRange(Enumerable.Range(0, count).Select(i => $"<< /Subtype /Widget /FT /Tx /T (f{i}) /Rect [0 0 1 1] /Kids 3 0 R >>"));
        using PdfDocument pdf = Build([.. objects]);
        PdfArray list = (PdfArray)((PdfDictionary)pdf.Catalog.Get("AcroForm")!).Get("Fields")!;
        WidgetFields known = new(pdf);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++)
        {
            Assert.NotNull(PdfField.ForWidget((PdfDictionary)list.Get(i)!, (PdfReference)list[i], pdf, known));
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 8_000_000, allocated.ToString(CultureInfo.InvariantCulture));
    }

    private static string Refs(int first, int count) => string.Join(' ', Enumerable.Range(first, count).Select(i => $"{i} 0 R"));
}
