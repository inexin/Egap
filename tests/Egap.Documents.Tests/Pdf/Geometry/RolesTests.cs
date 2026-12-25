using Egap.Documents.Pdf;
using Egap.Documents.Tests.Pdf.Synthetic;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf.Geometry;

/// <summary>Roles across a document (Build Plan task 6) on the synthetic pages: every paragraph's role and level as drawn.</summary>
public sealed class RolesTests
{
    public static TheoryData<string> Scenes => [.. SyntheticScenes.All.Keys];

    [Theory]
    [MemberData(nameof(Scenes))]
    public void EveryParagraphGetsItsRole(string scene)
    {
        SyntheticDocument doc = SyntheticScenes.All[scene]();
        using PdfDocument pdf = PdfDocument.Open(doc.Save());

        List<PageDraft> pages = Untagged(pdf);
        Roles.Assign(pages, PageReader.ReadOutline(pdf));

        List<string> wrong = [];
        foreach (PageDraft page in pages)
        {
            List<TruthTable> tables = [.. doc.Tables.Where(t => t.Page == page.Content.Index)];
            foreach (BlockDraft block in page.Blocks.Where(b => !tables.Any(t => t.Box.Contains(b.Box.CenterX, b.Box.CenterY, 1))))
            {
                TruthBlock? truth = doc.Blocks.FirstOrDefault(t => t.Page == page.Content.Index && t.Lines.Any(l => l.Box.Contains(block.Lines[0].Box.CenterX, block.Lines[0].Box.CenterY, 1)));
                if (truth is null)
                {
                    wrong.Add($"page {page.Content.Index + 1}: no truth for \"{block.Text}\"");
                    continue;
                }

                (LayoutRole role, int level) = Expected(truth);
                if (block.Role != role || (role is LayoutRole.Heading or LayoutRole.ListItem && block.Level != level))
                {
                    wrong.Add($"page {page.Content.Index + 1}: {block.Role} {block.Level} for {role} {level} \"{Short(block.Text)}\"");
                }
            }
        }

        Assert.True(wrong.Count == 0, $"{scene}: {string.Join("; ", wrong)}");
    }

    [Theory]
    [InlineData("Civil", 18, false)]
    [InlineData("DVD", 18, false)]
    [InlineData("CD", 18, false)]
    [InlineData("Vivid", 10, false)]
    [InlineData("LCD", 10, false)]
    [InlineData("7", 18, false)]
    [InlineData("7", 10, false)]
    [InlineData("3", 10, true)]
    [InlineData("iii", 10, true)]
    public void ALoneMarginLineBelowTheHeaderIsAPageNumberOnlyWhenItReadsAsOne(string text, int size, bool number)
    {
        // Page 3 of 4 has the line under the running header, at the top of the body.
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference font = pdf.Objects.Add(RawPdf.Font("Helvetica"));
        for (int i = 0; i < 4; i++)
        {
            string content = "BT /F1 10 Tf 72 752 Td (Report) Tj ET " + string.Concat(Enumerable.Range(0, 8)
                    .Select(n => $"BT /F1 10 Tf 72 {500 - (n * 12)} Td (Body text that runs on for a while on this page.) Tj ET "))
                + (i == 2 ? $" BT /F1 {size} Tf 72 715 Td ({text}) Tj ET" : "");
            PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 612, 792));
            page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
            page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes(content)));
        }

        IReadOnlyList<PdfPageLayout> pages = PdfLayoutAnalyzer.Analyze(pdf, cancellationToken: TestContext.Current.CancellationToken);

        LayoutBlock line = Assert.Single(pages[2].Blocks, b => b.Text == text);
        Assert.Equal(number, line.Role == LayoutRole.PageNumber);
    }

    [Fact]
    public void ALoneNumberFurthestDownItsPageIsAPageNumber()
    {
        using PdfDocument pdf = RawPdf.Page("BT /F1 10 Tf 72 500 Td (Body text that runs on for a while on this page.) Tj ET BT /F1 10 Tf 300 40 Td (12) Tj ET");

        PdfPageLayout page = PdfLayoutAnalyzer.Analyze(pdf, 0);

        Assert.Equal(LayoutRole.PageNumber, Assert.Single(page.Blocks, b => b.Text == "12").Role);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyMarginLinesAreGivenTheirRolesQuickly()
    {
        // 150 pages of 30 lines in the top margin, no two the same.
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference font = pdf.Objects.Add(RawPdf.Font("Helvetica"));
        for (int i = 0; i < 150; i++)
        {
            string content = string.Concat(Enumerable.Range(0, 30)
                .Select(n => $"BT /F1 2 Tf 20 {788 - (n * 3)} Td (w{(char)('a' + (i / 26))}{(char)('a' + (i % 26))}{(char)('a' + (n % 26))}{(char)('a' + (n / 26))}) Tj ET "));
            PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 612, 792));
            page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
            page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes(content)));
        }

        List<PageDraft> drafts = [.. Enumerable.Range(0, 150).Select(i => OneBlockPerLine(PageReader.Read(pdf, i)))];

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Roles.Assign(drafts, [], TestContext.Current.CancellationToken);

        Assert.True(watch.Elapsed.TotalSeconds < 3, $"took {watch.Elapsed}");
        Assert.All(drafts.SelectMany(d => d.Blocks), b => Assert.Equal(LayoutRole.Text, b.Role));
    }

    [Fact]
    public void APullQuoteBetweenTwoColumnsIsAQuote()
    {
        List<PageDraft> drafts =
        [
            OneBlockPerRun("BT /F1 10 Tf 40 600 Td (The left column of body text here) Tj ET", "BT /F1 10 Tf 360 600 Td (The right column of body text here) Tj ET",
                "BT /F1 16 Tf 150 596 Td (A quote across the gutter of the page) Tj ET"),
        ];
        // Four lines, more than a heading has, among columns long enough that theirs is the body style.
        BlockDraft quote = drafts[0].Blocks[2];
        quote.Lines.AddRange(Enumerable.Repeat(quote.Lines[0], 3));
        drafts[0].Blocks[0].Lines.AddRange(Enumerable.Repeat(drafts[0].Blocks[0].Lines[0], 9));

        Roles.Assign(drafts, [], TestContext.Current.CancellationToken);

        Assert.Equal(LayoutRole.Quote, drafts[0].Blocks[2].Role);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyItalicParagraphsAreJudgedQuickly()
    {
        using PdfDocument pdf = RawPdf.Page(string.Concat(Enumerable.Range(0, 3000).Select(i => $"BT /F1 10 Tf 72 {40000 - (i * 13)} Td (note {i} here) Tj ET ")),
            612, 40100);
        List<PageDraft> drafts = [OneBlockPerLine(PageReader.Read(pdf, 0))];
        foreach (BlockDraft block in drafts[0].Blocks)
        {
            // Stroked and filled text reads as bold, which body text is not: every paragraph is emphasised.
            block.Lines[0] = new PageLine([.. block.Lines[0].Words.Select(w => new PageWord([.. w.Glyphs.Select(g => g with { RenderMode = 2 })]))]);
        }

        drafts[0].Blocks.Add(new BlockDraft(LayoutRole.Text, [.. Enumerable.Repeat(drafts[0].Content.Lines[0], 2000)]) { Order = drafts[0].Blocks.Count });

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Roles.Assign(drafts, [], TestContext.Current.CancellationToken);

        Assert.True(watch.Elapsed.TotalSeconds < 5, $"took {watch.Elapsed}");
    }

    private static PageDraft OneBlockPerLine(PageContent content)
    {
        PageDraft draft = new(content);
        foreach (PageLine line in content.Lines)
        {
            draft.Blocks.Add(new BlockDraft(LayoutRole.Text, [line]) { Order = draft.Blocks.Count });
        }

        return draft;
    }

    /// <summary>A page with each run of content as a paragraph of its own, however near the others it stands.</summary>
    private static PageDraft OneBlockPerRun(params string[] runs)
    {
        using PdfDocument page = RawPdf.Page(string.Join(' ', runs));
        PageDraft draft = new(PageReader.Read(page, 0));
        foreach (string run in runs)
        {
            using PdfDocument alone = RawPdf.Page(run);
            draft.Blocks.Add(new BlockDraft(LayoutRole.Text, [Assert.Single(PageReader.Read(alone, 0).Lines)]) { Order = draft.Blocks.Count });
        }

        return draft;
    }

    [Fact]
    public void FootnotesLinkToTheirMarkers()
    {
        SyntheticDocument doc = SyntheticScenes.Footnotes();
        using PdfDocument pdf = PdfDocument.Open(doc.Save());
        List<PageDraft> pages = Untagged(pdf);

        List<Roles.NoteLink> links = Roles.Assign(pages, []);

        Assert.Equal(["1", "2"], links.Select(l => l.Note.Marker));
        Assert.All(links, l => Assert.Equal(l.Note.Marker, l.Marker.Text));
        Assert.All(links, l => Assert.True(l.Marker.Box.Bottom < l.Note.Box.Top));
    }

    [Fact]
    public void AnOutlineEntrySetsTheHeadingLevel()
    {
        SyntheticDocument doc = SyntheticScenes.OneColumn();
        using PdfDocument pdf = PdfDocument.Open(doc.Save());
        List<PageDraft> pages = Untagged(pdf);

        Roles.Assign(pages, [new OutlineEntry("Method", 2, 0, null)]);

        Assert.Equal(3, pages[0].Blocks.Single(b => b.Text == "Method").Level);
    }

    /// <summary>The untagged path so far: blocks, reading order and paragraphs on every page (tasks 2, 4 and 5).</summary>
    internal static List<PageDraft> Untagged(PdfDocument pdf)
    {
        List<PageDraft> pages = [];
        for (int page = 0; page < pdf.Pages.Count; page++)
        {
            PageDraft draft = new(PageReader.Read(pdf, page));
            List<BlockDraft> paragraphs = Paragraphs.Split(BlockBuilderTests.Analyze(pdf, page));
            Paragraphs.JoinAcrossColumns(paragraphs);
            for (int i = 0; i < paragraphs.Count; i++)
            {
                paragraphs[i].Order = i;
            }

            draft.Blocks.AddRange(paragraphs);
            pages.Add(draft);
        }

        return pages;
    }

    private static (LayoutRole Role, int Level) Expected(TruthBlock truth)
    {
        return truth.Role switch
        {
            TruthRole.Title => (LayoutRole.Title, 0),
            TruthRole.Heading => (LayoutRole.Heading, truth.Level),
            TruthRole.ListItem => (LayoutRole.ListItem, truth.Level),
            TruthRole.Quote => (LayoutRole.Quote, 0),
            TruthRole.Code => (LayoutRole.Code, 0),
            TruthRole.Caption => (LayoutRole.Caption, 0),
            TruthRole.Footnote => (LayoutRole.Footnote, 0),
            TruthRole.PageHeader => (LayoutRole.PageHeader, 0),
            TruthRole.PageFooter => (LayoutRole.PageFooter, 0),
            TruthRole.PageNumber => (LayoutRole.PageNumber, 0),
            _ => (LayoutRole.Text, 0),
        };
    }

    private static string Short(string text)
    {
        return text.Length <= 40 ? text : text[..40];
    }
}
