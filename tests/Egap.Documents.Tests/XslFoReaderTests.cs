using System.Diagnostics;
using System.Globalization;
using System.Text;

using Egap.Documents.Layout;
using Egap.Documents.XslFo;

namespace Egap.Documents.Tests;

/// <summary>The XSL-FO reader: the FO tree, the property engine and the mapping of formatting objects onto the document model.</summary>
public sealed class XslFoReaderTests
{
    private const string Masters = """
        <fo:layout-master-set>
          <fo:simple-page-master master-name="page" page-width="210mm" page-height="297mm" margin="10mm 20mm">
            <fo:region-body margin-top="15mm" margin-bottom="10mm"/>
            <fo:region-before extent="10mm"/>
            <fo:region-after extent="8mm"/>
          </fo:simple-page-master>
        </fo:layout-master-set>
        """;

    private static string Fo(string flow, string sequence = "", string root = "", string masters = Masters) => $"""
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" xmlns:svg="http://www.w3.org/2000/svg" {root}>
          {masters}
          <fo:page-sequence master-reference="page" {sequence}>
            <fo:flow flow-name="xsl-region-body">{flow}</fo:flow>
          </fo:page-sequence>
        </fo:root>
        """;

    private static Document Read(string flow, out IReadOnlyList<ConversionWarning> warnings, string sequence = "") => XslFoFormat.Parse(Fo(flow, sequence), out warnings);

    private static Document Read(string flow, string sequence = "") => Read(flow, out _, sequence);

    private static List<Paragraph> Paragraphs(Document document) => [.. document.Sections[0].Body.Blocks.OfType<Paragraph>()];

    // ---- Expressions and properties ---------------------------------------------------------------------------------

    private sealed class Context : IFoExpressionContext
    {
        public double EmSize(string property) => 10;

        public double PixelSize => 0.75;

        public IReadOnlyList<FoValue>? Function(string function, string property) => null;
    }

    [Theory]
    [InlineData("12pt", 12)]
    [InlineData("1in", 72)]
    [InlineData("2.54cm", 72)]
    [InlineData("25.4mm", 72)]
    [InlineData("6pc", 72)]
    [InlineData("96px", 72)]
    [InlineData("2em", 20)]
    [InlineData("1in + 6pt", 78)]
    [InlineData("2 * 3pt", 6)]
    [InlineData("12pt div 2", 6)]
    [InlineData("-(3pt)", -3)]
    [InlineData("max(2pt, 5pt)", 5)]
    [InlineData("abs(-4pt)", 4)]
    [InlineData("round(2.6)", 3)]
    public void LengthsAndArithmeticEvaluate(string text, double points)
    {
        List<FoValue> values = FoExpression.Evaluate(text, new Context(), "width");
        Assert.Single(values);
        Assert.Equal(points, values[0].Resolve(0), 3);
    }

    [Fact]
    public void PercentagesAndProportionalWidthsStayApartUntilResolved()
    {
        FoValue value = FoExpression.Evaluate("50% - 6pt", new Context(), "width")[0];
        Assert.Equal(94, value.Resolve(200), 3);
        FoValue proportional = FoExpression.Evaluate("proportional-column-width(2)", new Context(), "column-width")[0];
        Assert.Equal(2, proportional.Proportional);
    }

    [Fact]
    public void SpaceSeparatedLengthsAreAListNotASubtraction()
    {
        List<FoValue> values = FoExpression.Evaluate("1pt -2pt", new Context(), "margin");
        Assert.Equal(2, values.Count);
        Assert.Equal(-2, values[1].Resolve(0), 3);
    }

    [Theory]
    [InlineData("#f00", 255, 0, 0)]
    [InlineData("#00ff00", 0, 255, 0)]
    [InlineData("rgb(0, 0, 255)", 0, 0, 255)]
    [InlineData("rgb-icc(10, 20, 30, #CMYK, 0, 0, 0, 1)", 10, 20, 30)]
    public void ColoursEvaluate(string text, byte r, byte g, byte b)
    {
        FoValue value = FoExpression.Evaluate(text, new Context(), "color")[0];
        Assert.Equal(FoValueKind.Color, value.Kind);
        Assert.Equal((r, g, b), (value.Color.R, value.Color.G, value.Color.B));
    }

    [Theory]
    [InlineData("navy", 0, 0, 128)]
    [InlineData("orange", 255, 165, 0)]
    [InlineData("Silver", 192, 192, 192)]
    public void ColourNamesAreKnown(string name, byte r, byte g, byte b)
    {
        Egami.Pixels.Rgba8 color = FoColors.Named(name)!.Value;
        Assert.Equal((r, g, b), (color.R, color.G, color.B));
    }

    [Fact]
    public void InheritedPropertiesFlowDownAndOthersDoNot()
    {
        Document document = Read("""
            <fo:block font-size="14pt" color="red" background-color="yellow" font-family="serif">
              <fo:block>inner</fo:block>
            </fo:block>
            """);
        Run run = document.Descendants<Run>().Single(r => r.Text == "inner");
        Assert.Equal(14, run.Format.Size);
        Assert.Equal("Times New Roman", run.Format.FontAscii);
        // The background is the box's around the inner block, not the inner block's own.
        ContentControl box = document.Sections[0].Body.Blocks.OfType<ContentControl>().Single();
        Assert.NotNull(box.Box!.Background);
        Assert.Null(box.Descendants<Paragraph>().Single().Format.Shading);
    }

    [Fact]
    public void FontShorthandSetsItsParts()
    {
        Document document = Read("""<fo:block font="italic bold 16pt/20pt monospace">x</fo:block>""");
        Run run = document.Descendants<Run>().Single();
        Assert.True(run.Format.Bold);
        Assert.True(run.Format.Italic);
        Assert.Equal(16, run.Format.Size);
        Assert.Equal("Courier New", run.Format.FontAscii);
        Assert.Equal(20, Paragraphs(document)[0].Format.LineSpacing);
    }

    [Fact]
    public void MarginsBecomeIndentsAndSpaces()
    {
        Document document = Read("""
            <fo:block margin-left="1in" margin-top="6pt">
              <fo:block start-indent="inherited-property-value(start-indent) + 12pt" space-before="10pt">x</fo:block>
            </fo:block>
            """);
        Paragraph paragraph = Paragraphs(document).Single();
        Assert.Equal(84, paragraph.Format.LeftIndent);
        Assert.Equal(10, paragraph.Format.SpaceBefore);
    }

    [Fact]
    public void PercentageIndentsAreOfTheReferenceAreasWidth()
    {
        // The body is 210mm less 40mm of margins wide.
        Document document = Read("""<fo:block start-indent="10%">x</fo:block>""");
        Assert.Equal(170 / 25.4 * 72 * 0.1, Paragraphs(document)[0].Format.LeftIndent!.Value, 2);
    }

    // ---- Tree and safety --------------------------------------------------------------------------------------------

    [Fact]
    public void IdentifyFindsXslFoByNamespaceAndExtension()
    {
        byte[] fo = Encoding.UTF8.GetBytes(Fo("<fo:block>x</fo:block>"));
        Assert.Equal(DocumentFormatKind.XslFo, Document.Identify(new MemoryStream(fo)));
        Assert.Equal(DocumentFormatKind.XslFo, Document.Identify(new MemoryStream(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?>\n<!-- c -->\n" + Fo("")))));
        Assert.Equal(DocumentFormatKind.XslFo, Document.Identify(new MemoryStream("<root/>"u8.ToArray()), "a.fo"));
        Assert.NotEqual(DocumentFormatKind.XslFo, Document.Identify(new MemoryStream("<html><body>http://www.w3.org/1999/XSL/Format</body></html>"u8.ToArray())));
    }

    [Fact]
    public void DocumentLoadReadsAnFoFileAndItsGraphicsFromItsFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"egap-fo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "pic.svg"), """<svg xmlns="http://www.w3.org/2000/svg" width="40" height="20"><rect width="40" height="20"/></svg>""");
            string path = Path.Combine(folder, "doc.fo");
            File.WriteAllText(path, Fo("""<fo:block>Hello <fo:external-graphic src="url('pic.svg')"/></fo:block>"""));
            Document document = Document.Load(path, out IReadOnlyList<ConversionWarning> warnings);
            Assert.Equal(DocumentFormatKind.XslFo, document.SourceFormat);
            Picture picture = document.Descendants<Picture>().Single();
            Assert.Equal(40, picture.Width, 3);
            Assert.Equal(20, picture.Height, 3);
            Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.ResourceNotLoaded);
            using Egap.Pdf.PdfDocument pdf = Documents.Pdf.PdfConvert.FromFile(path);
            Assert.Single(pdf.Pages);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void GraphicsOutsideTheFolderAreNotRead()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"egap-fo-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(folder, "doc"));
        try
        {
            File.WriteAllText(Path.Combine(folder, "secret.svg"), """<svg xmlns="http://www.w3.org/2000/svg" width="40" height="20"/>""");
            string path = Path.Combine(folder, "doc", "doc.fo");
            File.WriteAllText(path, Fo("""<fo:block><fo:external-graphic src="../secret.svg"/></fo:block>"""));
            Document document = Document.Load(path, out IReadOnlyList<ConversionWarning> warnings);
            Assert.Empty(document.Descendants<Picture>());
            Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.ResourceNotLoaded);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void DtdsAreRefused()
    {
        string fo = "<?xml version=\"1.0\"?><!DOCTYPE fo:root [<!ENTITY x SYSTEM \"file:///c:/windows/win.ini\">]>" + Fo("<fo:block>&x;</fo:block>");
        Assert.Throws<DocumentException>(() => XslFoFormat.Parse(fo));
    }

    [Fact]
    public void ARootThatIsNotFoIsRefused()
    {
        Assert.Throws<DocumentException>(() => XslFoFormat.Parse("<root xmlns=\"urn:x\"/>"));
        Assert.Throws<DocumentException>(() => XslFoFormat.Parse("<fo:root xmlns:fo=\"http://www.w3.org/1999/XSL/Format\">"));
    }

    [Fact]
    public void DeepNestingHitsTheLimit()
    {
        string deep = string.Concat(Enumerable.Repeat("<fo:block>", 300)) + "x" + string.Concat(Enumerable.Repeat("</fo:block>", 300));
        Assert.Throws<DocumentLimitException>(() => XslFoFormat.Parse(Fo(deep), new XslFoLoadOptions { Limits = new DocumentLimits { MaxDepth = 100 } }));
    }

    [Fact]
    public void CancellationStopsTheRead()
    {
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(Fo("<fo:block>x</fo:block>")));
        Assert.ThrowsAny<OperationCanceledException>(() => XslFoFormat.Load(stream, null, cancelled.Token));
    }

    [Fact]
    public void UnknownElementsAndPropertiesAreReported()
    {
        Read("""<fo:block colour="red"><fo:blink>x</fo:blink><x:y xmlns:x="urn:x"/></fo:block>""", out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Message.Contains("colour", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Message.Contains("blink", StringComparison.Ordinal));
    }

    [Fact]
    public void SavingAsXslFoSaysItIsNotWritten()
    {
        Document document = Read("<fo:block>x</fo:block>");
        string path = Path.Combine(Path.GetTempPath(), $"egap-fo-{Guid.NewGuid():N}.fo");
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => document.Save(path));
        Assert.Contains("XSL-FO", error.Message, StringComparison.Ordinal);
    }

    // ---- Pages ------------------------------------------------------------------------------------------------------

    [Fact]
    public void PageMasterSetsSizeAndMargins()
    {
        Document document = Read("<fo:block>x</fo:block>");
        PageSetup setup = document.Sections[0].PageSetup;
        Assert.Equal(595.28, setup.PageWidth!.Value, 1);
        Assert.Equal(841.89, setup.PageHeight!.Value, 1);
        Assert.Equal(20 / 25.4 * 72, setup.MarginLeft!.Value, 2);
        Assert.Equal(-25 / 25.4 * 72, setup.MarginTop!.Value, 2);
        Assert.Equal(-20 / 25.4 * 72, setup.MarginBottom!.Value, 2);
    }

    [Fact]
    public void StaticContentBecomesHeadersAndFootersWithPageFields()
    {
        string fo = Fo("<fo:block id='end'>x</fo:block>").Replace("<fo:flow", """
            <fo:static-content flow-name="xsl-region-before"><fo:block>Head</fo:block></fo:static-content>
            <fo:static-content flow-name="xsl-region-after"><fo:block>Page <fo:page-number/> of <fo:page-number-citation ref-id="end"/></fo:block></fo:static-content>
            <fo:flow
            """, StringComparison.Ordinal);
        Document document = XslFoFormat.Parse(fo);
        Section section = document.Sections[0];
        Assert.Equal("Head", section.HeadersFooters[HeaderFooterKind.HeaderPrimary]!.GetText().Trim());
        string[] codes = [.. document.GetFields().Select(f => f.Code.Trim())];
        Assert.Contains("PAGE", codes);
        Assert.Contains("PAGEREF end", codes);
        DocumentLayout layout = document.Layout();
        Assert.Single(layout.Pages);
    }

    [Fact]
    public void FirstAndRestMastersGiveADifferentFirstPage()
    {
        const string masters = """
            <fo:layout-master-set>
              <fo:simple-page-master master-name="first" margin="1in"><fo:region-body/><fo:region-before region-name="first-head" extent="0.5in"/></fo:simple-page-master>
              <fo:simple-page-master master-name="rest" margin="1in"><fo:region-body/><fo:region-before extent="0.5in"/></fo:simple-page-master>
              <fo:page-sequence-master master-name="page">
                <fo:repeatable-page-master-alternatives>
                  <fo:conditional-page-master-reference master-reference="first" page-position="first"/>
                  <fo:conditional-page-master-reference master-reference="rest"/>
                </fo:repeatable-page-master-alternatives>
              </fo:page-sequence-master>
            </fo:layout-master-set>
            """;
        string fo = Fo("<fo:block>x</fo:block>", masters: masters).Replace("<fo:flow", """
            <fo:static-content flow-name="first-head"><fo:block>First</fo:block></fo:static-content>
            <fo:static-content flow-name="xsl-region-before"><fo:block>Rest</fo:block></fo:static-content>
            <fo:flow
            """, StringComparison.Ordinal);
        Document document = XslFoFormat.Parse(fo);
        Section section = document.Sections[0];
        Assert.True(section.PageSetup.DifferentFirstPage);
        Assert.Equal("First", section.HeadersFooters[HeaderFooterKind.HeaderFirst]!.GetText().Trim());
        Assert.Equal("Rest", section.HeadersFooters[HeaderFooterKind.HeaderPrimary]!.GetText().Trim());
    }

    [Fact]
    public void InitialPageNumberAndFormatSetThePageNumbering()
    {
        Document document = Read("<fo:block>x</fo:block>", "initial-page-number=\"5\" format=\"i\"");
        Assert.Equal(5, document.Sections[0].PageSetup.PageNumberStart);
        Assert.Equal(NumberStyle.LowerRoman, document.Sections[0].PageSetup.PageNumberStyle);
    }

    [Fact]
    public void EachPageSequenceIsASection()
    {
        string fo = Fo("<fo:block>one</fo:block>");
        fo = fo.Replace("</fo:root>", """<fo:page-sequence master-reference="page"><fo:flow flow-name="xsl-region-body"><fo:block>two</fo:block></fo:flow></fo:page-sequence></fo:root>""", StringComparison.Ordinal);
        Document document = XslFoFormat.Parse(fo);
        Assert.Equal(2, document.Sections.Count);
        Assert.Equal(2, document.Layout().Pages.Count);
    }

    // ---- Blocks and inlines -----------------------------------------------------------------------------------------

    [Fact]
    public void WhiteSpaceCollapsesAndLinefeedsCanBeKept()
    {
        Document document = Read("""
            <fo:block>  a
                b   c  </fo:block>
            <fo:block linefeed-treatment="preserve" white-space-collapse="false">x
            y</fo:block>
            """);
        List<Paragraph> paragraphs = Paragraphs(document);
        Assert.Equal("a b c", paragraphs[0].GetText());
        Assert.Contains(paragraphs[1].Inlines, i => i is Break);
    }

    [Fact]
    public void InlinesFormatRuns()
    {
        Document document = Read("""
            <fo:block>a<fo:inline font-weight="bold">b</fo:inline><fo:inline font-style="italic" text-decoration="underline">c</fo:inline><fo:inline baseline-shift="super">d</fo:inline><fo:inline font-variant="small-caps">e</fo:inline><fo:inline text-transform="uppercase">f</fo:inline><fo:inline baseline-shift="5pt">g<fo:inline font-weight="bold">h</fo:inline></fo:inline></fo:block>
            """);
        Dictionary<string, Run> runs = document.Descendants<Run>().ToDictionary(r => r.Text);
        Assert.True(runs["b"].Format.Bold);
        Assert.True(runs["c"].Format.Italic);
        Assert.NotNull(runs["c"].Format.Underline);
        Assert.True(runs["d"].Format.Position > 0);
        Assert.True(runs["e"].Format.SmallCaps);
        Assert.True(runs["f"].Format.AllCaps);
        Assert.Equal(5, runs["g"].Format.Position);
        Assert.Equal(5, runs["h"].Format.Position);
    }

    [Fact]
    public void TextAlignAndLineHeightMapToTheParagraph()
    {
        Document document = Read("""
            <fo:block text-align="center" line-height="18pt">a</fo:block>
            <fo:block text-align="justify" line-height="1.5" font-size="10pt">b</fo:block>
            <fo:block text-align="end">c</fo:block>
            """);
        List<Paragraph> paragraphs = Paragraphs(document);
        Assert.Equal(ParagraphAlignment.Center, paragraphs[0].Format.Alignment);
        Assert.Equal(18, paragraphs[0].Format.LineSpacing);
        Assert.Equal(ParagraphAlignment.Justify, paragraphs[1].Format.Alignment);
        Assert.Equal(15, paragraphs[1].Format.LineSpacing);
        Assert.Equal(ParagraphAlignment.Right, paragraphs[2].Format.Alignment);
    }

    [Fact]
    public void BordersPaddingAndBackgroundsGoOnParagraphs()
    {
        Document document = Read("""<fo:block border="1pt solid blue" padding="4pt" background-color="#eeeeee">x</fo:block>""");
        Paragraph paragraph = Paragraphs(document).Single();
        Assert.Equal(1, paragraph.Format.BorderTop!.Width);
        Assert.Equal(4, paragraph.Format.BorderTop.Space);
        Assert.Equal(BorderStyle.Single, paragraph.Format.BorderLeft!.Style);
        Assert.NotNull(paragraph.Format.Shading);
    }

    [Fact]
    public void KeepsAndBreaksMapToParagraphFlags()
    {
        Document document = Read("""
            <fo:block keep-with-next.within-page="always">a</fo:block>
            <fo:block break-before="page" keep-together.within-page="always">b</fo:block>
            <fo:block widows="1" orphans="1">c</fo:block>
            """);
        List<Paragraph> paragraphs = Paragraphs(document);
        Assert.True(paragraphs[0].Format.KeepWithNext);
        Assert.True(paragraphs[1].Format.PageBreakBefore);
        Assert.True(paragraphs[1].Format.KeepTogether);
        Assert.False(paragraphs[2].Format.WidowControl);
        Assert.Equal(2, document.Layout().Pages.Count);
    }

    [Fact]
    public void HyphenationAndLanguageAreKept()
    {
        Document document = Read("""<fo:block hyphenate="true" language="de" country="DE">Silbentrennung</fo:block>""");
        Assert.True(document.Settings.AutoHyphenation);
        Assert.Equal("de-DE", document.Descendants<Run>().Single().Format.Language);
    }

    [Fact]
    public void BlockContainerWithWidthIsABox()
    {
        Document document = Read("""<fo:block-container width="2in" border="1pt solid black" padding="3pt"><fo:block>x</fo:block></fo:block-container>""");
        ContentControl box = document.Sections[0].Body.Blocks.OfType<ContentControl>().Single();
        Assert.NotNull(box.Box);
        Assert.Equal(WidthUnit.Points, box.Box!.Width.Unit);
    }

    [Fact]
    public void SpanAllInAColumnedFlowStartsSections()
    {
        const string masters = """
            <fo:layout-master-set>
              <fo:simple-page-master master-name="page" margin="1in"><fo:region-body column-count="2" column-gap="12pt"/></fo:simple-page-master>
            </fo:layout-master-set>
            """;
        Document document = XslFoFormat.Parse(Fo("<fo:block>a</fo:block><fo:block span=\"all\">b</fo:block><fo:block>c</fo:block>", masters: masters));
        Assert.Equal(3, document.Sections.Count);
        Assert.Equal(2, document.Sections[0].PageSetup.ColumnCount);
        Assert.Null(document.Sections[1].PageSetup.ColumnCount);
        Assert.Equal(SectionStart.Continuous, document.Sections[1].PageSetup.SectionStart);
        Assert.Equal(2, document.Sections[2].PageSetup.ColumnCount);
    }

    // ---- Lists, tables, notes, leaders ------------------------------------------------------------------------------

    [Fact]
    public void ListItemsHangTheirLabels()
    {
        Document document = Read("""
            <fo:list-block provisional-distance-between-starts="20pt" provisional-label-separation="5pt">
              <fo:list-item>
                <fo:list-item-label end-indent="label-end()"><fo:block>•</fo:block></fo:list-item-label>
                <fo:list-item-body start-indent="body-start()"><fo:block>Item</fo:block></fo:list-item-body>
              </fo:list-item>
            </fo:list-block>
            """);
        Paragraph paragraph = Paragraphs(document).Single();
        Assert.Equal(20, paragraph.Format.LeftIndent);
        Assert.Equal(-20, paragraph.Format.FirstLineIndent);
        Assert.Equal("•\tItem", paragraph.GetText());
    }

    [Fact]
    public void TablesTakeColumnsSpansHeadersAndBorders()
    {
        Document document = Read("""
            <fo:table table-layout="fixed" width="300pt" border-collapse="collapse">
              <fo:table-column column-width="100pt"/>
              <fo:table-column column-width="proportional-column-width(1)" number-columns-repeated="2"/>
              <fo:table-header background-color="#dddddd"><fo:table-row><fo:table-cell><fo:block>H</fo:block></fo:table-cell></fo:table-row></fo:table-header>
              <fo:table-body>
                <fo:table-row>
                  <fo:table-cell number-rows-spanned="2" border="1pt solid black" padding="2pt"><fo:block>A</fo:block></fo:table-cell>
                  <fo:table-cell number-columns-spanned="2" background-color="red"><fo:block>B</fo:block></fo:table-cell>
                </fo:table-row>
                <fo:table-row><fo:table-cell><fo:block>C</fo:block></fo:table-cell><fo:table-cell><fo:block>D</fo:block></fo:table-cell></fo:table-row>
              </fo:table-body>
            </fo:table>
            """);
        Table table = document.Sections[0].Body.Blocks.OfType<Table>().Single();
        Assert.Equal([100, 100, 100], table.Grid!);
        Assert.Equal(TableLayoutKind.Fixed, table.Format.Layout);
        Assert.Equal(3, table.Rows.Count);
        Assert.True(table.Rows[0].Format.IsHeader);
        Assert.NotNull(table.Rows[0].Cells[0].Format.Shading);
        Cell a = table.Rows[1].Cells[0];
        Assert.Equal(VerticalMerge.Restart, a.Format.VerticalMerge);
        Assert.Equal(2.5, a.Format.MarginLeft); // its padding and half its border, which takes room in the collapsing model
        Assert.Equal(1, a.Format.BorderTop!.Width);
        Assert.Equal(2, table.Rows[1].Cells[1].Format.GridSpan);
        Assert.NotNull(table.Rows[1].Cells[1].Format.Shading);
        Assert.Equal(VerticalMerge.Continue, table.Rows[2].Cells[0].Format.VerticalMerge);
        Assert.Equal("C", table.Rows[2].Cells[1].GetText().Trim());
    }

    [Fact]
    public void CellsWithoutRowsStartAndEndRows()
    {
        Document document = Read("""
            <fo:table><fo:table-body>
              <fo:table-cell><fo:block>1</fo:block></fo:table-cell><fo:table-cell ends-row="true"><fo:block>2</fo:block></fo:table-cell>
              <fo:table-cell><fo:block>3</fo:block></fo:table-cell>
            </fo:table-body></fo:table>
            """);
        Table table = document.Sections[0].Body.Blocks.OfType<Table>().Single();
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(2, table.Rows[0].Cells.Count);
    }

    [Fact]
    public void FootnotesTakeTheirCitationAsMark()
    {
        Document document = Read("""
            <fo:block>Text<fo:footnote><fo:inline baseline-shift="super">*</fo:inline><fo:footnote-body><fo:block>* The note.</fo:block></fo:footnote-body></fo:footnote></fo:block>
            """);
        Footnote note = document.Descendants<Footnote>().Single();
        Assert.Equal("*", note.CustomMark);
        Assert.Equal("The note.", note.Story.GetText().Trim());
    }

    [Fact]
    public void DottedLeadersBecomeRightTabsWithDots()
    {
        Document document = Read("""<fo:block text-align-last="justify">Chapter<fo:leader leader-pattern="dots"/>7</fo:block>""");
        Paragraph paragraph = Paragraphs(document).Single();
        TabStop stop = Assert.Single(paragraph.Format.TabStops!);
        Assert.Equal(TabAlignment.Right, stop.Alignment);
        Assert.Equal(TabLeader.Dot, stop.Leader);
        Assert.Equal(170 / 25.4 * 72, stop.Position, 1);
        Assert.Equal("Chapter\t7", paragraph.GetText());
    }

    [Fact]
    public void SideFloatsFloat()
    {
        Document document = Read("""<fo:block><fo:float float="end"><fo:block-container width="1in"><fo:block>side</fo:block></fo:block-container></fo:float>Main text.</fo:block>""");
        Shape shape = document.Descendants<Shape>().Single();
        Assert.NotNull(shape.Floating);
        Assert.Equal(FloatingAlignment.End, shape.Floating!.HorizontalAlignment);
    }

    // ---- Graphics, links, bookmarks ---------------------------------------------------------------------------------

    [Fact]
    public void InstreamSvgIsAPictureSizedByContentWidth()
    {
        Document document = Read("""<fo:block><fo:instream-foreign-object content-width="80pt"><svg:svg width="40" height="20"><svg:rect width="40" height="20"/></svg:svg></fo:instream-foreign-object></fo:block>""");
        Picture picture = document.Descendants<Picture>().Single();
        Assert.Equal(80, picture.Width, 3);
        Assert.Equal(40, picture.Height, 3);
    }

    [Fact]
    public void DataAddressGraphicsAreRead()
    {
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'/>";
        string address = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
        Document document = Read($"""<fo:block><fo:external-graphic src="url('{address}')" width="20pt" content-width="scale-to-fit"/></fo:block>""");
        Assert.Equal(20, document.Descendants<Picture>().Single().Width, 3);
    }

    [Fact]
    public void BasicLinksAreHyperlinksAndIdsAreBookmarks()
    {
        Document document = Read("""
            <fo:block id="top">Top <fo:basic-link internal-destination="top">back</fo:basic-link> <fo:basic-link external-destination="url('https://example.com/')">web</fo:basic-link></fo:block>
            """);
        Hyperlink[] links = [.. document.Descendants<Hyperlink>()];
        Assert.Equal("top", links[0].Anchor);
        Assert.Equal("https://example.com/", links[1].Address);
        Assert.Contains(document.Descendants<BookmarkStart>(), b => b.Name == "top");
    }

    [Fact]
    public void BookmarkTreeBecomesThePdfOutline()
    {
        string fo = Fo("<fo:block id='a'>A</fo:block><fo:block id='b' break-before='page'>B</fo:block>").Replace("<fo:page-sequence", """
            <fo:bookmark-tree>
              <fo:bookmark internal-destination="a"><fo:bookmark-title>First</fo:bookmark-title>
                <fo:bookmark internal-destination="b"><fo:bookmark-title>Second</fo:bookmark-title></fo:bookmark>
              </fo:bookmark>
            </fo:bookmark-tree>
            <fo:page-sequence
            """, StringComparison.Ordinal);
        Document document = XslFoFormat.Parse(fo);
        using Egap.Pdf.PdfDocument pdf = Documents.Pdf.PdfConvert.FromDocument(document);
        Egap.Pdf.PdfOutlineItem first = Assert.Single(pdf.Outline.Children);
        Assert.Equal("First", first.Title);
        Assert.Equal("Second", Assert.Single(first.Children).Title);
        Assert.NotNull(first.Children[0].Destination);
    }

    [Fact]
    public void SampleDocumentLaysOut()
    {
        string fo = Fo("""
            <fo:block font-size="18pt" font-weight="bold" space-after="6pt">Title</fo:block>
            <fo:block text-align="justify">Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua.</fo:block>
            <fo:list-block><fo:list-item><fo:list-item-label end-indent="label-end()"><fo:block>1.</fo:block></fo:list-item-label><fo:list-item-body start-indent="body-start()"><fo:block>One</fo:block></fo:list-item-body></fo:list-item></fo:list-block>
            <fo:table><fo:table-body><fo:table-row><fo:table-cell><fo:block>Cell</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>
            """);
        Document document = XslFoFormat.Parse(fo, out IReadOnlyList<ConversionWarning> warnings);
        Assert.Empty(warnings);
        Assert.Single(document.Layout().Pages);
    }
    [Fact]
    public void LeadingMinusSignsDoNotRecurse()
    {
        Assert.Equal(-1, FoExpression.Evaluate("---1pt", new Context(), "width")[0].Resolve(0));
        Assert.Equal(1, FoExpression.Evaluate("----1pt", new Context(), "width")[0].Resolve(0));

        string signs = new('-', 1_000_000);
        Document document = Read($"""<fo:block font-size="{signs}1pt">Text</fo:block>""");
        Assert.Equal("Text", Paragraphs(document)[0].GetText());
    }

    [Fact]
    public void SelfRetrievingMarkersStop()
    {
        Document document = XslFoFormat.Parse(SelfRetrievingMarkers(), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Message.Contains("retrieve themselves", StringComparison.Ordinal));
        string header = document.Sections[0].HeadersFooters[HeaderFooterKind.HeaderPrimary]!.GetText();

        // The retrieved marker stands as its MARKER field's stored result.
        Assert.StartsWith("m", header[(header.IndexOf('\u0014', StringComparison.Ordinal) + 1)..], StringComparison.Ordinal);
        Assert.True(header.Length <= 2048);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SelfRetrievingMarkersStopQuickly()
    {
        Stopwatch watch = Stopwatch.StartNew();
        _ = XslFoFormat.Parse(SelfRetrievingMarkers());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    private static string SelfRetrievingMarkers()
    {
        // A marker that retrieves its own class twice, and a chain of classes that each retrieve the next twice: both would
        // expand without end or exponentially.
        StringBuilder chain = new();
        for (int i = 0; i < 60; i++)
        {
            chain.Append(CultureInfo.InvariantCulture, $"""<fo:marker marker-class-name="c{i}">x<fo:retrieve-marker retrieve-class-name="c{i + 1}"/><fo:retrieve-marker retrieve-class-name="c{i + 1}"/></fo:marker>""");
        }

        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              {Masters}
              <fo:page-sequence master-reference="page">
                <fo:static-content flow-name="xsl-region-before"><fo:block><fo:retrieve-marker retrieve-class-name="m"/><fo:retrieve-marker retrieve-class-name="c0"/></fo:block></fo:static-content>
                <fo:flow flow-name="xsl-region-body">
                  <fo:block><fo:marker marker-class-name="m">m<fo:retrieve-marker retrieve-class-name="m"/><fo:retrieve-marker retrieve-class-name="m"/></fo:marker>{chain}Body</fo:block>
                </fo:flow>
              </fo:page-sequence>
            </fo:root>
            """;
        return fo;
    }

    /// <summary>Each cell's text by the grid column it starts in, row by row.</summary>
    private static List<Dictionary<int, string>> Grid(Document document)
    {
        Table table = document.Sections[0].Body.Blocks.OfType<Table>().Single();
        List<Dictionary<int, string>> rows = [];
        foreach (Row row in table.Rows)
        {
            Dictionary<int, string> cells = [];
            int column = 0;
            foreach (Cell cell in row.Cells)
            {
                cells[column] = cell.Format.VerticalMerge == VerticalMerge.Continue ? "^" : cell.GetText().Trim();
                column += Math.Max(1, cell.Format.GridSpan ?? 1);
            }

            rows.Add(cells);
        }

        return rows;
    }

    [Theory]
    [InlineData(0, 2, 3)]
    [InlineData(1, 0, 3)]
    public void CellsSkipEveryColumnOfASpanFromAbove(int spanColumn, int p, int q)
    {
        // A 2x2 span at the given column of a four-column table: the next row's two cells go to the two columns it leaves.
        string spanRow = spanColumn == 0
            ? """<fo:table-cell number-columns-spanned="2" number-rows-spanned="2"><fo:block>S</fo:block></fo:table-cell><fo:table-cell><fo:block>X</fo:block></fo:table-cell><fo:table-cell><fo:block>Y</fo:block></fo:table-cell>"""
            : """<fo:table-cell><fo:block>X</fo:block></fo:table-cell><fo:table-cell number-columns-spanned="2" number-rows-spanned="2"><fo:block>S</fo:block></fo:table-cell><fo:table-cell><fo:block>Y</fo:block></fo:table-cell>""";
        Document document = Read($"""
            <fo:table table-layout="fixed" width="160mm">
              <fo:table-column column-width="40mm" number-columns-repeated="4"/>
              <fo:table-body>
                <fo:table-row>{spanRow}</fo:table-row>
                <fo:table-row><fo:table-cell><fo:block>P</fo:block></fo:table-cell><fo:table-cell><fo:block>Q</fo:block></fo:table-cell></fo:table-row>
              </fo:table-body>
            </fo:table>
            """);
        List<Dictionary<int, string>> grid = Grid(document);
        Assert.Equal("S", grid[0][spanColumn]);
        Assert.Equal("^", grid[1][spanColumn]);
        Assert.False(grid[1].ContainsKey(spanColumn + 1));
        Assert.Equal("P", grid[1][p]);
        Assert.Equal("Q", grid[1][q]);
    }

    [Fact]
    public void ACellNumberedInsideASpanMovesPastIt()
    {
        Document document = Read("""
            <fo:table table-layout="fixed" width="120mm">
              <fo:table-column column-width="40mm" number-columns-repeated="3"/>
              <fo:table-body>
                <fo:table-row><fo:table-cell number-columns-spanned="2" number-rows-spanned="2"><fo:block>S</fo:block></fo:table-cell><fo:table-cell><fo:block>X</fo:block></fo:table-cell></fo:table-row>
                <fo:table-row><fo:table-cell column-number="2"><fo:block>A</fo:block></fo:table-cell></fo:table-row>
              </fo:table-body>
            </fo:table>
            """);
        List<Dictionary<int, string>> grid = Grid(document);
        Assert.Equal("^", grid[1][0]);
        Assert.Equal("A", grid[1][2]);
    }

    [Fact]
    public void LeadersInTinyFontsStaySmall()
    {
        Document document = Read("""<fo:block font-size="0.00000001pt">a<fo:leader leader-pattern="dots" leader-length="100mm"/>b</fo:block>""");
        Assert.True(Paragraphs(document)[0].GetText().Length < 5000);
    }
}
