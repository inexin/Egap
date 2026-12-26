using System.IO.Compression;
using System.Text;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Pdf;
using Egap.Presentations.Drawing;

using Path = System.IO.Path;

namespace Egap.Presentations.Tests;

/// <summary>
/// Output: slides saved as pictures and SVG, notes pages, handouts, the package thumbnail, and the PDF export with its text,
/// links, bookmarks, hidden slides and tags.
/// </summary>
public sealed class OutputTests
{
    private const string Hyperlink = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink";

    private static readonly SlideRenderOptions Options = new() { Fonts = FontSettings.Portable, Date = new DateTime(2026, 11, 29, 9, 30, 0) };

    [Fact]
    public void SaveAsPdfWritesAPagePerShownSlideAtTheSlideSize()
    {
        Presentation deck = Deck(4);
        deck.Slides[2].Hidden = true;
        using PdfDocument pdf = Pdf(deck, new PresentationPdfOptions { Render = Options });
        Assert.Equal(3, pdf.Pages.Count);
        Assert.Equal(960, pdf.Pages[0].MediaBox.Width, 0.01);
        Assert.Equal(540, pdf.Pages[0].MediaBox.Height, 0.01);

        using PdfDocument all = Pdf(deck, new PresentationPdfOptions { IncludeHiddenSlides = true, Render = Options });
        Assert.Equal(4, all.Pages.Count);
    }

    [Fact]
    public void TextStaysTextOnceALine()
    {
        Presentation deck = Deck(1);
        AutoShape box = deck.Slides[0].Shapes.AddTextBox(new ShapeTransform(914400, 1828800, 2743200, 1828800), "alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu");
        using PdfDocument pdf = Pdf(deck, new PresentationPdfOptions { Render = Options });
        string text = pdf.Pages[0].ExtractText();
        Assert.Contains("Title 1", text, StringComparison.Ordinal);
        Assert.Equal(1, Count(text, "alpha"));
        Assert.Equal(1, Count(text, "lambda"));
        Assert.Equal(1, Count(text, "mu"));
        Assert.NotNull(box);
    }

    [Fact]
    public void BookmarksAreTheSlidesNumbersAndTitles()
    {
        Presentation deck = Deck(3);
        deck.Slides[1].Hidden = true;
        using PdfDocument pdf = Pdf(deck, new PresentationPdfOptions { Render = Options });
        Assert.Equal(["Slide 1: Title 1", "Slide 3: Title 3"], pdf.Outline.GetAllItems().Select(i => i.Title));

        using PdfDocument none = Pdf(deck, new PresentationPdfOptions { Bookmarks = false, Render = Options });
        Assert.Empty(none.Outline.GetAllItems());
    }

    [Fact]
    public void LinksBecomeLinkAnnotations()
    {
        PptxBuilder builder = new();
        builder.Slides.Add(PptxBuilder.Placeholder(2, "Title 1", "title", null, null, null, null, null, "Links")
            + Run(3, 1828800, "<a:hlinkClick r:id=\"rId90\"/>", "the web")
            + Run(4, 2743200, "<a:hlinkClick r:id=\"rId91\" action=\"ppaction://hlinksldjump\"/>", "slide two")
            + Run(5, 3657600, "<a:hlinkClick r:id=\"\" action=\"ppaction://hlinkshowjump?jump=lastslide\"/>", "the end")
            + Run(6, 4572000, "<a:hlinkClick r:id=\"\" action=\"ppaction://macro?name=Run\"/>", "a macro"));
        builder.Slides.Add(PptxBuilder.Placeholder(2, "Title 1", "title", null, null, null, null, null, "Two"));
        builder.Slides.Add(PptxBuilder.Placeholder(2, "Title 1", "title", null, null, null, null, null, "Three"));
        byte[] package = builder.Build();
        string rels = PptxBuilder.Entry(package, "ppt/slides/_rels/slide1.xml.rels").Replace("</Relationships>",
            $"<Relationship Id=\"rId90\" Type=\"{Hyperlink}\" Target=\"https://example.com/\" TargetMode=\"External\"/>"
            + "<Relationship Id=\"rId91\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide\" Target=\"slide2.xml\"/></Relationships>", StringComparison.Ordinal);
        Presentation deck = Presentation.Load(new MemoryStream(PptxBuilder.WithEntry(package, "ppt/slides/_rels/slide1.xml.rels", Encoding.UTF8.GetBytes(rels))));

        using PdfDocument pdf = Pdf(deck, new PresentationPdfOptions { Render = Options });
        PdfLinkAnnotation[] links = [.. pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>()];
        Assert.Equal(3, links.Length);
        Assert.Equal("https://example.com/", Assert.IsType<PdfUriAction>(links[0].Action).Uri);
        Assert.IsType<PdfGoToAction>(links[1].Action);
        Assert.IsType<PdfGoToAction>(links[2].Action);
        Assert.True(links[0].Rectangle.Bottom > links[1].Rectangle.Bottom, "the first link is higher on the page");

        using PdfDocument plain = Pdf(deck, new PresentationPdfOptions { Links = false, Render = Options });
        Assert.Empty(plain.Pages[0].Annotations);
    }

    [Fact]
    public void ALinkInATableCellBecomesALinkAnnotation()
    {
        PptxBuilder builder = new();
        builder.Slides.Add(FrameDrawingTests.OneCell("<a:r><a:rPr lang=\"en-US\"><a:hlinkClick r:id=\"\" action=\"ppaction://hlinkshowjump?jump=lastslide\"/></a:rPr><a:t>the end</a:t></a:r>", "", 2 * 914400));
        builder.Slides.Add(PptxBuilder.Placeholder(2, "Title 1", "title", null, null, null, null, null, "Two"));
        Presentation deck = Presentation.Load(new MemoryStream(builder.Build()));

        using PdfDocument pdf = Pdf(deck, new PresentationPdfOptions { Render = Options });
        Assert.IsType<PdfGoToAction>(Assert.Single(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>()).Action);
    }

    [Fact]
    public void NotesPagesShowTheSlideAndItsNotes()
    {
        Presentation deck = Deck(2);
        deck.Slides[0].NotesText = "Say hello to everyone";
        using PdfDocument pdf = Pdf(deck, new PresentationPdfOptions { Content = PresentationPdfContent.NotesPages, Render = Options });
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(deck.NotesSize.WidthPoints, pdf.Pages[0].MediaBox.Width, 0.01);
        Assert.Contains("Say hello to everyone", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Contains("Title 2", pdf.Pages[1].ExtractText(), StringComparison.Ordinal);

        using Raster<Rgba8> page = deck.Slides[1].RenderNotesPage(Options);
        Assert.Equal((720, 960), (page.Width, page.Height));
        Assert.True(Ink(page, new RectF(0, 0, 720, 480)) > 1000, "the slide's picture is in the top half");
    }

    [Fact]
    public void HandoutsHoldSlidesToAPage()
    {
        Presentation deck = Deck(10);
        foreach ((int perPage, int pages) in new[] { (1, 10), (2, 5), (3, 4), (4, 3), (6, 2), (9, 2) })
        {
            Assert.Equal(pages, deck.GetHandoutPageCount(new HandoutOptions { SlidesPerPage = perPage }));
            using PdfDocument pdf = Pdf(deck, new PresentationPdfOptions { Content = PresentationPdfContent.Handouts, SlidesPerPage = perPage, Render = Options });
            Assert.Equal(pages, pdf.Pages.Count);
        }

        deck.Slides[0].Hidden = true;
        Assert.Equal(1, deck.GetHandoutPageCount(new HandoutOptions { SlidesPerPage = 9 }));
        Assert.Equal(2, deck.GetHandoutPageCount(new HandoutOptions { SlidesPerPage = 9, IncludeHiddenSlides = true }));
        Assert.Throws<ArgumentOutOfRangeException>(() => deck.GetHandoutPageCount(new HandoutOptions { SlidesPerPage = 5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => deck.SaveAsPdf(new MemoryStream(), new PresentationPdfOptions { SlidesPerPage = 8 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => deck.RenderHandoutPage(5, options: Options));
    }

    [Fact]
    public void AHandoutPageNumbersItsSlidesAndItself()
    {
        Presentation deck = Deck(4);
        Assert.Null(deck.HandoutMaster);
        using PdfDocument pdf = Pdf(deck, new PresentationPdfOptions { Content = PresentationPdfContent.Handouts, SlidesPerPage = 3, Render = Options });
        string text = pdf.Pages[1].ExtractText();
        Assert.Contains("4", text, StringComparison.Ordinal);
        Assert.Contains("Title 4", text, StringComparison.Ordinal);
        Assert.Contains("2", text, StringComparison.Ordinal);

        using Raster<Rgba8> page = deck.RenderHandoutPage(0, new HandoutOptions { SlidesPerPage = 3 }, Options);
        Assert.Equal((720, 960), (page.Width, page.Height));
        Assert.True(Ink(page, new RectF(380, 100, 300, 200)) > 100, "three to a page have lines for notes on the right");
    }

    [Fact]
    public void HandoutSlidesPrintAtHalfSizeWhenTheFitIsNearIt()
    {
        RectF cell = Handouts.Cells(1)[0];
        RectF wide = Handouts.Place(cell, 960, 540);
        Assert.Equal(480, wide.Width, 0.01);
        Assert.Equal(cell.X + ((cell.Width - 480) / 2), wide.X, 0.01);

        RectF small = Handouts.Place(Handouts.Cells(9)[0], 960, 540);
        Assert.Equal(140.28f, small.Width, 0.01);
        Assert.Equal(6, Handouts.Cells(6).Length);
    }

    [Fact]
    public void ATaggedPdfHasASectionPerSlideWithItsTitleAndText()
    {
        Presentation deck = Deck(2);
        deck.Slides[0].Shapes.AddTextBox(new ShapeTransform(914400, 1828800, 2743200, 914400), "Body text");
        PictureShape picture = deck.Slides[1].Shapes.AddPicture(Convert.FromBase64String(PptxBuilder.PngBase64));
        picture.Description = "A dot";
        using PdfDocument pdf = Pdf(deck, new PresentationPdfOptions { Tagged = true, Language = "en-US", Render = Options });
        PdfStructureElement document = Assert.Single(pdf.Structure.Children);
        Assert.Equal(PdfStructureType.Document, document.Type);
        PdfStructureElement[] sections = [.. document.Elements];
        Assert.Equal(2, sections.Length);
        Assert.All(sections, s => Assert.Equal(PdfStructureType.Sect, s.Type));
        Assert.Equal([PdfStructureType.H1, PdfStructureType.P], sections[0].Elements.Select(e => e.Type));
        PdfStructureElement figure = Assert.Single(sections[1].Elements, e => e.Type == PdfStructureType.Figure);
        Assert.Equal("A dot", figure.AlternateText);
    }

    [Fact]
    public void SlidesSaveAsPicturesAndSvg()
    {
        Slide slide = Deck(1).Slides[0];
        string folder = Directory.CreateTempSubdirectory("egap-pres-out").FullName;
        try
        {
            slide.SaveAsImage(Path.Combine(folder, "slide.png"), new SlideRenderOptions { Width = 320, Fonts = FontSettings.Portable });
            slide.SaveAsImage(Path.Combine(folder, "slide.jpg"), new SlideRenderOptions { Width = 320, Fonts = FontSettings.Portable });
            slide.SaveAsImage(Path.Combine(folder, "slide.svg"), Options);
            Assert.Equal((320, 180), Raster.Probe(Path.Combine(folder, "slide.png")) is { } png ? (png.Width, png.Height) : default);
            Assert.Equal(320, Raster.Probe(Path.Combine(folder, "slide.jpg"))!.Width);
            string svg = File.ReadAllText(Path.Combine(folder, "slide.svg"));
            Assert.Contains("<svg", svg, StringComparison.Ordinal);
            Assert.Contains("960", svg, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AThumbnailIsWrittenOnlyWhenAsked()
    {
        Presentation deck = Deck(2);
        Assert.DoesNotContain(Entries(Saved(deck, null)), n => n.StartsWith("docProps/thumbnail", StringComparison.Ordinal));

        byte[] saved = Saved(deck, new PresentationSaveOptions { Thumbnail = true });
        Assert.Contains("docProps/thumbnail.jpeg", Entries(saved));
        Assert.Contains("metadata/thumbnail", PptxBuilder.Entry(saved, "_rels/.rels"), StringComparison.Ordinal);
        using Raster<Rgba8> thumbnail = Raster.Load<Rgba8>(new MemoryStream(PptxBuilder.Entries(saved).Single(e => e.Name == "docProps/thumbnail.jpeg").Data));
        Assert.Equal((256, 144), (thumbnail.Width, thumbnail.Height));

        // Saving again replaces it rather than adding a second.
        Presentation again = Presentation.Load(new MemoryStream(saved));
        byte[] twice = Saved(again, new PresentationSaveOptions { Thumbnail = true });
        Assert.Single(Entries(twice), n => n.StartsWith("docProps/thumbnail", StringComparison.Ordinal));
        Assert.Equal(1, Count(PptxBuilder.Entry(twice, "_rels/.rels"), "metadata/thumbnail"));
    }

    [Fact]
    public void HiddenRoundTrips()
    {
        Presentation deck = Deck(2);
        deck.Slides[1].Hidden = true;
        Presentation reloaded = Presentation.Load(new MemoryStream(Saved(deck, null)));
        Assert.False(reloaded.Slides[0].Hidden);
        Assert.True(reloaded.Slides[1].Hidden);
        reloaded.Slides[1].Hidden = false;
        Assert.DoesNotContain("show=", PptxBuilder.Entry(Saved(reloaded, null), "ppt/slides/slide2.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public void NullArgumentsThrow()
    {
        Presentation deck = Deck(1);
        Assert.Throws<ArgumentNullException>(() => deck.SaveAsPdf((Stream)null!));
        Assert.Throws<ArgumentException>(() => deck.SaveAsPdf(""));
        Assert.Throws<ArgumentNullException>(() => deck.Slides[0].DrawNotesPage(null!));
        Assert.Throws<ArgumentNullException>(() => deck.DrawHandoutPage(null!, 0));
        Assert.Throws<ArgumentNullException>(() => deck.Slides[0].SaveAsSvg(null!));
        Assert.Throws<ArgumentException>(() => deck.Slides[0].SaveAsImage(""));
    }

    private static Presentation Deck(int slides)
    {
        PptxBuilder builder = new();
        for (int i = 0; i < slides; i++)
        {
            builder.Slides.Add(PptxBuilder.Placeholder(2, "Title 1", "title", null, null, null, null, null, $"Title {i + 1}"));
            builder.SlideLayouts.Add(1);
        }

        return PresentationTests.Load(builder);
    }

    private static string Run(int id, long y, string link, string text) =>
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"{id}\" name=\"Text {id}\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"914400\" y=\"{y}\"/><a:ext cx=\"4572000\" cy=\"457200\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr>"
        + $"<p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang=\"en-US\">{link}</a:rPr><a:t>{text}</a:t></a:r></a:p></p:txBody></p:sp>";

    private static PdfDocument Pdf(Presentation deck, PresentationPdfOptions options)
    {
        using MemoryStream stream = new();
        deck.SaveAsPdf(stream, options);
        return PdfDocument.Open(stream.ToArray());
    }

    private static byte[] Saved(Presentation deck, PresentationSaveOptions? options)
    {
        using MemoryStream stream = new();
        deck.Save(stream, options);
        return stream.ToArray();
    }

    private static List<string> Entries(byte[] package)
    {
        using ZipArchive zip = new(new MemoryStream(package));
        return [.. zip.Entries.Select(e => e.FullName)];
    }

    private static int Count(string text, string word)
    {
        int count = 0;
        for (int i = text.IndexOf(word, StringComparison.Ordinal); i >= 0; i = text.IndexOf(word, i + word.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static int Ink(Raster<Rgba8> raster, RectF area)
    {
        int count = 0;
        for (int y = (int)area.Y; y < Math.Min(raster.Height, (int)area.Bottom); y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = (int)area.X; x < Math.Min(raster.Width, (int)area.Right); x++)
            {
                if (row[x].R + row[x].G + row[x].B < 600)
                {
                    count++;
                }
            }
        }

        return count;
    }
}
