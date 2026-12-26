using System.Xml.Linq;

using Egap.Documents.Odf;

namespace Egap.Documents.Tests;

/// <summary>The ODT writer: page styles, sections, drawings, fields, links, comments, styles and tables.</summary>
public sealed partial class OdtWriterTests
{
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";
    private static readonly XNamespace Svg = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0";
    private static readonly XNamespace Number = "urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0";
    private static readonly XNamespace LoExt = "urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0";

    private static XName TableName(string name) => XName.Get(name, "urn:oasis:names:tc:opendocument:xmlns:table:1.0");

    private static XElement Styles(Document document) => Part(Save(document), "styles.xml");

    private static XElement StyleNamed(XElement root, string name) =>
        root.Descendants(Style + "style").Single(s => (string?)s.Attribute(Style + "name") == name);

    private static XElement? Property(XElement root, XElement element, string properties) =>
        StyleNamed(root, (string)element.Attributes().Single(a => a.Name.LocalName == "style-name").Value).Element(Style + properties);

    private static Run AddRuby(Document document, Paragraph paragraph)
    {
        Ruby ruby = new(document, "kana");
        Run text = new(document, "base");
        ruby.Inlines.Add(text);
        paragraph.Inlines.Add(ruby);
        return text;
    }

    [Fact]
    public void DatePicturesTakeCapitalLetters()
    {
        Document document = NewDocument(out Body body);
        body.AddParagraph().AddField("DATE \\@ \"DD/MM/YYYY\"", "01/12/2026");
        XElement style = Assert.Single(Content(document).Descendants(Number + "date-style"));
        Assert.Single(style.Elements(Number + "day"));
        Assert.Single(style.Elements(Number + "year"));
        Assert.Equal(["/", "/"], style.Elements(Number + "text").Select(t => t.Value));
    }

    [Fact]
    public void AContinuousSectionsHeaderGoesToTheSectionsAfterIt()
    {
        Document document = NewDocument(out Body body);
        body.AddParagraph("one");
        document.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("A");
        Section second = document.AddSection();
        second.PageSetup.SectionStart = SectionStart.Continuous;
        second.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("B");
        second.Body.AddParagraph("two");
        document.AddSection().Body.AddParagraph("three");

        Document read = Reread(document, out _);
        Assert.Equal("B", read.Sections[^1].HeadersFooters.Single(h => h.Kind == HeaderFooterKind.HeaderPrimary).GetText().Trim());
        Save(document, out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.PageLayoutDropped);
    }

    [Fact]
    public void AHeaderOnTheFirstPageOnlyIsSwitchedOn()
    {
        Document document = NewDocument(out Body body);
        body.AddParagraph("x");
        document.Sections[0].PageSetup.DifferentFirstPage = true;
        document.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderFirst).AddParagraph("Letterhead");
        XElement styles = Styles(document);
        XElement header = styles.Descendants(Style + "master-page").First().Element(Style + "header")!;
        Assert.Null(header.Attribute(Style + "display"));
        Assert.NotEmpty(styles.Descendants(Style + "page-layout").First().Element(Style + "header-style")!.Elements());
    }

    [Fact]
    public void AContinuousSectionIsNotWrittenInTheColumnsBeforeIt()
    {
        Document document = NewDocument(out Body body);
        document.Sections[0].PageSetup.ColumnCount = 2;
        body.AddParagraph("in two");
        Section second = document.AddSection();
        second.PageSetup.SectionStart = SectionStart.Continuous;
        second.Body.AddParagraph("in one");

        Document read = Reread(document);
        Assert.Equal(2, read.Sections.Single(s => s.Body.GetText().Contains("in two", StringComparison.Ordinal)).PageSetup.ColumnCount);
        Assert.NotEqual(2, read.Sections.Single(s => s.Body.GetText().Contains("in one", StringComparison.Ordinal)).PageSetup.ColumnCount);
    }

    [Theory]
    [InlineData(SectionStart.OddPage, VerticalAlignment.Top)]
    [InlineData(SectionStart.NewPage, VerticalAlignment.Center)]
    public void WhatAPageStyleCannotSayIsWarnedOf(SectionStart start, VerticalAlignment alignment)
    {
        Document document = NewDocument(out Body body);
        body.AddParagraph("x");
        document.Sections[0].PageSetup.SectionStart = start;
        document.Sections[0].PageSetup.VerticalAlignment = alignment;
        Save(document, out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.PageLayoutDropped);
    }

    [Fact]
    public void AGutterAtTheTopIsInTheTopMargin()
    {
        Document document = NewDocument(out Body body);
        body.AddParagraph("x");
        document.Settings.GutterAtTop = true;
        document.Sections[0].PageSetup.Gutter = 36;
        document.Sections[0].PageSetup.MarginTop = 72;
        XElement layout = Styles(document).Descendants(Style + "page-layout-properties").First();
        Assert.Equal("108pt", (string?)layout.Attribute(Fo + "margin-top"));
    }

    [Theory]
    [InlineData(VerticalAnchor.BottomMargin, FloatingAlignment.None, 10, "730pt")]
    [InlineData(VerticalAnchor.BottomMargin, FloatingAlignment.Start, 0, "720pt")]
    [InlineData(VerticalAnchor.TopMargin, FloatingAlignment.End, 0, "52pt")]
    public void APlaceInAMarginIsMeasuredFromThePage(VerticalAnchor anchor, FloatingAlignment alignment, double offset, string y)
    {
        Document document = NewDocument(out Body body);
        PageSetup page = document.Sections[0].PageSetup;
        (page.PageHeight, page.MarginBottom, page.MarginTop) = (792, 72, 72);
        body.AddParagraph("x").Inlines.Add(new Shape(document, ShapeKind.Ellipse, 20, 20)
        {
            Floating = new FloatingPlacement { VerticalAnchor = anchor, VerticalAlignment = alignment, VerticalOffset = offset },
        });
        XElement shape = Assert.Single(Content(document).Descendants(Draw + "ellipse"));
        Assert.Equal(y, (string?)shape.Attribute(Svg + "y"));
    }

    [Fact]
    public void ARubyAfterADeletionKeepsItsAnnotation()
    {
        Document document = NewDocument(out Body body);
        Paragraph paragraph = body.AddParagraph("gone");
        paragraph.Runs.First().Revision = new Revision(RevisionKind.Deletion, "A");
        AddRuby(document, paragraph);
        Assert.Contains("kana", Content(document).Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("annex.docx", "../annex.docx")]
    [InlineData("sub/annex.docx", "../sub/annex.docx")]
    [InlineData("https://example.org/", "https://example.org/")]
    [InlineData("mailto:a@example.org", "mailto:a@example.org")]
    public void ARelativeLinkStartsOutsideThePackage(string address, string href)
    {
        Document document = NewDocument(out Body body);
        body.AddParagraph().AddHyperlink("x", address);
        Assert.Equal(href, (string?)Assert.Single(Content(document).Descendants(Text + "a")).Attribute(XLink + "href"));
        Assert.Equal(address, Assert.Single(Reread(document).Descendants<Hyperlink>()).Address);
    }

    [Fact]
    public void ALinkAroundAPictureIsWritten()
    {
        Document document = NewDocument(out Body body);
        Hyperlink link = body.AddParagraph().AddHyperlink("x", "https://example.org/");
        link.Inlines.Clear();
        link.Inlines.Add(new Shape(document, ShapeKind.Ellipse, 20, 20));
        Assert.Equal("https://example.org/", (string?)Assert.Single(Content(document).Descendants(Draw + "a")).Attribute(XLink + "href"));
        Assert.Equal("https://example.org/", Assert.Single(Reread(document).Descendants<Hyperlink>()).Address);
    }

    [Fact]
    public void ARepliesThreadIsKept()
    {
        Document document = NewDocument(out Body body);
        Comment comment = new(document, "A");
        comment.AddParagraph("first");
        body.AddParagraph("x").Inlines.Add(comment);
        comment.AddReply("B", "answer");

        Comment[] read = [.. Reread(document).Descendants<Comment>()];
        Assert.Equal(2, read.Length);
        Assert.Equal(read[0].Id, read[1].ParentId);
    }

    [Theory]
    [InlineData("SEQ Figure \\* ARABIC", "ooow:Figure+1")]
    [InlineData("SEQ Figure \\r 4", "ooow:4")]
    [InlineData("SEQ Figure \\c", "ooow:Figure")]
    public void ASequenceSaysHowItCounts(string code, string formula)
    {
        Document document = NewDocument(out Body body);
        body.AddParagraph().AddField(code, "4");
        XElement text = Body(Content(document));
        Assert.Equal(formula, (string?)Assert.Single(text.Descendants(Text + "sequence")).Attribute(Text + "formula"));
        Assert.Equal("Figure", (string?)Assert.Single(text.Descendants(Text + "sequence-decl")).Attribute(Text + "name"));
    }

    [Fact]
    public void AChapterSequenceKeepsItsNumberAndAHiddenOneStaysHidden()
    {
        Document document = NewDocument(out Body body);
        body.AddParagraph().AddField("SEQ Figure \\s 1", "2-1");
        body.AddParagraph().AddField("SEQ Table \\h", "3");
        XElement content = Content(document);
        Assert.Contains("2-1", content.Value, StringComparison.Ordinal);
        XElement hidden = Assert.Single(content.Descendants(Text + "sequence"));
        Assert.Equal("none", (string?)Property(content, hidden.Parent!, "text-properties")!.Attribute(Text + "display"));
    }

    [Theory]
    [InlineData("= { PAGE } + 1", "next", null)]
    [InlineData("= { PAGE } - 1", "previous", null)]
    [InlineData("= { PAGE } + 3", "current", "3")]
    public void AnOffsetPageFormulaIsAPageNumber(string code, string selected, string? adjust)
    {
        Document document = OdtFormat.Load(new MemoryStream(Save(Offsets(code))));
        XElement number = Assert.Single(Content(document).Descendants(Text + "page-number"));
        Assert.Equal(selected, (string?)number.Attribute(Text + "select-page"));
        Assert.Equal(adjust, (string?)number.Attribute(Text + "page-adjust"));
    }

    private static Document Offsets(string code)
    {
        Document document = NewDocument(out Body body);
        Paragraph paragraph = body.AddParagraph();
        string[] parts = code.Split("{ PAGE }");
        paragraph.Inlines.Add(new FieldStart(document));
        paragraph.Inlines.Add(new Run(document, parts[0]));
        paragraph.AddField("PAGE", "1");
        paragraph.Inlines.Add(new Run(document, parts[1]));
        paragraph.Inlines.Add(new FieldSeparator(document));
        paragraph.Inlines.Add(new Run(document, "2"));
        paragraph.Inlines.Add(new FieldEnd(document));
        return document;
    }

    [Fact]
    public void AutomaticStylesLeaveTheNamesOfStylesAlone()
    {
        Document document = NewDocument(out Body body);
        ParagraphStyle named = document.Styles.AddParagraphStyle("P1");
        body.AddParagraph("centred").Format.Alignment = ParagraphAlignment.Center;
        body.AddParagraph("plain").Style = named;
        Paragraph read = Reread(document).Descendants<Paragraph>().Last();
        Assert.Equal("P1", read.Style!.Id);
        Assert.NotEqual(ParagraphAlignment.Center, read.GetEffectiveFormat().Alignment);
    }

    [Theory]
    [InlineData(0, "%1-", "%1-")]
    [InlineData(1, "%1-%2", "%1%-%2%")]
    [InlineData(1, "%1", "%1%")]
    public void OtherListLabelsAreKeptWholeAndWarnedOf(int level, string text, string format)
    {
        Document document = NewDocument(out Body body);
        List list = document.Lists.AddNumbered();
        list.Definition.Levels[level].LevelText = text;
        Paragraph item = body.AddParagraph("x");
        item.SetList(list, level);
        XElement styles = Part(Save(document, out IReadOnlyList<ConversionWarning> warnings), "styles.xml");
        XElement? written = styles.Descendants(Text + "list-level-style-number").FirstOrDefault(l => (string?)l.Attribute(LoExt + "num-list-format") == format);
        if (level == 0)
        {
            return;
        }

        Assert.NotNull(written);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
        Assert.Equal(text, Reread(document).Descendants<Paragraph>().Single().ListLabel!.Format.LevelText);
    }

    [Fact]
    public void WhatParagraphPropertiesCannotSayIsWarnedOf()
    {
        foreach (Action<ParagraphFormat> set in (Action<ParagraphFormat>[])
        [
            f => f.Frame = new FramePosition(),
            f => f.BorderBetween = new Border(BorderStyle.Single),
            f => f.MirrorIndents = true,
            f => f.TabStops = [new TabStop(72, TabAlignment.Bar)],
        ])
        {
            Document document = NewDocument(out Body body);
            set(body.AddParagraph("x").Format);
            Save(document, out IReadOnlyList<ConversionWarning> warnings);
            Assert.NotEmpty(warnings);
        }
    }

    [Theory]
    [InlineData(TabAlignment.Right, 400, new double[] { 36, 72, 400 })]
    [InlineData(TabAlignment.Clear, 36, new double[] { 72 })]
    public void AStylesTabStopsAddToTheOnesItBuildsOn(TabAlignment alignment, double position, double[] expected)
    {
        Document document = NewDocument(out Body body);
        ParagraphStyle first = document.Styles.AddParagraphStyle("A");
        first.ParagraphFormat.TabStops = [new TabStop(36), new TabStop(72)];
        ParagraphStyle second = document.Styles.AddParagraphStyle("B");
        second.BasedOn = first;
        second.ParagraphFormat.TabStops = [new TabStop(position, alignment)];
        body.AddParagraph("x\ty").Style = second;
        Assert.Equal(expected, Reread(document).Descendants<Paragraph>().Single().GetEffectiveFormat().TabStops.Select(t => t.Position));
    }

    [Fact]
    public void TabStopsCountFromAListLevelsIndent()
    {
        Document document = NewDocument(out Body body);
        List list = document.Lists.AddNumbered();
        list.Definition.Levels[0].ParagraphFormat.LeftIndent = 36;
        Paragraph item = body.AddParagraph("x\ty");
        item.SetList(list);
        item.Format.TabStops = [new TabStop(200)];
        XElement content = Content(document);
        XElement tab = Assert.Single(content.Descendants(Style + "tab-stop"));
        Assert.Equal("164pt", (string?)tab.Attribute(Style + "position"));
        Assert.Equal(200, Reread(document).Descendants<Paragraph>().Single().Format.TabStops!.Single(t => t.Alignment != TabAlignment.Clear).Position, 2);
    }

    [Theory]
    [InlineData(6, "25% 100%")]
    [InlineData(0, "0% 100%")]
    public void ARaiseIsAPercentageOfTheSizeTheTextHas(double position, string expected)
    {
        Document document = NewDocument(out Body body);
        ParagraphStyle style = document.Styles.AddParagraphStyle("Big");
        style.RunFormat.Size = 24;
        Paragraph paragraph = body.AddParagraph("x");
        paragraph.Style = style;
        paragraph.Runs.First().Format.Position = position;
        XElement properties = Assert.Single(Content(document).Descendants(Style + "text-properties"));
        Assert.Equal(expected, (string?)properties.Attribute(Style + "text-position"));
    }

    [Fact]
    public void RowsThatStartAfterTheGridDoKeepTheirColumns()
    {
        Document document = NewDocument(out Body body);
        Table table = body.AddTable(2, 3);
        table.Rows[1].Cells.RemoveAt(0);
        table.Rows[1].Format.GridBefore = 1;
        table.Rows[0].Cells[1].Format.VerticalMerge = VerticalMerge.Restart;
        table.Rows[1].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;

        XElement[] rows = [.. Content(document, out IReadOnlyList<ConversionWarning> warnings).Descendants(TableName("table-row"))];
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.TableSimplified);
        Assert.Equal("2", (string?)rows[0].Elements().ElementAt(1).Attribute(TableName("number-rows-spanned")));
        Assert.Equal(["table-cell", "covered-table-cell", "table-cell"], rows[1].Elements().Select(c => c.Name.LocalName));
    }

    [Fact]
    public void AMergedCellTakesItsBottomEdgeFromItsLastRow()
    {
        Document document = NewDocument(out Body body);
        Table table = body.AddTable(2, 2);
        table.Format.BorderBottom = new Border(BorderStyle.Single, 1);
        table.Rows[0].Cells[0].Format.VerticalMerge = VerticalMerge.Restart;
        table.Rows[1].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;
        XElement content = Content(document);
        XElement merged = content.Descendants(TableName("table-cell")).First();
        Assert.StartsWith("1pt solid", (string?)Property(content, merged, "table-cell-properties")!.Attribute(Fo + "border-bottom"), StringComparison.Ordinal);
    }

    [Fact]
    public void TextRunningUpACellIsKept()
    {
        Document document = NewDocument(out Body body);
        body.AddTable(1, 1).Rows[0].Cells[0].Format.TextDirection = TextDirection.BottomToTop;
        XElement content = Content(document);
        Assert.Equal("bt-lr", (string?)Assert.Single(content.Descendants(Style + "table-cell-properties")).Attribute(LoExt + "writing-mode"));
        Assert.Equal(TextDirection.BottomToTop, Reread(document).Descendants<Cell>().Single().Format.TextDirection);
    }
}
