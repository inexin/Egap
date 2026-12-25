using Egap.Pdf;

namespace Egap.Cli.Tests;

/// <summary><c>redact --rect</c> measures its area on the page as a viewer shows it.</summary>
public sealed class RedactAreaTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    // The word starts at 200,300 in user space; each area covers user space 195..260 by 290..320, on a crop box of
    // 50,100..650,850.
    [Theory]
    [InlineData(0, 1.0, "1:145pt,190pt,65pt,30pt")]
    [InlineData(90, 1.0, "1:190pt,390pt,30pt,65pt")]
    [InlineData(180, 1.0, "1:390pt,530pt,65pt,30pt")]
    [InlineData(270, 1.0, "1:530pt,145pt,30pt,65pt")]
    [InlineData(0, 2.0, "1:290pt,380pt,130pt,60pt")]
    public void TheAreaIsMeasuredOnThePageAsShown(int rotate, double userUnit, string area)
    {
        using (PdfDocument document = PdfDocument.Create())
        {
            PdfPage page = document.Pages.AddBlank(new PdfRectangle(0, 0, 700, 900));
            page.CropBox = new PdfRectangle(50, 100, 650, 850);
            page.Rotate = rotate;
            page.UserUnit = userUnit;
            page.Resources = new PdfDictionary
            {
                ["Font"] = new PdfDictionary
                {
                    ["F1"] = new PdfDictionary { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") },
                },
            };
            page.AddContent("BT /F1 12 Tf 200 300 Td (SECRET) Tj ET BT /F1 12 Tf 200 500 Td (KEPT) Tj ET"u8);
            document.Save(_tool.PathOf("a.pdf"));
        }

        ToolRun run = _tool.Run("redact", "a.pdf", "--rect", area, "-o", "out.pdf");

        Assert.Equal(ExitCodes.Success, run.Code);
        using PdfDocument redacted = PdfDocument.Open(_tool.PathOf("out.pdf"));
        string text = redacted.Pages[0].ExtractText();
        Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
        Assert.Contains("KEPT", text, StringComparison.Ordinal);
    }
}
