using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>XSL-FO's footnote separator: none unless the page sequence gives xsl-footnote-separator content.</summary>
public sealed class XslFoNoteSeparatorTests
{
    private static string Fo(string separator) => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="300pt" page-height="200pt" margin="20pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
          <fo:page-sequence master-reference="p">{separator}
            <fo:flow flow-name="xsl-region-body"><fo:block>Text<fo:footnote><fo:inline>1</fo:inline><fo:footnote-body><fo:block>Note</fo:block></fo:footnote-body></fo:footnote></fo:block></fo:flow>
          </fo:page-sequence>
        </fo:root>
        """;

    private static AreaBox Notes(string fo) => XslFoFormat.Parse(fo).Layout().Pages[0].Boxes.OfType<AreaBox>().Single(b => b.Area == PageArea.Notes);

    [Fact]
    public void WithoutASeparatorNothingIsDrawnAboveTheNotes()
    {
        AreaBox notes = Notes(Fo(""));
        Assert.NotNull(notes.Node);
        Assert.Equal("Note", string.Concat(notes.Descendants().OfType<LineBox>().Select(l => l.Text)).Trim().TrimStart('1').Trim());
    }

    [Fact]
    public void TheSeparatorsContentIsLaidOutAboveTheNotes()
    {
        AreaBox notes = Notes(Fo("""<fo:static-content flow-name="xsl-footnote-separator"><fo:block>SEPARATOR</fo:block></fo:static-content>"""));
        List<LineBox> lines = [.. notes.Descendants().OfType<LineBox>()];
        Assert.Equal("SEPARATOR", lines[0].Text.Trim());
        Assert.True(lines[^1].Bounds.Y > lines[0].Bounds.Bottom - 0.01);
    }

    [Fact]
    public void DocxKeepsWordsSeparator()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("Text").AddFootnote("Note");
        AreaBox notes = document.Layout().Pages[0].Boxes.OfType<AreaBox>().Single(b => b.Area == PageArea.Notes);
        Assert.Null(notes.Node);
    }
}
