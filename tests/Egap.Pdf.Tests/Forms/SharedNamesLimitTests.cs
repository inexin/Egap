using System.Globalization;
using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Forms;

/// <summary>Limits on what many fields or replies share, and field lists that follow edits wherever the form is written.</summary>
public sealed class SharedNamesLimitTests
{
    [Fact]
    public void ImportDrawsAWidgetListThatFieldsShareOnlySoOftenAgain()
    {
        const int fields = 30, widgets = 4000;
        List<string> objects =
        [
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{string.Concat(Enumerable.Range(0, fields).Select(i => $"<< /FT /Tx /T (f{i}) /Kids 4 0 R >> "))}] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>",
            "<< /Type /Page /Parent 2 0 R >>",
            "[" + string.Concat(Enumerable.Range(0, widgets).Select(i => $"{5 + i} 0 R ")) + "]",
        ];
        objects.AddRange(Enumerable.Range(0, widgets).Select(_ => "<< /Type /Annot /Subtype /Widget /Rect [0 0 0 0] >>"));
        using PdfDocument pdf = Build([.. objects]);
        PdfFormData data = new();
        IList<PdfFormValue> record = data.Fields;
        for (int i = 0; i < fields; i++)
        {
            record.Add(new PdfFormValue($"f{i}", "x"));
        }

        PdfFormImportResult result = pdf.Form.ImportData(data);

        // The first field draws the list, and 25 more draw it again.
        Assert.Equal(26, result.Filled.Count);
        Assert.Equal(4, result.Rejected.Count);
    }

    [Fact]
    public void RepliesPastWhatTheirNamesMayComeToAreNotExported()
    {
        const int replies = 800;
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>",
            $"<< /Type /Page /Parent 2 0 R /Annots [{string.Concat(Enumerable.Range(0, replies).Select(i => $"{5 + i} 0 R "))}] >>",
            $"<< /Type /Annot /Subtype /Link /NM ({new string('n', 100_000)}) /Rect [0 0 1 1] >>",
        ];
        objects.AddRange(Enumerable.Range(0, replies).Select(_ => "<< /Type /Annot /Subtype /Text /Rect [0 0 9 9] /IRT 4 0 R >>"));
        using PdfDocument pdf = Build([.. objects]);

        PdfFormData data = pdf.ExportComments();

        Assert.Equal((64 << 20) / 100_000, data.Comments.Count);
    }

    [Fact]
    public void AFieldListInADirectCatalogFollowsAnEdit()
    {
        const int kids = 40;
        string names = string.Concat(Enumerable.Range(0, kids).Select(i => $"<< /FT /Tx /T (k{i}) >> "));
        StringBuilder file = new("%PDF-1.7\n");
        int pages = file.Length;
        file.Append("2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n");
        int xref = file.Length;
        file.Append(CultureInfo.InvariantCulture, $"xref\n0 1\n0000000000 65535 f\r\n2 1\n{pages:D10} 00000 n\r\n");
        file.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 3 /Root << /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [<< /T (a) /Kids [{names}] >>] >> >> >>\nstartxref\n{xref}\n%%EOF\n");
        using PdfDocument pdf = PdfDocument.Open(Encoding.Latin1.GetBytes(file.ToString()));
        Assert.Equal(kids, pdf.Form.GetTerminalFields().Count);

        PdfDictionary parent = (PdfDictionary)pdf.Catalog.Get<PdfDictionary>("AcroForm")!.Get<PdfArray>("Fields")![0];
        parent.Get<PdfArray>("Kids")!.RemoveAt(0);

        Assert.Equal(kids - 1, pdf.Form.GetTerminalFields().Count);
    }
}
