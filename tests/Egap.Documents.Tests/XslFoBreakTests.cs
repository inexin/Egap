using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>What XSL-FO repeats, omits or keeps where tables and blocks break across pages.</summary>
public sealed class XslFoBreakTests
{
    private static string Page(string flow) => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="200pt" page-height="200pt" margin="10pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
          <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>
        </fo:root>
        """;

    private static string Table(string attributes) => Page($"""
        <fo:table {attributes}><fo:table-column column-width="150pt"/>
          <fo:table-header><fo:table-row><fo:table-cell><fo:block>HEAD</fo:block></fo:table-cell></fo:table-row></fo:table-header>
          <fo:table-footer><fo:table-row><fo:table-cell><fo:block>FOOT</fo:block></fo:table-cell></fo:table-row></fo:table-footer>
          <fo:table-body>{string.Concat(Enumerable.Range(1, 30).Select(i => $"<fo:table-row><fo:table-cell><fo:block>Row {i}</fo:block></fo:table-cell></fo:table-row>"))}</fo:table-body>
        </fo:table>
        """);

    private static List<List<string>> Lines(string fo, out IReadOnlyList<ConversionWarning> warnings)
    {
        Document document = XslFoFormat.Parse(fo, out warnings);
        return [.. document.Layout().Pages.Select(p => p.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().Select(l => l.Text.Trim().Trim('\u200B')).Where(t => t.Length > 0).ToList())];
    }

    [Fact]
    public void HeadersAndFootersRepeatOnEveryPage()
    {
        List<List<string>> pages = Lines(Table(""), out _);
        Assert.True(pages.Count > 1);
        Assert.All(pages, p => Assert.Equal("HEAD", p[0]));
        Assert.All(pages, p => Assert.Equal("FOOT", p[^1]));
    }

    [Fact]
    public void OmittedAtBreaksTheyStandOnceAtTheTablesEnds()
    {
        List<List<string>> pages = Lines(Table("""table-omit-header-at-break="true" table-omit-footer-at-break="true" """), out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("omitted", StringComparison.Ordinal));
        Assert.True(pages.Count > 1);
        Assert.Equal(1, pages.Sum(p => p.Count(l => l == "HEAD")));
        Assert.Equal(1, pages.Sum(p => p.Count(l => l == "FOOT")));
        Assert.Equal("HEAD", pages[0][0]);
        Assert.Equal("FOOT", pages[^1][^1]);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("""border-before-width.conditionality="retain" border-after-width.conditionality="retain" """, true)]
    [InlineData("""padding-before.conditionality="retain" padding-after.conditionality="retain" """, true)]
    public void BordersAreKeptAtBreaksOnlyWhenRetained(string attributes, bool kept)
    {
        string text = string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet. ", 60));
        Document document = XslFoFormat.Parse(Page($"""<fo:block border="2pt solid red" padding="4pt" {attributes}>{text}</fo:block>"""));
        Paragraph paragraph = document.Sections[0].Body.Blocks.OfType<Paragraph>().First();
        Assert.Equal(kept, paragraph.RetainedBorders is (true, true, _));
        DocumentLayout layout = document.Layout();
        Assert.True(layout.Pages.Count > 1, $"pages {layout.Pages.Count}");

        // A kept border's room is left at the break: the first part ends above the column's foot, the next starts lower.
        ParagraphBox first = layout.Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<ParagraphBox>().Last(b => b.Paragraph == paragraph);
        ParagraphBox second = layout.Pages[1].Boxes.SelectMany(b => b.Descendants()).OfType<ParagraphBox>().First(b => b.Paragraph == paragraph);
        Assert.True(first.Continues, "first continues");
        Assert.True(second.IsContinuation, "second continued");
        Assert.Equal(kept, second.Bounds.Y > 10 + 5.9);
    }

    [Theory]
    [InlineData("", 10)]
    [InlineData("""space-before.conditionality="retain" """, 50)]
    public void SpaceBeforeIsDroppedAtThePageTopUnlessRetained(string attributes, double top)
    {
        Document document = XslFoFormat.Parse(Page($"""<fo:block>First</fo:block><fo:block break-before="page" space-before="40pt" {attributes}>Second</fo:block>"""));
        PageLayout second = document.Layout().Pages[1];
        LineBox line = second.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First(l => l.Text.Contains("Second", StringComparison.Ordinal));
        Assert.Equal(top, line.Bounds.Y, 1);
    }

    [Fact]
    public void WordDocumentsKeepTheirSpaceBeforeAtThePageTop()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("First");
        Paragraph second = body.AddParagraph("Second");
        second.Format.PageBreakBefore = true;
        second.Format.SpaceBefore = 40;
        LineBox line = document.Layout().Pages[1].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First();
        Assert.True(line.Bounds.Y > 72 + 39);
    }

    [Fact]
    public void CitationsOfTheLastPageCiteWhereTheElementEnds()
    {
        string paragraphs = string.Concat(Enumerable.Range(0, 20).Select(i => $"<fo:block>Para {i} {string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet. ", 6))}</fo:block>"));
        Document document = XslFoFormat.Parse(Page($"""
            <fo:block>From <fo:page-number-citation ref-id="ch"/> to <fo:page-number-citation-last ref-id="ch"/>.</fo:block>
            <fo:block id="ch">{paragraphs}</fo:block><fo:block>After</fo:block>
            """), out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain(warnings, w => w.Message.Contains("last page", StringComparison.Ordinal));
        DocumentLayout layout = document.Layout();
        int last = layout.Pages.Last(p => p.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().Any(l => l.Text.Contains("Para 19", StringComparison.Ordinal))).Index + 1;
        Assert.True(last > 2);
        string first = layout.Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First(l => l.Text.Contains("From", StringComparison.Ordinal)).Text;
        Assert.StartsWith($"From 1 to {last}.", first.Trim(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""keep-together.within-line="always" """)]
    [InlineData("""wrap-option="no-wrap" """)]
    public void TextKeptWithinALineDoesNotBreak(string attributes)
    {
        Document document = XslFoFormat.Parse(Page($"""<fo:block>Some words before <fo:inline {attributes}>New York City Hall</fo:inline> and after it, then more words.</fo:block>"""));
        List<string> lines = [.. document.Layout().Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().Select(l => l.Text)];
        Assert.Contains(lines, l => l.Contains("New\u00A0York\u00A0City\u00A0Hall", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("start", true)]
    [InlineData("both", true)]
    [InlineData("end", false)]
    [InlineData("none", false)]
    public void ClearStartsABlockBelowTheFloatsOnItsSide(string clear, bool below)
    {
        Document document = XslFoFormat.Parse(Page($"""
            <fo:block><fo:float float="start"><fo:block-container width="80pt"><fo:block>Float text that runs over several lines of the float.</fo:block></fo:block-container></fo:float>First</fo:block>
            <fo:block clear="{clear}">Cleared</fo:block>
            """));
        PageLayout page = document.Layout().Pages[0];
        LineBox[] lines = [.. page.Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>()];
        LineBox floatLine = lines.Last(l => l.Text.Contains("float", StringComparison.Ordinal));
        LineBox cleared = lines.First(l => l.Text.Contains("Cleared", StringComparison.Ordinal));
        Assert.Equal(below, cleared.Bounds.Y >= floatLine.Bounds.Bottom - 0.01);
    }
}
