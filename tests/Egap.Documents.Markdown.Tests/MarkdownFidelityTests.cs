namespace Egap.Documents.Markdown.Tests;

public sealed class MarkdownFidelityTests
{
    private static Document Read(string markdown) => MarkdownFormat.Parse(markdown);

    private static string Write(Document document) => MarkdownFormat.ToMarkdown(document);

    private static Paragraph Add(Document document, string text = "")
    {
        Body body = document.Sections.Count > 0 ? document.Sections[0].Body : document.AddSection().Body;
        return text.Length > 0 ? body.AddParagraph(text) : body.AddParagraph();
    }

    private static string Text(string markdown) => Read(markdown).GetText().ReplaceLineEndings("\n");

    [Theory]
    [InlineData("a.png?raw=true")]
    [InlineData("a.png#part")]
    [InlineData("a.png?x=1#y")]
    public void AFileIsFoundWithoutTheLinksQueryAndFragment(string link)
    {
        string folder = Directory.CreateTempSubdirectory("egap-md-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "a.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
            Document document = MarkdownFormat.Parse($"![x]({link})", MarkdownFormat.InFolder(folder));
            Assert.False(document.Sections[0].Body.Descendants<Picture>().Single().Image.Bytes.IsEmpty);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AListOfItemsWithSeveralBlocksReadsInLinearTime()
    {
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Read(string.Concat(Enumerable.Repeat("- a\n\n  b\n", 80_000)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Fact]
    public void CheckBoxMarksAwayFromTheStartOfAnItemStayText()
    {
        Assert.Contains("Mark it as [x] when done", Text("- Mark it as [x] when done\n"), StringComparison.Ordinal);
        Assert.Contains("[x] two", Text("- one\n\n  [x] two\n"), StringComparison.Ordinal);
        Assert.Contains("[ ] later", Text("- [x] done, [ ] later\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void ANoteReferredToOnlyFromANoteIsKept()
    {
        Document document = Read("Text[^a].\n\n[^a]: First, see[^b].\n\n[^b]: Second note text, back to[^a].\n");
        Assert.Equal(2, document.Sections[0].Body.Descendants<Footnote>().Count());
        Assert.Contains("Second note text", Write(document), StringComparison.Ordinal);
    }

    [Fact]
    public void DeletedItemsAndRowsAreLeftOut()
    {
        Document document = new();
        List list = document.Lists.AddNumbered();
        Revision deletion = new(RevisionKind.Deletion, "a", DateTimeOffset.UnixEpoch);
        foreach (string text in new[] { "one", "two", "three" })
        {
            Paragraph paragraph = Add(document, text);
            paragraph.SetList(list);
            if (text == "two")
            {
                paragraph.MarkRevision = deletion;
                paragraph.Inlines.OfType<Run>().Single().Revision = deletion;
            }
        }

        Table table = document.Sections[0].Body.Blocks.Add(new Table(document));
        foreach (string text in new[] { "head", "gone", "kept" })
        {
            Row row = table.Rows.Add(new Row(document));
            Paragraph paragraph = row.Cells.Add(new Cell(document)).AddParagraph(text);
            if (text == "gone")
            {
                row.Revision = deletion;
                paragraph.Inlines.OfType<Run>().Single().Revision = deletion;
            }
        }

        string markdown = Write(document);
        Assert.Contains("1. one\n2. three\n", markdown.Replace("3. three", "2. three", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("two", markdown, StringComparison.Ordinal);
        Assert.Contains("| head |\n|---|\n| kept |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void LineBreaksStayOutOfFigureAttributesAndLinkTitles()
    {
        Document document = new();
        Paragraph paragraph = Add(document);
        Picture picture = new(document, new ImageData(new byte[] { 1 }, "image/png"), 10, 10) { Description = "A chart\n\nDescription", SourceUrl = "c.png" };
        paragraph.Inlines.Add(picture);
        Paragraph caption = Add(document, "Figure");
        caption.Style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Caption);
        Paragraph linked = Add(document);
        Hyperlink link = new(document) { Address = "https://example.com/", Tooltip = "a\n\nb" };
        link.AddRun("site");
        linked.Inlines.Add(link);

        string markdown = MarkdownFormat.ToMarkdown(document, new MarkdownSaveOptions { CaptionsAsFigures = true });
        Assert.Contains("alt=\"A chart&#10;&#10;Description\"", markdown, StringComparison.Ordinal);
        Assert.Contains("\"a  b\")", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, "x", "- a\n\n  2. x\n")]
    [InlineData(1, "", "- a\n\n  1.\n")]
    public void ANestedListThatCannotInterruptTextGetsABlankLine(int startAt, string text, string expected)
    {
        Document document = new();
        List list = document.Lists.AddBulleted();
        list.Definition.Levels[1].NumberStyle = NumberStyle.Decimal;
        list.Definition.Levels[1].LevelText = "%2.";
        list.Definition.Levels[1].StartAt = startAt;
        Add(document, "a").SetList(list);
        Add(document, text).SetList(list, 1);
        Assert.Equal(expected, Write(document));
    }

    [Fact]
    public void AnIndentedParagraphAndARuleUnderAnItemStayTheirOwn()
    {
        Document document = new();
        Add(document, "Step one").SetList(document.Lists.AddNumbered());
        Add(document, "Explanation").Format.LeftIndent = 36;
        Assert.Contains("Step one\n\n   Explanation", Write(document), StringComparison.Ordinal);

        Assert.Contains("***", Write(Read("- a\n  ***\n  b\n")), StringComparison.Ordinal);
        Document back = Read(Write(Read("- a\n  ***\n  b\n")));
        Assert.DoesNotContain(back.Sections[0].Body.Paragraphs, p => p.Style?.Id == "Heading2");
    }

    [Fact]
    public void AHugeQuoteIndentIsBounded()
    {
        Document document = new();
        Paragraph paragraph = Add(document, "q");
        paragraph.Style = document.Styles.AddParagraphStyle("BlockQuote", "Block Quote");
        paragraph.Format.LeftIndent = 100_000_000;
        Assert.True(Write(document).Length < 100);
    }

    [Theory]
    [InlineData("(%1)", NumberStyle.Decimal, "3.")]
    [InlineData("%1.", NumberStyle.LowerLetter, "3.")]
    public void AListGoesOnCountingAfterAParagraphWhateverItsLabels(string levelText, NumberStyle style, string marker)
    {
        Document document = new();
        List list = document.Lists.AddNumbered();
        list.Definition.Levels[0].LevelText = levelText;
        list.Definition.Levels[0].NumberStyle = style;
        Add(document, "one").SetList(list);
        Add(document, "two").SetList(list);
        Add(document, "between");
        Add(document, "three").SetList(list);
        string markdown = MarkdownFormat.ToMarkdown(document, out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(marker + " three", markdown, StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Fact]
    public void ALeadingRuleIsNotFrontMatter()
    {
        Document back = Read(Write(Read("***\n\ntext\n\n***\n\nmore\n")));
        Assert.Contains("text", back.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void CellsAfterAMergedCellStayInTheirColumns()
    {
        Document document = new();
        Table table = document.AddSection().Body.Blocks.Add(new Table(document));
        foreach (string[] cells in (string[][])[["Item", "Qty", "Price"], ["Total", "30"]])
        {
            Row row = table.Rows.Add(new Row(document));
            foreach (string text in cells)
            {
                row.Cells.Add(new Cell(document)).AddParagraph(text);
            }
        }

        table.Rows[1].Cells[0].Format.GridSpan = 2;
        Assert.Contains("| Total |  | 30 |", Write(document), StringComparison.Ordinal);
    }

    [Fact]
    public void ABreakAtTheEndOfAParagraphIsLeftOut()
    {
        Document document = new();
        Paragraph paragraph = Add(document, "text\\");
        paragraph.AddBreak();
        Assert.Equal("text\\\\\n", Write(document));
    }

    [Fact]
    public void HiddenTextIsLeftOut()
    {
        Document document = new();
        Paragraph paragraph = Add(document, "shown ");
        paragraph.AddRun("internal note", new RunFormat { Hidden = true });
        ParagraphStyle style = document.Styles.AddParagraphStyle("Secret", "Secret");
        style.RunFormat.Hidden = true;
        Add(document, "by style").Style = style;
        string markdown = MarkdownFormat.ToMarkdown(document, out IReadOnlyList<ConversionWarning> warnings);
        Assert.DoesNotContain("internal", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("by style", markdown, StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Theory]
    [InlineData("/docs")]
    [InlineData("https://example.com/a b")]
    public void AnAddressThatIsNoAutolinkIsWrittenAsALink(string address)
    {
        Document document = new();
        Hyperlink link = new(document) { Address = address };
        link.AddRun(address);
        Add(document).Inlines.Add(link);
        Assert.Contains("](", Write(document), StringComparison.Ordinal);
    }

    [Fact]
    public void ABangBeforeALinkDoesNotMakeAnImage()
    {
        Document back = Read(Write(Read("Look here\\![the site](https://example.com/)\n")));
        Assert.Single(back.Sections[0].Body.Descendants<Hyperlink>());
        Assert.Empty(back.Sections[0].Body.Descendants<Picture>());
    }

    [Theory]
    [InlineData("注意：", "请阅读")]
    [InlineData("Note:", "read this")]
    [InlineData("Note:\u00A0", "read")]
    public void EmphasisBesidePunctuationStillHolds(string bold, string plain)
    {
        Document document = new();
        Paragraph paragraph = Add(document);
        paragraph.AddRun(bold, new RunFormat { Bold = true });
        paragraph.AddRun(plain);
        Assert.Equal($"<strong>{bold}</strong>{plain}\n", Write(document));
    }

    [Fact]
    public void EmphasisOpeningBeforePunctuationAfterALetterStillHolds()
    {
        Document document = new();
        Paragraph paragraph = Add(document, "x");
        paragraph.AddRun("(y)", new RunFormat { Bold = true, Italic = true });
        Assert.Equal("x<strong><em>(y)</em></strong>\n", Write(document));

        Document plain = new();
        Paragraph spaced = Add(plain);
        spaced.AddRun("Note:", new RunFormat { Bold = true });
        spaced.AddRun(" read");
        Assert.Equal("**Note:** read\n", Write(plain));
    }
}
