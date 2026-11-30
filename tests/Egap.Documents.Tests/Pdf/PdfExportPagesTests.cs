using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>The pages a PDF export writes (a range, inserted blank pages left out) and the stamps it adds.</summary>
public class PdfExportPagesTests
{
    private static readonly FontSettings IsolatedFonts = new() { UseSystemFonts = false };

    private static PdfDocument Reopen(Document document, PdfExportOptions? options = null, Action<LayoutWarning>? onWarning = null)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, (options ?? new PdfExportOptions()) with { Layout = new LayoutOptions { Fonts = IsolatedFonts, OnWarning = onWarning } });
        return PdfDocument.Open(stream.ToArray());
    }

    private static byte[] Save(Document document, PdfExportOptions options)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, options with { Layout = new LayoutOptions { Fonts = IsolatedFonts }, Save = new PdfSaveOptions { Deterministic = true } });
        return stream.ToArray();
    }

    /// <summary>
    /// Three sections, the second and third starting on an odd page: section one on page 1, a blank page 2, section two on
    /// page 3, a blank page 4, section three on page 5. Each page's footer prints its number.
    /// </summary>
    private static Document OddSections()
    {
        Document document = new();
        for (int s = 1; s <= 3; s++)
        {
            Section section = document.AddSection();
            if (s > 1)
            {
                section.PageSetup.SectionStart = SectionStart.OddPage;
            }

            Paragraph footer = section.HeadersFooters.GetOrAdd(HeaderFooterKind.FooterPrimary).AddParagraph("Folio ");
            footer.AddField(FieldKind.Page);
            Paragraph heading = section.Body.AddParagraph("Chapter " + s);
            heading.Format.OutlineLevel = 0;
            heading.Inlines.Add(new BookmarkStart(document, "chapter" + s));
        }

        Hyperlink jump = document.Sections[0].Body.AddParagraph().AddHyperlink("to chapter three", "x");
        jump.Address = null;
        jump.Anchor = "chapter3";
        return document;
    }

    private static string Text(PdfPage page) => string.Join(" ", page.GetText().Lines.Select(l => l.Text));

    [Fact]
    public void TheLayoutMarksTheBlankPagesItInserts()
    {
        DocumentLayout layout = OddSections().Layout(new LayoutOptions { Fonts = IsolatedFonts });

        Assert.Equal(5, layout.Pages.Count);
        Assert.Equal([false, true, false, true, false], layout.Pages.Select(p => p.IsInserted).ToArray());
    }

    [Fact]
    public void AnEvenPageSectionGetsABlankPageOnlyWhenItNeedsOne()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("One");
        Section even = document.AddSection();
        even.PageSetup.SectionStart = SectionStart.EvenPage;
        even.Body.AddParagraph("Two");
        Section odd = document.AddSection();
        odd.PageSetup.SectionStart = SectionStart.OddPage;
        odd.Body.AddParagraph("Three");

        DocumentLayout layout = document.Layout(new LayoutOptions { Fonts = IsolatedFonts });

        Assert.Equal([false, false, false], layout.Pages.Select(p => p.IsInserted).ToArray());
    }

    [Fact]
    public void KeepWritesTheBlankPages()
    {
        using PdfDocument pdf = Reopen(OddSections(), new PdfExportOptions { BlankPages = BlankPageMode.Keep });

        Assert.Equal(5, pdf.Pages.Count);
        Assert.Empty(pdf.Pages.GetLabelRanges());
        Assert.Single(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>());
    }

    [Fact]
    public void OmitLeavesOutTheInsertedPagesAndKeepsTheNumbers()
    {
        using PdfDocument pdf = Reopen(OddSections(), new PdfExportOptions { BlankPages = BlankPageMode.Omit });

        Assert.Equal(3, pdf.Pages.Count);
        Assert.Contains("Chapter 2", Text(pdf.Pages[1]), StringComparison.Ordinal);
        Assert.Contains("Folio 3", Text(pdf.Pages[1]), StringComparison.Ordinal);
        Assert.Contains("Folio 5", Text(pdf.Pages[2]), StringComparison.Ordinal);
        Assert.Equal(["1", "3", "5"], Enumerable.Range(0, 3).Select(pdf.Pages.GetLabel).ToArray());
        Assert.Equal(["Chapter 1", "Chapter 2", "Chapter 3"], pdf.Outline.Children.Select(i => i.Title).ToArray());
        Assert.Single(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>());
    }

    [Fact]
    public void OmitKeepsAPageTheDocumentLeavesEmpty()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("One");
        body.AddParagraph().Format.PageBreakBefore = true;
        body.AddParagraph("Three").Format.PageBreakBefore = true;

        using PdfDocument pdf = Reopen(document, new PdfExportOptions { BlankPages = BlankPageMode.Omit });

        Assert.Equal(3, pdf.Pages.Count);
        Assert.Empty(pdf.Pages.GetLabelRanges());
    }

    [Fact]
    public void ARangeWritesTheChosenPagesAndDropsWhatLeadsElsewhere()
    {
        using PdfDocument pdf = Reopen(OddSections(), new PdfExportOptions { Pages = PdfPageRange.Parse("1-3") });

        Assert.Equal(3, pdf.Pages.Count);
        Assert.Equal(["1", "2", "3"], Enumerable.Range(0, 3).Select(pdf.Pages.GetLabel).ToArray());
        Assert.Empty(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>());
        Assert.False(pdf.NamedDestinations.TryGet("chapter3", out _));
        Assert.True(pdf.NamedDestinations.TryGet("chapter2", out _));
        Assert.Equal(["Chapter 1", "Chapter 2"], pdf.Outline.Children.Select(i => i.Title).ToArray());
    }

    [Fact]
    public void ARangeCountsLaidOutPagesBeforeBlankPagesGo()
    {
        using PdfDocument pdf = Reopen(OddSections(), new PdfExportOptions { Pages = PdfPageRange.Parse("2-z"), BlankPages = BlankPageMode.Omit });

        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(["3", "5"], Enumerable.Range(0, 2).Select(pdf.Pages.GetLabel).ToArray());
        Assert.Contains("Chapter 2", Text(pdf.Pages[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void TheLastPageAloneAndPagesInAnotherOrder()
    {
        using PdfDocument last = Reopen(OddSections(), new PdfExportOptions { Pages = PdfPageRange.Parse("z") });
        Assert.Contains("Chapter 3", Text(Assert.Single(last.Pages)), StringComparison.Ordinal);
        Assert.Equal("5", last.Pages.GetLabel(0));

        using PdfDocument backwards = Reopen(OddSections(), new PdfExportOptions { Pages = PdfPageRange.Parse("5,3,1,1") });
        Assert.Equal(3, backwards.Pages.Count);
        Assert.Equal(["5", "3", "1"], Enumerable.Range(0, 3).Select(backwards.Pages.GetLabel).ToArray());
    }

    [Fact]
    public void ARangePastTheDocumentOrChoosingNothingThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Reopen(OddSections(), new PdfExportOptions { Pages = PdfPageRange.Parse("9") }).Dispose());
        Assert.Throws<ArgumentException>(() => Reopen(OddSections(), new PdfExportOptions { Pages = PdfPageRange.Parse("2,4"), BlankPages = BlankPageMode.Omit }).Dispose());
    }

    [Fact]
    public void RomanFrontMatterGetsRomanLabels()
    {
        Document document = new();
        Section front = document.AddSection();
        front.PageSetup.PageNumberStyle = NumberStyle.LowerRoman;
        front.Body.AddParagraph("Preface");
        front.Body.AddParagraph("More preface").Format.PageBreakBefore = true;
        Section main = document.AddSection();
        main.PageSetup.PageNumberStart = 1;
        main.Body.AddParagraph("Text");
        main.Body.AddParagraph("More text").Format.PageBreakBefore = true;

        using PdfDocument pdf = Reopen(document, new PdfExportOptions { Pages = PdfPageRange.Parse("2-4") });

        Assert.Equal(["ii", "1", "2"], Enumerable.Range(0, 3).Select(pdf.Pages.GetLabel).ToArray());
    }

    [Fact]
    public void TaggedExportOfSomePagesKeepsOnlyTheirElements()
    {
        Document document = OddSections();
        document.Properties.Title = "Chapters";
        document.Styles.DefaultRunFormat.Language = "en-US";

        using PdfDocument pdf = Reopen(document, new PdfExportOptions { UniversalAccessibility = true, Pages = PdfPageRange.Parse("3-z"), BlankPages = BlankPageMode.Omit });

        PdfAReport ua = PdfAConverter.CheckUniversalAccessibility(pdf);
        Assert.True(ua.Succeeded, string.Join("\n", ua.Unmet.Select(i => i.Clause + " " + i.Description)));
        string[] headings = [.. pdf.Structure.Descendants().Where(e => e.Type == PdfStructureType.H1).Select(e => e.ToString())];
        Assert.Equal(2, headings.Length);
        Assert.DoesNotContain(pdf.Structure.Descendants(), e => e.Type != PdfStructureType.Document && e.Children.Count == 0);
    }

    [Theory]
    [InlineData(PdfCommentMode.Annotations)]
    [InlineData(PdfCommentMode.Margin)]
    public void CommentsOnPagesLeftOutGoToo(PdfCommentMode mode)
    {
        Document document = OddSections();
        foreach (int s in (int[])[0, 2])
        {
            Comment comment = new(document, "Ann", new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));
            comment.AddParagraph("Note " + s);
            document.Sections[s].Body.Paragraphs.First().Inlines.Add(comment);
        }

        using PdfDocument pdf = Reopen(document, new PdfExportOptions { Comments = mode, Pages = PdfPageRange.Parse("1") });

        Assert.Single(pdf.Pages);
        string all = Text(pdf.Pages[0]) + string.Join(" ", pdf.Pages[0].Annotations.Select(a => a.Contents));
        Assert.Contains("Note 0", all, StringComparison.Ordinal);
        Assert.DoesNotContain("Note 2", all, StringComparison.Ordinal);
    }

    [Fact]
    public void StampsCountThePdfsOwnPages()
    {
        PdfStamp numbers = PdfStamp.Text("Sheet {page} of {total-pages}");
        using PdfDocument pdf = Reopen(OddSections(), new PdfExportOptions { BlankPages = BlankPageMode.Omit, Stamps = [numbers, PdfStamp.Watermark("DRAFT")] });

        Assert.Equal(3, pdf.Pages.Count);
        Assert.Contains("Sheet 2 of 3", Text(pdf.Pages[1]), StringComparison.Ordinal);
        Assert.Contains("DRAFT", Text(pdf.Pages[2]), StringComparison.Ordinal);
        Assert.Equal(6, pdf.RemoveStamps());
    }

    [Fact]
    public void AStampedTaggedExportStaysValid()
    {
        Document document = OddSections();
        document.Properties.Title = "Chapters";
        document.Styles.DefaultRunFormat.Language = "en-US";
        PdfExportOptions stamped = new() { Stamps = [PdfStamp.Watermark("DRAFT"), PdfStamp.Text("Page {page}")] };

        using PdfDocument tagged = Reopen(document, stamped with { Tagged = true });
        Assert.True(tagged.Structure.Exists);
        Assert.Equal(10, tagged.RemoveStamps());

        using PdfDocument accessible = Reopen(document, stamped with { UniversalAccessibility = true });
        PdfAReport ua = PdfAConverter.CheckUniversalAccessibility(accessible);
        Assert.True(ua.Succeeded, string.Join("\n", ua.Unmet.Select(i => i.Clause + " " + i.Description)));

        using PdfDocument archive = Reopen(document, stamped with { Conformance = PdfAConformance.PdfA2a, UniversalAccessibility = true });
        PdfAReport a = PdfAConverter.Check(archive, PdfAConformance.PdfA2a);
        Assert.True(a.Succeeded, string.Join("\n", a.Unmet.Select(i => i.Clause + " " + i.Description)));
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1b)]
    [InlineData(PdfAConformance.PdfA2b)]
    public void AWatermarkInPdfAStaysValid(PdfAConformance conformance)
    {
        List<LayoutWarning> warnings = [];
        Document document = OddSections();
        document.Properties.Title = "Chapters";

        using PdfDocument pdf = Reopen(document, new PdfExportOptions { Conformance = conformance, Stamps = [PdfStamp.Watermark("DRAFT")] }, warnings.Add);

        PdfAReport report = PdfAConverter.Check(pdf, conformance);
        Assert.True(report.Succeeded, string.Join("\n", report.Unmet.Select(i => i.Clause + " " + i.Description)));
        Assert.Equal(5, pdf.RemoveStamps());
        if (conformance == PdfAConformance.PdfA1b)
        {
            LayoutWarning warning = Assert.Single(warnings, w => w.Kind == LayoutWarningKind.StampDrawnOpaque);
            Assert.Contains("DRAFT", warning.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain(warnings, w => w.Kind == LayoutWarningKind.StampDrawnOpaque);
        }
    }

    [Fact]
    public void AnOpaqueStampIsBlendedTowardWhite()
    {
        PdfStamp opaque = ExportPages.Opaque(PdfStamp.Watermark("DRAFT"));

        Assert.Equal(1, opaque.Opacity);
        Assert.Equal(new Egami.Pixels.Rgba8(217, 217, 217, 255), opaque.Color);
    }

    [Fact]
    public void TheDefaultsWriteTheSameFileAsBefore()
    {
        Document document = OddSections();
        byte[] plain = Save(document, PdfExportOptions.Default);

        Assert.Equal(plain, Save(document, new PdfExportOptions { Pages = null, BlankPages = BlankPageMode.Keep, Stamps = [] }));
        Assert.Equal(plain, Save(document, new PdfExportOptions { Pages = PdfPageRange.All }));
        Assert.Equal(plain, Save(document, new PdfExportOptions { Pages = PdfPageRange.Parse("1-z") }));
    }
}
