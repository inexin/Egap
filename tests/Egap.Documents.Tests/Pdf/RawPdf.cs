using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>One-page documents from content stream text, for tests that need exact operators.</summary>
internal static class RawPdf
{
    /// <summary>A page running <paramref name="content"/>, with Helvetica as <c>/F1</c>.</summary>
    public static PdfDocument Page(string content, double width = 612, double height = 792)
    {
        PdfDocument pdf = PdfDocument.Create();
        PdfReference font = pdf.Objects.Add(Font("Helvetica"));
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, width, height));
        page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
        page.SetContent(PdfContent.Parse(System.Text.Encoding.Latin1.GetBytes(content)));
        return pdf;
    }

    public static PdfDictionary Font(string baseFont)
    {
        return new() { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get(baseFont), ["Encoding"] = PdfName.Get("WinAnsiEncoding") };
    }
}
