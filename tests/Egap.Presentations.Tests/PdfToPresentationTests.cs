using System.Xml.Linq;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>Presentation.FromPdf: a slide per page, text boxes per block, pictures, shapes, lists, links and warnings.</summary>
public sealed class PdfToPresentationTests
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace R = PptxNames.R;

    private static readonly PdfExportOptions Portable = new() { Layout = new Egap.Documents.Layout.LayoutOptions { Fonts = Egap.Documents.Layout.FontSettings.Portable } };

    /// <summary>The document as a PDF read back from its bytes, as a converter meets it.</summary>
    private static PdfDocument Pdf(Document document)
    {
        using PdfDocument made = document.ToPdf(Portable);
        MemoryStream bytes = new();
        made.Save(bytes);
        bytes.Position = 0;
        return PdfDocument.Open(bytes);
    }

    private static Document Letter(out Body body)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.PageWidth = 612;
        section.PageSetup.PageHeight = 792;
        body = section.Body;
        return document;
    }

    /// <summary>Each text box's text: its paragraphs' runs, a line break as a newline.</summary>
    private static List<string> Boxes(Slide slide)
    {
        return [.. slide.ShapeTree.Elements(P + "sp").Where(s => s.Element(P + "txBody") is not null).Select(s => string.Join("\n",
            s.Descendants(A + "p").Select(p => string.Concat(p.Elements().Select(Piece)))))];

        static string Piece(XElement e) => e.Name == A + "br" ? "\n" : e.Name == A + "r" ? e.Element(A + "t")?.Value ?? "" : "";
    }

    private static XElement Box(Slide slide, string text)
    {
        return slide.ShapeTree.Elements(P + "sp").First(s => s.Descendants(A + "t").Any(t => t.Value.Contains(text, StringComparison.Ordinal)));
    }

    [Fact]
    public void EachPageIsASlideOfItsSizeWithItsTextInBoxes()
    {
        Document document = Letter(out Body body);
        body.AddParagraph("Quarterly report").Format.Alignment = ParagraphAlignment.Center;
        body.AddParagraph(string.Join(' ', Enumerable.Repeat("The figures for the quarter are in and they look good.", 6)));
        body.AddParagraph("Second page").Format.PageBreakBefore = true;
        using PdfDocument pdf = Pdf(document);

        Presentation deck = Presentation.FromPdf(pdf);

        Assert.Equal(2, deck.Slides.Count);
        Assert.Equal(new SlideSize(7_772_400, 10_058_400), deck.SlideSize);
        List<string> boxes = Boxes(deck.Slides[0]);
        Assert.Contains("Quarterly report", boxes);

        // The paragraph is one box whose lines break where the PDF's do: line breaks, no wrapping, an exact spacing.
        XElement paragraph = Box(deck.Slides[0], "The figures");
        Assert.Equal("none", (string?)paragraph.Descendants(A + "bodyPr").Single().Attribute("wrap"));
        Assert.True(paragraph.Descendants(A + "br").Any());
        Assert.NotNull(paragraph.Descendants(A + "lnSpc").Single().Element(A + "spcPts"));
        string all = string.Join(" ", Boxes(deck.Slides[0])).Replace("\n", " ", StringComparison.Ordinal);
        Assert.Contains("they look good. The figures", all, StringComparison.Ordinal);

        // The title is centred on the page.
        XElement title = Box(deck.Slides[0], "Quarterly report");
        XElement offset = title.Descendants(A + "off").Single(), extent = title.Descendants(A + "ext").Single();
        double centre = ((long)offset.Attribute("x")! + ((long)extent.Attribute("cx")! / 2.0)) / 12700;
        Assert.InRange(centre, 304, 308);
        Assert.Contains("Second page", Boxes(deck.Slides[1]));
    }

    [Fact]
    public void RunsKeepFontSizeBoldItalicAndColour()
    {
        Document document = Letter(out Body body);
        Paragraph paragraph = body.AddParagraph();
        Run bold = paragraph.AddRun("Bold words ");
        bold.Format.Bold = true;
        bold.Format.Size = 18;
        Run red = paragraph.AddRun("in red italics");
        red.Format.Italic = true;
        red.Format.Color = DocumentColor.FromHex("C00000");
        red.Format.Size = 18;
        using PdfDocument pdf = Pdf(document);

        Slide slide = Presentation.FromPdf(pdf).Slides[0];

        XElement[] runs = [.. Box(slide, "Bold").Descendants(A + "r")];
        XElement first = runs.First(r => r.Element(A + "t")!.Value.Contains("Bold", StringComparison.Ordinal)).Element(A + "rPr")!;
        Assert.Equal("1", (string?)first.Attribute("b"));
        Assert.Equal("1800", (string?)first.Attribute("sz"));
        Assert.NotNull(first.Element(A + "latin")?.Attribute("typeface"));
        XElement last = runs.First(r => r.Element(A + "t")!.Value.Contains("italics", StringComparison.Ordinal)).Element(A + "rPr")!;
        Assert.Equal("1", (string?)last.Attribute("i"));
        Assert.Equal("C00000", (string?)last.Descendants(A + "srgbClr").First().Attribute("val"));
    }

    [Fact]
    public void ListMarkersBecomeBulletsAndNumbers()
    {
        Document document = Letter(out Body body);
        List bullets = document.Lists.AddBulleted();
        foreach (string text in (string[])["First point", "Second point"])
        {
            body.AddParagraph(text).Format.List = bullets;
        }

        body.AddParagraph("Between the lists.");
        List numbers = document.Lists.AddNumbered();
        foreach (string text in (string[])["Step one", "Step two"])
        {
            body.AddParagraph(text).Format.List = numbers;
        }

        using PdfDocument pdf = Pdf(document);

        Slide slide = Presentation.FromPdf(pdf).Slides[0];

        XElement point = Box(slide, "Second point");
        Assert.NotNull(point.Descendants(A + "buChar").SingleOrDefault());
        Assert.DoesNotContain(point.Descendants(A + "t"), t => t.Value.Contains('•', StringComparison.Ordinal));
        XElement step = Box(slide, "Step two");
        XElement number = step.Descendants(A + "buAutoNum").Single();
        Assert.Equal("arabicPeriod", (string?)number.Attribute("type"));
        Assert.Equal("2", (string?)number.Attribute("startAt"));
        Assert.Equal("Step two", string.Concat(step.Descendants(A + "t").Select(t => t.Value)));
    }

    [Fact]
    public void AJpegStaysAJpegAndALinkIsAHyperlink()
    {
        using Raster<Rgba8> raster = Raster.Create(64, 48, new Rgba8(30, 120, 200, 255));
        using MemoryStream jpeg = new();
        raster.Save(jpeg, JpegFormat.Info);
        Document document = Letter(out Body body);
        body.AddParagraph().AddPicture(new ImageData(jpeg.ToArray(), "image/jpeg"), 192, 144);
        body.AddParagraph("See ").AddHyperlink("the website", "https://example.com/figures");
        using PdfDocument pdf = Pdf(document);

        Presentation deck = Presentation.FromPdf(pdf);
        Slide slide = deck.Slides[0];

        XElement picture = Assert.Single(slide.ShapeTree.Elements(P + "pic"));
        string rid = (string)picture.Descendants(A + "blip").Single().Attribute(R + "embed")!;
        PackagePart? part = deck.Package.Target(slide.PartName, rid);
        Assert.NotNull(part);
        Assert.Equal("image/jpeg", part.ContentType);
        Assert.InRange((long)picture.Descendants(A + "ext").Single().Attribute("cx")!, 191 * 12700, 193 * 12700);

        XElement click = Box(slide, "website").Descendants(A + "hlinkClick").First();
        var link = deck.Package.Relationship(slide.PartName, (string)click.Attribute(R + "id")!);
        Assert.NotNull(link);
        Assert.True(link.External);
        Assert.Equal("https://example.com/figures", link.Target);
    }

    [Fact]
    public void ALinkToAPageJumpsToItsSlide()
    {
        Document document = Letter(out Body body);
        Hyperlink jump = body.AddParagraph().AddHyperlink("to the end", "x");
        jump.Address = null;
        jump.Anchor = "end";
        Paragraph end = body.AddParagraph("The end");
        end.Format.PageBreakBefore = true;
        end.Inlines.Add(new BookmarkStart(document, "end"));
        using PdfDocument pdf = Pdf(document);

        Presentation deck = Presentation.FromPdf(pdf);

        XElement click = Box(deck.Slides[0], "to the end").Descendants(A + "hlinkClick").First();
        Assert.Equal("ppaction://hlinksldjump", (string?)click.Attribute("action"));
        Assert.Equal(deck.Slides[1].PartName, deck.Package.Target(deck.Slides[0].PartName, (string)click.Attribute(R + "id")!)?.Name);
    }

    [Fact]
    public void ATurnedPageIsShownTurnedAndPagesOfAnotherSizeAreScaled()
    {
        Document document = Letter(out Body body);
        body.AddParagraph("Upright text");
        body.AddParagraph("On the second page").Format.PageBreakBefore = true;
        using PdfDocument pdf = Pdf(document);
        pdf.Pages[1].Rotate = 90;
        List<ConversionWarning> warnings = [];

        Presentation deck = Presentation.FromPdf(pdf, new PdfToPresentationOptions { OnWarning = warnings.Add });

        Assert.Equal(new SlideSize(7_772_400, 10_058_400), deck.SlideSize);
        XElement turned = Box(deck.Slides[1], "second page");
        Assert.Equal(90 * 60000, (long?)turned.Descendants(A + "xfrm").Single().Attribute("rot"));
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.LayoutApproximated && w.Message.Contains("another size", StringComparison.Ordinal));
    }

    [Fact]
    public void PagesPicksAndOrdersTheSlidesOnceEach()
    {
        Document document = Letter(out Body body);
        for (int i = 1; i <= 3; i++)
        {
            body.AddParagraph("Page " + i).Format.PageBreakBefore = i > 1;
        }

        using PdfDocument pdf = Pdf(document);

        Presentation deck = Presentation.FromPdf(pdf, new PdfToPresentationOptions { Pages = PdfPageRange.Parse("3,1,3") });

        Assert.Equal(2, deck.Slides.Count);
        Assert.Contains("Page 3", Boxes(deck.Slides[0]));
        Assert.Contains("Page 1", Boxes(deck.Slides[1]));
    }

    [Fact]
    public void ShapesAndTheDeckSurviveSavingAndDrawing()
    {
        Document document = Letter(out Body body);
        Table table = body.AddTable(0, 0);
        table.Style = (TableStyle)document.Styles.AddBuiltIn(BuiltInStyle.TableGrid);
        foreach ((string a, string b) in ((string, string)[])[("Region", "Sales"), ("North", "100")])
        {
            Row row = table.AddRow();
            row.AddCell().AddParagraph(a);
            row.AddCell().AddParagraph(b);
        }
        using PdfDocument pdf = Pdf(document);
        MemoryStream bytes = new();
        pdf.Save(bytes);
        bytes.Position = 0;

        Presentation deck = Presentation.FromPdf(bytes, new PdfToPresentationOptions { Tables = false });
        Assert.True(bytes.CanRead);
        MemoryStream saved = new();
        deck.Save(saved);
        saved.Position = 0;
        Presentation again = Presentation.Load(saved);

        Slide slide = again.Slides[0];
        Assert.Contains(Boxes(slide), b => b.Contains("North", StringComparison.Ordinal));
        // Without tables, the table's rules are drawn as shapes of their own.
        Assert.Contains(slide.ShapeTree.Elements(P + "sp"), s => s.Element(P + "txBody") is null && s.Descendants(A + "solidFill").Any());
        using Raster<Rgba8> drawn = slide.Render(new SlideRenderOptions { Width = 306 });
        Assert.Equal(306, drawn.Width);
    }

    [Fact]
    public void ThePathOverloadReadsTheFile()
    {
        Document document = Letter(out Body body);
        body.AddParagraph("From a file");
        string path = Path.Combine(Path.GetTempPath(), "egap-frompdf-" + Guid.NewGuid().ToString("N") + ".pdf");
        using (PdfDocument pdf = document.ToPdf(Portable))
        {
            pdf.Save(path);
        }

        try
        {
            Assert.Contains("From a file", Boxes(Presentation.FromPdf(path).Slides[0]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OptionsRefuseWhatTheyCannotTake()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfToPresentationOptions { FigureResolution = 5 });
        Assert.Throws<ArgumentNullException>(() => new PdfToPresentationOptions { Layout = null! });
        Assert.Throws<ArgumentNullException>(() => Presentation.FromPdf((PdfDocument)null!));
        Assert.Equal(200, PdfToPresentationOptions.Default.FigureResolution);
    }

    [Fact]
    public void AnEmptyPdfGivesAnEmptyDeck()
    {
        Document document = Letter(out _);
        using PdfDocument pdf = Pdf(document);

        Presentation deck = Presentation.FromPdf(pdf, new PdfToPresentationOptions { Pages = PdfPageRange.Parse("1") });

        Slide slide = Assert.Single(deck.Slides);
        Assert.Empty(Boxes(slide));
    }

    [Theory]
    [InlineData(612, 792, 7_772_400, 10_058_400, false)]
    [InlineData(36, 36, 914_400, 914_400, true)]
    [InlineData(10000, 5000, 51_206_400, 25_603_200, true)]
    public void SlideSizesStayWithinWhatPowerPointTakes(double width, double height, long cx, long cy, bool fitted)
    {
        Assert.Equal((cx, cy, fitted), PdfToPresentation.SizeOf(width, height));
    }

    [Fact]
    public void CleanDropsWhatXmlCannotHold()
    {
        Assert.Equal("ab\tc😀", PdfToPresentation.Clean("a\u0001b\tc\uD800😀￿"));
    }
}
