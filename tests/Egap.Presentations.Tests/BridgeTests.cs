using System.Xml.Linq;

using Egap.Documents;

using static Egap.Presentations.Tests.FrameDrawingTests;

using DocumentCell = Egap.Documents.Cell;

namespace Egap.Presentations.Tests;

/// <summary>Decks as documents: <see cref="Presentation.ToDocument(PresentationDocumentOptions?)"/> and <see cref="PresentationDocument.Register"/>.</summary>
public sealed class BridgeTests
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly byte[] Png = Convert.FromBase64String(PptxBuilder.PngBase64);

    [Fact]
    public void EachSlideIsASectionHeadedByItsTitle()
    {
        Presentation deck = Presentation.Create();
        Slide first = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Title)!);
        first.SetPlaceholderText(PlaceholderType.CenteredTitle, "Quarterly review");
        first.SetPlaceholderText(PlaceholderType.Subtitle, "Sales team");
        Slide second = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleAndContent)!);
        second.SetPlaceholderText(PlaceholderType.Title, "Agenda");
        second.SetPlaceholderText(PlaceholderType.Content, "Numbers\rPlans");
        deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!).Shapes.AddTextBox(new ShapeTransform(0, 0, 914400, 914400), "No title here");

        Document document = deck.ToDocument();

        Assert.Equal(3, document.Sections.Count);
        Paragraph[] opening = [.. document.Sections[0].Body.Paragraphs];
        Assert.Equal(["Quarterly review", "Sales team"], opening.Select(p => p.GetText()));
        Assert.Equal("Heading1", opening[0].Style?.Id);
        Assert.Equal("Subtitle", opening[1].Style?.Id);

        // The content placeholder's paragraphs are bullets, as the master's body style draws them.
        Paragraph[] agenda = [.. document.Sections[1].Body.Paragraphs];
        Assert.Equal(["Agenda", "Numbers", "Plans"], agenda.Select(p => p.GetText()));
        Assert.All(agenda[1..], p => Assert.NotNull(p.Format.List));
        Assert.Equal(0, agenda[1].Format.ListLevel);

        Assert.Equal(["Slide 3", "No title here"], document.Sections[2].Body.Paragraphs.Select(p => p.GetText()));
        Assert.Null(document.Sections[2].Body.Paragraphs.Last().Format.List);
    }

    [Fact]
    public void ShapesReadTopToBottomThenLeftToRightWithGroupsTakenApart()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleOnly)!);
        const long Unit = 914400;
        slide.Shapes.AddTextBox(new ShapeTransform(4 * Unit, 3 * Unit, Unit, Unit), "bottom right");
        slide.Shapes.AddTextBox(new ShapeTransform(Unit, 3 * Unit, Unit, Unit), "bottom left");
        GroupShape group = slide.Shapes.AddGroup(new ShapeTransform(Unit, 2 * Unit, 4 * Unit, Unit));
        group.Shapes.AddTextBox(new ShapeTransform(Unit, 2 * Unit, Unit, Unit), "middle in a group");
        slide.Shapes.AddTextBox(new ShapeTransform(Unit, Unit, Unit, Unit), "top");
        slide.SetPlaceholderText(PlaceholderType.Title, "Order");

        string[] text = [.. deck.ToDocument().Sections[0].Body.Paragraphs.Select(p => p.GetText())];

        Assert.Equal(["Order", "top", "middle in a group", "bottom left", "bottom right"], text);
    }

    [Fact]
    public void TablesKeepMergedCellsAndTheirHeaderRow()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        SlideTable source = slide.Shapes.AddTable(3, 3, new ShapeTransform(0, 0, 5486400, 1371600)).Table!;
        source.Cell(0, 0).Text = "Region";
        source.Cell(0, 1).Text = "Q1";
        source.Cell(0, 2).Text = "Q2";
        source.Cell(1, 0).Text = "North";
        source.Cell(1, 1).Text = "10";
        source.Cell(1, 2).Text = "12";
        source.Cell(2, 0).Text = "Total across";
        source.Merge(2, 0, 1, 3);

        Table table = Assert.IsType<Table>(deck.ToDocument().Sections[0].Body.Blocks.Single(b => b is Table));

        Assert.Equal(3, table.Rows.Count);
        Assert.True(table.Rows[0].Format.IsHeader);
        Assert.Equal(["Region", "Q1", "Q2"], table.Rows[0].Cells.Select(c => c.GetText().Trim()));
        DocumentCell merged = Assert.Single(table.Rows[2].Cells);
        Assert.Equal(3, merged.Format.GridSpan);
        Assert.Equal("Total across", merged.GetText().Trim());
    }

    [Fact]
    public void PicturesKeepTheirAlternativeTextAndChartsBecomeTheirData()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        PictureShape picture = slide.Shapes.AddPicture(Png, new ShapeTransform(0, 0, 914400, 457200));
        picture.Description = "A red dot";
        Documents.Charts.Chart chart = ContentEditingTests.SampleChart();
        chart.Title.Text = "Sales";
        slide.Shapes.AddChart(chart, new ShapeTransform(0, 914400, 4572000, 2743200));

        Body body = deck.ToDocument().Sections[0].Body;

        Picture inline = Assert.Single(body.Paragraphs.SelectMany(p => p.Inlines).OfType<Picture>());
        Assert.Equal("A red dot", inline.Description);
        Assert.Equal("image/png", inline.Image.ContentType);
        Assert.Equal(72, inline.Width, 3);
        Assert.Equal(36, inline.Height, 3);
        Assert.Contains(body.Paragraphs, p => p.GetText() == "Sales" && p.Style?.Id == "Caption");
        Table data = Assert.IsType<Table>(body.Blocks.Single(b => b is Table));
        Assert.Equal(["", "North", "South"], data.Rows[0].Cells.Select(c => c.GetText().Trim()));
        Assert.Equal(["Feb", "2", "5"], data.Rows[2].Cells.Select(c => c.GetText().Trim()));
    }

    [Fact]
    public void SmartArtTextBecomesAListByItsLevels()
    {
        const string Dgm = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
        static string Point(string id, string text) =>
            $"<dgm:pt modelId=\"{id}\"><dgm:prSet/><dgm:spPr/><dgm:t><a:bodyPr/><a:p><a:r><a:t>{text}</a:t></a:r></a:p></dgm:t></dgm:pt>";
        string data = $"<dgm:dataModel xmlns:dgm=\"{Dgm}\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><dgm:ptLst>"
            + "<dgm:pt modelId=\"0\" type=\"doc\"><dgm:prSet/><dgm:spPr/><dgm:t><a:bodyPr/><a:p><a:r><a:t>root</a:t></a:r></a:p></dgm:t></dgm:pt>"
            + Point("1", "Plan") + Point("2", "Research") + Point("3", "Build")
            + "<dgm:pt modelId=\"9\" type=\"parTrans\"><dgm:prSet/><dgm:spPr/><dgm:t><a:bodyPr/><a:p><a:r><a:t>not text</a:t></a:r></a:p></dgm:t></dgm:pt>"
            + "</dgm:ptLst><dgm:cxnLst><dgm:cxn modelId=\"c1\" srcId=\"0\" destId=\"1\"/><dgm:cxn modelId=\"c2\" srcId=\"1\" destId=\"2\"/><dgm:cxn modelId=\"c3\" srcId=\"0\" destId=\"3\"/></dgm:cxnLst></dgm:dataModel>";
        byte[] package = Package(
            Frame(Dgm, $"<dgm:relIds xmlns:dgm=\"{Dgm}\" r:dm=\"rId9\" r:lo=\"\" r:qs=\"\" r:cs=\"\"/>"),
            [("/ppt/diagrams/data1.xml", "application/vnd.openxmlformats-officedocument.drawingml.diagramData+xml", data)],
            [("rId9", Rel + "diagramData", "../diagrams/data1.xml")]);

        Paragraph[] items = [.. Presentation.Load(new MemoryStream(package)).ToDocument().Sections[0].Body.Paragraphs.Skip(1)];

        Assert.Equal(["Plan", "Research", "Build"], items.Select(p => p.GetText()));
        Assert.Equal([0, 1, 0], items.Select(p => p.Format.ListLevel ?? -1));
    }

    [Fact]
    public void NotesFollowTheSlideUnlessLeftOutAndHiddenSlidesOnlyWhenAsked()
    {
        Presentation deck = Presentation.Create();
        Slide shown = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleOnly)!);
        shown.SetPlaceholderText(PlaceholderType.Title, "Shown");
        shown.NotesText = "Say hello";
        Slide hidden = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleOnly)!);
        hidden.SetPlaceholderText(PlaceholderType.Title, "Hidden");
        hidden.Hidden = true;

        Document document = deck.ToDocument();
        Assert.Single(document.Sections);
        Paragraph[] paragraphs = [.. document.Sections[0].Body.Paragraphs];
        Assert.Equal(["Shown", "Notes", "Say hello"], paragraphs.Select(p => p.GetText()));
        Assert.Equal("Heading2", paragraphs[1].Style?.Id);
        Assert.Equal("Slide Notes", paragraphs[2].Style?.Name);

        Document without = deck.ToDocument(new PresentationDocumentOptions { IncludeNotes = false, IncludeHiddenSlides = true });
        Assert.Equal(2, without.Sections.Count);
        Assert.Equal(["Shown"], without.Sections[0].Body.Paragraphs.Select(p => p.GetText()));
        Assert.Equal("Hidden", without.Sections[1].Body.Paragraphs.First().GetText());
    }

    [Fact]
    public void RunsKeepBoldItalicAndWebLinks()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddTextBox(new ShapeTransform(0, 0, 914400, 914400), "x");
        box.TextBody!.Element.Element(A + "p")!.ReplaceNodes(
            new XElement(A + "r", new XElement(A + "rPr", new XAttribute("b", "1")), new XElement(A + "t", "Bold ")),
            new XElement(A + "r", new XElement(A + "rPr", new XAttribute("i", "1")), new XElement(A + "t", "italic")),
            new XElement(A + "br"),
            new XElement(A + "r", new XElement(A + "t", "line\vtwo")));
        box.TextBody.Refresh();

        Paragraph paragraph = deck.ToDocument().Sections[0].Body.Paragraphs.Skip(1).Single();
        Run[] runs = [.. paragraph.Inlines.OfType<Run>()];

        Assert.True(runs[0].Format.Bold);
        Assert.True(runs[1].Format.Italic);
        Assert.Single(paragraph.Inlines.OfType<Break>());
        Assert.Equal("line two", runs[2].GetText());
    }

    [Fact]
    public void EquationsBecomeTheirTextInALine()
    {
        XNamespace a14 = "http://schemas.microsoft.com/office/drawing/2010/main";
        XNamespace m = "http://schemas.openxmlformats.org/officeDocument/2006/math";
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddTextBox(new ShapeTransform(0, 0, 914400, 914400), "x");
        XElement Run(string text) => new(m + "r", new XElement(m + "t", text));
        box.TextBody!.Element.Element(A + "p")!.ReplaceNodes(
            new XElement(A + "r", new XElement(A + "t", "Sum ")),
            new XElement(a14 + "m", new XElement(m + "oMathPara", new XElement(m + "oMath",
                Run("y="),
                new XElement(m + "f", new XElement(m + "fPr"), new XElement(m + "num", Run("a")), new XElement(m + "den", Run("b"))),
                new XElement(m + "nary",
                    new XElement(m + "naryPr", new XElement(m + "chr", new XAttribute(m + "val", "∑"))),
                    new XElement(m + "sub", Run("k")),
                    new XElement(m + "e", Run("k")))))));
        box.TextBody.Refresh();

        Paragraph paragraph = deck.ToDocument().Sections[0].Body.Paragraphs.Skip(1).Single();

        Assert.Equal("Sum y=a b∑kk", paragraph.GetText());
    }

    [Fact]
    public void DocumentLoadReadsADeckOnceRegistered()
    {
        Presentation deck = Presentation.Create();
        deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleOnly)!).SetPlaceholderText(PlaceholderType.Title, "Loaded");
        using MemoryStream stream = new();
        deck.Save(stream);
        string path = Path.Combine(Path.GetTempPath(), $"egap-bridge-{Guid.NewGuid():N}.pptx");
        File.WriteAllBytes(path, stream.ToArray());
        try
        {
            Assert.Equal(DocumentFormatKind.Pptx, Document.Identify(path));
            stream.Position = 0;
            Assert.Equal(DocumentFormatKind.Pptx, Document.Identify(stream));

            PresentationDocument.Register();
            Document document = Document.Load(path);

            Assert.Equal(DocumentFormatKind.Pptx, document.SourceFormat);
            Assert.Equal("Loaded", document.Sections[0].Body.Paragraphs.First().GetText());

            // And the document saves as DOCX that loads back.
            using MemoryStream docx = new();
            document.SaveAsDocx(docx);
            docx.Position = 0;
            Assert.Equal("Loaded", Document.Load(docx).Sections[0].Body.Paragraphs.First().GetText());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AnEncryptedDeckLoadsWithItsPassword()
    {
        Presentation deck = Presentation.Create();
        deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleOnly)!).SetPlaceholderText(PlaceholderType.Title, "Secret");
        using MemoryStream stream = new();
        deck.Save(stream, new PresentationSaveOptions { Password = "pw" });
        string path = Path.Combine(Path.GetTempPath(), $"egap-bridge-{Guid.NewGuid():N}.pptx");
        File.WriteAllBytes(path, stream.ToArray());
        try
        {
            PresentationDocument.Register();
            Assert.Equal(DocumentFormatKind.Pptx, Document.Identify(path));
            Assert.True(Document.IsEncrypted(path));
            Assert.Throws<DocumentPasswordException>(() => Document.Load(path, new DocumentLoadOptions()));
            Document document = Document.Load(path, new DocumentLoadOptions { PasswordCallback = attempt => attempt == 1 ? "wrong" : "pw" });
            Assert.Equal("Secret", document.Sections[0].Body.Paragraphs.First().GetText());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
