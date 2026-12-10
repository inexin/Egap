using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>XSL-FO's masters for the last page and blank pages, and force-page-count, as laid out.</summary>
public sealed class XslFoPageMasterTests
{
    private static string Fo(int paragraphs, string force, string secondSequence = "") => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <fo:layout-master-set>
            <fo:simple-page-master master-name="normal" page-width="148mm" page-height="210mm" margin="10mm">
              <fo:region-body margin-top="15mm" margin-bottom="15mm"/><fo:region-before extent="10mm"/><fo:region-after extent="10mm"/>
            </fo:simple-page-master>
            <fo:simple-page-master master-name="last" page-width="148mm" page-height="210mm" margin="10mm">
              <fo:region-body margin-top="15mm" margin-bottom="15mm"/><fo:region-before extent="10mm" region-name="last-before"/><fo:region-after extent="10mm"/>
            </fo:simple-page-master>
            <fo:simple-page-master master-name="blank" page-width="148mm" page-height="210mm" margin="10mm">
              <fo:region-body margin-top="15mm" margin-bottom="15mm"/><fo:region-before extent="10mm" region-name="blank-before"/>
            </fo:simple-page-master>
            <fo:page-sequence-master master-name="seq">
              <fo:repeatable-page-master-alternatives>
                <fo:conditional-page-master-reference master-reference="blank" blank-or-not-blank="blank"/>
                <fo:conditional-page-master-reference master-reference="last" page-position="last"/>
                <fo:conditional-page-master-reference master-reference="normal"/>
              </fo:repeatable-page-master-alternatives>
            </fo:page-sequence-master>
          </fo:layout-master-set>
          <fo:page-sequence master-reference="seq" {force}>
            <fo:static-content flow-name="xsl-region-before"><fo:block>Normal</fo:block></fo:static-content>
            <fo:static-content flow-name="last-before"><fo:block>Last</fo:block></fo:static-content>
            <fo:static-content flow-name="blank-before"><fo:block>Blank</fo:block></fo:static-content>
            <fo:static-content flow-name="xsl-region-after"><fo:block>Foot</fo:block></fo:static-content>
            <fo:flow flow-name="xsl-region-body">{string.Concat(Enumerable.Range(0, paragraphs).Select(_ => "<fo:block break-after=\"page\">Text</fo:block>"))}<fo:block>End</fo:block></fo:flow>
          </fo:page-sequence>
          {secondSequence}
        </fo:root>
        """;

    private static List<(string Header, string Footer)> Pages(string fo)
    {
        Document document = XslFoFormat.Parse(fo, out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("blank pages", StringComparison.Ordinal) || w.Message.Contains("last page", StringComparison.Ordinal));
        return [.. document.Layout().Pages.Select(p => (Text(p, PageArea.Header), Text(p, PageArea.Footer)))];

        static string Text(PageLayout page, PageArea area) => string.Concat(page.Boxes.OfType<AreaBox>().Where(b => b.Area == area)
            .SelectMany(b => b.Descendants()).OfType<LineBox>().Select(l => l.Text)).Trim().Trim('\u200B');
    }

    [Fact]
    public void TheLastPageTakesTheLastMastersHeader()
    {
        List<(string Header, string Footer)> pages = Pages(Fo(2, ""));
        Assert.Equal(["Normal", "Normal", "Last"], pages.Select(p => p.Header));
        Assert.All(pages, p => Assert.Equal("Foot", p.Footer));
    }

    [Fact]
    public void ForcePageCountEvenAddsABlankPageWithTheBlankMaster()
    {
        List<(string Header, string Footer)> pages = Pages(Fo(2, "force-page-count=\"even\""));
        Assert.Equal(["Normal", "Normal", "Normal", "Blank"], pages.Select(p => p.Header));

        // The blank master has no region after: no footer on the blank page.
        Assert.Equal("", pages[3].Footer);
    }

    [Theory]
    [InlineData("even", 1, 2)]
    [InlineData("even", 2, 2)]
    [InlineData("odd", 1, 1)]
    [InlineData("odd", 2, 3)]
    [InlineData("end-on-even", 1, 2)]
    [InlineData("end-on-odd", 2, 3)]
    [InlineData("no-force", 2, 2)]
    public void ForcePageCountRoundsThePagesUp(string force, int pages, int laidOut)
    {
        Assert.Equal(laidOut, Pages(Fo(pages - 1, $"force-page-count=\"{force}\"")).Count);
    }

    [Fact]
    public void EachSequenceHasItsOwnLastPage()
    {
        string second = """
            <fo:page-sequence master-reference="seq">
              <fo:static-content flow-name="xsl-region-before"><fo:block>Second</fo:block></fo:static-content>
              <fo:flow flow-name="xsl-region-body"><fo:block>Short</fo:block></fo:flow>
            </fo:page-sequence>
            """;
        List<(string Header, string Footer)> pages = Pages(Fo(1, "", second));

        // The second sequence's only page is its last; its last master's region has no static content there.
        Assert.Equal(["Normal", "Last", ""], pages.Select(p => p.Header));
    }

    [Fact]
    public void LastAndBlankStoriesStayOutOfDocx()
    {
        Document document = XslFoFormat.Parse(Fo(2, "force-page-count=\"even\""));
        Assert.NotNull(document.Sections[0].HeadersFooters[HeaderFooterKind.HeaderLast]);
        using MemoryStream docx = new();
        DocxFormat.Save(document, docx);
        docx.Position = 0;
        Document read = DocxFormat.Load(docx);
        Assert.All(read.Sections, s => Assert.All(s.HeadersFooters, h => Assert.True(h.Kind <= HeaderFooterKind.FooterEven)));
    }
}
