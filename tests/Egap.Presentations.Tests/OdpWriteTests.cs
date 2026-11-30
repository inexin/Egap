using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egami;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Layout;

namespace Egap.Presentations.Tests;

/// <summary>OpenDocument presentations written by Egap (ODP, OTP, FODP and encrypted ODP), read back.</summary>
public sealed class OdpWriteTests
{
    private const string Password = "Egap pässword 2";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly byte[] Png = Convert.FromBase64String(PptxBuilder.PngBase64);
    private static readonly SlideRenderOptions Options = new() { Width = 320, Fonts = FontSettings.Portable, Date = new DateTime(2026, 11, 30, 9, 0, 0) };

    [Fact]
    public void AnOdpSavesAsOdpAndReadsBackTheSame()
    {
        Presentation deck = Presentation.Load(new MemoryStream(OdpTests.Package(OdpTests.MediaType)));

        Presentation back = Reload(deck, PresentationFormat.Odp);

        Assert.Equal(PresentationFormat.Odp, back.Format);
        Assert.Equal(2, back.Slides.Count);
        Assert.Equal(deck.SlideSize, back.SlideSize);
        AutoShape title = Assert.IsType<AutoShape>(back.Slides[0].Shapes[0]);
        Assert.Equal("Hello ODP", title.TextBody!.Text);
        Assert.Equal(PlaceholderType.Title, title.Placeholder!.Type);
        AutoShape body = Assert.IsType<AutoShape>(back.Slides[0].Shapes[1]);
        Assert.Equal("First point\rSecond level", body.TextBody!.Text);
        Assert.Equal(1, body.TextBody.Paragraphs[1].Level);
        Assert.Equal("Speaker notes here", back.Slides[0].NotesText);
        Assert.NotNull(back.Slides[0].Transition);
        Assert.True(back.Slides[1].Hidden);

        GraphicFrame table = Assert.IsType<GraphicFrame>(back.Slides[1].Shapes[0]);
        Assert.Equal(GraphicFrameKind.Table, table.Kind);
        Assert.Equal(2, table.Table!.Rows.Count);
        Assert.Equal(2, table.Table.Rows[0].Cells[0].ColumnSpan);
        Assert.Equal("Merged", table.Table.Rows[0].Cells[0].TextBody.Text);
        Assert.IsType<PictureShape>(back.Slides[1].Shapes[1]);
    }

    [Fact]
    public void ARoundTripDrawsAsTheDeckDid()
    {
        Presentation deck = Built();

        Presentation back = Reload(deck, PresentationFormat.Odp);

        for (int i = 0; i < deck.Slides.Count; i++)
        {
            using Raster<Rgba8> before = deck.Slides[i].Render(Options);
            using Raster<Rgba8> after = back.Slides[i].Render(Options);
            Assert.True(Differing(before, after) < 0.02, $"slide {i + 1} differs in {Differing(before, after):P1} of its pixels");
        }

        // And once more, ODP to ODP: what came back writes and reads as it is.
        Presentation again = Reload(back, PresentationFormat.Odp);
        for (int i = 0; i < back.Slides.Count; i++)
        {
            using Raster<Rgba8> first = back.Slides[i].Render(Options);
            using Raster<Rgba8> second = again.Slides[i].Render(Options);
            Assert.True(Differing(first, second) < 0.005, $"slide {i + 1} differs in {Differing(first, second):P1} of its pixels after a second round trip");
        }
    }

    [Fact]
    public void RunsKeepTheirLookAndShapesTheirPlace()
    {
        Presentation back = Reload(Built(), PresentationFormat.Odp);
        Slide slide = back.Slides[0];

        AutoShape styled = slide.Shapes.OfType<AutoShape>().Single(s => s.TextBody?.Text.StartsWith("Bold", StringComparison.Ordinal) == true);
        XElement rPr = styled.TextBody!.Paragraphs[0].Runs[0].Element.Element(A + "rPr")!;
        Assert.Equal("1", (string?)rPr.Attribute("b"));
        Assert.Equal("2800", (string?)rPr.Attribute("sz"));
        Assert.Equal("C00000", (string?)rPr.Element(A + "solidFill")?.Element(A + "srgbClr")?.Attribute("val"), ignoreCase: true);
        XElement italic = styled.TextBody.Paragraphs[0].Runs[1].Element.Element(A + "rPr")!;
        Assert.Equal("1", (string?)italic.Attribute("i"));
        Assert.Equal("sng", (string?)italic.Attribute("u"));

        AutoShape turned = slide.Shapes.OfType<AutoShape>().Single(s => s.Name == "Turned");
        ShapeTransform transform = turned.Transform!.Value;
        Assert.Equal(30, transform.Rotation, 1);
        Assert.True(Math.Abs(transform.X - 914400) < 200 && Math.Abs(transform.Y - 2743200) < 200);
        Assert.True(Math.Abs(transform.Width - 1828800) < 200 && Math.Abs(transform.Height - 914400) < 200);

        AutoShape bullets = slide.Shapes.OfType<AutoShape>().Single(s => s.Name == "Bullets");
        Assert.Equal(["One", "Two", "Three"], bullets.TextBody!.Paragraphs.Select(p => p.Text));
        Assert.Equal(1, bullets.TextBody.Paragraphs[1].Level);
        Assert.NotNull(bullets.TextBody.Paragraphs[0].Element.Element(A + "pPr")?.Element(A + "buChar"));
        Assert.Equal("arabicPeriod", (string?)bullets.TextBody.Paragraphs[2].Element.Element(A + "pPr")?.Element(A + "buAutoNum")?.Attribute("type"));

        Assert.Contains(slide.Shapes, s => s is GroupShape { Shapes.Count: 2 });
        Assert.Contains(slide.Shapes, s => s is PictureShape);
    }

    [Fact]
    public void ThePackageIsWellFormedOdf()
    {
        byte[] bytes = Save(Built(), PresentationFormat.Odp);
        using ZipArchive zip = new(new MemoryStream(bytes));

        // The media type first, stored, so that readers find it at a fixed place.
        ZipArchiveEntry first = zip.Entries[0];
        Assert.Equal("mimetype", first.FullName);
        Assert.Equal(first.Length, first.CompressedLength);
        Assert.Equal("application/vnd.oasis.opendocument.presentation", new StreamReader(first.Open()).ReadToEnd());
        Assert.Equal("PK", Encoding.ASCII.GetString(bytes, 0, 2));
        Assert.Equal("mimetype", Encoding.ASCII.GetString(bytes, 30, 8));

        XDocument manifest = XDocument.Load(zip.GetEntry("META-INF/manifest.xml")!.Open());
        XNamespace m = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";
        string[] listed = [.. manifest.Root!.Elements(m + "file-entry").Select(e => (string)e.Attribute(m + "full-path")!)];
        foreach (string part in new[] { "/", "content.xml", "styles.xml", "meta.xml", "settings.xml" })
        {
            Assert.Contains(part, listed);
        }

        foreach (ZipArchiveEntry entry in zip.Entries.Where(e => e.FullName.StartsWith("Pictures/", StringComparison.Ordinal)))
        {
            Assert.Contains(entry.FullName, listed);
        }

        XDocument content = XDocument.Load(zip.GetEntry("content.xml")!.Open());
        XNamespace draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
        XNamespace style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
        XNamespace office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
        XDocument styles = XDocument.Load(zip.GetEntry("styles.xml")!.Open());
        HashSet<string> masters = [.. styles.Descendants(style + "master-page").Select(e => (string)e.Attribute(style + "name")!)];
        HashSet<string> automatic = [.. content.Root!.Element(office + "automatic-styles")!.Elements().Select(e => (string?)e.Attribute(style + "name")).OfType<string>()];
        foreach (XElement page in content.Descendants(draw + "page"))
        {
            Assert.Contains((string)page.Attribute(draw + "master-page-name")!, masters);
            Assert.Contains((string)page.Attribute(draw + "style-name")!, automatic);
        }
    }

    [Fact]
    public void ATemplateSavesAsOtp()
    {
        byte[] bytes = Save(Built(), PresentationFormat.Otp);
        using (ZipArchive zip = new(new MemoryStream(bytes)))
        {
            Assert.Equal("application/vnd.oasis.opendocument.presentation-template", new StreamReader(zip.GetEntry("mimetype")!.Open()).ReadToEnd());
        }

        Presentation back = Presentation.Load(new MemoryStream(bytes));
        Assert.Equal(PresentationFormat.Otp, back.Format);
        Assert.Equal(2, back.Slides.Count);
    }

    [Fact]
    public void AFlatFodpHoldsItsPicturesInline()
    {
        byte[] bytes = Save(Built(), PresentationFormat.Fodp);

        XDocument flat = XDocument.Load(new MemoryStream(bytes));
        XNamespace office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
        Assert.Equal(office + "document", flat.Root!.Name);
        Assert.Equal("application/vnd.oasis.opendocument.presentation", (string?)flat.Root.Attribute(office + "mimetype"));
        Assert.NotEmpty(flat.Descendants(office + "binary-data"));

        Presentation back = Presentation.Load(new MemoryStream(bytes));
        Assert.Equal(PresentationFormat.Fodp, back.Format);
        Assert.Contains(back.Slides[0].Shapes, s => s is PictureShape);
    }

    [Fact]
    public void AnEncryptedOdpReadsBackOnlyWithItsPassword()
    {
        Presentation deck = Built();
        using MemoryStream saved = new();
        deck.Save(saved, new PresentationSaveOptions { Format = PresentationFormat.Odp, Password = Password });
        byte[] bytes = saved.ToArray();

        using (ZipArchive zip = new(new MemoryStream(bytes)))
        {
            // The content is ciphertext: no XML to be read without the key; the manifest says how it was encrypted.
            using Stream content = zip.GetEntry("content.xml")!.Open();
            Assert.Throws<System.Xml.XmlException>(() => XDocument.Load(content));
            string manifest = new StreamReader(zip.GetEntry("META-INF/manifest.xml")!.Open()).ReadToEnd();
            Assert.Contains("encryption-data", manifest, StringComparison.Ordinal);
        }

        DocumentPasswordException missing = Assert.Throws<DocumentPasswordException>(() => Presentation.Load(new MemoryStream(bytes)));
        Assert.False(missing.WrongPassword);
        Assert.Throws<DocumentPasswordException>(() => Presentation.Load(new MemoryStream(bytes), new PresentationLoadOptions { Password = "wrong" }));
        Presentation back = Presentation.Load(new MemoryStream(bytes), new PresentationLoadOptions { Password = Password });
        Assert.Equal(PresentationFormat.Odp, back.Format);
        Assert.Equal(deck.Slides.Count, back.Slides.Count);
        Assert.Contains(back.Slides[0].Shapes, s => s is AutoShape { Name: "Bullets" });
    }

    [Fact]
    public void AFlatFodpCannotBeEncrypted()
    {
        Presentation deck = Built();
        Assert.Throws<ArgumentException>(() => deck.Save(new MemoryStream(), new PresentationSaveOptions { Format = PresentationFormat.Fodp, Password = Password }));
    }

    [Fact]
    public void AnOdpPathSavesAsOdp()
    {
        string path = Path.Combine(Path.GetTempPath(), "egap-odp-" + Guid.NewGuid().ToString("N") + ".odp");
        try
        {
            Built().Save(path);
            Presentation back = Presentation.Load(path);
            Assert.Equal(PresentationFormat.Odp, back.Format);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(PresentationFormat.Odp)]
    [InlineData(PresentationFormat.Fodp)]
    public void WarpedTextWithBreaksIsWrittenAsPlainParagraphs(PresentationFormat format)
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape warped = slide.Shapes.AddTextBox(new ShapeTransform(914400, 914400, 4572000, 1828800), "x");
        XElement txBody = warped.Element.Descendants(A + "p").First().Parent!;
        txBody.Element(A + "bodyPr")!.Add(new XElement(A + "prstTxWarp", new XAttribute("prst", "textArchUp"), new XElement(A + "avLst")));
        txBody.Elements(A + "p").Remove();
        txBody.Add(
            new XElement(A + "p", Run("First"), new XElement(A + "br"), Run("line\u0001")),
            new XElement(A + "p", Run("Second")));
        warped.Element.Descendants().First(e => e.Name.LocalName == "cNvPr").SetAttributeValue("descr", "Alt\u0002 text");

        byte[] bytes = Save(deck, format);

        XDocument content = format == PresentationFormat.Fodp ? XDocument.Load(new MemoryStream(bytes)) : Part(bytes, "content.xml");
        XNamespace draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0", text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        XElement image = content.Descendants(draw + "image").Single(i => i.Elements(text + "p").Any());
        Assert.Equal(["Firstline", "Second"], image.Elements(text + "p").Select(p => p.Value));
        Assert.Single(image.Elements(text + "p").First().Elements(text + "line-break"));
        Assert.Contains(content.Descendants(), e => e.Name.LocalName == "desc" && e.Value == "Alt text");

        Presentation back = Presentation.Load(new MemoryStream(bytes));
        Assert.Contains(back.Slides[0].Shapes, s => s is PictureShape);

        static XElement Run(string value) => new(A + "r", new XElement(A + "rPr", new XAttribute("lang", "en-US")), new XElement(A + "t", value));
    }

    [Fact]
    public void APictureBulletSurvivesAFlatFodp()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        PictureShape picture = slide.Shapes.AddPicture(Png, new ShapeTransform(6400800, 4572000, 914400, 914400));
        string rid = picture.Element.Descendants(A + "blip").Single().Attributes().Single(a => a.Name.LocalName == "embed").Value;
        AutoShape list = slide.Shapes.AddTextBox(new ShapeTransform(914400, 914400, 4572000, 1828800), "x");
        XElement txBody = list.Element.Descendants(A + "p").First().Parent!;
        txBody.Elements(A + "p").Remove();
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        txBody.Add(new XElement(A + "p",
            new XElement(A + "pPr", new XAttribute("marL", 342900), new XAttribute("indent", -342900),
                new XElement(A + "buBlip", new XElement(A + "blip", new XAttribute(r + "embed", rid)))),
            new XElement(A + "r", new XElement(A + "rPr", new XAttribute("lang", "en-US")), new XElement(A + "t", "Pictured"))));

        byte[] bytes = Save(deck, PresentationFormat.Fodp);

        XDocument flat = XDocument.Load(new MemoryStream(bytes));
        XNamespace text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0", office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
        XElement level = flat.Descendants(text + "list-level-style-image").Single();
        Assert.Null(level.Attributes().FirstOrDefault(a => a.Name.LocalName == "href"));
        Assert.NotNull(level.Element(office + "binary-data"));

        Presentation back = Presentation.Load(new MemoryStream(bytes));
        AutoShape shape = back.Slides[0].Shapes.OfType<AutoShape>().Single(s => s.TextBody?.Text == "Pictured");
        Assert.NotNull(shape.Element.Descendants(A + "buBlip").SingleOrDefault());
    }

    private static XDocument Part(byte[] package, string name)
    {
        using ZipArchive zip = new(new MemoryStream(package));
        using Stream stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream);
    }

    /// <summary>A deck with styled text, a turned shape, bullets and numbers, a group, a picture and a table.</summary>
    private static Presentation Built()
    {
        Presentation deck = Presentation.Create();
        SlideLayout blank = deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!;
        Slide slide = deck.Slides.Add(blank);

        AutoShape styled = slide.Shapes.AddTextBox(new ShapeTransform(457200, 457200, 5486400, 914400), "Bold red");
        XElement run = styled.TextBody!.Paragraphs[0].Runs[0].Element;
        XElement rPr = run.Element(A + "rPr") ?? new XElement(A + "rPr");
        if (rPr.Parent is null)
        {
            run.AddFirst(rPr);
        }

        rPr.SetAttributeValue("b", "1");
        rPr.SetAttributeValue("sz", "2800");
        rPr.Add(new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", "C00000"))));
        run.AddAfterSelf(new XElement(A + "r", new XElement(A + "rPr", new XAttribute("lang", "en-US"), new XAttribute("i", "1"), new XAttribute("u", "sng")), new XElement(A + "t", " and slanted")));

        AutoShape turned = slide.Shapes.AddShape("roundRect", new ShapeTransform(914400, 2743200, 1828800, 914400, Rotation: 30), "Turned");
        turned.Element.Descendants().First(e => e.Name.LocalName == "cNvPr").SetAttributeValue("name", "Turned");

        AutoShape bullets = slide.Shapes.AddTextBox(new ShapeTransform(4572000, 1828800, 3657600, 1828800), "One");
        bullets.Element.Descendants().First(e => e.Name.LocalName == "cNvPr").SetAttributeValue("name", "Bullets");
        XElement txBody = bullets.Element.Descendants(A + "p").First().Parent!;
        txBody.Elements(A + "p").Remove();
        txBody.Add(
            Paragraph("One", 0, new XElement(A + "buChar", new XAttribute("char", "•"))),
            Paragraph("Two", 1, new XElement(A + "buChar", new XAttribute("char", "–"))),
            Paragraph("Three", 0, new XElement(A + "buAutoNum", new XAttribute("type", "arabicPeriod"))));

        GroupShape group = slide.Shapes.AddGroup(new ShapeTransform(457200, 4572000, 2743200, 914400));
        group.Shapes.AddShape("ellipse", new ShapeTransform(457200, 4572000, 914400, 914400));
        group.Shapes.AddShape("rect", new ShapeTransform(2286000, 4572000, 914400, 914400));
        slide.Shapes.AddPicture(Png, new ShapeTransform(6400800, 4572000, 914400, 914400));

        Slide second = deck.Slides.Add(blank);
        GraphicFrame table = second.Shapes.AddTable(2, 3, new ShapeTransform(914400, 914400, 5486400, 914400));
        table.Table!.Rows[0].Cells[0].TextBody.Text = "Cell";
        second.Shapes.AddShape("star5", new ShapeTransform(914400, 2743200, 1828800, 1828800, FlipVertical: true), "Star");
        return deck;

        static XElement Paragraph(string text, int level, XElement bullet) => new(A + "p",
            new XElement(A + "pPr", new XAttribute("lvl", level), new XAttribute("marL", 342900 * (level + 1)), new XAttribute("indent", -342900), bullet),
            new XElement(A + "r", new XElement(A + "rPr", new XAttribute("lang", "en-US")), new XElement(A + "t", text)));
    }

    private static byte[] Save(Presentation deck, PresentationFormat format)
    {
        using MemoryStream saved = new();
        deck.Save(saved, new PresentationSaveOptions { Format = format });
        return saved.ToArray();
    }

    private static Presentation Reload(Presentation deck, PresentationFormat format) => Presentation.Load(new MemoryStream(Save(deck, format)));

    /// <summary>The share of pixels whose channels differ by more than a little.</summary>
    private static double Differing(Raster<Rgba8> a, Raster<Rgba8> b)
    {
        Assert.Equal(a.Width, b.Width);
        Assert.Equal(a.Height, b.Height);
        long differing = 0;
        for (int y = 0; y < a.Height; y++)
        {
            ReadOnlySpan<Rgba8> left = a.Row(y), right = b.Row(y);
            for (int x = 0; x < a.Width; x++)
            {
                if (Math.Abs(left[x].R - right[x].R) > 48 || Math.Abs(left[x].G - right[x].G) > 48 || Math.Abs(left[x].B - right[x].B) > 48)
                {
                    differing++;
                }
            }
        }

        return differing / (double)(a.Width * a.Height);
    }
}
