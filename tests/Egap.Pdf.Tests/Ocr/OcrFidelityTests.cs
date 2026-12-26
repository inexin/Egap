using System.Text;

using Egami.Ocr;

using Egap.Pdf.Ocr;

namespace Egap.Pdf.Tests.Ocr;

/// <summary>The OCR text layer: its characters, where it lands, and what redoing it keeps.</summary>
public sealed class OcrFidelityTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>
    /// A 200 by 400 point page (400 by 400 when <paramref name="pageWidth"/> says so) turned by /Rotate, and an OCR page of
    /// one word, 40 to 80 across and 20 to 40 down: where its baseline starts and ends in user space.
    /// </summary>
    [Theory]
    [InlineData(90, 200, 400, 200, 40, 40, 40, 80)] // as shown
    [InlineData(90, 200, 200, 400, 40, 360, 80, 360)] // as stored
    [InlineData(270, 200, 400, 200, 160, 360, 160, 320)]
    [InlineData(270, 200, 200, 400, 40, 360, 80, 360)]
    [InlineData(180, 200, 200, 400, 160, 40, 120, 40)]
    [InlineData(90, 400, 400, 400, 40, 40, 40, 80)] // a square page counts as shown
    [InlineData(90, 200, 300, 300, 26.667, 53.333, 26.667, 106.667)] // and so does a square OCR page
    [InlineData(0, 200, 200, 400, 40, 360, 80, 360)]
    public void OcrFileWordsLandWhereTheTurnedPageShowsThem(int rotate, int pageWidth, int width, int height, double x0, double y0, double x1, double y1)
    {
        string hocr = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"<html><body><div class='ocr_page' title='bbox 0 0 {width} {height}'><span class='ocr_line' title='bbox 40 20 80 40'><span class='ocrx_word' title='bbox 40 20 80 40'>Word</span></span></div></body></html>");
        string alto = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"<alto><Layout><Page WIDTH='{width}' HEIGHT='{height}'><PrintSpace><TextBlock><TextLine><String CONTENT='Word' HPOS='40' VPOS='20' WIDTH='40' HEIGHT='20'/></TextLine></TextBlock></PrintSpace></Page></Layout></alto>");
        foreach ((string file, bool isAlto) in new[] { (hocr, false), (alto, true) })
        {
            using PdfDocument pdf = PdfDocument.Create();
            PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, pageWidth, 400));
            page.Rotate = rotate;
            using MemoryStream input = new(Encoding.UTF8.GetBytes(file));

            Assert.Equal(1, isAlto ? PdfOcrLayer.AddAlto(page, input) : PdfOcrLayer.AddHocr(page, input));

            IReadOnlyList<PdfTextGlyph> glyphs = page.GetText().Glyphs;
            Assert.Equal(x0, glyphs[0].Origin.X, 0.01);
            Assert.Equal(y0, glyphs[0].Origin.Y, 0.01);
            Assert.Equal(x1, glyphs[^1].End.X, 0.01);
            Assert.Equal(y1, glyphs[^1].End.Y, 0.01);
        }
    }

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
