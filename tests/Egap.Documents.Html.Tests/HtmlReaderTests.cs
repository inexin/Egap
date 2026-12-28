using Egap.Documents.Layout;

namespace Egap.Documents.Html.Tests;

/// <summary>HTML read into the model through the CSS cascade (Phase 6 Build Plan task 25).</summary>
public class HtmlReaderTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html lang="en"><head><title>T</title>
        <style>
          @page { size: A4; margin: 2cm; }
          body { font-family: Georgia, serif; font-size: 11pt; }
          .note { color: #c00; border: 1px solid black; padding: 4pt; background: #eee; }
          h1 { page-break-before: always; }
        </style></head>
        <body>
          <h1 id="top">Title</h1>
          <p>Plain <b>bold</b> <i>italic</i>   and <a href="https://example.com/">a link</a>.</p>
          <p class="note">Boxed</p>
          <ul><li>one<ul><li>nested</li></ul></li><li>two</li></ul>
          <ol start="3"><li>three</li></ol>
          <table border="1"><tr><td colspan="2">wide</td><td rowspan="2">tall</td></tr><tr><td>a</td><td>b</td></tr></table>
          <pre>line one
          line two</pre>
          <div style="display:flex"><span>flex</span></div>
        </body></html>
        """;

    [Theory]
    [InlineData("<ul><li>a<ul><li>x</li></ul></li><li>b<ol><li>one</li><li>two</li></ol></li><li>c<ol><li>one</li></ol></li></ul>", "1. 2. 1.")]
    [InlineData("<ol><li>a<ol type=a><li>x</li></ol></li><li>b<ol><li>one</li></ol></li><li>c<ol><li>one</li><li>two</li></ol></li></ol>", "a. 1. 1. 2.")]
    public void NestedListsOfAnotherKindEachNumberFromTheStart(string html, string labels)
    {
        Document document = HtmlFormat.Parse(html);

        Assert.Equal(labels, string.Join(' ', document.Sections[0].Body.Paragraphs
            .Where(p => p.Format.ListLevel == 1 && p.ListLabel is { } label && label.Text.EndsWith('.'))
            .Select(p => p.ListLabel!.Text)));
    }

    [Theory]
    [InlineData("inline-block")]
    [InlineData("inline-flex")]
    public void TheBackgroundOfAnInlineBoxReachesTheTextOfElementsInIt(string display)
    {
        Document document = HtmlFormat.Parse($"<p><a href='https://e.com' style='display:{display};background:#007bff;color:#fff'><strong>Buy now</strong></a></p>");

        Run run = Assert.Single(document.Descendants().OfType<Run>(), r => r.Text == "Buy now");
        Assert.NotNull(run.Format.Shading);
    }

    [Theory]
    [InlineData("<table dir=rtl style='margin-right:20px'><tr><td style='padding-right:8px;border-right:1px solid'>1<td>2</table>")]
    [InlineData("<div dir=rtl><table style='margin-right:20px'><tr><td style='padding-right:8px;border-right:1px solid'>1<td>2</table></div>")]
    public void ARightToLeftTableHasItsColumnsFromTheRight(string html)
    {
        Table table = Assert.Single(HtmlFormat.Parse(html).Descendants().OfType<Table>());

        Assert.True(table.Format.Bidi);
        Assert.Equal(21, table.Format.Indent);
        CellFormat first = table.Rows[0].Cells[0].Format;
        Assert.Equal(6, first.MarginLeft);
        Assert.NotNull(first.BorderLeft);
        Assert.Null(first.BorderRight);
    }

    [Fact]
    public void ATableOfAFixedWidthInACellKeepsItsWidth()
    {
        Document document = HtmlFormat.Parse(
            "<table width=600><tr><td width=20></td><td><table width=560><tr><td>Text</td></tr></table></td><td width=20></td></tr></table>");

        Table inner = Assert.Single(document.Descendants().OfType<Table>(), t => t.Parent is Cell);
        Assert.Equal(TableWidth.Points(420), inner.Format.Width);
    }

    [Theory]
    [InlineData(400, 200)]
    [InlineData(400, 400)]
    [InlineData(560, 20)]
    public void TablesInNeighbouringCellsStayInTheirColumns(int left, int right)
    {
        Document document = HtmlFormat.Parse(
            $"<table width=600><tr><td><table width={left}><tr><td>Left</td></tr></table></td><td><table width={right}><tr><td>Right</td></tr></table></td></tr></table>");

        DocumentLayout layout = document.Layout(new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } });

        List<Table> inner = [.. document.Descendants().OfType<Table>().Where(t => t.Parent is Cell)];
        LayoutRect first = layout.FindBoxes(inner[0]).Single().Box.Bounds;
        LayoutRect second = layout.FindBoxes(inner[1]).Single().Box.Bounds;
        Assert.True(first.X + first.Width <= second.X + 0.5, $"{first} runs into {second}");
        LayoutRect outer = layout.FindBoxes(document.Descendants().OfType<Table>().Single(t => t.Parent is not Cell)).Single().Box.Bounds;
        Assert.True(second.Right <= outer.Right + 0.5, $"{second} runs out of {outer}");
    }

    [Fact]
    public void ATableInACellWithRoomForItKeepsItsWidthOnThePage()
    {
        Document document = HtmlFormat.Parse(
            "<table width=600><tr><td width=20></td><td><table width=560><tr><td>Text</td></tr></table></td><td width=20></td></tr></table>");

        DocumentLayout layout = document.Layout(new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } });

        Table inner = Assert.Single(document.Descendants().OfType<Table>(), t => t.Parent is Cell);
        Assert.InRange(layout.FindBoxes(inner).Single().Box.Bounds.Width, 415, 421);
    }

    [Fact]
    public void ARightToLeftTableIsLaidFromTheRight()
    {
        Document document = HtmlFormat.Parse(
            "<table dir=rtl style='width:200px; margin-right:40px'><tr><td style='border-right:3px solid; padding-right:20px'>1</td><td>2</td></tr></table>");

        DocumentLayout layout = document.Layout(new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } });

        Table table = Assert.Single(document.Descendants().OfType<Table>());
        CellBox first = (CellBox)layout.FindBoxes(table.Rows[0].Cells[0]).Single().Box;
        CellBox second = (CellBox)layout.FindBoxes(table.Rows[0].Cells[1]).Single().Box;
        PageSetup page = document.Sections[0].PageSetup;
        Assert.True(first.Bounds.X > second.Bounds.X, $"{first.Bounds} is not right of {second.Bounds}");
        Assert.NotNull(first.Borders.Right);
        Assert.Null(first.Borders.Left);
        double bodyRight = (page.PageWidth ?? 612) - (page.MarginRight ?? 72);
        Assert.InRange(bodyRight - first.Bounds.Right, 29, 39);
        Assert.True(first.Bounds.Right - first.Children[0].Bounds.Right >= 15, $"the padding is on the right: {first.Children[0].Bounds} in {first.Bounds}");
    }

    [Fact]
    public void BlocksInlinesAndPageSetup()
    {
        Document document = HtmlFormat.Parse(Page, out IReadOnlyList<ConversionWarning> warnings);
        Section section = document.Sections[0];
        Paragraph[] paragraphs = [.. section.Body.Paragraphs];

        Assert.Equal(595.28, section.PageSetup.PageWidth!.Value, 1);
        Assert.Equal(56.69, section.PageSetup.MarginLeft!.Value, 1);

        Paragraph title = paragraphs[0];
        Assert.Equal("Title", title.GetText().Trim('\r'));
        Assert.Equal(0, title.GetEffectiveFormat().OutlineLevel);
        Assert.True(title.Format.PageBreakBefore);
        Assert.Contains(title.Inlines, i => i is BookmarkStart { Name: "top" });
        Assert.Equal(22, title.Runs.Single().GetEffectiveFormat().Size);

        Paragraph plain = paragraphs[1];
        Assert.Equal("Plain bold italic and a link.", string.Concat(plain.Descendants<Run>().Select(r => r.Text)));
        Assert.True(plain.Runs.Single(r => r.Text == "bold").GetEffectiveFormat().Bold);
        Assert.Equal("Georgia", plain.Runs.First().Format.FontAscii);
        Assert.Equal("https://example.com/", plain.Inlines.OfType<Hyperlink>().Single().Address);

        Paragraph boxed = paragraphs[2];
        Assert.Equal(DocumentColor.FromHex("CC0000"), boxed.Runs.Single().Format.Color);
        Assert.Equal(0.75, boxed.Format.BorderTop!.Width, 2);
        Assert.Equal(4, boxed.Format.BorderTop.Space, 2);
        Assert.NotNull(boxed.Format.Shading);

        Paragraph[] items = [.. paragraphs.Where(p => p.ListLabel is not null)];
        Assert.Equal(["one", "nested", "two", "three"], items.Select(p => p.GetText().Trim('\r')).ToArray());
        Assert.Equal(1, items[1].Format.ListLevel);
        Assert.Equal("3.", items[3].ListLabel!.Text);

        Table table = section.Body.Tables.Single();
        Assert.Equal(2, table.Rows[0].Cells[0].Format.GridSpan);
        Assert.Equal(VerticalMerge.Restart, table.Rows[0].Cells[1].Format.VerticalMerge);
        Assert.Equal(VerticalMerge.Continue, table.Rows[1].Cells[2].Format.VerticalMerge);
        Assert.NotNull(table.Rows[1].Cells[0].Format.BorderTop);

        Paragraph pre = paragraphs.Single(p => p.GetText().StartsWith("line one", StringComparison.Ordinal));
        Assert.Contains(pre.Inlines, i => i is Break);
        Assert.Equal("Courier New", pre.Runs.First().Format.FontAscii);

        // A flex container is laid out as one, with nothing approximated.
        Assert.Equal("flex", Assert.Single(section.Body.Blocks.OfType<FlexContainer>()).Items.Single().GetText().Trim());
        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.LayoutApproximated);
    }

    [Fact]
    public void PicturesFromDataUrlsOrTheResolver()
    {
        byte[] png;
        using (MemoryStream stream = new())
        {
            new Document().Layout(new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } }).Pages[0].Render(8).Save(stream, "png");
            png = stream.ToArray();
        }

        string html = $"""<p><img src="data:image/png;base64,{Convert.ToBase64String(png)}" width="40" alt="inline"><img src="pic.png" style="float:right; width: 30pt"><img src="missing.png" alt="gone"></p>""";
        Uri? asked = null;
        Document document = HtmlFormat.Parse(html, out IReadOnlyList<ConversionWarning> warnings, new HtmlLoadOptions
        {
            BaseUri = new Uri("https://example.com/docs/"),
            ResourceResolver = uri =>
            {
                asked ??= uri;
                return uri.AbsolutePath.EndsWith("pic.png", StringComparison.Ordinal) ? png : null;
            },
        });

        Picture[] pictures = [.. document.Descendants<Picture>()];
        Assert.Equal(2, pictures.Length);
        Assert.Equal(30, pictures[0].Width, 1);
        Assert.Equal("image/png", pictures[0].Image.ContentType);
        Assert.Equal(30, pictures[1].Width, 1);
        Assert.Equal(FloatingAlignment.End, pictures[1].Floating!.HorizontalAlignment);
        Assert.Equal(new Uri("https://example.com/docs/pic.png"), asked);
        Assert.Contains("gone", document.GetText(), StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.ResourceNotLoaded);
    }

    [Fact]
    public void NothingIsFetchedWithoutAResolver()
    {
        Document document = HtmlFormat.Parse("<link rel=stylesheet href=\"https://example.com/x.css\"><p style=\"color: blue\">x <img src=\"https://example.com/i.png\"></p>");

        Assert.Empty(document.Descendants<Picture>());
        Assert.Equal(DocumentColor.FromHex("0000FF"), document.Descendants<Run>().First().Format.Color);
    }

    [Fact]
    public void TheDocumentLaysOut()
    {
        Document document = HtmlFormat.Parse(Page);

        DocumentLayout layout = document.Layout(new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } });

        Assert.True(layout.Pages.Count >= 1);
        Assert.Contains(layout.Pages.SelectMany(p => p.BodyLines), l => l.Text.Contains("nested", StringComparison.Ordinal));
    }

    [Fact]
    public void TextHiddenInALineIsHiddenText()
    {
        // Word writes hidden text as spans with display: none, and reads them back as hidden text.
        Document document = HtmlFormat.Parse("<p><span style='display:none'>&lt;@33&gt;</span><i>Depth class:</i><span style='display:none'>&lt;p&gt;</span> Very deep</p><div style='display:none'><p>Gone</p></div>");

        Paragraph paragraph = document.Sections[0].Body.Paragraphs.Single();
        Assert.Equal("<@33>Depth class:<p> Very deep", paragraph.GetText().TrimEnd('\r'));
        Assert.Equal(["<@33>", "<p>"], paragraph.Runs.Where(r => r.Format.Hidden == true).Select(r => r.Text));
    }

    [Fact]
    public void AParagraphOfOneNoBreakSpaceIsEmpty()
    {
        Document document = HtmlFormat.Parse("<p>One</p><p style='font-size:14pt'>&nbsp;</p><p>&nbsp;x</p>");

        List<Paragraph> paragraphs = [.. document.Sections[0].Body.Paragraphs];
        Assert.Empty(paragraphs[1].Inlines);
        Assert.Equal(14, paragraphs[1].MarkFormat.Size);
        Assert.Equal("\u00A0x", paragraphs[2].GetText().TrimEnd('\r'));
    }

    [Fact]
    public void JustifiedLinesBeforeABreakStayAsBrowsersSetThem()
    {
        // Browsers lay the line before a <br> out like a last line, unlike Word.
        Document document = HtmlFormat.Parse("<p style=\"text-align: justify\">In olden times<br>when wishing still helped one</p>");
        Paragraph paragraph = document.Sections[0].Body.Paragraphs.First();

        Assert.False(document.Settings.WordCompatibility.JustifiesLikeWord);
        Assert.False(((Document)document.Clone()).Settings.WordCompatibility.JustifiesLikeWord);
        LineBox first = ((ParagraphBox)document.Layout().FindBoxes(paragraph).First(b => b.Box is ParagraphBox).Box).Lines[0];
        Assert.True(first.Line.Width < 200, $"{first.Line.Width}");
    }
}
