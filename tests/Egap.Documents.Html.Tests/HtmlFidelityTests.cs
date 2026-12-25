namespace Egap.Documents.Html.Tests;

/// <summary>What a browser shows of a page, kept in the model and written back.</summary>
public class HtmlFidelityTests
{
    private static Paragraph[] Paragraphs(Document document) => [.. document.Sections[0].Body.Paragraphs];

    private static Run RunOf(Document document, string text) => document.Descendants<Run>().Single(r => r.Text.Trim() == text);

    private static string[] Labels(Document document) => [.. document.Descendants<Paragraph>().Where(p => p.ListLabel is not null).Select(p => p.ListLabel!.Text)];

    [Theory]
    [InlineData("<html dir='rtl'><body><p>שלום (עולם) 123!</p></body></html>")]
    [InlineData("<p style='direction:rtl'>שלום</p>")]
    public void RightToLeftParagraphsAreReadAndWrittenAsSuch(string html)
    {
        Document document = HtmlFormat.Parse(html);

        Assert.True(Paragraphs(document).Single().Format.Bidi);
        Assert.Equal(ParagraphAlignment.Left, Paragraphs(document).Single().Format.Alignment);
        string written = HtmlFormat.ToHtml(document);
        Assert.Contains("dir=\"rtl\"", written, StringComparison.Ordinal);
        Assert.True(Paragraphs(HtmlFormat.Parse(written)).Single().Format.Bidi);
    }

    [Fact]
    public void RightToLeftIndentsAndAlignmentFollowThePage()
    {
        Paragraph read = Paragraphs(HtmlFormat.Parse("<div dir=rtl><p style='margin-right:30pt;margin-left:10pt;text-align:left'>a</p></div>")).Single();

        Assert.Equal(ParagraphAlignment.Right, read.Format.Alignment);
        // The margin plus the body's own 8 pixels, at the start: the right.
        Assert.Equal(36, read.Format.LeftIndent!.Value, 0);
    }

    [Theory]
    [InlineData("block")]
    [InlineData("flex")]
    [InlineData("grid")]
    [InlineData("list-item")]
    public void ALinkShownAsABoxKeepsItsAddress(string display)
    {
        Document document = HtmlFormat.Parse($"<a href='https://example.com/' style='display:{display}'>Read more</a><p>after</p>");

        Hyperlink link = document.Descendants<Hyperlink>().Single();
        Assert.Equal("https://example.com/", link.Address);
        Assert.Equal("Read more", string.Concat(link.Inlines.OfType<Run>().Select(r => r.Text)));
    }

    [Fact]
    public void DecorationsActOnTheElementsInside()
    {
        Document document = HtmlFormat.Parse("<p>E<sup><a href='#n1'>1</a></sup> <u>a <b>b</b></u> <del>x <i>y</i></del> <mark>m <b>n</b></mark></p>");

        Assert.Equal(VerticalTextPosition.Superscript, RunOf(document, "1").Format.VerticalPosition);
        Assert.Equal(RunOf(document, "E").Format.Size, RunOf(document, "1").Format.Size);
        Assert.Equal(UnderlineStyle.Single, RunOf(document, "b").Format.Underline);
        Assert.True(RunOf(document, "y").Format.Strikethrough);
        Assert.NotNull(RunOf(document, "n").Format.Shading);
    }

    [Fact]
    public void AnInlineBlockDoesNotTakeTheLineAroundIt()
    {
        Document document = HtmlFormat.Parse("<p><u>a <span style='display:inline-block'>b</span></u></p>");

        Assert.Null(RunOf(document, "b").Format.Underline);
    }

    [Theory]
    [InlineData("<div style='display:table;margin:0 auto'><p>Hello</p></div>")]
    [InlineData("<div style='display:table'>Hello</div>")]
    [InlineData("<div style='display:table'><div style='display:table-cell'>Hello</div></div>")]
    [InlineData("<div style='display:table'><div style='display:table-row'><div>Hello</div></div></div>")]
    public void ContentOfACssTableOutsideRowsAndCellsIsKept(string html)
    {
        Document document = HtmlFormat.Parse(html);

        Assert.Contains("Hello", document.GetText(), StringComparison.Ordinal);
        Assert.Single(document.Descendants<Table>().Single().Rows);
    }

    [Fact]
    public void ARowSpanBeforeOtherCellsIsContinued()
    {
        Table table = HtmlFormat.Parse("<table><tr><td rowspan=2>A</td><td>B</td><td rowspan=2>D</td></tr><tr><td>C</td></tr></table>").Descendants<Table>().Single();

        Cell[] second = [.. table.Rows[1].Cells];
        Assert.Equal(3, second.Length);
        Assert.Equal(VerticalMerge.Continue, second[0].Format.VerticalMerge);
        Assert.Equal("C", second[1].Paragraphs.First().GetText());
        Assert.Equal(VerticalMerge.Continue, second[2].Format.VerticalMerge);
    }

    [Theory]
    [InlineData("<ol style='border-radius:6px;background:#eee'><li>a</li><li>b</li><li>c</li></ol>")]
    [InlineData("<ol style='display:flex'><li>a</li><li>b</li><li>c</li></ol>")]
    [InlineData("<ol style='display:grid'><li>a</li><li>b</li><li>c</li></ol>")]
    [InlineData("<div style='display:flex'><ol><li>a</li><li>b</li><li>c</li></ol></div>")]
    [InlineData("<ol style='position:absolute'><li>a</li><li>b</li><li>c</li></ol>")]
    public void ListsInBoxesAndColumnsKeepCounting(string html)
    {
        Assert.Equal(["1.", "2.", "3."], Labels(HtmlFormat.Parse(html)));
    }

    [Fact]
    public void PositionedBoxesKeepTheOrderOfThePage()
    {
        const string box = "<div style='position:absolute;left:0;top:0;width:100px;height:50px'>";

        Document document = HtmlFormat.Parse($"<p>t</p>{box}a</div>{box}b</div>{box}c</div>");

        Assert.Equal(["a", "b", "c"], Paragraphs(document)[0].Inlines.OfType<Shape>().Select(s => s.TextBox!.Paragraphs.First().GetText()));
    }

    [Theory]
    [InlineData("rgba(0,0,0,0.05)", 242)]
    [InlineData("rgba(0,0,0,0.5)", 127)]
    public void ATranslucentColourIsMixedWithWhatIsBehindIt(string color, int grey)
    {
        Document document = HtmlFormat.Parse($"<p style='background-color:{color}'>Hello</p>");

        Assert.Equal(DocumentColor.FromRgb(new((byte)grey, (byte)grey, (byte)grey, 255)), Paragraphs(document).Single().Format.Shading!.Fill);
    }

    [Fact]
    public void NumberingGoesOnAfterAParagraphInBetween()
    {
        Document document = new();
        Section section = document.AddSection();
        List list = document.Lists.AddNumbered();
        section.Body.AddParagraph("a").SetList(list);
        section.Body.AddParagraph("between");
        section.Body.AddParagraph("b").SetList(list);
        section.Body.AddParagraph("c").SetList(document.Lists.AddNumbered());

        string html = HtmlFormat.ToHtml(document);

        Assert.Contains("start=\"2\"", html, StringComparison.Ordinal);
        Assert.Equal(["1.", "2.", "1."], Labels(HtmlFormat.Parse(html)));
    }

    [Theory]
    [InlineData("if x:\n    y = 1")]
    [InlineData("a  b")]
    [InlineData(" lead")]
    public void SpacesABrowserWouldCollapseAreKept(string text)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                paragraph.Inlines.Add(new Break(document, BreakKind.Line));
            }

            paragraph.AddRun(lines[i]);
        }

        Document read = HtmlFormat.Parse(HtmlFormat.ToHtml(document));

        Assert.Equal(paragraph.GetText(), Paragraphs(read).Single().GetText());
    }

    [Fact]
    public void AnOrdinaryParagraphGetsNoWhiteSpaceRule()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("one two ");

        Assert.DoesNotContain("pre-wrap", HtmlFormat.ToHtml(document), StringComparison.Ordinal);
    }

    [Fact]
    public void APictureWithoutASizeIsWrittenWithoutOne()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Inlines.Add(new Picture(document, new ImageData(ReadOnlyMemory<byte>.Empty, "image/png"), 0, 0) { SourceUrl = "https://example.com/logo.png" });

        string html = HtmlFormat.ToHtml(document);

        Assert.Contains("<img src=\"https://example.com/logo.png\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("0pt", html.Split("<body>")[1], StringComparison.Ordinal);
    }
}
