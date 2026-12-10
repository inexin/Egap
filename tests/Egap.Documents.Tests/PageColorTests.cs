using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egami;
using Egami.Formats.Png;
using Egami.Pixels;

using Egap.Documents.Docx;
using Egap.Documents.Layout;
using Egap.Documents.Odf;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary>The page colour: read and written in DOCX, ODT and RTF, drawn on every page under everything else, and its switches.</summary>
public sealed class PageColorTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };
    private const string Vml = "xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:o=\"urn:schemas-microsoft-com:office:office\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";

    // ---- Helpers ----

    /// <summary>A two-page DOCX whose main part has <paramref name="background"/> before its body, with a picture part rIdM when given.</summary>
    private static byte[] Docx(string background, byte[]? png = null)
    {
        string xml = "<w:document xmlns:w=\"" + W.NamespaceName + "\" " + Vml + ">" + background
            + "<w:body><w:p><w:r><w:t>First page</w:t></w:r></w:p><w:p><w:r><w:br w:type=\"page\"/><w:t>Second page</w:t></w:r></w:p>"
            + "<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr></w:body></w:document>";
        OpcPackageWriter writer = new();
        writer.AddPart("/word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", Encoding.UTF8.GetBytes(xml));
        writer.AddRelationship("/", "rId1", OpcRelationshipTypes.OfficeDocument, "word/document.xml");
        if (png is not null)
        {
            writer.AddPart("/word/media/image1.png", "image/png", png);
            writer.AddRelationship("/word/document.xml", "rIdM", OpcRelationshipTypes.Image, "media/image1.png");
        }

        using MemoryStream stream = new();
        writer.Save(stream);
        return stream.ToArray();
    }

    private static Document LoadDocx(byte[] bytes) => DocxFormat.Load(new MemoryStream(bytes));

    private static byte[] SaveDocx(Document document)
    {
        using MemoryStream stream = new();
        DocxFormat.Save(document, stream);
        return stream.ToArray();
    }

    private static XElement Part(byte[] package, string name)
    {
        using ZipArchive zip = new(new MemoryStream(package), ZipArchiveMode.Read);
        using Stream stream = zip.GetEntry(name)!.Open();
        return XElement.Load(stream);
    }

    private static byte[] Png(int width, int height, Func<int, int, Rgba8> pixel)
    {
        using Raster<Rgba8> raster = Raster.Create(width, height, new Rgba8(0, 0, 0, 255));
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                raster.SetPixel(x, y, pixel(x, y));
            }
        }

        using MemoryStream stream = new();
        raster.Save(stream, PngFormat.Info);
        return stream.ToArray();
    }

    private static Document TwoPages(DocumentColor? color)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("First page");
        body.AddParagraph("Second page").Format.PageBreakBefore = true;
        document.PageColor = color;
        return document;
    }

    private static (byte R, byte G, byte B) Rgb(Rgba8 pixel) => (pixel.R, pixel.G, pixel.B);

    private static void Near((byte R, byte G, byte B) expected, Rgba8 actual, int tolerance = 2)
    {
        Assert.True(Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance,
            $"Expected {expected}, got ({actual.R}, {actual.G}, {actual.B}).");
    }

    // ---- Model ----

    [Fact]
    public void ANewDocumentHasWhitePagesAndAutoMeansNone()
    {
        Document document = new();
        Assert.Null(document.PageColor);
        document.PageColor = DocumentColor.Auto;
        Assert.Null(document.PageColor);
        document.PageColor = DocumentColor.FromHex("FFF2CC");
        Assert.Equal(DocumentColor.FromHex("FFF2CC"), document.Clone().PageColor);
    }

    // ---- DOCX ----

    [Fact]
    public void DocxReadsTheBackgroundColourAndWritesItBack()
    {
        byte[] original = Docx("<w:background w:color=\"FFF2CC\"/>");
        Document document = LoadDocx(original);
        Assert.Equal(DocumentColor.FromHex("FFF2CC"), document.PageColor);

        byte[] saved = SaveDocx(document);
        XElement background = Part(saved, "word/document.xml").Element(W + "background")!;
        Assert.Equal("FFF2CC", (string?)background.Attribute(W + "color"));
        Assert.NotNull(Part(saved, "word/settings.xml").Element(W + "displayBackgroundShape"));
        Assert.Equal(DocumentColor.FromHex("FFF2CC"), LoadDocx(saved).PageColor);
    }

    [Fact]
    public void DocxThemeColourKeepsItsTintAndDrawsAsWordDoes()
    {
        // Word draws accent 1 (#4472C4) lighter 80 % as #D9E2F3, whatever the colour stored beside it.
        Document document = LoadDocx(Docx("<w:background w:color=\"DEEAF6\" w:themeColor=\"accent1\" w:themeTint=\"33\"/>"));
        DocumentColor color = document.PageColor!.Value;
        Assert.Equal(DocumentColorKind.Theme, color.Kind);
        Assert.Equal(ThemeColor.Accent1, color.Theme);
        Assert.Equal(0.8, color.Tint, 3);
        Near((0xD9, 0xE2, 0xF3), document.Layout(Isolated).Pages[0].Render(36).GetPixel(5, 5));

        XElement written = Part(SaveDocx(document), "word/document.xml").Element(W + "background")!;
        Assert.Equal("accent1", (string?)written.Attribute(W + "themeColor"));
        Assert.Equal("33", (string?)written.Attribute(W + "themeTint"));
    }

    [Fact]
    public void DocxNewThemeColourIsWrittenWithItsShadeAndItsColour()
    {
        Document document = TwoPages(DocumentColor.FromTheme(ThemeColor.Accent1, shade: 1 - (0xBF / 255.0)));
        XElement written = Part(SaveDocx(document), "word/document.xml").Element(W + "background")!;
        Assert.Equal("accent1", (string?)written.Attribute(W + "themeColor"));
        Assert.Equal("BF", (string?)written.Attribute(W + "themeShade"));
        Assert.Equal("2F5496", (string?)written.Attribute(W + "color"));
        DocumentColor read = LoadDocx(SaveDocx(document)).PageColor!.Value;
        Assert.Equal((ThemeColor.Accent1, document.PageColor!.Value.Shade), (read.Theme, read.Shade));
    }

    [Fact]
    public void DocxFillEffectIsKeptAsReadUntilThePageColourChanges()
    {
        string background = "<w:background w:color=\"FFFF00\"><v:background id=\"_x0000_s1025\" o:bwmode=\"white\" fillcolor=\"yellow\" o:targetscreensize=\"1024,768\">"
            + "<v:fill color2=\"#0070c0\" focus=\"100%\" type=\"gradient\"/></v:background></w:background>";
        Document document = LoadDocx(Docx(background));
        Assert.Equal(DocumentColor.FromHex("FFFF00"), document.PageColor);

        XElement kept = Part(SaveDocx(document), "word/document.xml").Element(W + "background")!;
        Assert.Equal("gradient", (string?)kept.Descendants().Single(e => e.Name.LocalName == "fill").Attribute("type"));

        document.PageColor = DocumentColor.FromHex("C00000");
        XElement plain = Part(SaveDocx(document), "word/document.xml").Element(W + "background")!;
        Assert.Equal("C00000", (string?)plain.Attribute(W + "color"));
        Assert.False(plain.HasElements);

        document.PageColor = null;
        Assert.Null(Part(SaveDocx(document), "word/document.xml").Element(W + "background"));
    }

    [Fact]
    public void DocxVmlGradientRepeatsAsWordsPdfDoes()
    {
        // Word's PDF repeats an upright gradient every 92.18 points down the page, the second colour on the page's top edge at
        // a focus of 0, the first in the middle of each period; a focus of 100 % swaps them.
        string background = "<w:background w:color=\"FFFF00\"><v:background id=\"_x0000_s1025\" fillcolor=\"yellow\">"
            + "<v:fill color2=\"#0070c0\" type=\"gradient\"/></v:background></w:background>";
        Raster<Rgba8> page = LoadDocx(Docx(background)).Layout(Isolated).Pages[1].Render(72);
        Near((0x00, 0x70, 0xC0), page.GetPixel(300, 0), 12);
        Near((0xFF, 0xFF, 0x00), page.GetPixel(300, 46), 12);
        Near((0x00, 0x70, 0xC0), page.GetPixel(300, 92), 12);
        Near((0xFF, 0xFF, 0x00), page.GetPixel(300, 46 + (92 * 7)), 12);

        Raster<Rgba8> swapped = LoadDocx(Docx(background.Replace("type=", "focus=\"100%\" type=", StringComparison.Ordinal))).Layout(Isolated).Pages[0].Render(72);
        Near((0xFF, 0xFF, 0x00), swapped.GetPixel(300, 0), 12);
        Near((0x00, 0x70, 0xC0), swapped.GetPixel(300, 46), 12);
    }

    [Fact]
    public void DocxVmlSlantedGradientRunsAcrossTwoBoxes()
    {
        // At 45° the second colour is on the page's corner and the first a box's width along the stretched axis, 147.7 points.
        string background = "<w:background w:color=\"FFFF00\"><v:background id=\"_x0000_s1025\" fillcolor=\"yellow\">"
            + "<v:fill color2=\"#0070c0\" angle=\"45\" type=\"gradient\"/></v:background></w:background>";
        Raster<Rgba8> page = LoadDocx(Docx(background)).Layout(Isolated).Pages[0].Render(72);
        Near((0x00, 0x70, 0xC0), page.GetPixel(0, 0), 12);
        Near((0xFF, 0xFF, 0x00), page.GetPixel(89, 118), 12);
        Near((0x00, 0x70, 0xC0), page.GetPixel(177, 236), 12);

        // A negative angle swaps the colours, and -45° also halves the period.
        Raster<Rgba8> negative = LoadDocx(Docx(background.Replace("\"45\"", "\"-315\"", StringComparison.Ordinal))).Layout(Isolated).Pages[0].Render(72);
        Near((0xFF, 0xFF, 0x00), negative.GetPixel(0, 0), 12);
        Raster<Rgba8> halved = LoadDocx(Docx(background.Replace("\"45\"", "\"-135\"", StringComparison.Ordinal))).Layout(Isolated).Pages[0].Render(72);
        Near((0x00, 0x70, 0xC0), halved.GetPixel(0, 0), 12);
        Near((0xFF, 0xFF, 0x00), halved.GetPixel(44, 59), 12);
        Near((0x00, 0x70, 0xC0), halved.GetPixel(89, 118), 12);
    }

    [Fact]
    public void DocxVmlRadialGradientIsATileOfWordsSize()
    {
        // Word's PDF repeats a radial gradient in tiles of 123 by 92.28 points, the second colour in each tile's middle.
        string background = "<w:background w:color=\"FFFF00\"><v:background id=\"_x0000_s1025\" fillcolor=\"yellow\">"
            + "<v:fill color2=\"#0070c0\" focusposition=\".5,.5\" type=\"gradientRadial\"/></v:background></w:background>";
        Raster<Rgba8> page = LoadDocx(Docx(background)).Layout(Isolated).Pages[0].Render(72);
        Near((0x00, 0x70, 0xC0), page.GetPixel(61, 46), 16);
        Near((0x00, 0x70, 0xC0), page.GetPixel(61 + 123, 46 + 92), 16);
        Near((0xFF, 0xFF, 0x00), page.GetPixel(1, 1), 16);
        Near((0xFF, 0xFF, 0x00), page.GetPixel(122, 46), 16);
    }

    [Fact]
    public void DocxVmlPictureFillsTileAsWordsPdfDoes()
    {
        // A frame picture is a small tile, as in Word's PDF: every third pixel, at 0.12 points a picture pixel, so 64 pixels
        // become 21 that repeat every 7.68 points.
        byte[] quarters = Png(64, 64, (x, y) => x < 32 && y < 32 ? new Rgba8(255, 0, 0, 255) : new Rgba8(0, 0, 255, 255));
        string frame = "<w:background w:color=\"FFFFFF\"><v:background id=\"_x0000_s1025\" fillcolor=\"white\"><v:fill r:id=\"rIdM\" type=\"frame\"/></v:background></w:background>";
        Raster<Rgba8> framed = LoadDocx(Docx(frame, quarters)).Layout(Isolated).Pages[0].Render(288);
        Near((255, 0, 0), framed.GetPixel(6, 6), 8);
        Near((0, 0, 255), framed.GetPixel(24, 24), 8);
        Near((255, 0, 0), framed.GetPixel(37, 37), 8);
        Near((255, 0, 0), framed.GetPixel(6 + 1229, 6 + 1229), 8); // 40 tiles of 30.72 pixels on

        // A texture repeats at 96 pixels to the inch from the page's corner: 64 pixels are 48 points.
        string tile = frame.Replace("type=\"frame\"", "type=\"tile\"", StringComparison.Ordinal);
        Raster<Rgba8> tiled = LoadDocx(Docx(tile, quarters)).Layout(Isolated).Pages[1].Render(72);
        Near((255, 0, 0), tiled.GetPixel(10, 10), 8);
        Near((0, 0, 255), tiled.GetPixel(34, 34), 8);
        Near((255, 0, 0), tiled.GetPixel(58, 58), 8);
    }

    [Fact]
    public void DocxFillEffectWithoutAPageColourIsNotDrawn()
    {
        // Word draws a fill effect only under a page colour of the background's own.
        string background = "<w:background><v:background id=\"_x0000_s1025\" fillcolor=\"yellow\">"
            + "<v:fill color2=\"#0070c0\" type=\"gradient\"/></v:background></w:background>";
        Document document = LoadDocx(Docx(background));
        Raster<Rgba8> page = document.Layout(Isolated).Pages[0].Render(36);
        Near((255, 255, 255), page.GetPixel(page.Width / 2, 1), 0);
        Assert.Equal("gradient", (string?)Part(SaveDocx(document), "word/document.xml").Element(W + "background")!.Descendants().Single(e => e.Name.LocalName == "fill").Attribute("type"));
    }

    [Fact]
    public void DocxVmlPatternTakesItsTwoColours()
    {
        byte[] lines = Png(8, 8, (_, y) => y % 4 == 0 ? new Rgba8(0, 0, 0, 255) : new Rgba8(255, 255, 255, 255));
        string pattern = "<w:background w:color=\"FF0000\"><v:background id=\"_x0000_s1025\" fillcolor=\"red\"><v:fill r:id=\"rIdM\" color2=\"yellow\" type=\"pattern\"/></v:background></w:background>";
        Raster<Rgba8> page = LoadDocx(Docx(pattern, lines)).Layout(Isolated).Pages[0].Render(96);
        Near((255, 0, 0), page.GetPixel(20, 16), 8);
        Near((255, 255, 0), page.GetPixel(20, 18), 8);
    }

    [Fact]
    public void VmlColoursAndFocusesAreRead()
    {
        Rgba8 fill = new(200, 100, 50, 255);
        Assert.Equal(new Rgba8(0x5B, 0x9B, 0xD5, 255), VmlFills.Color("#5b9bd5 [3204]", fill));
        Assert.Equal(new Rgba8(0, 0, 139, 255), VmlFills.Color("darkblue", fill));
        Assert.Equal(new Rgba8(0xFF, 0xAA, 0x00, 255), VmlFills.Color("#fa0", fill));
        Assert.Equal(new Rgba8(100, 50, 25, 255), VmlFills.Color("fill darken(128)", fill));
        Assert.Null(VmlFills.Color("no such colour", fill));

        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        XElement middle = VmlFills.Gradient(new XElement("fill", new XAttribute("focus", "50%")), radial: false, new Rgba8(255, 0, 0, 255), new Rgba8(0, 0, 255, 255));
        Assert.Equal(["0:FF0000", "50000:0000FF", "100000:FF0000"], middle.Descendants(a + "gs").Select(g => (string?)g.Attribute("pos") + ":" + (string?)g.Element(a + "srgbClr")!.Attribute("val")));
        Assert.Equal("16200000", (string?)middle.Element(a + "lin")!.Attribute("ang"));
        XElement turned = VmlFills.Gradient(new XElement("fill", new XAttribute("angle", "-90")), radial: false, new Rgba8(255, 0, 0, 255), new Rgba8(0, 0, 255, 255));
        Assert.Equal("0", (string?)turned.Element(a + "lin")!.Attribute("ang"));
    }

    // ---- ODT, RTF ----

    [Fact]
    public void OdtWritesAndReadsThePageLayoutBackground()
    {
        Document document = TwoPages(DocumentColor.FromTheme(ThemeColor.Accent1, tint: 0.8));
        using MemoryStream stream = new();
        OdtFormat.Save(document, stream);
        XElement styles = Part(stream.ToArray(), "styles.xml");
        XNamespace style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
        XNamespace fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
        Rgba8 resolved = document.PageColor!.Value.Resolve(document.Theme, default);
        string hex = $"#{resolved.R:x2}{resolved.G:x2}{resolved.B:x2}";
        Assert.All(styles.Descendants(style + "page-layout-properties"), p => Assert.Equal(hex, ((string?)p.Attribute(fo + "background-color"))?.ToLowerInvariant()));

        // ODF has no theme colours: the colour comes back fixed.
        stream.Position = 0;
        Assert.Equal(DocumentColor.FromRgb(resolved), OdtFormat.Load(stream).PageColor);
    }

    [Fact]
    public void OdtReadsASolidDrawingFill()
    {
        Document document = TwoPages(DocumentColor.FromHex("FFF2CC"));
        using MemoryStream stream = new();
        OdtFormat.Save(document, stream);
        stream.Position = 0;
        Assert.Equal(DocumentColor.FromHex("FFF2CC"), OdtFormat.Load(stream).PageColor);
        Assert.Null(Reread(TwoPages(null)).PageColor);

        static Document Reread(Document document)
        {
            using MemoryStream stream = new();
            OdtFormat.Save(document, stream);
            stream.Position = 0;
            return OdtFormat.Load(stream);
        }
    }

    [Fact]
    public void RtfWritesAndReadsTheBackgroundShape()
    {
        Document document = TwoPages(DocumentColor.FromHex("FFFFCC"));
        using MemoryStream stream = new();
        RtfFormat.Save(document, stream);
        string rtf = Encoding.Latin1.GetString(stream.ToArray());
        Assert.Contains("\\viewbksp1", rtf, StringComparison.Ordinal);
        Assert.Contains("{\\*\\background{\\shp", rtf, StringComparison.Ordinal);
        Assert.Contains("{\\sn fillColor}{\\sv 13434879}", rtf, StringComparison.Ordinal);

        stream.Position = 0;
        Document read = RtfFormat.Load(stream);
        Assert.Equal(DocumentColor.FromHex("FFFFCC"), read.PageColor);

        // Written once: the reader takes the group, so it is not kept as an unknown one too.
        using MemoryStream again = new();
        RtfFormat.Save(read, again);
        string twice = Encoding.Latin1.GetString(again.ToArray());
        Assert.Equal(1, twice.Split("\\background").Length - 1);
    }

    [Fact]
    public void RtfReadsWordsBackground()
    {
        const string rtf = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Calibri;}}\\viewbksp1{\\*\\background {\\shp{\\*\\shpinst\\shpleft0\\shptop0\\shpright0\\shpbottom0"
            + "{\\sp{\\sn shapeType}{\\sv 1}}{\\sp{\\sn fillColor}{\\sv 65535}}{\\sp{\\sn fFilled}{\\sv 1}}{\\sp{\\sn fBackground}{\\sv 1}}}}}\\pard Text\\par}";
        Document document = RtfFormat.Parse(rtf);
        Assert.Equal(DocumentColor.FromHex("FFFF00"), document.PageColor);
        Assert.Equal("Text", document.Sections[0].Body.Paragraphs.First().GetText());
    }

    // ---- Drawing and the switches ----

    [Fact]
    public void EveryPageImageHasThePageColourUnlessSwitchedOff()
    {
        Document document = TwoPages(DocumentColor.FromHex("FFF2CC"));
        DocumentLayout layout = document.Layout(Isolated);
        Assert.Equal(2, layout.Pages.Count);
        foreach (PageLayout page in layout.Pages)
        {
            using Raster<Rgba8> image = page.Render(36);
            Assert.Equal((0xFF, 0xF2, 0xCC), Rgb(image.GetPixel(2, 2)));
            Assert.Equal((0xFF, 0xF2, 0xCC), Rgb(image.GetPixel(image.Width - 2, image.Height - 2)));
        }

        // The text is drawn over the colour.
        using Raster<Rgba8> first = layout.Pages[0].Render(72);
        Assert.Contains(Enumerable.Range(72, 60), x => first.GetPixel(x, 80).R < 100 || first.GetPixel(x, 84).R < 100);

        using Raster<Rgba8> white = document.Layout(new LayoutOptions { Fonts = Isolated.Fonts, DrawPageColor = false }).Pages[1].Render(36);
        Assert.Equal((255, 255, 255), Rgb(white.GetPixel(2, 2)));
    }

    [Fact]
    public void PdfExportDrawsThePageColourAsAnArtifactUnlessSwitchedOff()
    {
        Document document = TwoPages(DocumentColor.FromHex("FFF2CC"));
        document.Properties.Title = "Page colour";
        using MemoryStream saved = new();
        document.SaveAsPdf(saved, new PdfExportOptions { Layout = Isolated, UniversalAccessibility = true, Language = "en" });
        using PdfDocument tagged = PdfDocument.Open(saved.ToArray());
        Assert.Equal(2, tagged.Pages.Count);
        foreach (PdfPage page in tagged.Pages)
        {
            // The first thing on the page is the colour, an artifact.
            PdfOperation first = page.GetContent().First(o => o.Operator is "BDC" or "BMC");
            Assert.Equal("Artifact", first.GetName(0)?.Value);
            using Raster<Rgba8> image = page.Render(PdfRenderOptions.Default with { Dpi = 36 }, TestContext.Current.CancellationToken);
            Assert.Equal((0xFF, 0xF2, 0xCC), Rgb(image.GetPixel(3, 3)));
        }

        PdfAReport ua = PdfAConverter.CheckUniversalAccessibility(tagged);
        Assert.True(ua.Succeeded, string.Join("\n", ua.Unmet.Select(i => i.Clause + " " + i.Description)));

        using PdfDocument white = document.ToPdf(new PdfExportOptions { Layout = Isolated, DrawPageColor = false });
        using Raster<Rgba8> plain = white.Pages[0].Render(PdfRenderOptions.Default with { Dpi = 36 }, TestContext.Current.CancellationToken);
        Assert.Equal((255, 255, 255), Rgb(plain.GetPixel(3, 3)));

        using PdfDocument offInLayout = document.ToPdf(new PdfExportOptions { Layout = new LayoutOptions { Fonts = Isolated.Fonts, DrawPageColor = false }, RevisionView = RevisionView.Markup });
        using Raster<Rgba8> alsoPlain = offInLayout.Pages[0].Render(PdfRenderOptions.Default with { Dpi = 36 }, TestContext.Current.CancellationToken);
        Assert.Equal((255, 255, 255), Rgb(alsoPlain.GetPixel(3, 3)));
    }

    [Fact]
    public void ThePageColourIsOneArtifactMoreOnEachPage()
    {
        static int[] Artifacts(Document document)
        {
            using PdfDocument pdf = document.ToPdf(new PdfExportOptions { Layout = Isolated, Tagged = true });
            return [.. pdf.Pages.Select(p => p.GetContent().Count(o => o.Operator is "BDC" or "BMC" && o.GetName(0)?.Value == "Artifact"))];
        }

        int[] plain = Artifacts(TwoPages(null));
        int[] colored = Artifacts(TwoPages(DocumentColor.FromHex("FFF2CC")));
        Assert.Equal(plain.Select(n => n + 1), colored);
    }
}
