using System.Text;
using System.Text.RegularExpressions;

namespace Egap.Presentations.Tests;

/// <summary>Editing and saving details: part names, sections, comment threads, replacing, slide size and properties.</summary>
public sealed class SlideEditingDetailTests
{
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string Ns = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"";

    [Fact]
    public void APartNameWithEscapesIsWrittenAsItWasRead()
    {
        byte[] package = PictureDeck();
        byte[] data = PptxBuilder.Entries(package).Single(e => e.Name == "ppt/media/image1.png").Data;
        package = PptxBuilder.WithEntry(PptxBuilder.WithEntry(package, "ppt/media/image1.png", null), "ppt/media/my%20photo.png", data);
        package = Edit(package, "ppt/slides/_rels/slide1.xml.rels", x => x.Replace("image1.png", "my%20photo.png", StringComparison.Ordinal));
        Presentation deck = Load(package);
        Assert.Contains(PptxBuilder.Entries(PresentationTests.Saved(deck)), e => e.Name == "ppt/media/my%20photo.png");

        // A copy of the part in another deck is named the same way, and found again.
        Presentation other = Presentation.Create();
        other.Slides.Import(deck.Slides[0]);
        byte[] saved = PresentationTests.Saved(other);
        Assert.DoesNotContain(PptxBuilder.Entries(saved), e => e.Name.Contains(' ', StringComparison.Ordinal));
        Presentation back = Load(saved);
        string slide = back.Slides[0].PartName;
        Assert.Contains(back.Package.Relationships(slide), r => r.Type == Rel + "image" && back.Package.GetPart(r.TargetName) is not null);
    }

    [Fact]
    public void ImportingAnSvgWithADocumentTypeCopiesItsBytes()
    {
        byte[] svg = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\"><svg xmlns=\"http://www.w3.org/2000/svg\" width=\"4\" height=\"4\"/>");
        byte[] package = PptxBuilder.WithEntry(PictureDeck(), "ppt/media/image2.svg", svg);
        package = Edit(package, "[Content_Types].xml", x => x.Replace("</Types>", "<Default Extension=\"svg\" ContentType=\"image/svg+xml\"/></Types>", StringComparison.Ordinal));
        package = Edit(package, "ppt/slides/_rels/slide1.xml.rels", x => x.Replace("</Relationships>", $"<Relationship Id=\"rId8\" Type=\"{Rel}image\" Target=\"../media/image2.svg\"/></Relationships>", StringComparison.Ordinal));
        Presentation source = Load(package);
        Presentation other = Presentation.Create();
        other.Slides.Import(source.Slides[0]);

        Assert.Contains(PptxBuilder.Entries(PresentationTests.Saved(other)), e => e.Name.EndsWith(".svg", StringComparison.Ordinal) && e.Data.AsSpan().SequenceEqual(svg));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACopiedSlidesLegacyRepliesStayWithTheirComment(bool intoAnotherDeck)
    {
        byte[] package = new PptxBuilder().Build();
        package = PptxBuilder.WithEntry(package, "ppt/commentAuthors.xml", Encoding.UTF8.GetBytes($"<p:cmAuthorLst {Ns}><p:cmAuthor id=\"0\" name=\"Lin\" initials=\"L\" lastIdx=\"9\" clrIdx=\"0\"/></p:cmAuthorLst>"));
        package = PptxBuilder.WithEntry(package, "ppt/comments/comment1.xml", Encoding.UTF8.GetBytes($"<p:cmLst {Ns}>"
            + "<p:cm authorId=\"0\" dt=\"2026-11-29T10:00:00.000\" idx=\"8\"><p:pos x=\"10\" y=\"10\"/><p:text>First</p:text></p:cm>"
            + "<p:cm authorId=\"0\" dt=\"2026-11-29T10:01:00.000\" idx=\"9\"><p:pos x=\"10\" y=\"10\"/><p:text>Answer</p:text><p:extLst><p:ext uri=\"{C676402C-5697-4E1C-873F-D02D1690AC5C}\"><p15:threadingInfo xmlns:p15=\"http://schemas.microsoft.com/office/powerpoint/2012/main\" timeZoneBias=\"0\"><p15:parentCm authorId=\"0\" idx=\"8\"/></p15:threadingInfo></p:ext></p:extLst></p:cm></p:cmLst>"));
        package = Edit(package, "[Content_Types].xml", x => x.Replace("</Types>",
            "<Override PartName=\"/ppt/commentAuthors.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.commentAuthors+xml\"/><Override PartName=\"/ppt/comments/comment1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.comments+xml\"/></Types>", StringComparison.Ordinal));
        package = Edit(package, "ppt/_rels/presentation.xml.rels", x => x.Replace("</Relationships>", $"<Relationship Id=\"rId80\" Type=\"{Rel}commentAuthors\" Target=\"commentAuthors.xml\"/></Relationships>", StringComparison.Ordinal));
        package = Edit(package, "ppt/slides/_rels/slide1.xml.rels", x => x.Replace("</Relationships>", $"<Relationship Id=\"rId80\" Type=\"{Rel}comments\" Target=\"../comments/comment1.xml\"/></Relationships>", StringComparison.Ordinal));
        Presentation deck = Load(package);
        Assert.Single(deck.Slides[0].Comments);

        Presentation target = intoAnotherDeck ? Presentation.Create() : deck;
        Slide copy = intoAnotherDeck ? target.Slides.Import(deck.Slides[0]) : deck.Slides.Duplicate(deck.Slides[0]);
        int index = target.Slides.IndexOf(copy);

        SlideComment thread = Assert.Single(BuildingTests.Reload(target).Slides[index].Comments);
        Assert.Equal("Answer", Assert.Single(thread.Replies).Text);
    }

    [Theory]
    [InlineData("a; b", "; ")]
    [InlineData("one; two; three", "; ")]
    public void ALineBreakInAReplacementIsALineBreak(string text, string find)
    {
        Presentation deck = Box(text);
        deck.Replace(find, "\v");
        Assert.Contains("<a:br>", PresentationTests.Entry(deck, "ppt/slides/slide1.xml"), StringComparison.Ordinal);
        Assert.Equal(text.Replace(find, "\v", StringComparison.Ordinal), ((AutoShape)BuildingTests.Reload(deck).Slides[0].Shapes[0]).TextBody!.Text);
    }

    [Fact]
    public void ReplacingAroundALineBreakKeepsIt()
    {
        Presentation deck = Box("Q3\vResults");
        deck.Replace(new Regex(@"(\w+)\v(\w+)"), "$2\v$1");
        Assert.Equal("Results\vQ3", ((AutoShape)BuildingTests.Reload(deck).Slides[0].Shapes[0]).TextBody!.Text);
    }

    [Fact]
    public void ResizingSlidesScalesTheTextOfTables()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        GraphicFrame frame = slide.Shapes.AddTable(2, 2, new ShapeTransform(914400, 914400, 4572000, 914400));
        frame.Table!.Cell(0, 0).Text = "Cell";
        deck.SetSlideSize(new SlideSize(deck.SlideSize.Width / 2, deck.SlideSize.Height / 2), SlideScaling.Fit);

        string xml = PresentationTests.Entry(deck, "ppt/slides/slide1.xml");
        Assert.Contains("sz=\"900\"", xml[..xml.IndexOf("Cell<", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Equal(4, Regex.Count(xml, "sz=\"900\""));
    }

    [Fact]
    public void ATurnedShapeIsStretchedAsItLies()
    {
        Presentation deck = Load(Deck("<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Turned\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm rot=\"5400000\"><a:off x=\"2000000\" y=\"2000000\"/><a:ext cx=\"1000000\" cy=\"400000\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr></p:sp>"));
        deck.SetSlideSize(new SlideSize(6096000, 6858000), SlideScaling.Stretch);

        // On the slide the box is 400000 wide and 1000000 tall: only its width halves, about a centre that halves across.
        ShapeTransform turned = deck.Slides[0].Shapes[0].Transform!.Value;
        Assert.Equal(new ShapeTransform(750000, 2100000, 1000000, 200000), turned with { Rotation = 0 });
    }

    [Fact]
    public void ASectionWithoutASlideListCanBeUsed()
    {
        Presentation deck = Sectioned("<p14:section name=\"Empty\" id=\"{00000000-0000-0000-0000-000000000001}\"/><p14:section name=\"Full\" id=\"{00000000-0000-0000-0000-000000000002}\"><p14:sldIdLst><p14:sldId id=\"256\"/></p14:sldIdLst></p14:section>");
        deck.Slides.Insert(0, deck.SlideMasters[0].Layouts[0]);
        deck.Sections.MoveSlide(deck.Slides[1], deck.Sections[0]);
        Assert.Equal("Empty", deck.Sections.SectionOf(deck.Slides[0])!.Name);
        Assert.True(deck.Sections.Remove(deck.Sections[1]));
    }

    [Fact]
    public void RemovingASectionNextToOneWithoutASlideListKeepsItsSlides()
    {
        Presentation deck = Sectioned("<p14:section name=\"Empty\" id=\"{00000000-0000-0000-0000-000000000001}\"/><p14:section name=\"Full\" id=\"{00000000-0000-0000-0000-000000000002}\"><p14:sldIdLst><p14:sldId id=\"256\"/></p14:sldIdLst></p14:section>");
        Assert.True(deck.Sections.Remove(deck.Sections[1]));
        Assert.Equal("Empty", deck.Sections.SectionOf(deck.Slides[0])!.Name);
    }

    [Fact]
    public void AnAddedSlideJoinsTheLastSectionThoughItIsEmpty()
    {
        Presentation deck = Box("text");
        deck.Sections.Add("Intro");
        deck.Sections.Add("Results");
        Slide added = deck.Slides.Add(deck.SlideMasters[0].Layouts[0]);
        Assert.Equal("Results", deck.Sections.SectionOf(added)!.Name);
        Slide inserted = deck.Slides.Insert(1, deck.SlideMasters[0].Layouts[0]);
        Assert.Equal("Intro", deck.Sections.SectionOf(inserted)!.Name);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyCustomPropertiesAreNamedQuickly()
    {
        StringBuilder properties = new("<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/custom-properties\" xmlns:vt=\"http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes\">");
        for (int i = 0; i < 100_000; i++)
        {
            properties.Append(System.Globalization.CultureInfo.InvariantCulture, $"<property fmtid=\"{{D5CDD505-2E9C-101B-9397-08002B2CF9AE}}\" pid=\"{i + 2}\" name=\"n{i}\"><vt:lpwstr>v</vt:lpwstr></property>");
        }

        byte[] package = PptxBuilder.WithEntry(new PptxBuilder().Build(), "docProps/custom.xml", Encoding.UTF8.GetBytes(properties.Append("</Properties>").ToString()));
        package = Edit(package, "_rels/.rels", x => x.Replace("</Relationships>", $"<Relationship Id=\"rId8\" Type=\"{Rel}custom-properties\" Target=\"docProps/custom.xml\"/></Relationships>", StringComparison.Ordinal));
        Presentation deck = Load(package);
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(100_000, deck.Properties.CustomNames.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
    }

    private static Presentation Load(byte[] package) => Presentation.Load(new MemoryStream(package));

    private static byte[] Deck(string shapes)
    {
        PptxBuilder builder = new();
        builder.Slides.Add(shapes);
        return builder.Build();
    }

    private static byte[] PictureDeck()
    {
        PptxBuilder builder = new() { Image = true };
        builder.Slides.Add("<p:pic><p:nvPicPr><p:cNvPr id=\"2\" name=\"Picture\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed=\"rId2\"/><a:stretch/></p:blipFill><p:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"914400\" cy=\"914400\"/></a:xfrm></p:spPr></p:pic>");
        return builder.Build();
    }

    private static Presentation Box(string text)
    {
        Presentation deck = Load(Deck("<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Box\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/><a:lstStyle/><a:p/></p:txBody></p:sp>"));
        ((AutoShape)deck.Slides[0].Shapes[0]).TextBody!.Text = text;
        return deck;
    }

    private static Presentation Sectioned(string sections)
    {
        PptxBuilder builder = new()
        {
            PresentationTail = "<p:extLst><p:ext uri=\"{521415D9-36F7-43E2-AB2F-B90AF26B5E84}\"><p14:sectionLst xmlns:p14=\"http://schemas.microsoft.com/office/powerpoint/2010/main\">" + sections + "</p14:sectionLst></p:ext></p:extLst>",
        };
        return PresentationTests.Load(builder);
    }

    private static byte[] Edit(byte[] package, string name, Func<string, string> change) =>
        PptxBuilder.WithEntry(package, name, Encoding.UTF8.GetBytes(change(PptxBuilder.Entry(package, name).TrimStart('\uFEFF'))));
}
