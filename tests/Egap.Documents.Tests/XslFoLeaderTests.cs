using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary>fo:leader with leader-pattern="use-content", drawn by the layout.</summary>
public sealed class XslFoLeaderTests
{
    private static string Text(string block)
    {
        Document document = XslFoFormat.Parse($"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="250pt" page-height="150pt" margin="10pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">{block}</fo:flow></fo:page-sequence>
            </fo:root>
            """, out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("own content", StringComparison.Ordinal));
        using MemoryStream pdf = new();
        document.SaveAsPdf(pdf, new PdfExportOptions { Layout = new LayoutOptions { Fonts = FontSettings.Portable } });
        using PdfDocument read = PdfDocument.Open(pdf.ToArray());
        return string.Concat(read.Pages[0].GetText().Glyphs.Select(g => g.Text)).Replace("\u200B", "", StringComparison.Ordinal);
    }

    [Fact]
    public void AFillingLeaderRepeatsItsContent()
    {
        string text = Text("""<fo:block text-align-last="justify">One<fo:leader leader-pattern="use-content">-*</fo:leader>7</fo:block>""");
        Assert.Matches(@"^One(-\*){8,}-?7$", text.Replace(" ", "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(".", '.')]
    [InlineData("_", '_')]
    public void ContentOfOneLeaderCharacterIsThatLeader(string content, char drawn)
    {
        string text = Text($"""<fo:block text-align-last="justify">One<fo:leader leader-pattern="use-content">{content}</fo:leader>7</fo:block>""");
        Assert.True(text.Count(c => c == drawn) > 20);
    }

    [Fact]
    public void ALeaderOfASetLengthRepeatsItsContentToThatLength()
    {
        string text = Text("""<fo:block>A<fo:leader leader-pattern="use-content" leader-length="60pt">=</fo:leader>B</fo:block>""");
        Assert.InRange(text.Count(c => c == '='), 5, 20);
    }
}
