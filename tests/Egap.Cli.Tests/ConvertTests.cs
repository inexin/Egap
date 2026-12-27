using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Egami;
using Egami.Metadata;
using Egami.Pixels;

using Egap.Cli.Commands;
using Egap.Cli.Host;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Cli.Tests;

public sealed class ConvertTests : IDisposable
{
    private const string Html = "<html><head><title>Report</title><style>h1 { color: #336 }</style></head><body><h1>Quarterly report</h1><p>Sales rose by a tenth.</p><img src=\"pixel.png\"><img src=\"http://example.invalid/remote.png\"></body></html>";

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData("file://host.invalid/share/a.png")]
    [InlineData("file://host.invalid/share/a.png?v=2")]
    [InlineData("file:///no-such-folder/a.png?v=2")]
    public void ALinkOutsideTheFoldersIsNeverLookedFor(string link)
    {
        List<string> asked = [];
        EgapSession session = new(new CliConsole(() => Stream.Null, () => Stream.Null, TextWriter.Null, TextWriter.Null), _tool.Folder, _ => null);

        byte[]? read = ConvertCommand.Resolve(session, new Uri(link), [_tool.Folder], false, path =>
        {
            asked.Add(path);
            return false;
        });

        Assert.Null(read);
        Assert.Empty(asked);
    }

    [Fact]
    public void ALinkWithAQueryReadsItsFileInsideTheFolders()
    {
        _tool.Write("a.png", [1, 2, 3]);
        EgapSession session = new(new CliConsole(() => Stream.Null, () => Stream.Null, TextWriter.Null, TextWriter.Null), _tool.Folder, _ => null);
        Uri link = new(new Uri(_tool.PathOf("page.html")), "a.png?v=2");

        Assert.Equal([1, 2, 3], ConvertCommand.Resolve(session, link, [_tool.Folder], false));
    }

    [Theory]
    [InlineData("report.html")]
    [InlineData("report.md")]
    public void ToPdfEqualsTheLibraryCallByteForByte(string name)
    {
        WriteInputs();
        ToolRun run = _tool.Run("convert", name, "-o", "out.pdf", "--page-size", "A4", "--margins", "2cm", "--footer", "Page {page} of {total-pages}", "--deterministic");
        Assert.Equal(ExitCodes.Success, run.Code);

        PdfConvertOptions options = new()
        {
            PageSize = PdfPageSize.A4,
            Margins = PageMargins.All(Length.Cm(2)),
            Footer = PageBand.Text(center: "Page {page} of {total-pages}"),
        };
        using PdfDocument expected = PdfConvert.FromFile(_tool.PathOf(name), options);
        using MemoryStream bytes = new();
        expected.Save(bytes, PdfSaveOptions.Default with { Deterministic = true });
        Assert.Equal(bytes.ToArray(), File.ReadAllBytes(_tool.PathOf("out.pdf")));
    }

    [Fact]
    public void ALinkToALocalPictureMayCarryAQuery()
    {
        WriteInputs();
        _tool.Write("query.html", "<img src=\"pixel.png?v=2\">"u8.ToArray());

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "query.html", "-o", "query.pdf").Code);

        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("query.pdf"));
        Assert.Single(pdf.Pages[0].GetImages());
    }

    [Fact]
    public void AGeoTiffKeepsItsCoordinatesUnlessNoGeo()
    {
        using (Raster<Rgb8> map = Raster.Create<Rgb8>(8, 8, new Rgb8(0, 128, 0)))
        {
            map.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 10, -10), GeoCrs.FromEpsg(32632));
            map.Save(_tool.PathOf("map.tif"));
        }

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "map.tif", "-o", "kept.pdf").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "map.tif", "-o", "plain.pdf", "--no-geo").Code);

        using PdfDocument kept = PdfDocument.Open(_tool.PathOf("kept.pdf"));
        Assert.Equal(32632, Assert.Single(kept.Pages[0].GeoViewports).Epsg);
        using PdfDocument plain = PdfDocument.Open(_tool.PathOf("plain.pdf"));
        Assert.Empty(plain.Pages[0].GeoViewports);
    }

    [Fact]
    public void InfoListsAMapAndRenderWritesItAsAGeoTiff()
    {
        GeoReference geo = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 10, -10), GeoCrs.FromEpsg(32632));
        using (Raster<Rgb8> map = Raster.Create<Rgb8>(8, 8, new Rgb8(0, 128, 0)))
        {
            map.Metadata.GeoReference = geo;
            map.Metadata.Resolution = new Resolution(72, 72, ResolutionUnit.PerInch);
            map.Save(_tool.PathOf("map.tif"));
        }

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "map.tif", "-o", "map.pdf").Code);

        ToolRun text = _tool.Run("info", "map.pdf");
        Assert.Equal(ExitCodes.Success, text.Code);
        Assert.Contains("1 map", text.Text, StringComparison.Ordinal);
        Assert.Contains("map on page 1", text.Text, StringComparison.Ordinal);
        Assert.Contains("EPSG:32632", text.Text, StringComparison.Ordinal);

        ToolRun run = _tool.Run("info", "map.pdf", "--json");
        Assert.Empty(Schema.Check("egap-info-1.json", run.Text));
        using JsonDocument json = JsonDocument.Parse(run.Text);
        JsonElement found = Assert.Single(json.RootElement.GetProperty("files")[0].GetProperty("maps").EnumerateArray());
        Assert.Equal(32632, found.GetProperty("epsg").GetInt32());
        JsonElement topLeft = found.GetProperty("corners")[0];
        GeoLatLong expected = geo.ToLatLong(geo.PixelToModel(0, 0)!.Value)!.Value;
        Assert.Equal(expected.Latitude, topLeft.GetProperty("latitude").GetDouble(), 1e-6);
        Assert.Equal(expected.Longitude, topLeft.GetProperty("longitude").GetDouble(), 1e-6);

        Assert.Equal(ExitCodes.Success, _tool.Run("render", "map.pdf", "-o", "back-{page}.tif", "--dpi", "72").Code);
        using Raster<Rgba8> back = Raster.Load<Rgba8>(_tool.PathOf("back-1.tif"));
        Assert.Equal(32632, back.Metadata.GeoReference!.Crs.ProjectedCrs);
        Assert.Equal(500000, back.Metadata.GeoReference.Transform!.Value.OriginX, 0.1);
        Assert.Equal(10, back.Metadata.GeoReference.Transform!.Value.PixelWidth, 1e-3);
    }

    [Fact]
    public void ADjVuBookBecomesALayeredPdf()
    {
        _tool.Write("book.djvu", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "files", "djvu", "book.djvu")));

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "book.djvu", "-o", "book.pdf").Code);

        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("book.pdf"));
        Assert.Equal(3, pdf.Pages.Count);
        Assert.Contains("hidden", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    private const string PostScript = "%!PS-Adobe-3.0\n1 1 4 { 20 mul 700 moveto /Helvetica findfont 12 scalefont setfont (A page) show showpage } for\n";

    [Fact]
    public void PostScriptAndEpsBecomePdf()
    {
        _tool.Write("job.ps", Encoding.ASCII.GetBytes(PostScript));
        _tool.Write("figure.eps", "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 10 10 110 60\n%%EndComments\n1 0 0 setrgbcolor 10 10 100 50 rectfill\n"u8.ToArray());
        _tool.Write("unnamed", Encoding.ASCII.GetBytes(PostScript));

        ToolRun run = _tool.Run("convert", "*.ps", "figure.eps", "unnamed", "-o", "out/{name}.pdf");
        Assert.Equal((ExitCodes.Success, string.Empty), (run.Code, run.Error));

        using PdfDocument job = PdfDocument.Open(_tool.PathOf("out/job.pdf"));
        Assert.Equal(4, job.Pages.Count);
        Assert.Contains("A page", job.Pages[3].ExtractText(), StringComparison.Ordinal);
        using PdfDocument figure = PdfDocument.Open(_tool.PathOf("out/figure.pdf"));
        Assert.Equal((100.0, 50.0), (Assert.Single(figure.Pages).MediaBox.Width, figure.Pages[0].MediaBox.Height));
        Assert.True(File.Exists(_tool.PathOf("out/unnamed.pdf")));

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "job.ps", "-o", "some.pdf", "--pages", "2-3").Code);
        using PdfDocument some = PdfDocument.Open(_tool.PathOf("some.pdf"));
        Assert.Equal(2, some.Pages.Count);
    }

    [Fact]
    public void PostScriptIsRunWithinTheLimitsGiven()
    {
        _tool.Write("loop.ps", Encoding.ASCII.GetBytes(PostScript + "{} loop\n"));
        ToolRun run = _tool.Run("convert", "loop.ps", "-o", "loop.pdf", "--limit", "steps=100K,memory=64MB");
        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Contains("PostScriptLimitReached", run.Error, StringComparison.Ordinal);
        using (PdfDocument kept = PdfDocument.Open(_tool.PathOf("loop.pdf")))
        {
            Assert.Equal(4, kept.Pages.Count);
        }

        Assert.Equal(ExitCodes.Limit, _tool.Run("convert", "loop.ps", "-o", "strict.pdf", "--limit", "steps=100K", "--strict").Code);
        Assert.False(File.Exists(_tool.PathOf("strict.pdf")));

        _tool.Write("endless.ps", "%!PS\n{} loop\n"u8.ToArray());
        ToolRun none = _tool.Run("convert", "endless.ps", "-o", "endless.pdf", "--limit", "steps=100K");
        Assert.Equal(ExitCodes.Limit, none.Code);
        Assert.Contains("--limit", none.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void PostScriptIsWrittenAsPdfOnlyAndKeepsItsOwnPages()
    {
        _tool.Write("job.ps", Encoding.ASCII.GetBytes(PostScript));
        ToolRun docx = _tool.Run("convert", "job.ps", "-o", "job.docx");
        Assert.Equal(ExitCodes.Usage, docx.Code);
        Assert.Contains("convert writes PDF from it", docx.Error, StringComparison.Ordinal);

        ToolRun sized = _tool.Run("convert", "job.ps", "-o", "job.pdf", "--page-size", "A4", "--pdfa", "2b");
        Assert.Equal(ExitCodes.Success, sized.Code);
        Assert.Contains("PostScript has its own pages", sized.Error, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, _tool.Run("pdfa", "check", "job.pdf").Code);
    }

    /// <summary>A package of two 2 by 1 inch pages, each a red square; OpenXPS when asked.</summary>
    internal static byte[] Xps(bool openXps = false, string fill = "#FF0000")
    {
        string ns = openXps ? "http://schemas.openxps.org/oxps/v1.0" : "http://schemas.microsoft.com/xps/2005/06";
        string page = $"<FixedPage xmlns=\"{ns}\" Width=\"192\" Height=\"96\" xml:lang=\"und\"><Path Fill=\"{fill}\" Data=\"M0,0 H48 V48 H0 Z\"/></FixedPage>";
        using MemoryStream bytes = new();
        using (ZipArchive zip = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }

            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/></Types>");
            Add("_rels/.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"R0\" Type=\"{ns}/fixedrepresentation\" Target=\"/seq.fdseq\"/></Relationships>");
            Add("seq.fdseq", $"<FixedDocumentSequence xmlns=\"{ns}\"><DocumentReference Source=\"/doc.fdoc\"/></FixedDocumentSequence>");
            Add("doc.fdoc", $"<FixedDocument xmlns=\"{ns}\"><PageContent Source=\"/1.fpage\"/><PageContent Source=\"/2.fpage\"/></FixedDocument>");
            Add("1.fpage", page);
            Add("2.fpage", page);
        }

        return bytes.ToArray();
    }

    [Fact]
    public void XpsAndOpenXpsBecomePdfWhateverTheyAreNamed()
    {
        _tool.Write("a.xps", Xps());
        _tool.Write("b.oxps", Xps(openXps: true));
        _tool.Write("unnamed", Xps());
        _tool.Write("folder/c.oxps", Xps(openXps: true));

        ToolRun run = _tool.Run("convert", "*.xps", "b.oxps", "unnamed", "-o", "out/{name}.pdf");
        Assert.Equal((ExitCodes.Success, string.Empty), (run.Code, run.Error));
        foreach (string name in (string[])["a", "b", "unnamed"])
        {
            using PdfDocument pdf = PdfDocument.Open(_tool.PathOf($"out/{name}.pdf"));
            Assert.Equal(2, pdf.Pages.Count);
        }

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "folder", "--recursive", "-o", "found/{name}.pdf").Code);
        Assert.True(File.Exists(_tool.PathOf("found/c.pdf")));

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "a.xps", "-o", "some.pdf", "--pages", "2").Code);
        using PdfDocument some = PdfDocument.Open(_tool.PathOf("some.pdf"));
        Assert.Single(some.Pages);
    }

    [Fact]
    public void XpsIsWrittenAsPdfOnlyKeepsItsOwnPagesAndFailsWhenStrictAndBroken()
    {
        _tool.Write("a.xps", Xps());
        ToolRun docx = _tool.Run("convert", "a.xps", "-o", "a.docx");
        Assert.Equal(ExitCodes.Usage, docx.Code);
        Assert.Contains("convert writes PDF from it", docx.Error, StringComparison.Ordinal);

        ToolRun sized = _tool.Run("convert", "a.xps", "-o", "a.pdf", "--page-size", "A4", "--pdfa", "2b");
        Assert.Equal(ExitCodes.Success, sized.Code);
        Assert.Contains("XPS has its own pages", sized.Error, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, _tool.Run("pdfa", "check", "a.pdf").Code);

        _tool.Write("broken.xps", Xps(fill: "not a colour"));
        ToolRun lenient = _tool.Run("convert", "broken.xps", "-o", "broken.pdf");
        Assert.Equal(ExitCodes.Success, lenient.Code);
        Assert.Contains("XpsContentSkipped", lenient.Error, StringComparison.Ordinal);
        Assert.NotEqual(ExitCodes.Success, _tool.Run("convert", "broken.xps", "-o", "strict.pdf", "--strict").Code);
        Assert.False(File.Exists(_tool.PathOf("strict.pdf")));
    }

    [Fact]
    public void ARemoteImageIsLeftOutWithoutAllowNetwork()
    {
        WriteInputs();
        ToolRun run = _tool.Run("convert", "report.html", "-o", "out.pdf", "--allow-path", "assets");
        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Contains("add --allow-network", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void XslFoConvertsToPdfAndDocx()
    {
        File.WriteAllText(_tool.PathOf("dot.svg"), """<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><circle cx="5" cy="5" r="5"/></svg>""");
        File.WriteAllText(_tool.PathOf("note.fo"), """
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="p" margin="1in"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">
                <fo:block>First page <fo:external-graphic src="dot.svg"/></fo:block>
                <fo:block break-before="page">Second page</fo:block>
              </fo:flow></fo:page-sequence>
            </fo:root>
            """);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "note.fo", "-o", "note.pdf").Code);
        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("note.pdf"));
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "note.fo", "-o", "note.docx").Code);
        Egap.Documents.Document docx = Egap.Documents.Document.Load(_tool.PathOf("note.docx"));
        Assert.Single(docx.Descendants<Egap.Documents.Picture>());
    }

    [Fact]
    public void XmlConvertsThroughAStylesheetWithItsParameters()
    {
        Directory.CreateDirectory(_tool.PathOf("xsl"));
        File.WriteAllText(_tool.PathOf("xsl/page.xsl"), """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <xsl:template name="page">
                <fo:layout-master-set><fo:simple-page-master master-name="p" margin="1in"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              </xsl:template>
            </xsl:stylesheet>
            """);
        File.WriteAllText(_tool.PathOf("xsl/notes.xsl"), """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <xsl:include href="page.xsl"/>
              <xsl:param name="title" select="'Notes'"/>
              <xsl:template match="/notes">
                <fo:root><xsl:call-template name="page"/>
                  <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">
                    <fo:block><xsl:value-of select="$title"/></fo:block>
                    <xsl:for-each select="note"><fo:block break-before="page"><xsl:value-of select="."/></fo:block></xsl:for-each>
                  </fo:flow></fo:page-sequence>
                </fo:root>
              </xsl:template>
            </xsl:stylesheet>
            """);
        File.WriteAllText(_tool.PathOf("notes.xml"), "<notes><note>One</note><note>Two</note></notes>");
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "notes.xml", "-o", "notes.pdf", "--xsl", "xsl/notes.xsl", "--param", "title=Minutes").Code);
        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("notes.pdf"));
        Assert.Equal(3, pdf.Pages.Count);
        Assert.Contains("Minutes", _tool.Run("text", "notes.pdf").Text, StringComparison.Ordinal);

        // XML naming its style sheet runs it only when asked to.
        File.WriteAllText(_tool.PathOf("named.xml"), """<?xml-stylesheet type="text/xsl" href="xsl/notes.xsl"?><notes><note>One</note></notes>""");
        ToolRun refused = _tool.Run("convert", "named.xml", "-o", "named.pdf");
        Assert.Equal(ExitCodes.Failed, refused.Code);
        Assert.Contains("--apply-stylesheet-instruction", refused.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("named.pdf")));
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "named.xml", "-o", "named.pdf", "--apply-stylesheet-instruction").Code);
        using PdfDocument named = PdfDocument.Open(_tool.PathOf("named.pdf"));
        Assert.Equal(2, named.Pages.Count);

        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "notes.xml", "-o", "bad.pdf", "--xsl", "xsl/notes.xsl", "--param", "novalue").Code);
    }

    [Fact]
    public void ManyInputsNeedAFolderOrATemplate()
    {
        WriteInputs();
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "report.html", "report.md", "-o", "out.pdf").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.html", "report.md", "-o", "out/{name}-{ext}.pdf").Code);
        Assert.True(File.Exists(_tool.PathOf("out/report-html.pdf")));
        Assert.True(File.Exists(_tool.PathOf("out/report-md.pdf")));
    }

    [Theory]
    [InlineData("md", "Quarterly report")]
    [InlineData("txt", "Sales rose by a tenth.")]
    [InlineData("html", "Quarterly report")]
    [InlineData("rtf", "Quarterly report")]
    public void FromPdfToFlowFormats(string format, string expected)
    {
        WriteInputs();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.md", "-o", "report.pdf").Code);
        ToolRun run = _tool.Run("convert", "report.pdf", "-o", "back." + format);
        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Contains(expected, File.ReadAllText(_tool.PathOf("back." + format)), StringComparison.Ordinal);
    }

    [Fact]
    public void BinaryWordInputsConvertAndOpenWithTheirPassword()
    {
        // The DOC fuzz seeds the binary Word tests build: a plain one and one encrypted with RC4 CryptoAPI and the password "pw".
        string seeds = Path.Combine(RepositoryRoot(), "tests", "fuzz-seeds", "doc");
        File.Copy(Path.Combine(seeds, "own-reads-paragraphs-of-unicode-text.doc"), _tool.PathOf("plain.doc"));
        File.Copy(Path.Combine(seeds, "own-cryptoapi-encrypted.doc"), _tool.PathOf("locked.doc"));
        _tool.Environment["OPEN"] = "pw";

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "plain.doc", "-o", "plain.docx").Code);
        Assert.Equal(Egap.Documents.DocumentFormatKind.Docx, Egap.Documents.Document.Identify(_tool.PathOf("plain.docx")));
        Assert.NotEqual(ExitCodes.Success, _tool.Run("convert", "locked.doc", "-o", "back.txt").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "locked.doc", "-o", "back.txt", "--password-env", "OPEN").Code);
        Assert.StartsWith("Secret", File.ReadAllText(_tool.PathOf("back.txt")), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "locked.doc", "-o", "back.pdf", "--password-env", "OPEN").Code);
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Egap.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The tests run outside the repository.");
    }

    [Fact]
    public void SavePasswordEncryptsADocxThatPasswordOpens()
    {
        Egap.Documents.Document document = new();
        document.AddSection().Body.AddParagraph("Kept secret.");
        document.Protection.Protect(Egap.Documents.ProtectionKind.ReadOnly, "edit");
        Egap.Documents.DocxFormat.Save(document, _tool.PathOf("plain.docx"));
        _tool.Environment["SAVE"] = "open sesame";

        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "plain.docx", "-o", "locked.rtf", "--save-password-env", "SAVE").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "plain.docx", "-o", "locked.docx", "--save-password-env", "SAVE").Code);
        Assert.True(Egap.Documents.Document.IsEncrypted(_tool.PathOf("locked.docx")));
        Assert.NotEqual(ExitCodes.Success, _tool.Run("convert", "locked.docx", "-o", "back.rtf").Code);

        // The input's password opens it, to a flow format and to PDF; the editing restriction comes through.
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "locked.docx", "-o", "back.rtf", "--password-env", "SAVE").Code);
        Egap.Documents.Document back = Egap.Documents.RtfFormat.Load(_tool.PathOf("back.rtf"));
        Assert.Contains("Kept secret.", back.GetText(), StringComparison.Ordinal);
        Assert.True(back.Protection.Verify("edit"));
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "locked.docx", "-o", "back.pdf", "--password-env", "SAVE").Code);
        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("back.pdf"));
        Assert.Contains("Kept secret.", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertWritesOdtKindsVersionsAndPasswords()
    {
        Egap.Documents.Document document = new();
        document.AddSection().Body.AddParagraph("Open text.");
        Egap.Documents.DocxFormat.Save(document, _tool.PathOf("plain.docx"));
        _tool.Environment["SAVE"] = "open sesame";

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "plain.docx", "-o", "out.odt", "--set", "version=1.2").Code);
        Assert.Contains("Open text.", Egap.Documents.OdtFormat.Load(_tool.PathOf("out.odt")).GetText(), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "plain.docx", "-o", "out.fodt").Code);
        Assert.StartsWith("<?xml", File.ReadAllText(_tool.PathOf("out.fodt")), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "plain.docx", "-o", "bad.odt", "--set", "version=2.0").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "plain.docx", "-o", "locked.fodt", "--save-password-env", "SAVE").Code);

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "plain.docx", "-o", "locked.odt", "--save-password-env", "SAVE", "--set", "encryption=aes-gcm").Code);
        Assert.NotEqual(ExitCodes.Success, _tool.Run("convert", "locked.odt", "-o", "back.txt").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "locked.odt", "-o", "back.txt", "--password-env", "SAVE").Code);
        Assert.Contains("Open text.", File.ReadAllText(_tool.PathOf("back.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public void CommentsBecomeAnnotations()
    {
        Egap.Documents.Document document = new();
        Egap.Documents.Paragraph paragraph = document.AddSection().Body.AddParagraph("Sales ");
        Egap.Documents.Comment comment = new(document, "Ann");
        comment.AddParagraph("Is this right?");
        paragraph.Inlines.Add(new Egap.Documents.CommentRangeStart(document, comment));
        paragraph.AddRun("rose");
        paragraph.Inlines.Add(new Egap.Documents.CommentRangeEnd(document, comment));
        paragraph.Inlines.Add(comment);
        Egap.Documents.DocxFormat.Save(document, _tool.PathOf("notes.docx"));

        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "notes.docx", "-o", "x.pdf", "--comments", "balloons").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "notes.docx", "-o", "notes.pdf", "--comments", "annotations").Code);
        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("notes.pdf"));
        Assert.Contains(pdf.Pages[0].Annotations, a => a is PdfHighlightAnnotation { Contents: "Is this right?" });
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "notes.docx", "-o", "printed.pdf", "--comments", "margin").Code);
        using PdfDocument printed = PdfDocument.Open(_tool.PathOf("printed.pdf"));
        Assert.Contains("Is this right?", printed.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void HybridPdfsConvertBackThroughTheirSource()
    {
        WriteInputs();
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "report.md", "-o", "a.pdf", "--embed-source", "--pdfa", "2b").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.md", "-o", "report.pdf", "--embed-source").Code);
        using (PdfDocument pdf = PdfDocument.Open(_tool.PathOf("report.pdf")))
        {
            Assert.Equal("Source", Assert.Single(pdf.Attachments).Relationship);
        }

        ToolRun back = _tool.Run("convert", "report.pdf", "-o", "back.md");
        Assert.Equal(ExitCodes.Success, back.Code);
        Assert.Contains("# Quarterly report", File.ReadAllText(_tool.PathOf("back.md")), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.pdf", "-o", "pages.md", "--ignore-embedded-source").Code);
        Assert.Contains("Quarterly report", File.ReadAllText(_tool.PathOf("pages.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void AnEncryptedHybridPdfGivesItsSourceBack()
    {
        Egap.Documents.Document document = new();
        document.Properties.SetCustom("Origin", "model");
        document.AddSection().Body.AddParagraph("Text");
        document.SaveAsPdf(_tool.PathOf("secret.pdf"), new Egap.Documents.Pdf.PdfExportOptions
        {
            EmbedSource = true,
            Save = PdfSaveOptions.Default with { Encryption = PdfEncryption.Aes256("pw", "owner") },
        });

        ToolRun run = _tool.Run("convert", "secret.pdf", "-o", "back.docx", "--password", "pw");

        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Equal("model", Egap.Documents.DocxFormat.Load(_tool.PathOf("back.docx")).Properties.GetCustom("Origin"));
    }

    [Fact]
    public void BetweenFlowFormats()
    {
        WriteInputs();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.md", "-o", "report.docx").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.docx", "--to", "md", "-o", "-").Code);
    }

    [Fact]
    public void RtfInEveryDirection()
    {
        WriteInputs();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.md", "-o", "report.rtf").Code);
        Assert.StartsWith("{\\rtf1", File.ReadAllText(_tool.PathOf("report.rtf")), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.rtf", "-o", "report.docx").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.docx", "-o", "again.rtf").Code);
        Assert.Contains("Sales rose by a tenth.", Egap.Documents.RtfFormat.Load(_tool.PathOf("again.rtf")).GetText(), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.rtf", "-o", "report.pdf").Code);
        using (PdfDocument pdf = PdfDocument.Open(_tool.PathOf("report.pdf")))
        {
            Assert.Contains("Quarterly report", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        }

        ToolRun markdown = _tool.Run("convert", "report.rtf", "--to", "md", "-o", "-");
        Assert.Equal(ExitCodes.Success, markdown.Code);
        Assert.Contains("Quarterly report", Encoding.UTF8.GetString(markdown.Bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void RtfTakesTheUnknownGroupsSetting()
    {
        File.WriteAllText(_tool.PathOf("kept.rtf"), "{\\rtf1\\ansi Text{\\*\\myword data}\\par}");
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "kept.rtf", "-o", "kept-out.rtf").Code);
        Assert.Contains("\\myword", File.ReadAllText(_tool.PathOf("kept-out.rtf")), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "kept.rtf", "-o", "plain.rtf", "--set", "unknown-groups=false").Code);
        Assert.DoesNotContain("myword", File.ReadAllText(_tool.PathOf("plain.rtf")), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "kept.rtf", "-o", "x.rtf", "--set", "images=omit").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "kept.rtf", "-o", "x.rtf", "--set", "unknown-groups=maybe").Code);
    }

    [Fact]
    public void AnUnknownTargetIsAUsageError()
    {
        WriteInputs();
        ToolRun run = _tool.Run("convert", "report.md", "-o", "report.xyz");
        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("pdf, docx, odt, ott, fodt, fott, rtf, html, md, txt", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfaWritesTheClaim()
    {
        WriteInputs();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.md", "-o", "a.pdf", "--pdfa", "2b").Code);
        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("a.pdf"));
        Assert.Equal(PdfAConformance.PdfA2b, pdf.Conformance);
    }

    [Fact]
    public void LayoutWarningsAreWarnings()
    {
        Egap.Documents.Document document = new();
        Egap.Documents.Table outer = document.AddSection().Body.AddTable(1, 1);
        Egap.Documents.Paragraph framed = outer.Rows[0].Cells[0].Paragraphs.Single();
        framed.AddRun("framed in a cell");
        framed.Format.Frame = new Egap.Documents.FramePosition { Width = 120 };
        Egap.Documents.DocxFormat.Save(document, _tool.PathOf("framed.docx"));

        ToolRun run = _tool.Run("convert", "framed.docx", "-o", "framed.pdf");

        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Contains("framed.docx: FloatLaidOutInline: A framed paragraph in a table cell", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void SetTakesTheWritersSettings()
    {
        WriteInputs();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.md", "-o", "report.txt", "--set", "newline=crlf").Code);
        Assert.Contains("Quarterly report\r\n", File.ReadAllText(_tool.PathOf("report.txt")), StringComparison.Ordinal);

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "report.md", "-o", "page.html", "--set", "page-setup=false").Code);
        Assert.DoesNotContain("@page", File.ReadAllText(_tool.PathOf("page.html")), StringComparison.Ordinal);

        WritePictureDocx();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "picture.docx", "-o", "inline.md", "--set", "images=data-uris").Code);
        Assert.Contains("](data:image/png;base64,", File.ReadAllText(_tool.PathOf("inline.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownImagesGoBesideTheOutputByItsName()
    {
        WritePictureDocx();

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "picture.docx", "-o", "pages.md").Code);

        Assert.Contains("](pages.images/", File.ReadAllText(_tool.PathOf("pages.md")), StringComparison.Ordinal);
        Assert.NotEmpty(Directory.GetFiles(_tool.PathOf("pages.images")));
        Assert.Empty(Directory.GetDirectories(_tool.Folder, ".egap-*"));
    }

    [Theory]
    [InlineData("report.pdf", "embed-images=false", "embed-images is a html setting; this writes pdf")]
    [InlineData("report.txt", "nope=1", "unknown txt setting 'nope'; txt settings are headers-footers, notes, newline")]
    [InlineData("report.docx", "links=false", "links is a pdf setting; this writes docx")]
    [InlineData("out.md", "images=everywhere", "images='everywhere' is not files, data-uris, placeholders or omit")]
    public void ASettingTheWriterDoesNotTakeIsAUsageError(string output, string setting, string expected)
    {
        WriteInputs();
        ToolRun run = _tool.Run("convert", "report.md", "-o", output, "--set", setting);
        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains(expected, run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void OptimizeEqualsTheLibraryCallByteForByte()
    {
        WritePhotoDocx();
        ToolRun run = _tool.Run("convert", "photo.docx", "-o", "out.pdf", "--optimize", "ebook", "--jpeg-quality", "70", "--image-dpi", "120", "--deterministic", "--verbose");
        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Contains("1 images made smaller", run.Error, StringComparison.Ordinal);

        PdfConvertOptions options = new() { Export = PdfExportOptions.Default with { Optimize = PdfOptimizeOptions.Ebook with { JpegQuality = 70, ImageResolution = 120 } } };
        using PdfDocument expected = PdfConvert.FromFile(_tool.PathOf("photo.docx"), options);
        using MemoryStream bytes = new();
        expected.Save(bytes, PdfSaveOptions.Default with { Deterministic = true });
        Assert.Equal(bytes.ToArray(), File.ReadAllBytes(_tool.PathOf("out.pdf")));
        Assert.True(bytes.Length < new FileInfo(_tool.PathOf("photo.docx")).Length / 2);
    }

    [Theory]
    [InlineData("out.pdf", "--image-dpi", "--image-dpi and --jpeg-quality go with --optimize")]
    [InlineData("out.docx", "--optimize", "--optimize makes PDFs smaller; this writes docx")]
    [InlineData("out.pdf", "--optimize", "--optimize 'tiny' is not lossless, print, ebook or screen")]
    public void OptimizeOptionsOutOfPlaceAreUsageErrors(string output, string option, string expected)
    {
        WritePhotoDocx();
        string value = option == "--image-dpi" ? "150" : output.EndsWith(".pdf", StringComparison.Ordinal) ? "tiny" : "ebook";
        ToolRun run = _tool.Run("convert", "photo.docx", "-o", output, option, value);
        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains(expected, run.Error, StringComparison.Ordinal);
    }

    /// <summary>A DOCX with a 1600 by 1200 JPEG photo shown at 240 by 180 points, 480 dpi.</summary>
    private void WritePhotoDocx()
    {
        using Egami.Raster<Egami.Pixels.Rgb8> photo = Egami.Raster.Create<Egami.Pixels.Rgb8>(1600, 1200);
        Random random = new(7);
        for (int y = 0; y < photo.Height; y++)
        {
            Span<Egami.Pixels.Rgb8> row = photo.Row(y);
            for (int x = 0; x < photo.Width; x++)
            {
                int grain = random.Next(-10, 11);
                row[x] = new Egami.Pixels.Rgb8((byte)Math.Clamp((x / 7) + grain, 0, 255), (byte)Math.Clamp((y / 5) + grain, 0, 255), (byte)Math.Clamp(120 + grain, 0, 255));
            }
        }

        using MemoryStream jpeg = new();
        photo.Save(jpeg, Egami.Formats.Jpeg.JpegFormat.Info, new Egami.Formats.Jpeg.JpegWriterOptions { Quality = 95 });
        Egap.Documents.Document document = new();
        document.AddSection().Body.AddParagraph().AddPicture(new Egap.Documents.ImageData(jpeg.ToArray(), "image/jpeg"), 240, 180);
        Egap.Documents.DocxFormat.Save(document, _tool.PathOf("photo.docx"));
    }

    /// <summary>A DOCX with an embedded 40 by 30 point picture, which has no address of its own.</summary>
    private void WritePictureDocx()
    {
        Egap.Documents.Document document = new();
        Egap.Documents.Paragraph paragraph = document.AddSection().Body.AddParagraph("A picture:");
        paragraph.AddPicture(new Egap.Documents.ImageData(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="), "image/png"), 40, 30);
        Egap.Documents.DocxFormat.Save(document, _tool.PathOf("picture.docx"));
    }

    /// <summary>Three sections, the later two starting on an odd page, saved as DOCX: five laid-out pages, the 2nd and 4th blank.</summary>
    private string OddSections()
    {
        Egap.Documents.Document document = new();
        for (int s = 1; s <= 3; s++)
        {
            Egap.Documents.Section section = document.AddSection();
            if (s > 1)
            {
                section.PageSetup.SectionStart = Egap.Documents.SectionStart.OddPage;
            }

            section.Body.AddParagraph("Chapter " + s);
        }

        Egap.Documents.DocxFormat.Save(document, _tool.PathOf("chapters.docx"));
        return "chapters.docx";
    }

    [Fact]
    public void BlankPagesAndAPageRangeToPdf()
    {
        string docx = OddSections();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", docx, "-o", "all.pdf").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", docx, "-o", "omit.pdf", "--blank-pages", "omit").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", docx, "-o", "last.pdf", "--pages", "3-z", "--blank-pages", "omit").Code);

        using PdfDocument all = PdfDocument.Open(_tool.PathOf("all.pdf"));
        using PdfDocument omit = PdfDocument.Open(_tool.PathOf("omit.pdf"));
        using PdfDocument last = PdfDocument.Open(_tool.PathOf("last.pdf"));
        Assert.Equal(5, all.Pages.Count);
        Assert.Equal(["1", "3", "5"], Enumerable.Range(0, 3).Select(omit.Pages.GetLabel).ToArray());
        Assert.Equal(["3", "5"], Enumerable.Range(0, 2).Select(last.Pages.GetLabel).ToArray());
    }

    [Fact]
    public void AWatermarkAtConvertMeansWhatItMeansInStamp()
    {
        string docx = OddSections();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", docx, "-o", "plain.pdf", "--blank-pages", "omit", "--deterministic").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", docx, "-o", "draft.pdf", "--blank-pages", "omit", "--watermark", "DRAFT", "--opacity", "0.2", "--deterministic").Code);
        Assert.Equal(ExitCodes.Success, _tool.Run("stamp", "plain.pdf", "-o", "stamped.pdf", "--watermark", "DRAFT", "--opacity", "0.2").Code);

        using PdfDocument draft = PdfDocument.Open(_tool.PathOf("draft.pdf"));
        using PdfDocument stamped = PdfDocument.Open(_tool.PathOf("stamped.pdf"));
        Assert.Equal(3, draft.Pages.Count);
        Assert.Equal(draft.Pages[0].GetText().Lines.Select(l => l.Text), stamped.Pages[0].GetText().Lines.Select(l => l.Text));
        Assert.Equal(3, draft.RemoveStamps());
    }

    [Fact]
    public void PageNumbersAtConvertCountTheWrittenPages()
    {
        string docx = OddSections();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", docx, "-o", "out.pdf", "--blank-pages", "omit", "--text", "Sheet {page} of {total-pages}", "--anchor", "top-right").Code);

        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("out.pdf"));
        Assert.Contains("Sheet 3 of 3", string.Join(" ", pdf.Pages[2].GetText().Lines.Select(l => l.Text)), StringComparison.Ordinal);
    }

    [Fact]
    public void AWorkbookTakesPagesAndStamps()
    {
        Egap.Spreadsheets.Workbook book = Egap.Spreadsheets.Workbook.Create();
        Egap.Spreadsheets.Worksheet sheet = book.Worksheets[0];
        sheet.PageSetup.PaperSize = 9;
        for (int r = 0; r < 150; r++)
        {
            sheet[r, 0].Value = "Row " + (r + 1);
        }

        book.Save(_tool.PathOf("rows.xlsx"));
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "rows.xlsx", "-o", "rows.pdf", "--pages", "z", "--watermark", "DRAFT").Code);

        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("rows.pdf"));
        PdfPage page = Assert.Single(pdf.Pages);
        Assert.Contains("Row 150", string.Join(" ", page.GetText().Lines.Select(l => l.Text)), StringComparison.Ordinal);
        Assert.Equal(1, pdf.RemoveStamps());
    }

    [Fact]
    public void ConvertTilesAStamp()
    {
        string docx = OddSections();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", docx, "-o", "tiled.pdf", "--watermark", "DRAFT", "--tile", "1in").Code);

        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("tiled.pdf"));
        Assert.True(pdf.Pages[0].GetContent().Count(o => o.Operator == "Do") > 4);
        Assert.Equal(pdf.Pages.Count, pdf.RemoveStamps());
    }

    [Fact]
    public void WrongPageOptionsAreUsageErrors()
    {
        string docx = OddSections();
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", docx, "-o", "out.pdf", "--blank-pages", "drop").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", docx, "-o", "out.pdf", "--pages", "one").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", docx, "-o", "out.pdf", "--watermark", "A", "--text", "B").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", docx, "-o", "out.md", "--pages", "1").Code);
    }

    private void WriteMessage()
    {
        const string Eml = "From: Ada <ada@example.com>\r\nTo: Bob <bob@example.com>\r\nSubject: Notes\r\nMIME-Version: 1.0\r\n"
            + "Content-Type: multipart/mixed; boundary=XX\r\n\r\n--XX\r\nContent-Type: text/plain\r\n\r\nSee the notes.\r\n"
            + "--XX\r\nContent-Type: text/plain; name=notes.txt\r\nContent-Disposition: attachment; filename=notes.txt\r\n\r\nThe attached notes.\r\n"
            + "--XX\r\nContent-Type: application/zip; name=data.zip\r\nContent-Disposition: attachment; filename=data.zip\r\nContent-Transfer-Encoding: base64\r\n\r\nUEsFBgAAAAAAAAAAAAAAAAAAAAAAAA==\r\n--XX--\r\n";
        _tool.Write("message.eml", Encoding.ASCII.GetBytes(Eml));
    }

    [Fact]
    public void MessageAttachmentsEmbeddedAndDrawn()
    {
        WriteMessage();
        ToolRun run = _tool.Run("convert", "message.eml", "-o", "out.pdf", "--attachments", "embed,draw");
        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Contains("data.zip", run.Error, StringComparison.Ordinal);

        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("out.pdf"));
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Contains("The attached notes.", pdf.Pages[1].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(["data.zip", "notes.txt"], pdf.Attachments.Select(a => a.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void MessageAttachmentsListedByDefault()
    {
        WriteMessage();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "message.eml", "-o", "out.pdf").Code);
        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("out.pdf"));
        Assert.Single(pdf.Pages);
        Assert.Empty(pdf.Attachments);

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "message.eml", "-o", "out.docx", "--attachments", "draw").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "message.eml", "-o", "out.pdf", "--attachments", "print").Code);
    }

    [Fact]
    public void ALetterheadAndAppendedFormEqualTheLibraryCall()
    {
        WriteInputs();
        WritePdfs();
        ToolRun run = _tool.Run("convert", "report.md", "-o", "out.pdf", "--letterhead", "first.pdf,others.pdf", "--append-pdf", "form.pdf#2", "--append-pdf", "form.pdf", "--deterministic");
        Assert.Equal(ExitCodes.Success, run.Code);

        PdfConvertOptions options = new()
        {
            Letterhead = Egap.Documents.PdfLetterhead.FromFiles(_tool.PathOf("first.pdf"), _tool.PathOf("others.pdf")),
            AppendPdfs = [new PdfAppendFile(_tool.PathOf("form.pdf"), new PdfAppendOptions { Pages = PdfPageRange.Parse("2") }), new PdfAppendFile(_tool.PathOf("form.pdf"))],
        };
        using PdfDocument expected = PdfConvert.FromFile(_tool.PathOf("report.md"), options);
        using MemoryStream bytes = new();
        expected.Save(bytes, PdfSaveOptions.Default with { Deterministic = true });
        Assert.Equal(bytes.ToArray(), File.ReadAllBytes(_tool.PathOf("out.pdf")));

        using PdfDocument written = PdfDocument.Open(File.ReadAllBytes(_tool.PathOf("out.pdf")));
        Assert.Equal(4, written.Pages.Count);
        Assert.Contains("LETTER", written.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(new PdfRectangle(0, 0, 300, 500), written.Pages[1].MediaBox);
        Assert.Equal(["city", "name"], written.Form.Select(f => f.FullName));
    }

    [Theory]
    [InlineData("--letterhead", "first.pdf", "-o", "out.docx")]
    [InlineData("--letterhead", "first.pdf,others.pdf,first.pdf", "-o", "out.pdf")]
    [InlineData("--letterhead", "missing.pdf", "-o", "out.pdf")]
    [InlineData("--append-pdf", "form.pdf#x", "-o", "out.pdf")]
    [InlineData("--append-pdf", "form.pdf", "-o", "out.html")]
    public void LetterheadAndAppendOptionsAreChecked(string option, string value, string outputOption, string output)
    {
        WriteInputs();
        WritePdfs();
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "report.md", option, value, outputOption, output).Code);
    }

    /// <summary>first.pdf and others.pdf say LETTER and OTHERS; form.pdf has a 400 × 300 page with field "name" and a 300 × 500 one with "city".</summary>
    private void WritePdfs()
    {
        foreach ((string name, string word) in (ReadOnlySpan<(string, string)>)[("first.pdf", "LETTER"), ("others.pdf", "OTHERS")])
        {
            using PdfDocument paper = PdfDocument.Create();
            PdfReference font = paper.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") });
            PdfPage page = paper.Pages.AddBlank(new PdfRectangle(0, 0, 595, 842));
            page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
            page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes($"BT /F1 20 Tf 20 800 Td ({word}) Tj ET")));
            paper.Save(_tool.PathOf(name));
        }

        using PdfDocument form = PdfDocument.Create();
        form.Pages.AddBlank(new PdfRectangle(0, 0, 400, 300));
        form.Pages.AddBlank(new PdfRectangle(0, 0, 300, 500));
        form.Form.AddTextField("name", 0, new PdfRectangle(50, 100, 250, 130));
        form.Form.AddTextField("city", 1, new PdfRectangle(50, 400, 250, 430));
        form.Save(_tool.PathOf("form.pdf"));
    }

    private void WriteInputs()
    {
        _tool.Write("report.html", Encoding.UTF8.GetBytes(Html));
        _tool.Write("report.md", "# Quarterly report\n\nSales rose by a tenth.\n"u8.ToArray());
        _tool.Write("pixel.png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        Directory.CreateDirectory(_tool.PathOf("assets"));
    }
}
