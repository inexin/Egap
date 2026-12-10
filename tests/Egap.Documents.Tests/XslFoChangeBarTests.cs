using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>fo:change-bar-begin and fo:change-bar-end, kept as bars beside the paragraphs between them.</summary>
public sealed class XslFoChangeBarTests
{
    private static Document Parse(string flow, out IReadOnlyList<ConversionWarning> warnings) => XslFoFormat.Parse($"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="250pt" page-height="250pt" margin="20pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
          <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>
        </fo:root>
        """, out warnings);

    [Fact]
    public void TheParagraphsBetweenBeginAndEndCarryTheBar()
    {
        Document document = Parse("""
            <fo:block>Before</fo:block>
            <fo:block><fo:change-bar-begin change-bar-class="a" change-bar-style="solid" change-bar-color="red" change-bar-width="2pt" change-bar-placement="end"/>One</fo:block>
            <fo:block>Two<fo:change-bar-end change-bar-class="a"/></fo:block>
            <fo:block>After</fo:block>
            """, out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("Change bars", StringComparison.Ordinal));
        Paragraph[] paragraphs = [.. document.Sections[0].Body.Blocks.OfType<Paragraph>()];
        Assert.Equal([false, true, true, false], paragraphs.Select(p => document.ChangeBars!.ContainsKey(p)));
        ChangeBar bar = document.ChangeBars![paragraphs[1]].Single();
        Assert.Equal(2, bar.Width);
        Assert.Equal("end", bar.Placement);
        Assert.Equal(255, bar.Color.R);

        // The layout draws them: the page still lays out and renders.
        Assert.NotNull(document.Layout().Pages[0].Render(1));
    }

    [Fact]
    public void BarsOfStyleNoneAreNotDrawn()
    {
        Document document = Parse("""<fo:block><fo:change-bar-begin change-bar-class="a"/>One<fo:change-bar-end change-bar-class="a"/></fo:block>""", out _);
        Assert.Null(document.ChangeBars);
    }
}
