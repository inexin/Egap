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

    [Theory]
    [InlineData("break-before=\"page\"", "")]
    [InlineData("", "break-after=\"page\"")]
    public void ATableAndCaptionBreaksAsItIsTold(string table, string after)
    {
        string flow = $"""
            <fo:block>a</fo:block>
            <fo:table-and-caption {table}{after}><fo:table-caption><fo:block>T1</fo:block></fo:table-caption>
              <fo:table><fo:table-column column-width="150pt"/><fo:table-body><fo:table-row><fo:table-cell><fo:block>cell</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>
            </fo:table-and-caption>
            <fo:block>b</fo:block>
            """;

        List<List<string>> pages = Lines(Page(flow), out _);

        Assert.Equal(2, pages.Count);
        Assert.Equal(table.Length > 0 ? ["a"] : ["a", "T1", "cell"], pages[0]);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ASpannedRowOfManyCellsIsPassedOverOnce()
    {
        // 1,500 cells spanning down, then 1,500 cells that each ask for the first column.
        string flow = $"""
            <fo:table><fo:table-body>
              <fo:table-row>{string.Concat(Enumerable.Repeat("<fo:table-cell number-rows-spanned=\"3\"><fo:block/></fo:table-cell>", 1500))}</fo:table-row>
              <fo:table-row>{string.Concat(Enumerable.Repeat("<fo:table-cell column-number=\"1\"><fo:block/></fo:table-cell>", 1500))}</fo:table-row>
            </fo:table-body></fo:table>
            """;

        long started = System.Diagnostics.Stopwatch.GetTimestamp();

        Document document = XslFoFormat.Parse(Page(flow));

        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5));
        Row second = document.Sections[0].Body.Blocks.OfType<Table>().Single().Rows[1];
        Assert.Equal(3000, second.Cells.Count);
    }

    [Theory]
    [InlineData("<fo:block><fo:marker marker-class-name=\"t\">A</fo:marker>1.</fo:block>")]
    [InlineData("<fo:block><fo:marker marker-class-name=\"t\">A</fo:marker></fo:block>")]
    public void AMarkerInAListLabelIsRetrieved(string label)
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="200pt" page-height="200pt" margin="10pt"><fo:region-body margin-top="30pt"/><fo:region-before extent="30pt"/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p">
                <fo:static-content flow-name="xsl-region-before"><fo:block>[<fo:retrieve-marker retrieve-class-name="t"/>]</fo:block></fo:static-content>
                <fo:flow flow-name="xsl-region-body"><fo:list-block><fo:list-item>
                  <fo:list-item-label>{label}</fo:list-item-label><fo:list-item-body><fo:block>x</fo:block></fo:list-item-body>
                </fo:list-item></fo:list-block></fo:flow>
              </fo:page-sequence>
            </fo:root>
            """;

        List<List<string>> pages = Lines(fo, out _);

        Assert.Contains("[A]", pages[0]);
    }

    [Fact]
    public void AColumnsBordersAreOnItsOwnSidesInARightToLeftTable()
    {
        string fo = Page("""
            <fo:table writing-mode="rl-tb" border-collapse="collapse"><fo:table-column column-width="150pt" border-start-style="solid" border-start-width="2pt"/>
              <fo:table-body><fo:table-row><fo:table-cell><fo:block>x</fo:block></fo:table-cell></fo:table-row></fo:table-body>
            </fo:table>
            """);

        Document document = XslFoFormat.Parse(fo);

        CellFormat format = document.Sections[0].Body.Blocks.OfType<Table>().Single().Rows[0].Cells[0].Format;
        Assert.NotNull(format.BorderRight);
        Assert.Null(format.BorderLeft);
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
    public void AMarginIsKeptAtThePageTop()
    {
        // XSL 1.1, 5.3.2: the space a margin makes has conditionality retain.
        Document document = XslFoFormat.Parse(Page("""<fo:block>First</fo:block><fo:block break-before="page" margin-top="40pt">Second</fo:block>"""));
        LineBox line = document.Layout().Pages[1].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First(l => l.Text.Contains("Second", StringComparison.Ordinal));
        Assert.Equal(50, line.Bounds.Y, 1);
    }

    [Fact]
    public void ABoxsSpaceAndItsFirstBlocksSpaceResolveIntoOne()
    {
        // With no border or padding between them, the outer and inner space are adjacent: the larger stands (XSL 1.1, 4.3.1).
        static double SecondTop(string second)
        {
            Document document = XslFoFormat.Parse(Page($"""<fo:block>First</fo:block>{second}<fo:block>Third</fo:block>"""));
            return document.Layout().Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First(l => l.Text.Contains("Second", StringComparison.Ordinal)).Bounds.Y;
        }

        double single = SecondTop("""<fo:block space-before="20pt" background-color="yellow">Second</fo:block>""");
        double nested = SecondTop("""<fo:block space-before="20pt" background-color="yellow"><fo:block space-before="12pt">Second</fo:block></fo:block>""");
        Assert.Equal(single, nested, 1);
    }

    [Fact]
    public void LinesTakeTheFontsTypographicAscender()
    {
        // XSL-FO formatters place a line's baseline by the font's ascender and descender, not Word's line metrics.
        static double Baseline(bool typographic)
        {
            // Noto Sans with its typographic ascender (OS/2 sTypoAscender) lowered to 700 of 1000, below its line ascender.
            byte[] font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"));
            int tables = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
            for (int i = 0; i < tables; i++)
            {
                if (font.AsSpan(12 + (16 * i), 4).SequenceEqual("OS/2"u8))
                {
                    int os2 = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(12 + (16 * i) + 8));
                    System.Buffers.Binary.BinaryPrimitives.WriteInt16BigEndian(font.AsSpan(os2 + 68), 700);
                }
            }

            Document document = XslFoFormat.Parse(Page("""<fo:block font-family="Test Sans" font-size="20pt" line-height="30pt">Text</fo:block>"""));
            document.EmbeddedFonts.Add(new EmbeddedFont("Test Sans", false, false, font));
            Assert.True(document.TypographicLineMetrics);
            document.TypographicLineMetrics = typographic;
            return document.Layout().Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First(l => l.Text.Contains("Text", StringComparison.Ordinal)).Baseline;
        }

        double fo = Baseline(true);
        double word = Baseline(false);
        Assert.True(fo < word, $"{fo} {word}");
    }

    [Fact]
    public void JustifiedSpacesShrinkByWordSpacingsMinimum()
    {
        Document document = XslFoFormat.Parse(Page("""
            <fo:block text-align="justify">Normal</fo:block>
            <fo:block text-align="justify" font-size="12pt" word-spacing.minimum="-1.5pt" word-spacing.optimum="0pt">Given</fo:block>
            <fo:block text-align="justify" word-spacing="2pt">Fixed</fo:block>
            """));
        Assert.True(document.Settings.WordCompatibility.ShrinkJustifiedSpaces);
        List<Paragraph> paragraphs = [.. document.Sections[0].Body.Blocks.OfType<Paragraph>().Where(p => p.GetText().Trim('\u200B', '\r').Length > 0)];
        Assert.False(document.SpaceShrinks?.ContainsKey(paragraphs[0]) ?? false);
        Assert.Equal(0.5f, document.SpaceShrinks![paragraphs[1]], 3);
        Assert.Equal(0f, document.SpaceShrinks[paragraphs[2]]);
    }

    [Theory]
    [InlineData("""border-collapse="separate" border="4pt solid black" """, "", 0, 4)]
    [InlineData("""border-collapse="separate" border="4pt solid black" """, """border="4pt solid black" """, 4, 8)]
    [InlineData("", """border="4pt solid black" """, 2, 2)]
    [InlineData("""border="4pt solid black" """, "", 2, 2)]
    public void TableBordersTakeRoomFromTheCellText(string table, string cell, double right, double down)
    {
        static LineBox Line(string table, string cell)
        {
            Document document = XslFoFormat.Parse(Page($"""
                <fo:table width="100%" table-layout="fixed" {table}><fo:table-column column-width="proportional-column-width(1)"/>
                  <fo:table-body><fo:table-row><fo:table-cell {cell}><fo:block>Text</fo:block></fo:table-cell></fo:table-row></fo:table-body>
                </fo:table>
                """));
            return document.Layout().Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().First(l => l.Text.Contains("Text", StringComparison.Ordinal));
        }

        LineBox plain = Line("""border-collapse="separate" """, "");
        LineBox framed = Line(table, cell);
        Assert.Equal(right, framed.Bounds.X - plain.Bounds.X, 1);
        Assert.Equal(down, framed.Baseline - plain.Baseline, 1);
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
