using System.IO.Compression;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Charts;
using Egap.Documents.Docx;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>Details of a presentation that an OpenDocument save keeps.</summary>
public sealed class OdpWritingDetailTests
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    private static readonly XNamespace Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
    private static readonly XNamespace Smil = "urn:oasis:names:tc:opendocument:xmlns:smil-compatible:1.0";
    private static readonly XNamespace Meta = "urn:oasis:names:tc:opendocument:xmlns:meta:1.0";
    private static readonly XName Listener = XName.Get("event-listener", "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0");
    private static readonly XName Href = XName.Get("href", "http://www.w3.org/1999/xlink");

    [Fact]
    public void AGradientOfOneSeeThroughColourStaysSeeThrough()
    {
        Presentation deck = Blank(out Slide slide);
        AutoShape shape = slide.Shapes.AddShape("rect", new ShapeTransform(914400, 914400, 914400, 914400));
        XElement spPr = shape.Element.Element(P + "spPr")!;
        static XElement Stop(int at) => new(A + "gs", new XAttribute("pos", at), new XElement(A + "srgbClr", new XAttribute("val", "00FF00"), new XElement(A + "alpha", new XAttribute("val", 50000))));
        spPr.Element(A + "prstGeom")!.AddAfterSelf(new XElement(A + "gradFill", new XElement(A + "gsLst", Stop(0), Stop(100000))));

        Presentation back = Reload(deck);

        XElement fill = back.Slides[0].Xml.Root.Descendants(P + "spPr").Elements(A + "solidFill").Single();
        // A colour's opacity is held in eight bits.
        Assert.InRange((int?)fill.Descendants(A + "alpha").SingleOrDefault()?.Attribute("val") ?? 0, 49800, 50400);
    }

    [Fact]
    public void ABackgroundPictureOfTheThemeIsKept()
    {
        Presentation deck = Blank(out Slide slide);
        PptxPackage package = deck.Package;
        PackagePart theme = package.Related(deck.SlideMasters[0].PartName, PptxNames.ThemeRelationship)!;
        byte[] picture = OdpReadingDetailTests.Picture(8, 8, perInch: null);
        package.AddPart("/ppt/media/theme.png", "image/png", picture);
        package.AddRelationship(theme.Name, PptxNames.Office + "image", "/ppt/media/theme.png", "rId1", external: false);
        XElement first = package.Xml(theme).Root.Descendants(A + "bgFillStyleLst").Single().Elements().First();
        first.ReplaceWith(new XElement(A + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", "rId1")), new XElement(A + "stretch")));
        slide.Xml.Root.Element(P + "cSld")!.AddFirst(new XElement(P + "bg", new XElement(P + "bgRef", new XAttribute("idx", 1001), new XElement(A + "schemeClr", new XAttribute("val", "bg1")))));

        byte[] saved = Save(deck);

        XElement page = Part(saved, "content.xml").Descendants(Style + "drawing-page-properties").Single();
        Assert.Equal("bitmap", (string?)page.Attribute(Draw + "fill"));
        Assert.Contains(PptxBuilder.Entries(saved), e => e.Name.StartsWith("Pictures/", StringComparison.Ordinal) && e.Data.AsSpan().SequenceEqual(picture));
    }

    [Theory]
    [InlineData(SlideTransitionType.Push, "u", "fromBottom", false)]
    [InlineData(SlideTransitionType.Push, null, "fromRight", false)]
    [InlineData(SlideTransitionType.Wipe, null, "leftToRight", true)]
    [InlineData(SlideTransitionType.Cover, null, "fromRight", false)]
    [InlineData(SlideTransitionType.Uncover, null, "fromRight", true)]
    [InlineData(SlideTransitionType.Blinds, null, "horizontal", false)]
    [InlineData(SlideTransitionType.RandomBars, null, "horizontal", false)]
    [InlineData(SlideTransitionType.Split, null, "horizontal", false)]
    public void ATransitionKeepsItsDirection(SlideTransitionType type, string? direction, string subtype, bool reverse)
    {
        Presentation deck = Blank(out Slide slide);

        // A duration of its own puts the transition into mc:AlternateContent.
        slide.Transition = new SlideTransition(type) { Direction = direction, DurationMilliseconds = 1500 };

        byte[] saved = Save(deck);

        XElement page = Part(saved, "content.xml").Descendants(Style + "drawing-page-properties").Single();
        Assert.Equal(subtype, (string?)page.Attribute(Smil + "subtype"));
        Assert.Equal(reverse, page.Attribute(Smil + "direction") is not null);
        Assert.Equal(type, Presentation.Load(new MemoryStream(saved)).Slides[0].Transition!.Type);
    }

    [Fact]
    public void AHiddenShapeStaysHidden()
    {
        Presentation deck = Blank(out Slide slide);
        AutoShape shape = slide.Shapes.AddShape("rect", new ShapeTransform(914400, 914400, 914400, 914400), "Unseen");
        shape.Element.Descendants(P + "cNvPr").Single().SetAttributeValue("hidden", "1");

        Presentation back = Reload(deck);

        SlideShape kept = Assert.Single(back.Slides[0].Shapes);
        Assert.True(kept.Hidden);
    }

    [Fact]
    public void AHiddenGroupStaysHidden()
    {
        Presentation deck = Blank(out Slide slide);
        AutoShape shape = slide.Shapes.AddShape("rect", new ShapeTransform(914400, 914400, 914400, 914400), "Unseen");
        XElement element = shape.Element;
        element.ReplaceWith(new XElement(P + "grpSp",
            new XElement(P + "nvGrpSpPr", new XElement(P + "cNvPr", new XAttribute("id", 9), new XAttribute("name", "G"), new XAttribute("hidden", "1")),
                new XElement(P + "cNvGrpSpPr"), new XElement(P + "nvPr")),
            new XElement(P + "grpSpPr"),
            element));

        byte[] saved = Save(BuildingTests.Reload(deck));
        SlideShape kept = Assert.Single(Presentation.Load(new MemoryStream(saved)).Slides[0].Shapes);

        // Each shape of the group is on the hidden layer: draw:g takes no draw:layer.
        XElement group = Part(saved, "content.xml").Descendants(Draw + "g").Single();
        Assert.Null(group.Attribute(Draw + "layer"));
        Assert.All(group.Elements(), child => Assert.Equal("Invisible", (string?)child.Attribute(Draw + "layer")));
        Assert.True(kept.Hidden);
        Assert.False(Assert.Single(Assert.IsType<GroupShape>(kept).Shapes).Hidden);
    }

    [Fact]
    public void ALinkToASlideOnAMasterIsKept()
    {
        Presentation deck = Blank(out Slide slide);
        SlideMaster master = deck.SlideMasters[0];
        deck.Package.AddRelationship(master.PartName, PptxNames.SlideRelationship, slide.PartName, "rId99", external: false);
        AutoShape home = master.Shapes.AddShape("rect", new ShapeTransform(0, 0, 914400, 914400), "Home");
        home.Element.Descendants(P + "cNvPr").Single().Add(new XElement(A + "hlinkClick", new XAttribute(R + "id", "rId99"), new XAttribute("action", "ppaction://hlinksldjump")));

        XDocument styles = Part(Save(deck), "styles.xml");

        Assert.Contains(styles.Descendants(Listener), e => ((string?)e.Attribute(Href))?.StartsWith('#') == true);
    }

    [Fact]
    public void LinksOfShapesAndToSlidesAreKept()
    {
        Presentation deck = Blank(out Slide slide);
        Slide second = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        deck.Package.AddRelationship(slide.PartName, PptxNames.Office + "hyperlink", "https://example.com/", "rId8", external: true);
        deck.Package.AddRelationship(slide.PartName, PptxNames.SlideRelationship, second.PartName, "rId9", external: false);
        static XElement Jump() => new(A + "hlinkClick", new XAttribute(R + "id", "rId9"), new XAttribute("action", "ppaction://hlinksldjump"));
        AutoShape outward = slide.Shapes.AddShape("rect", new ShapeTransform(0, 0, 914400, 914400));
        outward.Element.Descendants(P + "cNvPr").Single().Add(new XElement(A + "hlinkClick", new XAttribute(R + "id", "rId8")));
        AutoShape inward = slide.Shapes.AddShape("rect", new ShapeTransform(914400, 0, 914400, 914400));
        inward.Element.Descendants(P + "cNvPr").Single().Add(Jump());
        AutoShape text = slide.Shapes.AddTextBox(new ShapeTransform(0, 914400, 914400, 914400), "Next");
        text.Element.Descendants(A + "r").Single().Element(A + "rPr")!.Add(Jump());

        Presentation back = Reload(deck);

        Slide first = back.Slides[0];
        List<string> targets = [.. first.Xml.Root.Descendants(A + "hlinkClick")
            .Select(link => (string)link.Attribute(R + "id")!)
            .Select(id => back.Package.Target(first.PartName, id)?.Name ?? back.Package.Relationship(first.PartName, id)!.Target)];
        Assert.Equal(["https://example.com/", back.Slides[1].PartName, back.Slides[1].PartName], targets);
        Assert.Equal(3, first.Shapes.Count);
    }

    [Fact]
    public void AListIsIndentedOnce()
    {
        Presentation deck = Blank(out Slide slide);
        Paragraphs(slide, Paragraph("Point", new XElement(A + "buChar", new XAttribute("char", "•"))));

        XElement level = Part(Save(deck), "content.xml").Descendants(Text + "list-level-style-bullet").Single()
            .Element(Style + "list-level-properties")!;

        Assert.Equal("label-alignment", (string?)level.Attribute(Text + "list-level-position-and-space-mode"));
        Assert.Null(level.Attribute(Text + "space-before"));
        XElement alignment = level.Element(Style + "list-level-label-alignment")!;
        Assert.Equal("0.375in", (string?)alignment.Attribute(Fo + "margin-left"));
        Assert.Equal("-0.375in", (string?)alignment.Attribute(Fo + "text-indent"));
    }

    [Fact]
    public void APictureBulletOfTheMasterIsKept()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleAndContent)!);
        SlideMaster master = deck.SlideMasters[0];
        deck.Package.AddPart("/ppt/media/bullet.png", "image/png", OdpReadingDetailTests.Picture(8, 8, perInch: null));
        deck.Package.AddRelationship(master.PartName, PptxNames.Office + "image", "/ppt/media/bullet.png", "rId90", external: false);
        XElement level = master.Xml.Root.Element(P + "txStyles")!.Element(P + "bodyStyle")!.Element(A + "lvl1pPr")!;
        level.Elements().Where(e => e.Name.LocalName is "buNone" or "buChar" or "buAutoNum").Remove();
        level.Element(A + "defRPr")!.AddBeforeSelf(new XElement(A + "buBlip", new XElement(A + "blip", new XAttribute(R + "embed", "rId90"))));
        AutoShape body = slide.Shapes.OfType<AutoShape>().Last();
        body.TextBody!.Text = "Pictured";

        XDocument content = Part(Save(deck), "content.xml");

        Assert.Contains(content.Descendants(Text + "list-level-style-image"), _ => true);
    }

    [Fact]
    public void CustomPropertiesAreKept()
    {
        Presentation deck = Blank(out _);
        deck.Properties.SetCustom("Project", "X");
        deck.Properties.SetCustom("Count", "4");
        deck.Properties.Category = "Plans";
        XElement count = deck.Package.Xml(deck.Package.Related("/", OpcRelationshipTypes.CustomProperties)!).Root.Elements().Last().Elements().Single();
        count.Name = count.Name.Namespace + "i4";

        byte[] saved = Save(deck);

        XElement written = Part(saved, "meta.xml").Descendants(Meta + "user-defined").Single(e => (string?)e.Attribute(Meta + "name") == "Count");
        Assert.Equal("float", (string?)written.Attribute(Meta + "value-type"));
        Presentation back = Presentation.Load(new MemoryStream(saved));
        Assert.Equal(["Project", "Count"], back.Properties.CustomNames);
        Assert.Equal("X", back.Properties.GetCustom("Project"));
        Assert.Equal("4", back.Properties.GetCustom("Count"));
        Assert.Equal("Plans", back.Properties.Category);
    }

    [Fact]
    public void ACropIsWrittenAtThePicturesOwnResolution()
    {
        Presentation deck = Blank(out Slide slide);

        // An inch of picture at 300 pixels to the inch: a quarter of it is 18 points.
        PictureShape picture = slide.Shapes.AddPicture(OdpReadingDetailTests.Picture(300, 300, perInch: 300), new ShapeTransform(0, 0, 914400, 914400));
        picture.Element.Element(P + "blipFill")!.Element(A + "blip")!.AddAfterSelf(new XElement(A + "srcRect", new XAttribute("l", 25000)));

        byte[] saved = Save(deck);

        XElement clip = Part(saved, "content.xml").Descendants(Style + "graphic-properties").Single(e => e.Attribute(Fo + "clip") is not null);
        Assert.Equal("rect(0pt, 0pt, 0pt, 18pt)", (string?)clip.Attribute(Fo + "clip"));
        XElement back = Presentation.Load(new MemoryStream(saved)).Slides[0].Xml.Root.Descendants(A + "srcRect").Single();
        Assert.InRange((int)back.Attribute("l")!, 24900, 25100);
    }

    [Theory]
    [InlineData("end ")]
    [InlineData("end   ")]
    [InlineData(" ")]
    public void SpacesAtTheEndOfAParagraphAreKept(string text)
    {
        Presentation deck = Blank(out Slide slide);
        Paragraphs(slide, Paragraph(text), Paragraph("after"));

        Presentation back = Reload(deck);

        Assert.Equal(text + "\rafter", ((AutoShape)back.Slides[0].Shapes[0]).TextBody!.Text);
    }

    [Fact]
    public void ANumberedListsNewStartIsKept()
    {
        Presentation deck = Blank(out Slide slide);
        static XElement Numbered(int start) => new(A + "buAutoNum", new XAttribute("type", "arabicPeriod"), new XAttribute("startAt", start));
        Paragraphs(slide, Paragraph("a", Numbered(5)), Paragraph("b", Numbered(5)), Paragraph("c", Numbered(10)));

        XDocument content = Part(Save(deck), "content.xml");

        Dictionary<string, string> starts = content.Descendants(Text + "list-style").ToDictionary(
            s => (string)s.Attribute(Style + "name")!, s => (string)s.Elements().Single().Attribute(Text + "start-value")!);
        Assert.Equal(["5", "6", "10"], content.Descendants(Text + "list").Where(l => l.Attribute(Text + "style-name") is not null)
            .Select(l => starts[(string)l.Attribute(Text + "style-name")!]));
    }

    [Fact]
    public void TheSecondAxisKeepsItsOwnBarGap()
    {
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add([1, 2], ["a", "b"], "One");
        chart.Plots[0].GapWidth = 200;
        ChartPlot second = chart.AddPlot(ChartType.Column, secondaryAxis: true);
        second.Series.Add([3, 4], ["a", "b"], "Two");
        second.GapWidth = 50;

        Chart back = Charted(Reload(Deck(chart)));

        Assert.Equal([200, 50], back.Plots.Select(p => p.GapWidth ?? 150));
    }

    [Theory]
    [InlineData("0\" days\"")]
    [InlineData("0.0\" hours\"")]
    [InlineData("#,##0,")]
    [InlineData("#,##0.0,,\"M\"")]
    [InlineData("$#,##0")]
    [InlineData("\"kr \"0.00")]
    [InlineData("0.00E+00")]
    [InlineData("##0.0E+0")]
    [InlineData("0E-00")]
    [InlineData("# ?/?")]
    [InlineData("# ??/??")]
    [InlineData("?/8")]
    [InlineData("000-0000")]
    [InlineData("General\" kg\"")]
    [InlineData("\"$\"General")]
    public void AnAxisKeepsItsNumberFormat(string code)
    {
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add([1000, 2000], ["a", "b"], "One");
        chart.Axes.Single(a => a.Kind == ChartAxisKind.Value).NumberFormat = code;

        string? back = Charted(Reload(Deck(chart))).Axes.Single(a => a.Kind == ChartAxisKind.Value).NumberFormat;

        // Quotes around a single sign may go; the parts stay.
        Assert.Equal(code.Replace("\"", "", StringComparison.Ordinal), back?.Replace("\"", "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0 %")]
    [InlineData("(0%)")]
    [InlineData("0%\" share\"")]
    public void APercentSignAmongTextStillShowsPercentages(string code)
    {
        Chart chart = Chart.Create(ChartType.Column);
        chart.Plots[0].Series.Add([0.25, 0.5], ["a", "b"], "One");
        chart.Axes.Single(a => a.Kind == ChartAxisKind.Value).NumberFormat = code;

        Assert.Equal(code, Charted(Reload(Deck(chart))).Axes.Single(a => a.Kind == ChartAxisKind.Value).NumberFormat);
    }

    [Fact]
    public void CategoriesInLevelsKeepTheirOuterLabels()
    {
        Chart chart = Chart.Create(ChartType.Column);
        ChartSeries series = chart.Plots[0].Series.Add([1, 2, 3, 4], ["x", "x", "x", "x"], "One");
        series.Categories.Reference = "Sheet1!$A$2:$B$5";
        series.Categories.SetTextLevels([["Q1", "Q2", "Q1", "Q2"], ["2023", null, "2024", null]]);

        ChartData back = Charted(Reload(Deck(chart))).Series[0].Categories;

        Assert.Equal(["2023 Q1", "2023 Q2", "2024 Q1", "2024 Q2"], back.Text);
    }

    [Fact]
    public void ALongSeriesKeepsAllItsPoints()
    {
        const int Count = 6000;
        Chart chart = Chart.Create(ChartType.Line);
        chart.Plots[0].Series.Add(Enumerable.Range(1, Count).Select(i => (double?)i), Enumerable.Range(1, Count).Select(i => $"c{i}"), "Long");

        ChartSeries back = Charted(Reload(Deck(chart))).Series[0];

        Assert.Equal(Count, back.Values.Count);
        Assert.Equal((double)Count, back.Values.Numbers[Count - 1]);
        Assert.Equal("c6000", back.Categories.Text[Count - 1]);
    }

    [Fact]
    public void AStockChartStaysOne()
    {
        Chart chart = Chart.Create(ChartType.Stock);
        chart.Plots[0].Series.Add([9, 9], ["a", "b"], "High");
        chart.Plots[0].Series.Add([1, 1], ["a", "b"], "Low");
        chart.Plots[0].Series.Add([5, 5], ["a", "b"], "Close");

        Chart back = Charted(Reload(Deck(chart)));

        Assert.Equal(ChartType.Stock, back.Type);
        Assert.Equal(["High", "Low", "Close"], back.Series.OrderBy(s => s.Order).Select(s => s.Name));
        Assert.Equal(ChartMarkerSymbol.Dot, back.Series.OrderBy(s => s.Order).Last().Marker.Symbol);
    }

    [Fact]
    public void AStockChartIsSavedWithItsHighLowLines()
    {
        Chart chart = Chart.Create(ChartType.Stock);
        chart.Plots[0].Series.Add([9, 9], ["a", "b"], "High");
        chart.Plots[0].Series.Add([1, 1], ["a", "b"], "Low");
        chart.Plots[0].Series.Add([5, 5], ["a", "b"], "Close");
        using MemoryStream saved = new();
        Deck(chart).Save(saved, new PresentationSaveOptions { Format = PresentationFormat.Fodp });

        Assert.Contains("chart:stock-range-line ", System.Text.Encoding.UTF8.GetString(saved.ToArray()), StringComparison.Ordinal);
    }

    private static Presentation Deck(Chart chart)
    {
        Presentation deck = Blank(out Slide slide);
        slide.Shapes.AddChart(chart, new ShapeTransform(914400, 914400, 6400800, 4114800));
        return deck;
    }

    private static Chart Charted(Presentation deck) =>
        Assert.Single(deck.Slides[0].Shapes.OfType<GraphicFrame>(), f => f.Kind == GraphicFrameKind.Chart).Chart!;

    private static Presentation Blank(out Slide slide)
    {
        Presentation deck = Presentation.Create();
        slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        return deck;
    }

    private static XElement Paragraph(string text, XElement? bullet = null) => new(A + "p",
        new XElement(A + "pPr", new XAttribute("marL", 342900), new XAttribute("indent", -342900), bullet ?? new XElement(A + "buNone")),
        new XElement(A + "r", new XElement(A + "rPr", new XAttribute("lang", "en-US")), new XElement(A + "t", text)));

    private static void Paragraphs(Slide slide, params XElement[] paragraphs)
    {
        AutoShape box = slide.Shapes.AddTextBox(new ShapeTransform(914400, 914400, 4572000, 1828800), "x");
        XElement body = box.Element.Descendants(A + "p").First().Parent!;
        body.Elements(A + "p").Remove();
        body.Add(paragraphs);
    }

    private static byte[] Save(Presentation deck)
    {
        using MemoryStream saved = new();
        deck.Save(saved, new PresentationSaveOptions { Format = PresentationFormat.Odp });
        return saved.ToArray();
    }

    private static Presentation Reload(Presentation deck) => Presentation.Load(new MemoryStream(Save(deck)));

    private static XDocument Part(byte[] package, string name)
    {
        using ZipArchive zip = new(new MemoryStream(package));
        using Stream stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream);
    }
}
