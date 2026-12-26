using System.Text;

using Egap.Documents.Odf;

namespace Egap.Documents.Tests;

/// <summary>The ODT reader: what files say about drawings, fields, styles, numbering, sections and links.</summary>
public sealed partial class OdtReaderTests
{
    private const string PictureFrame = "<draw:frame text:anchor-type=\"as-char\" svg:width=\"2cm\" svg:height=\"2cm\"><draw:image xlink:href=\"Pictures/a.png\"/></draw:frame>";

    private static Parts WithPicture(string body, string automatic = "") =>
        new(body, automatic, Files: new Dictionary<string, byte[]> { ["Pictures/a.png"] = Png });

    private static string ListStyle(string name, params string[] levels) => $"<text:list-style style:name=\"{name}\">{string.Concat(levels)}</text:list-style>";

    private static string NumberLevel(int level, string format = "1", string suffix = ".") =>
        $"<text:list-level-style-number text:level=\"{level}\" style:num-format=\"{format}\" style:num-suffix=\"{suffix}\"/>";

    [Fact]
    public void ALinkedPictureKeepsItsLink()
    {
        Document document = Read(WithPicture($"<text:p><draw:a xlink:type=\"simple\" xlink:href=\"https://example.org/\">{PictureFrame}</draw:a></text:p>"));
        Hyperlink link = Assert.Single(document.Descendants<Hyperlink>());
        Assert.Equal("https://example.org/", link.Address);
        Assert.Single(link.Inlines.OfType<Picture>());
    }

    [Fact]
    public void ATurnedTextFrameIsTurnedAndATurnedPictureIsWarnedOf()
    {
        const string Turn = "draw:transform=\"rotate (1.5707963) translate (2cm 5cm)\" svg:width=\"4cm\" svg:height=\"2cm\"";
        Document box = Read($"<text:p><draw:frame text:anchor-type=\"paragraph\" {Turn}><draw:text-box><text:p>Up</text:p></draw:text-box></draw:frame></text:p>");
        Assert.NotEqual(0, Assert.Single(box.Descendants<Shape>()).Rotation);

        Read(WithPicture($"<text:p><draw:frame text:anchor-type=\"paragraph\" {Turn}><draw:image xlink:href=\"Pictures/a.png\"/></draw:frame></text:p>"), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.LayoutApproximated);
    }

    [Theory]
    [InlineData("fo:padding=\"0cm\"", 0, 0, 0, 0)]
    [InlineData("fo:padding=\"2pt\" fo:padding-left=\"9pt\"", 9, 2, 2, 2)]
    [InlineData("", 0, 0, 0, 0)]
    public void ATextFramesPaddingIsItsInsets(string padding, double left, double top, double right, double bottom)
    {
        string automatic = $"<style:style style:name=\"fr1\" style:family=\"graphic\"><style:graphic-properties {padding}/></style:style>";
        Document document = Read("<text:p><draw:frame draw:style-name=\"fr1\" text:anchor-type=\"as-char\" svg:width=\"4cm\" svg:height=\"2cm\"><draw:text-box><text:p>In</text:p></draw:text-box></draw:frame></text:p>", automatic);
        Assert.Equal((left, top, right, bottom), Assert.Single(document.Descendants<Shape>()).TextInsets);
    }

    [Theory]
    [InlineData("text:select-page=\"next\"", "+ 1")]
    [InlineData("text:select-page=\"previous\"", "- 1")]
    [InlineData("text:select-page=\"current\" text:page-adjust=\"3\"", "+ 3")]
    public void AnOffsetPageNumberCountsFromItsPage(string attributes, string formula)
    {
        Document document = Read(new Parts($"<text:p>See page <text:page-number {attributes}>5</text:page-number></text:p>"), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.LayoutApproximated);
        FieldStart[] fields = [.. document.Descendants<FieldStart>()];
        Assert.Equal(2, fields.Length);
        Assert.Equal("=", FieldCode.Parse(fields[0].GetField()!.Code).Instruction);
        Assert.Equal("PAGE", fields[1].GetField()!.Code.Trim());
        Assert.EndsWith(formula, fields[0].GetField()!.Code.TrimEnd(), StringComparison.Ordinal);
        document.UpdateFields();
        Assert.Equal("5", string.Concat(fields[0].GetField()!.ResultNodes.OfType<Run>().Select(r => r.Text)));
    }

    [Theory]
    [InlineData("<style:font-face style:name=\"F1\" svg:font-family=\"'Times New Roman', serif\"/>", "style:font-name=\"F1\"", "Times New Roman")]
    [InlineData("", "fo:font-family=\"Arial, Helvetica, sans-serif\"", "Arial")]
    [InlineData("", "fo:font-family=\"'A, B', serif\"", "A, B")]
    public void TheFirstFamilyOfAListNamesTheFont(string face, string property, string expected)
    {
        string flat = $"<office:document {Namespaces} office:mimetype=\"application/vnd.oasis.opendocument.text\"><office:font-face-decls>{face}</office:font-face-decls>"
            + $"<office:automatic-styles><style:style style:name=\"T1\" style:family=\"text\"><style:text-properties {property}/></style:style></office:automatic-styles>"
            + "<office:body><office:text><text:p><text:span text:style-name=\"T1\">a</text:span></text:p></office:text></office:body></office:document>";
        Document document = OdtFormat.Load(new MemoryStream(Encoding.UTF8.GetBytes(flat)));
        Assert.Equal(expected, Runs(document).Single().GetEffectiveFormat().FontAscii);
    }

    [Fact]
    public void ManyStylesOfOneLongNameGetShortIdsCheaply()
    {
        string name = new('n', 2000);
        string styles = string.Concat(Enumerable.Range(0, 500).Select(i => $"<style:style style:name=\"S{i}\" style:display-name=\"{name}\" style:family=\"paragraph\"/>"));
        byte[] bytes = Package(new Parts("<text:p>x</text:p>", Styles: styles));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Document document = OdtFormat.Load(new MemoryStream(bytes));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 100_000_000, $"{allocated:N0} bytes");
        List<string> ids = [.. document.Styles.OfType<ParagraphStyle>().Select(s => s.Id)];
        Assert.True(ids.Count >= 500);
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(ids, id => Assert.InRange(id.Length, 1, 253));
    }

    [Fact]
    public void TheMarginShorthandSetsEverySideWithoutItsOwn()
    {
        string automatic = "<style:style style:name=\"P1\" style:family=\"paragraph\"><style:paragraph-properties fo:margin=\"1in\" fo:margin-right=\"6pt\"/></style:style>";
        ParagraphFormat format = Paragraphs(Read("<text:p text:style-name=\"P1\">a</text:p>", automatic))[0].Format;
        Assert.Equal((72d, 6d, 72d, 72d), (format.LeftIndent, format.RightIndent, format.SpaceBefore, format.SpaceAfter));
    }

    [Theory]
    [InlineData("<style:tab-stops><style:tab-stop style:position=\"200pt\"/></style:tab-stops>", new double[] { 200 })]
    [InlineData("<style:tab-stops/>", new double[0])]
    [InlineData("", new double[] { 100, 300 })]
    public void AParagraphsTabStopsReplaceItsStyles(string own, double[] expected)
    {
        string styles = "<style:style style:name=\"Footer\" style:family=\"paragraph\"><style:paragraph-properties><style:tab-stops>"
            + "<style:tab-stop style:position=\"100pt\" style:type=\"center\"/><style:tab-stop style:position=\"300pt\" style:type=\"right\"/></style:tab-stops></style:paragraph-properties></style:style>"
            + "<style:style style:name=\"Child\" style:family=\"paragraph\" style:parent-style-name=\"Footer\"><style:paragraph-properties>" + own + "</style:paragraph-properties></style:style>";
        string automatic = "<style:style style:name=\"P1\" style:family=\"paragraph\" style:parent-style-name=\"Footer\"><style:paragraph-properties>" + own + "</style:paragraph-properties></style:style>";
        List<Paragraph> paragraphs = Paragraphs(Read("<text:p text:style-name=\"P1\">a</text:p><text:p text:style-name=\"Child\">b</text:p>", automatic, styles));
        Assert.All(paragraphs, p => Assert.Equal(expected, p.GetEffectiveFormat().TabStops.Select(t => t.Position)));
    }

    [Fact]
    public void ATenthListLevelLeavesTheNinthAlone()
    {
        string style = ListStyle("L1", [.. Enumerable.Range(1, 9).Select(l => NumberLevel(l)), "<text:list-level-style-bullet text:level=\"10\" text:bullet-char=\"*\"/>"]);
        string body = string.Concat(Enumerable.Repeat("<text:list><text:list-item>", 8)) + "<text:list><text:list-item><text:p>deep</text:p></text:list-item></text:list>"
            + string.Concat(Enumerable.Repeat("</text:list-item></text:list>", 8));
        Document document = Read(body.Replace("<text:list><text:list-item>", "<text:list text:style-name=\"L1\"><text:list-item>", StringComparison.Ordinal), style);
        ListLabel label = Paragraphs(document).Single(p => p.GetText() == "deep").ListLabel!;
        Assert.Equal(8, label.Level);
        Assert.Equal("1.", label.Text);
    }

    [Fact]
    public void SectionsBeforeALeftHeaderGetTheirEvenPagesToo()
    {
        string masters = "<style:master-page style:name=\"Standard\" style:page-layout-name=\"pm1\"><style:header><text:p>A</text:p></style:header><style:footer><text:p>F</text:p></style:footer></style:master-page>"
            + "<style:master-page style:name=\"Chapter\" style:page-layout-name=\"pm1\"><style:header><text:p>B</text:p></style:header><style:header-left><text:p>L</text:p></style:header-left></style:master-page>";
        string layout = "<style:page-layout style:name=\"pm1\"><style:page-layout-properties fo:page-width=\"200pt\" fo:page-height=\"200pt\" fo:margin=\"20pt\"/></style:page-layout>";
        string automatic = "<style:style style:name=\"P1\" style:family=\"paragraph\" style:master-page-name=\"Chapter\"/>";
        Document document = Read(new Parts("<text:p>one</text:p><text:p text:style-name=\"P1\">two</text:p>", automatic, Masters: masters, StylesAutomatic: layout));

        Assert.True(document.Settings.EvenAndOddHeaders);
        Assert.Equal("A", document.Sections[0].HeadersFooters.Single(h => h.Kind == HeaderFooterKind.HeaderEven).GetText().Trim());
        Assert.Equal("F", document.Sections[0].HeadersFooters.Single(h => h.Kind == HeaderFooterKind.FooterEven).GetText().Trim());
    }

    [Fact]
    public void ATableAlignedToItsMarginsKeepsThem()
    {
        string automatic = "<style:style style:name=\"T1\" style:family=\"table\"><style:table-properties style:width=\"200pt\" table:align=\"margins\" fo:margin-left=\"60pt\" fo:margin-right=\"80pt\"/></style:style>";
        Document document = Read("<table:table table:style-name=\"T1\"><table:table-column/><table:table-row><table:table-cell><text:p>a</text:p></table:table-cell></table:table-row></table:table>", automatic);
        TableFormat format = Assert.Single(document.Descendants<Table>()).Format;
        Assert.Equal(TableWidth.Points(200), format.Width);
        Assert.Equal(60, format.Indent);
    }

    [Fact]
    public void NumberedParagraphsAreNumbered()
    {
        string style = ListStyle("L1", NumberLevel(1), NumberLevel(2, "a", ")"));
        static string Numbered(string text, string attributes) =>
            $"<text:numbered-paragraph text:list-id=\"l1\" text:style-name=\"L1\" {attributes}><text:p>{text}</text:p></text:numbered-paragraph>";
        Document document = Read(Numbered("one", "") + "<text:p>between</text:p>" + Numbered("two", "") + Numbered("sub", "text:level=\"2\"") + Numbered("seven", "text:start-value=\"7\""), style);
        Assert.Equal(["1.", null, "2.", "a)", "7."], Paragraphs(document).Select(p => p.ListLabel?.Text));
    }

    [Fact]
    public void AHeadingRestartsItsNumber()
    {
        string styles = "<text:outline-style style:name=\"Outline\"><text:outline-level-style text:level=\"1\" style:num-format=\"1\" style:num-suffix=\".\"/></text:outline-style>";
        string body = "<text:h text:outline-level=\"1\">A</text:h><text:h text:outline-level=\"1\" text:restart-numbering=\"true\" text:start-value=\"5\">B</text:h><text:h text:outline-level=\"1\">C</text:h>";
        Assert.Equal(["1.", "5.", "6."], Paragraphs(Read(body, styles: styles)).Select(p => p.ListLabel?.Text));
    }

    [Theory]
    [InlineData("text:display=\"none\"")]
    [InlineData("text:display=\"condition\" text:condition=\"ooow:x\" text:is-hidden=\"true\"")]
    public void AHiddenSectionIsNotShownAndIsSavedAgain(string hidden)
    {
        Document document = Read(new Parts($"<text:p>a</text:p><text:section text:name=\"S\" {hidden}><text:p>unseen</text:p></text:section><text:p>b</text:p>"), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Equal(["a", "b"], Paragraphs(document).Select(p => p.GetText()));
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);

        using MemoryStream saved = new();
        OdtFormat.Save(document, saved);
        saved.Position = 0;
        Document again = OdtFormat.Load(saved, out IReadOnlyList<ConversionWarning> second);
        Assert.Equal(["a", "b"], Paragraphs(again).Select(p => p.GetText()));
        Assert.Contains(second, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Fact]
    public void AnIndexsColumnsAreRead()
    {
        string automatic = "<style:style style:name=\"Sect1\" style:family=\"section\"><style:section-properties><style:columns fo:column-count=\"2\"/></style:section-properties></style:style>";
        string body = "<text:p>a</text:p><text:alphabetical-index text:style-name=\"Sect1\" text:name=\"I\"><text:alphabetical-index-source/><text:index-body><text:p>entry</text:p></text:index-body></text:alphabetical-index>";
        Document document = Read(body, automatic);
        Section columns = Assert.Single(document.Sections, s => s.PageSetup.ColumnCount == 2);
        Assert.Contains("entry", columns.Body.GetText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<style:style style:name=\"P1\" style:family=\"paragraph\" style:master-page-name=\"Other\"/>")]
    [InlineData("<style:style style:name=\"P1\" style:family=\"paragraph\"/>")]
    public void AContentsFieldStartsAtItsFirstEntry(string automatic)
    {
        string masters = "<style:master-page style:name=\"Standard\"/><style:master-page style:name=\"Other\"/>";
        string body = "<text:p>a</text:p><text:p>b</text:p><text:p>c</text:p><text:table-of-content text:name=\"T\"><text:table-of-content-source/>"
            + "<text:index-body><text:p text:style-name=\"P1\">one</text:p><text:p>two</text:p></text:index-body></text:table-of-content>";
        Document document = Read(new Parts(body, automatic, Masters: masters));
        Paragraph start = (Paragraph)Assert.Single(document.Descendants<FieldStart>()).Parent!;
        Assert.EndsWith("one", start.GetText(), StringComparison.Ordinal);
        Assert.StartsWith("two", ((Paragraph)Assert.Single(document.Descendants<FieldEnd>()).Parent!).GetText(), StringComparison.Ordinal);
        Assert.Equal(5, document.Descendants<Paragraph>().Count());
    }

    [Theory]
    [InlineData("../annex.odt", "annex.odt")]
    [InlineData("../../up.odt", "../up.odt")]
    [InlineData("https://example.org/", "https://example.org/")]
    public void APackagesRelativeLinksStartOutsideIt(string href, string address)
    {
        Document document = Read($"<text:p><text:a xlink:type=\"simple\" xlink:href=\"{href}\">x</text:a></text:p>");
        Assert.Equal(address, Assert.Single(document.Descendants<Hyperlink>()).Address);
    }

    [Fact]
    public void AReplyNamesTheCommentItAnswers()
    {
        static string Comment(string attributes, string text) => $"<office:annotation {attributes}><dc:creator>A</dc:creator><text:p>{text}</text:p></office:annotation>";
        Document document = Read("<text:p>x" + Comment("office:name=\"c1\"", "first") + "<office:annotation-end office:name=\"c1\"/>"
            + Comment("loext:parent-name=\"c1\"", "answer") + "</text:p>");
        Comment[] comments = [.. document.Descendants<Comment>()];
        Assert.Equal(comments[0].Id, comments[1].ParentId);
    }
}
