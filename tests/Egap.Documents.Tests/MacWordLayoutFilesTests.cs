using System.Buffers.Binary;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>
/// Word 4.0 and 5.1a for the Macintosh: the 17 test documents Word wrote from RTF files (tests/files/macword/layout, with the RTF,
/// the dialogs' numbers and what Print Preview showed in each version), read against what Word showed, and the Fast Save
/// files that Word 4.0 and 5.1a wrote.
/// </summary>
public sealed class MacWordLayoutFilesTests
{
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "files", "macword", "layout");

    private static Document Load(string version, string name)
    {
        Document document = Document.Load(Path.Combine(Folder, $"{version}-{name}.bin"), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Empty(warnings);
        return document;
    }

    private static string Text(HeaderFooter story) => string.Concat(story.Descendants<Run>().Select(r => r.Text));

    private static HeaderFooter Story(Section section, HeaderFooterKind kind) => section.HeadersFooters.Single(h => h.Kind == kind);

    private static List<Paragraph> Paragraphs(Document document, int section = 0) => [.. document.Sections[section].Body.Descendants<Paragraph>()];

    private static SectionStart StartOf(Section section) => section.PageSetup.SectionStart ?? SectionStart.NewPage;

    private static IEnumerable<LineBox> Lines(PageLayout page, PageArea area) =>
        page.Boxes.OfType<AreaBox>().Where(a => a.Area == area).SelectMany(a => a.Descendants()).OfType<LineBox>();

    private static List<string> AreaLines(Document document, PageArea area) =>
        [.. document.Layout().Pages.Select(page => string.Join(' ', Lines(page, area).Select(l => l.Text)))];

    // ---- The page (Format > Document, File > Page Setup; the numbers are in notes/*-m-margins.txt and its kin) ----

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void TheMarginsAreThoseOfFormatDocument(string version)
    {
        // Word 4.0 and 5.1a show left 1.5in, right 1.25in, top 0.75in, bottom 1in, no gutter, default tab stops 0.5in.
        Document document = Load(version, "m-margins");

        PageSetup setup = document.Sections.Single().PageSetup;
        Assert.Equal((612, 792), (setup.PageWidth, setup.PageHeight));
        Assert.Equal((54, 72, 108, 90, 0), (setup.MarginTop, setup.MarginBottom, setup.MarginLeft, setup.MarginRight, setup.Gutter));
        Assert.Equal((36, 36), (setup.HeaderDistance, setup.FooterDistance));
        Assert.Equal(36, document.Settings.DefaultTabStop);
        Assert.Equal(SectionStart.NewPage, StartOf(document.Sections[0]));
        Assert.Equal(1, setup.ColumnCount ?? 1);
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void TheA4PaperAndTheGutterAreKept(string version)
    {
        // Neither version's printer offers A4, but Word keeps the 8.27 x 11.69in the RTF gave and draws the page that shape.
        PageSetup setup = Load(version, "m-a4").Sections.Single().PageSetup;

        Assert.Equal((595.3, 841.9), (setup.PageWidth, setup.PageHeight));
        Assert.Equal((72, 72, 72, 72, 36), (setup.MarginTop, setup.MarginBottom, setup.MarginLeft, setup.MarginRight, setup.Gutter));
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void ALandscapePageIsLaidOutWide(string version)
    {
        // Word's preview draws 11 x 8.5in, though Page Setup shows the printer's portrait.
        PageSetup setup = Load(version, "m-landscape").Sections.Single().PageSetup;

        Assert.Equal((792, 612, PageOrientation.Landscape), (setup.PageWidth, setup.PageHeight, setup.Orientation));
        Assert.Equal((72, 72, 72, 72), (setup.MarginTop, setup.MarginBottom, setup.MarginLeft, setup.MarginRight));
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void AWholeDocumentHasOnePageSizeAndSetOfMargins(string version)
    {
        // s-margins asked for a landscape section with other margins and an A4 section with a left margin of 2in. Word 4.0 and
        // 5.1a drop them: page size and margins are the document's, and only the header and footer distances are a section's.
        Document document = Load(version, "s-margins");

        Assert.Equal(3, document.Sections.Count);
        foreach (Section section in document.Sections)
        {
            PageSetup setup = section.PageSetup;
            Assert.Equal((612, 792, 90, 90, 72, 72), (setup.PageWidth, setup.PageHeight, setup.MarginLeft, setup.MarginRight, setup.MarginTop, setup.MarginBottom));
        }

        Assert.Equal([36.0, 18.0, 36.0], document.Sections.Select(s => s.PageSetup.HeaderDistance).ToArray());
        Assert.Equal([36.0, 18.0, 36.0], document.Sections.Select(s => s.PageSetup.FooterDistance).ToArray());
    }

    // ---- Sections ----

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void ASectionStartsAsFormatSectionSays(string version)
    {
        // The dialogs: No Break, New Page, No Break, New Column; and New Page, Odd Page, Even Page and, with none given, New Page.
        Assert.Equal([SectionStart.Continuous, SectionStart.NewPage, SectionStart.Continuous, SectionStart.NewColumn],
            Load(version, "s-breaks").Sections.Select(StartOf).ToArray());
        Assert.Equal([SectionStart.NewPage, SectionStart.OddPage, SectionStart.EvenPage, SectionStart.NewPage],
            Load(version, "s-breaks-oddeven").Sections.Select(StartOf).ToArray());
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void SectionBreaksPlaceThePagesAsPrintPreviewDid(string version)
    {
        // Print Preview: three pages (the second holds sections 2 and 3, the third the New Column of section 4); and pages
        // 1, 3, 4 and 5 for the odd and even page breaks, with the blank page between 1 and 3 that the odd page asks for.
        DocumentLayout breaks = Load(version, "s-breaks").Layout();
        Assert.Equal(["1", "2", "3"], breaks.Pages.Select(p => p.Number));

        DocumentLayout oddEven = Load(version, "s-breaks-oddeven").Layout();
        Assert.Equal(["1", "2", "3", "4", "5"], oddEven.Pages.Select(p => p.Number));
        Assert.Equal([false, true, false, false, false], oddEven.Pages.Select(p => p.IsInserted));
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void ColumnsHaveTheirCountAndSpacing(string version)
    {
        // Format Section: columns 1, 2 and 3 with 0.5in, 0.25in and 0.5in between; all No Break.
        Document document = Load(version, "s-columns");

        Assert.Equal([1, 2, 3], document.Sections.Select(s => s.PageSetup.ColumnCount ?? 1).ToArray());
        Assert.Equal([36.0, 18.0, 36.0], document.Sections.Select(s => s.PageSetup.ColumnSpacing ?? 36).ToArray());
        Assert.All(document.Sections, s => Assert.Equal(SectionStart.Continuous, StartOf(s)));
    }

    // ---- Headers, footers and page numbers ----

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void AHeaderAndAFooterWithAPageNumberAreOnEveryPage(string version)
    {
        Document document = Load(version, "h-header-footer");

        Section section = document.Sections.Single();
        Assert.Equal(2, section.HeadersFooters.Count);
        Assert.Equal("HEADER-ALL", Text(Story(section, HeaderFooterKind.HeaderPrimary)));
        HeaderFooter footer = Story(section, HeaderFooterKind.FooterPrimary);
        Assert.Equal("FOOTER-ALL page PAGE1", Text(footer));
        Assert.Equal(FieldKind.Page, footer.Descendants<FieldStart>().Single().GetField()!.Kind);
        Assert.Equal(["FOOTER-ALL page 1", "FOOTER-ALL page 2", "FOOTER-ALL page 3"], AreaLines(document, PageArea.Footer));
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void TheFirstPageHasItsOwnHeaderAndFooter(string version)
    {
        Document document = Load(version, "h-first-page");

        Section section = document.Sections.Single();
        Assert.True(section.PageSetup.DifferentFirstPage);
        Assert.Equal("HEADER-FIRST", Text(Story(section, HeaderFooterKind.HeaderFirst)));
        Assert.Equal("FOOTER-FIRST", Text(Story(section, HeaderFooterKind.FooterFirst)));
        Assert.Equal(["HEADER-FIRST", "HEADER-REST"], AreaLines(document, PageArea.Header));
        Assert.Equal(["FOOTER-FIRST", "FOOTER-REST page 2"], AreaLines(document, PageArea.Footer));
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void EvenAndOddHeadersAreOnTheirPages(string version)
    {
        // Word shows HEADER-ODD right-aligned on pages 1 and 3 and HEADER-EVEN at the left on pages 2 and 4; the dialog calls the
        // setting Even/Odd Headers.
        Document document = Load(version, "h-facing");

        Assert.True(document.Settings.EvenAndOddHeaders);
        Assert.Equal(["HEADER-ODD (right page)", "HEADER-EVEN (left page)", "HEADER-ODD (right page)", "HEADER-EVEN (left page)"], AreaLines(document, PageArea.Header));
        Assert.Equal(["FOOTER-ODD page 1", "FOOTER-EVEN page 2", "FOOTER-ODD page 3", "FOOTER-EVEN page 4"], AreaLines(document, PageArea.Footer));
        Section section = document.Sections.Single();
        Assert.Equal(ParagraphAlignment.Right, Story(section, HeaderFooterKind.HeaderPrimary).Descendants<Paragraph>().First().Format.Alignment);
    }

    [Theory]
    [InlineData("w4", "DATE \\@ \"M/d/yy\"")]
    [InlineData("w51", "DATE \\@ \"MMMM d, yyyy\"")]
    public void TheDateTimeAndPageOfAHeaderAreFields(string version, string dateCode)
    {
        // Word 4.0 shows the date as 12/22/26 and Word 5.1a as December 22, 2026; both show the time as 9:31 AM.
        Document document = Load(version, "h-date");

        HeaderFooter header = Story(document.Sections.Single(), HeaderFooterKind.HeaderPrimary);
        List<Field> fields = [.. header.Descendants<FieldStart>().Select(f => f.GetField()!)];
        Assert.Equal([FieldKind.Date, FieldKind.Time, FieldKind.Page], fields.Select(f => f.Kind).ToArray());
        Assert.Equal(dateCode, fields[0].Code.Trim());
        Assert.Equal("TIME \\@ \"h:mm AM/PM\"", fields[1].Code.Trim());
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void AnAutomaticPageNumberEndsWhereTheSectionPutsItFromTheRightEdge(string version)
    {
        // Word's dialog says Margin Page Numbers From Top 10.25in and From Right 4.44in (not From Left, as the RTF has it), and
        // its preview draws the number's right edge 4.06in from the left edge of the page.
        Document document = Load(version, "p-autonum");

        HeaderFooter footer = document.Sections.Single().HeadersFooters.Single();
        Assert.Equal(HeaderFooterKind.FooterPrimary, footer.Kind);
        Paragraph number = footer.Descendants<Paragraph>().Single();
        Assert.Equal(ParagraphAlignment.Right, number.Format.Alignment);
        Assert.Equal((10440 - (12240 - 6390)) / 20.0, number.Format.RightIndent);
        Assert.Equal(FieldKind.Page, footer.Descendants<FieldStart>().Single().GetField()!.Kind);
        Assert.Equal(["1", "2"], document.Layout().Pages.Select(p => p.Number));
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void PageNumbersTakeTheirFormatAndRestart(string version)
    {
        // Section 1: i ii iii, Restart at 1, and a footer "FOOTER page" with the number; Word 4 and 5 have no start-at number,
        // so the RTF's 5 is lost. Section 2 continues in arabic and keeps the footer of the section before.
        Document document = Load(version, "p-numfmt");

        Assert.Equal((NumberStyle.LowerRoman, 1), (document.Sections[0].PageSetup.PageNumberStyle, document.Sections[0].PageSetup.PageNumberStart));
        Assert.Null(document.Sections[1].PageSetup.PageNumberStart);
        Assert.Empty(document.Sections[1].HeadersFooters);
        DocumentLayout layout = document.Layout();
        Assert.Equal(["i", "ii", "3"], layout.Pages.Select(p => p.Number));
        Assert.Equal(["FOOTER page i", "FOOTER page ii", "FOOTER page 3"],
            layout.Pages.Select(p => Lines(p, PageArea.Footer).Select(l => l.Text).Single(t => t.StartsWith("FOOTER", StringComparison.Ordinal))));
    }

    // ---- Paragraphs and characters ----

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void TabStopsHaveTheirAlignmentAndLeader(string version)
    {
        // The ruler: left 1in, centre 3in, right 5in and a decimal tab at 6in with a dot leader; then right tabs at 5in
        // with a hyphen, a dot and an underscore leader.
        List<Paragraph> paragraphs = Paragraphs(Load(version, "t-tabs"));

        TabStop[] stops = [new(72), new(216, TabAlignment.Center), new(360, TabAlignment.Right), new(432, TabAlignment.Decimal, TabLeader.Dot)];
        Assert.Equal(stops, paragraphs.Single(p => p.GetText().StartsWith("L\t", StringComparison.Ordinal)).Format.TabStops);
        Assert.Equal(stops, paragraphs.Single(p => p.GetText().StartsWith("aa\t", StringComparison.Ordinal)).Format.TabStops);
        List<Paragraph> leaders = [.. paragraphs.Where(p => p.Format.TabStops is { Count: 1 })];
        Assert.Equal([TabLeader.Hyphen, TabLeader.Dot, TabLeader.Underscore], leaders.Select(p => p.Format.TabStops![0].Leader).ToArray());
        Assert.All(leaders, p => Assert.Equal((360, TabAlignment.Right), (p.Format.TabStops![0].Position, p.Format.TabStops[0].Alignment)));
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void LineSpacingIsAtLeastOrExactly(string version)
    {
        // Word 4.0 and 5.1a have no multiples of a line: single, double and one and a half lines are At Least 12, 24 and 18
        // points; exactly 24 is Exactly.
        List<Paragraph> paragraphs = [.. Paragraphs(Load(version, "b-spacing-borders")).Where(p => p.GetText().StartsWith("LINE", StringComparison.Ordinal))];

        Assert.Equal(
            [(LineSpacingRule.AtLeast, 12.0), (LineSpacingRule.AtLeast, 24.0), (LineSpacingRule.Exactly, 24.0), (LineSpacingRule.AtLeast, 24.0), (LineSpacingRule.AtLeast, 18.0)],
            paragraphs.Select(p => (p.Format.LineSpacingRule!.Value, p.Format.LineSpacing!.Value)).ToArray());
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void ParagraphBordersAndShadingAreRead(string version)
    {
        // Format Border: a box of single lines 3 points from the text; a single line above and a double one below; a thick line
        // at the left; a box with 20% shading, which Word 4.0 has no dialog for.
        List<Paragraph> paragraphs = [.. Paragraphs(Load(version, "b-spacing-borders")).Where(p => p.GetText().StartsWith("BORDER", StringComparison.Ordinal))];

        ParagraphFormat box = paragraphs[0].Format;
        Assert.All(new[] { box.BorderTop, box.BorderLeft, box.BorderBottom, box.BorderRight }, b => Assert.Equal((BorderStyle.Single, 3.0), (b!.Style, b.Space)));
        ParagraphFormat rules = paragraphs[1].Format;
        Assert.Equal(BorderStyle.Single, rules.BorderTop!.Style);
        Assert.Equal(BorderStyle.Double, rules.BorderBottom!.Style);
        Assert.Null(rules.BorderLeft);
        ParagraphFormat thick = paragraphs[2].Format;
        Assert.Equal(BorderStyle.Thick, thick.BorderLeft!.Style);
        Assert.Null(thick.BorderTop);
        ParagraphFormat shaded = paragraphs[3].Format;
        Assert.Equal(BorderStyle.Single, shaded.BorderTop!.Style);
        Assert.Equal(version == "w51" ? 20 : null, shaded.Shading?.Percent);
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void StrikeThroughRaisedAndLoweredTextAndCharacterSpacingAreRead(string version)
    {
        // Format Character: Strikethru; Superscript by 6pt and Subscript by 4pt (the file has half points: 12 and -8); Expanded by
        // 3pt and Condensed by 1.5pt (sixteenths of a point: 48 and -24).
        Dictionary<string, RunFormat> formats = [];
        foreach (Run run in Load(version, "c-strike-raised").Sections[0].Body.Descendants<Run>())
        {
            formats[run.Text] = run.Format;
        }

        Assert.True(formats["struck through"].Strikethrough);
        Assert.Equal(6, formats["raised"].Position);
        Assert.Equal(-4, formats["lowered"].Position);
        Assert.Equal(3, formats["e x p a n d e d"].Spacing);
        Assert.Equal(-1.5, formats["condensed"].Spacing);
    }

    [Theory]
    [InlineData("w4")]
    [InlineData("w51")]
    public void FootnotesStartAtTheNumberTheDocumentGives(string version)
    {
        // Format Document: footnotes at the bottom of the page, numbered from 3.
        Document document = Load(version, "n-footnotes");

        Assert.Equal(3, document.Settings.FootnoteStartAt);
        List<Footnote> notes = [.. document.Sections[0].Body.Descendants<Footnote>()];
        Assert.Equal(["3", "4"], notes.Select(n => n.Mark));
        Assert.Equal(["3 First note.", "4 Second note."], Lines(document.Layout().Pages[0], PageArea.Notes).Select(l => l.Text));
    }

    // ---- Fast Save: the files Word 4.0 and 5.1a wrote when the document was saved again under its own name ----

    private static byte[] Fork(string name)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Folder, name + ".bin"));
        return bytes[128..(128 + (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(83)))];
    }

    [Theory]
    [InlineData("w4", 0x20, 419)]
    [InlineData("w51", 0x24, 420)]
    public void AFastSavedDocumentIsReadThroughItsPieceTable(string version, int flags, int length)
    {
        // The header's flags say two Fast Saves ($20 and $24); the piece table (zone 18) has no $01 block; the full save has
        // none of either. Word 5.1a flags the pieces from before the first edit $8002, so the flags are not read.
        byte[] fork = Fork($"{version}-m-margins-fast");
        Assert.Equal(flags, fork[0x0A]);
        Assert.NotEqual(0, BinaryPrimitives.ReadUInt16BigEndian(fork.AsSpan(0x40 + (6 * 18) + 4)));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(Fork($"{version}-m-margins").AsSpan(0x40 + (6 * 18) + 4)));

        string text = string.Concat(Load(version, "m-margins-fast").Sections.Single().Body.Descendants<Paragraph>().Select(p => p.GetText() + "\r"));
        string full = string.Concat(Load(version, "m-margins").Sections.Single().Body.Descendants<Paragraph>().Select(p => p.GetText() + "\r"));
        Assert.Equal(length, text.Length);
        Assert.Contains("Margins: Letter, left 1.5in, right 1.25in, top 0.75in, bottom 1in.", text, StringComparison.Ordinal);
        Assert.EndsWith(full[full.IndexOf("Body line 2", StringComparison.Ordinal)..], text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("w4", "zz|qqMargins: Letter, left 1.5in, right 1.25in, top 0.75in, bottom 1in.|Bo")]
    [InlineData("w51", "Body")]
    public void TheBoldTheFastSaveWroteIsOnTheBoldPieces(string version, string bold)
    {
        // The property word $3C81 (sprm $3C, bold, with the toggle operand $81) is on exactly the bold pieces. Word 4.0 made the
        // first line bold and the file's bold piece goes two characters past it; Word 5.1a bolded the word Body.
        Document document = Load(version, "m-margins-fast");

        string[] runs = [.. document.Sections.Single().Body.Descendants<Run>().Where(r => r.Format.Bold == true).Select(r => r.Text)];
        Assert.Equal(bold, string.Join('|', runs));
    }

    // ---- The layout against the screenshots (Print Preview, 0.84 pixel to the point: one pixel is 1.2 points) ----

    [Fact]
    public void TheHeaderAndFooterAreWhereWord5PrintPreviewDrewThem()
    {
        // w51-h-header-footer-p1.png: the header's text starts 90.4pt from the left and its letters end (baseline) 48.8pt from
        // the top; the footer's baseline is 752.8pt from the top; the first body line's baseline is 84.4pt from the top. The
        // preview resolves 1.2pt, and Egap lays out in a font that is not Word's New York, so the tolerance is 2.5pt.
        PageLayout page = Load("w51", "h-header-footer").Layout().Pages[0];

        LineBox header = Lines(page, PageArea.Header).Single(l => l.Text.StartsWith("HEADER-ALL", StringComparison.Ordinal));
        LineBox footer = Lines(page, PageArea.Footer).Single(l => l.Text.StartsWith("FOOTER-ALL", StringComparison.Ordinal));
        LineBox body = Lines(page, PageArea.Body).First(l => l.Text.StartsWith("Page one", StringComparison.Ordinal));
        Assert.InRange(header.Bounds.X, 90.4 - 2.5, 90.4 + 2.5);
        Assert.InRange(header.Baseline, 48.8 - 2.5, 48.8 + 2.5);
        Assert.InRange(footer.Baseline, 752.8 - 2.5, 752.8 + 2.5);
        Assert.InRange(body.Baseline, 84.4 - 2.5, 84.4 + 2.5);
    }

    [Fact]
    public void TheLeftMarginIsWhereWord5PrintPreviewDrewIt()
    {
        // w51-m-margins-p1.png: the first body line's ink starts 107.0pt from the left edge (the margin is 108pt).
        PageLayout page = Load("w51", "m-margins").Layout().Pages[0];

        Assert.InRange(Lines(page, PageArea.Body).First(l => l.Text.StartsWith("Margins", StringComparison.Ordinal)).Bounds.X, 107.0 - 2.5, 107.0 + 2.5);
    }

    [Fact]
    public void TheAutomaticPageNumberIsWhereWord5PrintPreviewDrewIt()
    {
        // w51-p-autonum-p2.png: the digit's ink ends 290.2pt from the left edge (the dialog says 4.44in from the right: 292.5pt)
        // and starts 740.9pt from the top.
        PageLayout page = Load("w51", "p-autonum").Layout().Pages[1];

        LineBox number = Lines(page, PageArea.Footer).Single();
        Assert.InRange(number.Bounds.Right, 290.2 - 2.5, 290.2 + 2.5);
        Assert.InRange(number.Bounds.Y, 740.9 - 4, 740.9 + 2.5);
    }

    [Fact]
    public void TheRightAlignedHeaderEndsAtTheRightMarginAsWord5PrintPreviewDrewIt()
    {
        // w51-h-facing-p1.png: HEADER-ODD's ink ends 519.7pt from the left edge (the right margin is at 522pt).
        PageLayout page = Load("w51", "h-facing").Layout().Pages[0];

        Assert.InRange(Lines(page, PageArea.Header).Single().Bounds.Right, 519.7 - 2.5, 519.7 + 2.5);
    }
}
