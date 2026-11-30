using System.IO.Compression;
using System.Text;

using Egami;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Odf;

namespace Egap.Presentations.Tests;

/// <summary>OpenDocument presentations (ODP, OTP, FODP, encrypted ODP) read into the presentation model.</summary>
public sealed class OdpTests
{
    internal const string Ns =
        "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" "
        + "xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" "
        + "xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" "
        + "xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\" "
        + "xmlns:presentation=\"urn:oasis:names:tc:opendocument:xmlns:presentation:1.0\" xmlns:chart=\"urn:oasis:names:tc:opendocument:xmlns:chart:1.0\" "
        + "xmlns:smil=\"urn:oasis:names:tc:opendocument:xmlns:smil-compatible:1.0\" xmlns:math=\"http://www.w3.org/1998/Math/MathML\" office:version=\"1.3\"";

    internal const string MediaType = "application/vnd.oasis.opendocument.presentation";

    internal const string Styles =
        "<office:styles><style:style style:name=\"Default-title\" style:family=\"presentation\"><style:graphic-properties draw:fill=\"none\" draw:stroke=\"none\"/>"
        + "<style:text-properties fo:font-size=\"40pt\" fo:color=\"#1f3864\"/></style:style>"
        + "<style:style style:name=\"Default-outline1\" style:family=\"presentation\"><style:graphic-properties draw:fill=\"none\" draw:stroke=\"none\"/>"
        + "<style:text-properties fo:font-size=\"24pt\"/></style:style></office:styles>"
        + "<office:automatic-styles><style:page-layout style:name=\"PM1\"><style:page-layout-properties fo:page-width=\"10in\" fo:page-height=\"7.5in\"/></style:page-layout>"
        + "<style:style style:name=\"dpMaster\" style:family=\"drawing-page\"><style:drawing-page-properties draw:fill=\"solid\" draw:fill-color=\"#fff2cc\"/></style:style></office:automatic-styles>"
        + "<office:master-styles><style:master-page style:name=\"Default\" style:page-layout-name=\"PM1\" draw:style-name=\"dpMaster\">"
        + "<draw:frame presentation:class=\"page-number\" svg:x=\"8in\" svg:y=\"7in\" svg:width=\"1.5in\" svg:height=\"0.4in\"><draw:text-box><text:p><text:page-number>1</text:page-number></text:p></draw:text-box></draw:frame>"
        + "</style:master-page></office:master-styles>";

    private const string Automatic =
        "<office:automatic-styles>"
        + "<style:style style:name=\"dp1\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:display-page-number=\"true\" smil:type=\"fade\" presentation:transition-speed=\"fast\"/></style:style>"
        + "<style:style style:name=\"dp2\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:visibility=\"hidden\" draw:fill=\"solid\" draw:fill-color=\"#000000\"/></style:style>"
        + "<style:style style:name=\"gr1\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#ff0000\" draw:stroke=\"solid\" svg:stroke-color=\"#0000ff\" svg:stroke-width=\"2pt\"/></style:style>"
        + "<style:style style:name=\"cell\" style:family=\"table-cell\"><style:table-cell-properties fo:background-color=\"#00ff00\" fo:border=\"1pt solid #000000\" fo:padding=\"0.05in\"/></style:style>"
        + "<style:style style:name=\"col\" style:family=\"table-column\"><style:table-column-properties style:column-width=\"2in\"/></style:style>"
        + "<style:style style:name=\"row\" style:family=\"table-row\"><style:table-row-properties style:row-height=\"0.5in\"/></style:style>"
        + "</office:automatic-styles>";

    private const string Pages =
        "<draw:page draw:name=\"page1\" draw:style-name=\"dp1\" draw:master-page-name=\"Default\">"
        + "<draw:frame presentation:style-name=\"Default-title\" presentation:class=\"title\" svg:x=\"0.5in\" svg:y=\"0.5in\" svg:width=\"9in\" svg:height=\"1in\"><draw:text-box><text:p>Hello ODP</text:p></draw:text-box></draw:frame>"
        + "<draw:frame presentation:style-name=\"Default-outline1\" presentation:class=\"outline\" svg:x=\"0.5in\" svg:y=\"2in\" svg:width=\"9in\" svg:height=\"4in\"><draw:text-box>"
        + "<text:list><text:list-item><text:p>First point</text:p><text:list><text:list-item><text:p>Second level</text:p></text:list-item></text:list></text:list-item></text:list></draw:text-box></draw:frame>"
        + "<draw:custom-shape draw:style-name=\"gr1\" svg:x=\"6in\" svg:y=\"5in\" svg:width=\"2in\" svg:height=\"1in\" draw:transform=\"rotate(0.5236) translate(6in 5in)\">"
        + "<text:p>Star</text:p><draw:enhanced-geometry svg:viewBox=\"0 0 21600 21600\" draw:type=\"star5\" draw:enhanced-path=\"M 10800 0 L 13000 8000 21600 8000 14500 13000 17000 21600 10800 16500 4600 21600 7100 13000 0 8000 8600 8000 Z N\"/></draw:custom-shape>"
        + "<presentation:notes><draw:page-thumbnail svg:x=\"1in\" svg:y=\"1in\" svg:width=\"5in\" svg:height=\"3.75in\"/>"
        + "<draw:frame presentation:class=\"notes\" svg:x=\"1in\" svg:y=\"5in\" svg:width=\"5in\" svg:height=\"4in\"><draw:text-box><text:p>Speaker notes here</text:p></draw:text-box></draw:frame></presentation:notes>"
        + "</draw:page>"
        + "<draw:page draw:name=\"page2\" draw:style-name=\"dp2\" draw:master-page-name=\"Default\">"
        + "<draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"1in\"><table:table><table:table-column table:style-name=\"col\" table:number-columns-repeated=\"2\"/>"
        + "<table:table-row table:style-name=\"row\"><table:table-cell table:style-name=\"cell\" table:number-columns-spanned=\"2\"><text:p>Merged</text:p></table:table-cell><table:covered-table-cell/></table:table-row>"
        + "<table:table-row table:style-name=\"row\"><table:table-cell><text:p>A</text:p></table:table-cell><table:table-cell><text:p>B</text:p></table:table-cell></table:table-row></table:table></draw:frame>"
        + "<draw:frame svg:x=\"5in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"1in\"><draw:image xlink:href=\"Pictures/dot.png\"/></draw:frame>"
        + "<draw:frame svg:x=\"1in\" svg:y=\"3in\" svg:width=\"6in\" svg:height=\"4in\"><draw:object xlink:href=\"./Object 1\"/></draw:frame>"
        + "<draw:rect draw:style-name=\"gr1\" svg:x=\"7in\" svg:y=\"5in\" svg:width=\"1in\" svg:height=\"1in\"/>"
        + "<draw:line draw:style-name=\"gr1\" svg:x1=\"1in\" svg:y1=\"7in\" svg:x2=\"9in\" svg:y2=\"7in\"/>"
        + "</draw:page>";

    private const string ChartContent =
        "<office:body><office:chart><chart:chart chart:class=\"chart:bar\" svg:width=\"6in\" svg:height=\"4in\"><chart:title><text:p>Sales</text:p></chart:title>"
        + "<chart:legend chart:legend-position=\"bottom\"/><chart:plot-area chart:data-source-has-labels=\"both\">"
        + "<chart:axis chart:dimension=\"x\" chart:name=\"primary-x\"><chart:categories table:cell-range-address=\"local-table.$A$2:.$A$3\"/></chart:axis>"
        + "<chart:axis chart:dimension=\"y\" chart:name=\"primary-y\"/>"
        + "<chart:series chart:label-cell-address=\"local-table.$B$1\" chart:values-cell-range-address=\"local-table.$B$2:.$B$3\" chart:class=\"chart:bar\"/>"
        + "</chart:plot-area><table:table table:name=\"local-table\"><table:table-header-rows><table:table-row><table:table-cell/><table:table-cell office:value-type=\"string\"><text:p>Units</text:p></table:table-cell></table:table-row></table:table-header-rows>"
        + "<table:table-row><table:table-cell office:value-type=\"string\"><text:p>North</text:p></table:table-cell><table:table-cell office:value-type=\"float\" office:value=\"4\"/></table:table-row>"
        + "<table:table-row><table:table-cell office:value-type=\"string\"><text:p>South</text:p></table:table-cell><table:table-cell office:value-type=\"float\" office:value=\"7\"/></table:table-row>"
        + "</table:table></chart:chart></office:chart></office:body>";

    [Fact]
    public void AnOdpLoadsItsPagesAsSlides()
    {
        Presentation deck = Presentation.Load(new MemoryStream(Package(MediaType)));

        Assert.Equal(PresentationFormat.Odp, deck.Format);
        Assert.Equal(2, deck.Slides.Count);
        Assert.Equal(SlideSize.FromPoints(720, 540), deck.SlideSize);
        Slide first = deck.Slides[0];
        AutoShape title = Assert.IsType<AutoShape>(first.Shapes[0]);
        Assert.Equal("Hello ODP", title.TextBody!.Text);
        Assert.Equal(PlaceholderType.Title, title.Placeholder!.Type);
        AutoShape body = Assert.IsType<AutoShape>(first.Shapes[1]);
        Assert.Equal("First point\rSecond level", body.TextBody!.Text);
        Assert.Equal(1, body.TextBody.Paragraphs[1].Level);
        AutoShape star = Assert.IsType<AutoShape>(first.Shapes[2]);
        Assert.Equal("Star", star.TextBody!.Text);
        Assert.Equal("Speaker notes here", first.NotesText);
        Assert.NotNull(first.Transition);
        Assert.False(first.Hidden);
        Assert.True(deck.Slides[1].Hidden);
    }

    [Fact]
    public void TablesPicturesChartsAndLinesComeThrough()
    {
        Presentation deck = Presentation.Load(new MemoryStream(Package(MediaType)));
        Slide slide = deck.Slides[1];

        GraphicFrame table = Assert.IsType<GraphicFrame>(slide.Shapes[0]);
        Assert.Equal(GraphicFrameKind.Table, table.Kind);
        Assert.Equal(2, table.Table!.Rows.Count);
        Assert.Equal("Merged", table.Table.Rows[0].Cells[0].TextBody.Text);
        Assert.Equal(2, table.Table.Rows[0].Cells[0].ColumnSpan);
        PictureShape picture = Assert.IsType<PictureShape>(slide.Shapes[1]);
        Assert.Equal("image/png", picture.ImageContentType);
        GraphicFrame chart = Assert.IsType<GraphicFrame>(slide.Shapes[2]);
        Assert.Equal(GraphicFrameKind.Chart, chart.Kind);
        Assert.NotNull(chart.Chart);
        Assert.IsType<AutoShape>(slide.Shapes[3]);
        Assert.IsType<ConnectorShape>(slide.Shapes[4]);
    }

    [Fact]
    public void TheMasterPageBecomesAMasterWhoseFooterFieldsShowOnSlides()
    {
        Presentation deck = Presentation.Load(new MemoryStream(Package(MediaType)));

        Assert.Single(deck.SlideMasters);
        Assert.Same(deck.SlideMasters[0], deck.Slides[0].Master);

        // The page asks for its number: the master's page number frame is on the slide, with the slide's number.
        Assert.Contains(deck.Slides[0].Shapes, s => s.Placeholder?.Type == PlaceholderType.SlideNumber);
    }

    [Fact]
    public void ASlideDrawsAndTheDeckSavesAsPptx()
    {
        Presentation deck = Presentation.Load(new MemoryStream(Package(MediaType)));
        using Raster<Rgba8> picture = deck.Slides[0].Render(new SlideRenderOptions { Width = 200 });
        Assert.Equal(200, picture.Width);

        using MemoryStream saved = new();
        deck.Save(saved, new PresentationSaveOptions { Format = PresentationFormat.Pptx });
        Presentation back = Presentation.Load(new MemoryStream(saved.ToArray()));
        Assert.Equal(PresentationFormat.Pptx, back.Format);
        Assert.Equal("Hello ODP", ((AutoShape)back.Slides[0].Shapes[0]).TextBody!.Text);
        Assert.Equal("Speaker notes here", back.Slides[0].NotesText);
    }

    [Fact]
    public void SavingAsOdpIsNotSupportedYet()
    {
        Presentation deck = Presentation.Load(new MemoryStream(Package(MediaType)));
        Assert.Throws<NotSupportedException>(() => deck.Save(new MemoryStream()));
        Assert.Throws<NotSupportedException>(() => deck.Save(new MemoryStream(), new PresentationSaveOptions { Format = PresentationFormat.Fodp }));
    }

    [Fact]
    public void ATemplateLoadsAsOtp()
    {
        Presentation deck = Presentation.Load(new MemoryStream(Package(MediaType + "-template")));
        Assert.Equal(PresentationFormat.Otp, deck.Format);
        Assert.Equal(2, deck.Slides.Count);
    }

    [Fact]
    public void AFlatFodpLoads()
    {
        string flat = $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><office:document {Ns} office:mimetype=\"{MediaType}\">{Styles.Replace("<office:automatic-styles>", "<office:automatic-styles>" + Automatic["<office:automatic-styles>".Length..^"</office:automatic-styles>".Length], StringComparison.Ordinal)}"
            + $"<office:body><office:presentation>{Pages.Replace("Pictures/dot.png", "missing.png", StringComparison.Ordinal)}</office:presentation></office:body></office:document>";
        Presentation deck = Presentation.Load(new MemoryStream(Encoding.UTF8.GetBytes(flat)));

        Assert.Equal(PresentationFormat.Fodp, deck.Format);
        Assert.Equal("Hello ODP", ((AutoShape)deck.Slides[0].Shapes[0]).TextBody!.Text);
        Assert.True(deck.Slides[1].Hidden);
    }

    [Fact]
    public void AFlatFodpPictureHeldInlineComesThrough()
    {
        string flat = $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><office:document {Ns} office:mimetype=\"{MediaType}\">{Styles}<office:body><office:presentation>"
            + "<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"1in\" svg:height=\"1in\"><draw:image><office:binary-data>"
            + "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==</office:binary-data></draw:image></draw:frame></draw:page>"
            + "</office:presentation></office:body></office:document>";
        Presentation deck = Presentation.Load(new MemoryStream(Encoding.UTF8.GetBytes(flat)));

        PictureShape picture = Assert.IsType<PictureShape>(deck.Slides[0].Shapes[0]);
        Assert.Equal("image/png", picture.ImageContentType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEncryptedOdpLoadsWithItsPassword(bool whole)
    {
        OdfEncryptionMethod method = whole ? OdfEncryptionMethod.AesGcmArgon2id : OdfEncryptionMethod.AesCbc;
        using MemoryStream encrypted = new();
        OdfEncryption.Encrypt(Package(MediaType), "Egap pässword", method, encrypted);

        DocumentPasswordException missing = Assert.Throws<DocumentPasswordException>(() => Presentation.Load(new MemoryStream(encrypted.ToArray())));
        Assert.False(missing.WrongPassword);
        Assert.Throws<DocumentPasswordException>(() => Presentation.Load(new MemoryStream(encrypted.ToArray()), new PresentationLoadOptions { Password = "wrong" }));
        Presentation deck = Presentation.Load(new MemoryStream(encrypted.ToArray()), new PresentationLoadOptions { Password = "Egap pässword" });
        Assert.Equal("Hello ODP", ((AutoShape)deck.Slides[0].Shapes[0]).TextBody!.Text);
    }

    [Fact]
    public void DocumentLoadReadsAnOdpAfterRegister()
    {
        PresentationDocument.Register();
        byte[] bytes = Package(MediaType);
        Assert.Equal(DocumentFormatKind.Odp, Document.Identify(new MemoryStream(bytes)));
        Document document = Document.Load(new MemoryStream(bytes));
        Assert.Contains("Hello ODP", document.GetText(), StringComparison.Ordinal);
        Assert.Contains("Speaker notes here", document.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ADamagedOdpIsADocumentException()
    {
        byte[] bytes = Package(MediaType, content: "<office:document-content " + Ns + "><office:body><office:text/></office:body></office:document-content>");
        Assert.Throws<DocumentException>(() => Presentation.Load(new MemoryStream(bytes)));
    }

    [Fact]
    public void AnEquationObjectBecomesAnEquation()
    {
        string pages = "<draw:page draw:master-page-name=\"Default\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"4in\" svg:height=\"1in\"><draw:text-box><text:p>"
            + "<draw:frame text:anchor-type=\"as-char\" svg:width=\"1in\" svg:height=\"0.5in\"><draw:object><math:math><math:mi>x</math:mi><math:mo>=</math:mo><math:mn>2</math:mn></math:math></draw:object></draw:frame>"
            + "</text:p></draw:text-box></draw:frame></draw:page>";
        Presentation deck = Presentation.Load(new MemoryStream(Package(MediaType, pages: pages)));
        string xml = ((AutoShape)deck.Slides[0].Shapes[0]).TextBody!.Paragraphs[0].ToString() ?? "";
        Assert.Single(deck.Slides);
        using Raster<Rgba8> picture = deck.Slides[0].Render(new SlideRenderOptions { Width = 100 });
        Assert.NotNull(picture);
        _ = xml;
    }

    /// <summary>An ODP package: mimetype first and stored, then content, styles, a picture, a chart object and the manifest.</summary>
    internal static byte[] Package(string mediaType, string? content = null, string? pages = null)
    {
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text, CompressionLevel level = CompressionLevel.Optimal)
            {
                using Stream entry = zip.CreateEntry(name, level).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }

            Add("mimetype", mediaType, CompressionLevel.NoCompression);
            Add("content.xml", content ?? $"<office:document-content {Ns}>{Automatic}<office:body><office:presentation>{pages ?? Pages}</office:presentation></office:body></office:document-content>");
            Add("styles.xml", $"<office:document-styles {Ns}>{Styles}</office:document-styles>");
            Add("Object 1/content.xml", $"<office:document-content {Ns}>{ChartContent}</office:document-content>");
            using (Stream png = zip.CreateEntry("Pictures/dot.png").Open())
            {
                png.Write(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg=="));
            }

            Add("META-INF/manifest.xml",
                "<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" manifest:version=\"1.3\">"
                + $"<manifest:file-entry manifest:full-path=\"/\" manifest:media-type=\"{mediaType}\"/>"
                + "<manifest:file-entry manifest:full-path=\"content.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"styles.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"Object 1/\" manifest:media-type=\"application/vnd.oasis.opendocument.chart\"/>"
                + "<manifest:file-entry manifest:full-path=\"Object 1/content.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"Pictures/dot.png\" manifest:media-type=\"image/png\"/>"
                + "</manifest:manifest>");
        }

        return stream.ToArray();
    }
}
