using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>
/// What a deck as a document keeps of numbering, run formatting, pictures in groups, chart categories and SmartArt.
/// </summary>
public sealed class SlideDocumentDetailTests
{
    private const long Inch = 914400;
    private const string Dgm = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private static readonly XNamespace A = PptxNames.A;

    private static Slide Blank(Presentation deck) => deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);

    private static void Number(XElement paragraph, string type, int? startAt = null, int level = 0)
    {
        XElement? properties = paragraph.Element(A + "pPr");
        if (properties is null)
        {
            paragraph.AddFirst(properties = new XElement(A + "pPr"));
        }

        properties.SetAttributeValue("lvl", level);
        properties.Add(new XElement(A + "buAutoNum", new XAttribute("type", type), startAt is { } s ? new XAttribute("startAt", s) : null));
    }

    private static void Bullet(XElement paragraph, string kind, int level)
    {
        XElement? properties = paragraph.Element(A + "pPr");
        if (properties is null)
        {
            paragraph.AddFirst(properties = new XElement(A + "pPr"));
        }

        properties.SetAttributeValue("lvl", level);
        properties.Add(new XElement(A + kind, kind == "buChar" ? new XAttribute("char", "-") : null));
    }

    private static ListLevel LevelOf(Paragraph paragraph) => paragraph.Format.List!.Definition.Levels[paragraph.Format.ListLevel ?? 0];

    [Theory]
    [InlineData("alphaUcParenR", NumberStyle.UpperLetter, "%1)")]
    [InlineData("romanLcParenBoth", NumberStyle.LowerRoman, "(%1)")]
    [InlineData("arabicPlain", NumberStyle.Decimal, "%1")]
    [InlineData("alphaLcPeriod", NumberStyle.LowerLetter, "%1.")]
    public void ANumberedListKeepsItsStyleAndFirstNumber(string type, NumberStyle style, string text)
    {
        Presentation deck = Presentation.Create();
        AutoShape box = Blank(deck).Shapes.AddTextBox(new ShapeTransform(0, 0, Inch, Inch), "One\rTwo");
        foreach (XElement p in box.TextBody!.Paragraphs.Select(p => p.Element))
        {
            Number(p, type, startAt: 3);
        }

        Paragraph[] written = [.. deck.ToDocument().Sections[0].Body.Paragraphs.Skip(1)];

        Assert.Equal(written[0].Format.List, written[1].Format.List);
        ListLevel level = LevelOf(written[0]);
        Assert.Equal((style, text, 3), (level.NumberStyle, level.LevelText, level.StartAt));
    }

    [Fact]
    public void AnotherStyleOrFirstNumberStartsAnotherList()
    {
        Presentation deck = Presentation.Create();
        AutoShape box = Blank(deck).Shapes.AddTextBox(new ShapeTransform(0, 0, Inch, Inch), "One\rTwo\rThree");
        XElement[] paragraphs = [.. box.TextBody!.Paragraphs.Select(p => p.Element)];
        Number(paragraphs[0], "arabicPeriod");
        Number(paragraphs[1], "romanUcPeriod");
        Number(paragraphs[2], "romanUcPeriod", startAt: 7);

        Paragraph[] written = [.. deck.ToDocument().Sections[0].Body.Paragraphs.Skip(1)];

        Assert.Equal(3, written.Select(p => p.Format.List).Distinct().Count());
        Assert.Equal((NumberStyle.UpperRoman, 7), (LevelOf(written[2]).NumberStyle, LevelOf(written[2]).StartAt));
    }

    [Fact]
    public void ANumberedListInATableCellStaysNumbered()
    {
        Presentation deck = Presentation.Create();
        SlideTable table = Blank(deck).Shapes.AddTable(1, 1, new ShapeTransform(0, 0, 4 * Inch, Inch)).Table!;
        table.Cell(0, 0).Text = "One\rTwo";
        foreach (XElement p in table.Cell(0, 0).Element.Descendants(A + "p"))
        {
            Number(p, "alphaLcParenR");
        }

        Table written = (Table)deck.ToDocument().Sections[0].Body.Blocks.Single(b => b is Table);

        Paragraph[] items = [.. written.Rows[0].Cells[0].Paragraphs.Where(p => p.GetText().Length > 0)];
        Assert.Equal(["One", "Two"], items.Select(p => p.GetText()));
        Assert.Equal(items[0].Format.List, items[1].Format.List);
        Assert.Equal((NumberStyle.LowerLetter, "%1)"), (LevelOf(items[0]).NumberStyle, LevelOf(items[0]).LevelText));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SuperscriptSubscriptAndStrikethroughStay(bool linked)
    {
        PptxBuilder builder = new();
        string Run(string text, string attributes) => $"<a:r><a:rPr lang=\"en-US\" {attributes}>{(linked ? "<a:hlinkClick r:id=\"rId9\"/>" : "")}</a:rPr><a:t>{text}</a:t></a:r>";
        builder.Slides.Add("<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Box\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/><a:lstStyle/><a:p>"
            + Run("up", "baseline=\"30000\"") + Run("down", "baseline=\"-25000\"") + Run("gone", "strike=\"sngStrike\"") + Run("twice", "strike=\"dblStrike\"")
            + Run("plain", "baseline=\"0\" strike=\"noStrike\"") + "</a:p></p:txBody></p:sp>");
        byte[] package = builder.Build();
        if (linked)
        {
            const string Rels = "ppt/slides/_rels/slide1.xml.rels";
            string xml = PptxBuilder.Entry(package, Rels).Replace("</Relationships>",
                $"<Relationship Id=\"rId9\" Type=\"{Rel}hyperlink\" Target=\"https://example.com/\" TargetMode=\"External\"/></Relationships>", StringComparison.Ordinal);
            package = PptxBuilder.WithEntry(package, Rels, System.Text.Encoding.UTF8.GetBytes(xml));
        }

        Paragraph written = Presentation.Load(new MemoryStream(package)).ToDocument().Sections[0].Body.Paragraphs.Last();

        Run[] runs = [.. written.Inlines.SelectMany(i => i is Hyperlink link ? link.Inlines.OfType<Run>() : i is Run run ? [run] : [])];
        Assert.Equal(["up", "down", "gone", "twice", "plain"], runs.Select(r => r.Text));
        Assert.Equal(VerticalTextPosition.Superscript, runs[0].Format.VerticalPosition);
        Assert.Equal(VerticalTextPosition.Subscript, runs[1].Format.VerticalPosition);
        Assert.True(runs[2].Format.Strikethrough);
        Assert.True(runs[3].Format.DoubleStrikethrough);
        Assert.Null(runs[4].Format.VerticalPosition);
        Assert.NotEqual(true, runs[4].Format.Strikethrough);
    }

    [Fact]
    public void APictureInScaledGroupsHasItsSizeOnTheSlide()
    {
        PptxBuilder builder = new() { Image = true };
        static string Group(int id, long size, long childSize, string content) =>
            $"<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"{id}\" name=\"G{id}\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{size}\" cy=\"{size / 2}\"/>"
            + $"<a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"{childSize}\" cy=\"{childSize / 2}\"/></a:xfrm></p:grpSpPr>{content}</p:grpSp>";
        string picture = $"<p:pic><p:nvPicPr><p:cNvPr id=\"5\" name=\"Dot\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed=\"rId2\"/><a:stretch><a:fillRect/></a:stretch></p:blipFill>"
            + $"<p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{Inch}\" cy=\"{Inch / 2}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr></p:pic>";

        // Doubled by the inner group and halved and halved again by the outer one: half an inch wide.
        builder.Slides.Add(Group(2, Inch, 4 * Inch, Group(3, 2 * Inch, Inch, picture)));

        Picture written = PresentationTests.Load(builder).ToDocument().Sections[0].Body.Paragraphs.SelectMany(p => p.Inlines).OfType<Picture>().Single();

        Assert.Equal(36, written.Width, 3);
        Assert.Equal(18, written.Height, 3);
    }

    [Theory]
    [InlineData("buNone")]
    [InlineData("buChar")]
    public void NumbersStartAgainAfterAParagraphWithoutOne(string plain)
    {
        Presentation deck = Presentation.Create();
        AutoShape box = Blank(deck).Shapes.AddTextBox(new ShapeTransform(0, 0, Inch, Inch), "One\rTwo\rSection\rThree");
        XElement[] paragraphs = [.. box.TextBody!.Paragraphs.Select(p => p.Element)];
        Number(paragraphs[0], "arabicPeriod");
        Number(paragraphs[1], "arabicPeriod");
        Bullet(paragraphs[2], plain, 0);
        Number(paragraphs[3], "arabicPeriod");

        Paragraph[] written = [.. deck.ToDocument().Sections[0].Body.Paragraphs.Skip(1)];

        Assert.Equal(written[0].Format.List, written[1].Format.List);
        Assert.NotEqual(written[0].Format.List, written[3].Format.List);
        Assert.Equal(1, LevelOf(written[3]).StartAt);
    }

    [Fact]
    public void ASublistStartsAgainAfterAPlainParagraphOfItsLevel()
    {
        Presentation deck = Presentation.Create();
        AutoShape box = Blank(deck).Shapes.AddTextBox(new ShapeTransform(0, 0, Inch, Inch), "One\rA\rSection\rB\rTwo\rC");
        XElement[] paragraphs = [.. box.TextBody!.Paragraphs.Select(p => p.Element)];
        Number(paragraphs[0], "arabicPeriod");
        Number(paragraphs[1], "arabicPeriod", level: 1);
        Bullet(paragraphs[2], "buNone", 1);
        Number(paragraphs[3], "arabicPeriod", level: 1);
        Number(paragraphs[4], "arabicPeriod");
        Number(paragraphs[5], "arabicPeriod", level: 1);

        Paragraph[] written = [.. deck.ToDocument().Sections[0].Body.Paragraphs.Skip(1)];

        Assert.Equal(written[0].Format.List, written[1].Format.List);
        Assert.NotEqual(written[1].Format.List, written[3].Format.List);
        Assert.Equal(written[0].Format.List, written[4].Format.List);
        Assert.Equal(written[0].Format.List, written[5].Format.List);
    }

    [Fact]
    public void APictureScaledFarPastTheSlideKeepsItsOwnSize()
    {
        PptxBuilder builder = new() { Image = true };
        static string Group(int id, string content) =>
            $"<p:grpSp><p:nvGrpSpPr><p:cNvPr id=\"{id}\" name=\"G{id}\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1000000000000000000\" cy=\"1000000000000000000\"/>"
            + $"<a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"1\" cy=\"1\"/></a:xfrm></p:grpSpPr>{content}</p:grpSp>";
        string shapes = $"<p:pic><p:nvPicPr><p:cNvPr id=\"5\" name=\"Dot\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed=\"rId2\"/><a:stretch><a:fillRect/></a:stretch></p:blipFill>"
            + $"<p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{Inch}\" cy=\"{Inch / 2}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr></p:pic>";
        for (int i = 0; i < 18; i++)
        {
            shapes = Group(10 + i, shapes);
        }

        builder.Slides.Add(shapes);

        Picture written = PresentationTests.Load(builder).ToDocument().Sections[0].Body.Paragraphs.SelectMany(p => p.Inlines).OfType<Picture>().Single();

        Assert.Equal((72d, 36d), (written.Width, written.Height));
    }

    private static string Table(IEnumerable<string> rows, int columns) =>
        FrameDrawingTests.Frame("http://schemas.openxmlformats.org/drawingml/2006/table",
            "<a:tbl><a:tblPr/><a:tblGrid>" + string.Concat(Enumerable.Repeat("<a:gridCol w=\"914400\"/>", columns)) + "</a:tblGrid>"
            + string.Concat(rows.Select(r => $"<a:tr h=\"370840\">{r}</a:tr>")) + "</a:tbl>");

    private static string Cell(string attributes = "") => $"<a:tc{attributes}><a:txBody><a:bodyPr/><a:lstStyle/><a:p/></a:txBody><a:tcPr/></a:tc>";

    [Fact]
    public void ABlockMergedBothWaysKeepsItsSpanOnEveryRow()
    {
        PptxBuilder builder = new();
        builder.Slides.Add(Table(
        [
            Cell(" gridSpan=\"2\" rowSpan=\"3\"") + Cell(" hMerge=\"1\" rowSpan=\"3\"") + Cell(),
            Cell(" gridSpan=\"2\" vMerge=\"1\"") + Cell(" hMerge=\"1\" vMerge=\"1\"") + Cell(),
            Cell(" vMerge=\"1\"") + Cell(" hMerge=\"1\" vMerge=\"1\"") + Cell(),
        ], 3));

        Table written = (Table)PresentationTests.Load(builder).ToDocument().Sections[0].Body.Blocks.Single(b => b is Table);

        Assert.All(written.Rows, row => Assert.Equal((2, 2), (row.Cells.Count, row.Cells[0].Format.GridSpan)));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ATableOfOneTallMergedCellIsWrittenQuickly()
    {
        PptxBuilder builder = new();
        builder.Slides.Add(Table([Cell(" rowSpan=\"40000\""), .. Enumerable.Repeat(Cell(" vMerge=\"1\""), 39_999)], 1));
        Presentation deck = PresentationTests.Load(builder);
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

        Document document = deck.ToDocument();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"{watch.Elapsed}");
        Assert.Equal(40_000, ((Table)document.Sections[0].Body.Blocks.Single(b => b is Table)).Rows.Count);
    }

    [Fact]
    public void NumberCategoriesShowAsTheirFormatShowsThem()
    {
        Presentation deck = Presentation.Create();
        Chart chart = Chart.Create(ChartType.Column);
        ChartSeries series = chart.Plots[0].Series.Add([1d, 2d], name: "S");
        series.Categories.SetNumbers([45000, 45031], "yyyy-mm-dd");
        Blank(deck).Shapes.AddChart(chart, new ShapeTransform(0, 0, 5 * Inch, 3 * Inch));

        Table table = (Table)deck.ToDocument().Sections[0].Body.Blocks.Single(b => b is Table);

        Assert.Equal(["2023-03-15", "2023-04-15"], table.Rows.Skip(1).Select(r => r.Cells[0].GetText().Trim()));
        Assert.Equal(["1", "2"], table.Rows.Skip(1).Select(r => r.Cells[1].GetText().Trim()));
    }

    private static string Point(string id, string text, string? type = null) =>
        $"<dgm:pt modelId=\"{id}\"{(type is null ? "" : $" type=\"{type}\"")}><dgm:prSet/><dgm:spPr/><dgm:t><a:bodyPr/><a:p>{text}</a:p></dgm:t></dgm:pt>";

    private static string Word(string text) => $"<a:r><a:t>{text}</a:t></a:r>";

    private static string Child(string parent, string child, int order) =>
        $"<dgm:cxn modelId=\"c{parent}-{child}\" srcId=\"{parent}\" destId=\"{child}\" srcOrd=\"{order}\" destOrd=\"0\"/>";

    private static Document Diagram(string points, string connections, (string Id, string Type, string Target)? link = null)
    {
        string data = $"<dgm:dataModel xmlns:dgm=\"{Dgm}\" xmlns:a=\"{A.NamespaceName}\" xmlns:r=\"{Rel.TrimEnd('/')}\"><dgm:ptLst>{points}</dgm:ptLst><dgm:cxnLst>{connections}</dgm:cxnLst></dgm:dataModel>";
        byte[] package = FrameDrawingTests.Package(
            FrameDrawingTests.Frame(Dgm, $"<dgm:relIds xmlns:dgm=\"{Dgm}\" r:dm=\"rId9\" r:lo=\"\" r:qs=\"\" r:cs=\"\"/>"),
            [("/ppt/diagrams/data1.xml", "application/vnd.openxmlformats-officedocument.drawingml.diagramData+xml", data)],
            [("rId9", Rel + "diagramData", "../diagrams/data1.xml")]);
        if (link is { } of)
        {
            package = PptxBuilder.WithEntry(package, "ppt/diagrams/_rels/data1.xml.rels",
                System.Text.Encoding.UTF8.GetBytes("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                    + $"<Relationship Id=\"{of.Id}\" Type=\"{of.Type}\" Target=\"{of.Target}\" TargetMode=\"External\"/></Relationships>"));
        }

        return Presentation.Load(new MemoryStream(package)).ToDocument();
    }

    [Fact]
    public void SmartArtReadsItsTreeInOrderWithItsAssistants()
    {
        // The points are stored in another order than the tree's, and the connections too.
        Document document = Diagram(
            Point("0", Word("root"), "doc") + Point("b", Word("Second")) + Point("b1", Word("Under second")) + Point("a", Word("First"))
                + Point("h", Word("Helper"), "asst") + Point("t", Word("not a node"), "parTrans"),
            Child("0", "b", 1) + Child("b", "b1", 0) + Child("0", "a", 0) + Child("a", "h", 0));

        Paragraph[] items = [.. document.Sections[0].Body.Paragraphs.Where(p => p.Format.List is not null)];

        Assert.Equal(["First", "Helper", "Second", "Under second"], items.Select(p => p.GetText()));
        Assert.Equal([0, 1, 0, 1], items.Select(p => p.Format.ListLevel ?? -1));
    }

    [Fact]
    public void ALinkInSmartArtTextIsItsDataPartsLink()
    {
        Document document = Diagram(
            Point("0", Word("root"), "doc") + Point("a", "<a:r><a:rPr lang=\"en-US\"><a:hlinkClick r:id=\"rId1\"/></a:rPr><a:t>Read</a:t></a:r>"),
            Child("0", "a", 0),
            ("rId1", Rel + "hyperlink", "https://example.com/diagram"));

        Hyperlink link = document.Sections[0].Body.Paragraphs.SelectMany(p => p.Inlines).OfType<Hyperlink>().Single();

        Assert.Equal("https://example.com/diagram", link.Address);
    }
}
