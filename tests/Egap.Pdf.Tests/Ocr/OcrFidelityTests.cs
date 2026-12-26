using System.Text;

using Egami.Ocr;

using Egap.Pdf.Ocr;

namespace Egap.Pdf.Tests.Ocr;

/// <summary>The OCR text layer: its characters, where it lands, and what redoing it keeps.</summary>
public sealed class OcrFidelityTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed class FailingEngine : IOcrEngine
    {
        public OcrEngineInfo Info { get; } = new("failing");

        public Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("The engine is not available.");
        }
    }

    [Theory]
    [InlineData("\U00020BB7\u91CE\u5BB6")]
    [InlineData("a\U0001F600b \U0001D49C\U0001F600")]
    public void CharactersPastTheBasicPlaneReadBack(string word)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();

        Add(page, word);
        Add(page, "\U0002000B");

        using PdfDocument back = Reopen(pdf);
        string text = back.Pages[0].ExtractText();
        Assert.Contains(word, text, StringComparison.Ordinal);
        Assert.Contains("\U0002000B", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BT /Helv 12 Tf 72 700 Td 3 Tr (hidden) Tj 0 Tr (shown) Tj ET")]
    [InlineData("BT /Helv 12 Tf 72 700 Td 3 Tr [(hid) -250 (den)] TJ 0 Tr (shown) Tj ET")]
    [InlineData("BT /Helv 12 Tf 14 TL 72 700 Td 3 Tr (a) ' 0 Tr (shown) ' ET")]
    [InlineData("BT /Helv 12 Tf 14 TL 72 700 Td 3 Tr (hidden) ' 0 Tr (shown) Tj ET")]
    [InlineData("BT /Helv 12 Tf 14 TL 72 700 Td 3 Tr 5 2 (a b) \" 0 Tr (shown) ' ET")]
    public void RemovingInvisibleTextLeavesTheRestWhereItWas(string content)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary
        {
            ["Font"] = new PdfDictionary { ["Helv"] = pdf.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") }) },
        };
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));
        PdfRectangle before = Shown(page);

        Assert.True(InvisibleTextRemover.Remove(page) > 0);

        PdfRectangle after = Shown(page);
        Assert.Equal(before.Left, after.Left, 2);
        Assert.Equal(before.Bottom, after.Bottom, 2);
        Assert.Equal("shown", page.ExtractText().Replace(" ", "", StringComparison.Ordinal).Trim());
    }

    [Fact]
    public async Task APageTheEngineFailsOnKeepsItsOldLayer()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        Add(page, "kept");

        PdfOcrReport report = await PdfOcr.MakeSearchableAsync(pdf, new FailingEngine(), new PdfOcrOptions { Mode = PdfOcrMode.Redo, StopOnError = false }, Cancel);

        Assert.Equal(PdfOcrPageStatus.Failed, report.Pages[0].Status);
        Assert.Contains("kept", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("q 2 0 0 2 0 0 cm")]
    [InlineData("q 2 0 0 2 0 0 cm q 1 0 0 1 9 9 cm")]
    [InlineData("Q q 2 0 0 2 0 0 cm")]
    public void TheLayerStartsFromACleanStateAfterContentThatLeavesStatesSaved(string content)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));

        Add(page, "placed");

        PdfRectangle box = page.GetText().Lines[0].Words[0].Box;
        Assert.Equal(100, box.Left, 1);
        Assert.InRange(box.Bottom, 95, 105);
    }

    private static void Add(PdfPage page, string word)
    {
        PdfOcrLayer.AddLines(page, [new PdfOcrLine([new PdfOcrWord(word, new PdfRectangle(100, 100, 200, 120))])]);
    }

    private static PdfRectangle Shown(PdfPage page)
    {
        return page.GetText().Glyphs.Single(g => g.Text == "s").Box;
    }

    private static PdfDocument Reopen(PdfDocument pdf)
    {
        using MemoryStream saved = new();
        pdf.Save(saved);
        return PdfDocument.Open(saved.ToArray());
    }
}
