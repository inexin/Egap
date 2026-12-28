using System.IO.Compression;
using System.Text;

using Egami;
using Egami.Metadata;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>One-line conversions and HTML stamps.</summary>
public sealed class PdfConvertTests : IDisposable
{
    private static readonly PdfConvertOptions Isolated = new()
    {
        Export = new PdfExportOptions { Layout = new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } } },
    };

    private readonly string folder = Path.Combine(Path.GetTempPath(), "egap-convert-" + Guid.NewGuid().ToString("N"));

    public PdfConvertTests()
    {
        Directory.CreateDirectory(folder);
    }

    public void Dispose()
    {
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void ADjVuBookConvertsByItsExtensionOrItsBytes()
    {
        string book = Path.Combine(AppContext.BaseDirectory, "files", "djvu", "book.djvu");
        string unnamed = Path.Combine(folder, "book");
        File.Copy(book, unnamed);

        using PdfDocument byName = PdfConvert.FromFile(book);
        using PdfDocument byBytes = PdfConvert.FromFile(unnamed);

        Assert.Equal(3, byName.Pages.Count);
        Assert.Equal(3, byBytes.Pages.Count);
        Assert.Contains("hidden", byName.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(144, byName.Pages[0].MediaBox.Right, 3);                      // the page's own size, not a page size
    }

    [Theory]
    [InlineData("job.ps", "")]
    [InlineData("job.eps", "")]
    [InlineData("job", "")]
    [InlineData("job.prn", "\u001b%-12345X@PJL JOB\r\n@PJL ENTER LANGUAGE=POSTSCRIPT\r\n")]
    [InlineData("job.bin", "\u0004")]
    public void PostScriptConvertsByItsExtensionOrItsBytes(string name, string before)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, before + "%!PS-Adobe-3.0\n<< /PageSize [200 100] >> setpagedevice 1 1 3 { 10 mul 10 moveto /Helvetica findfont 12 scalefont setfont (Page) show showpage } for\n", System.Text.Encoding.Latin1);

        using PdfDocument all = PdfConvert.FromFile(path);
        Assert.Equal(3, all.Pages.Count);
        Assert.Equal((200.0, 100.0), (all.Pages[0].MediaBox.Right, all.Pages[0].MediaBox.Top));
        Assert.Contains("Page", all.Pages[2].ExtractText(), StringComparison.Ordinal);

        using PdfDocument some = PdfConvert.FromFile(path, new PdfConvertOptions { PostScript = new PdfPostScriptOptions { Pages = PdfPageRange.Parse("2-3") } });
        Assert.Equal(2, some.Pages.Count);
        using PdfDocument exported = PdfConvert.FromFile(path, new PdfConvertOptions
        {
            Conformance = PdfAConformance.PdfA2b,
            Export = Isolated.Export! with { Pages = PdfPageRange.Parse("1"), Stamps = [PdfStamp.Text("DRAFT")] },
        });
        Assert.Contains("DRAFT", Assert.Single(exported.Pages).ExtractText(), StringComparison.Ordinal);
        Assert.True(PdfAConverter.Check(exported, PdfAConformance.PdfA2b).Succeeded);
    }

    [Fact]
    public void PostScriptThatShowsNoPageIsAnError()
    {
        string path = Path.Combine(folder, "none.ps");
        File.WriteAllText(path, "%!PS\nnosuchoperator\n");
        Assert.Contains("undefined", Assert.Throws<DocumentException>(() => PdfConvert.FromFile(path)).Message, StringComparison.Ordinal);
        File.WriteAllText(path, "%!PS\n{} loop\n");
        Assert.Throws<DocumentLimitException>(() => PdfConvert.FromFile(path, new PdfConvertOptions { PostScript = new PdfPostScriptOptions { MaxSteps = 1000 } }));
        File.WriteAllText(path, "%!PS\n1 pop\n");
        Assert.Throws<DocumentException>(() => PdfConvert.FromFile(path));
    }

    /// <summary>A package of two 2 by 1 inch pages, each a red square; OpenXPS when asked.</summary>
    private static byte[] Xps(bool openXps = false, string fill = "#FF0000")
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

    [Theory]
    [InlineData("pages.xps", false)]
    [InlineData("pages.oxps", true)]
    [InlineData("pages", true)]
    [InlineData("pages.docx", false)]
    [InlineData("pages.zip", true)]
    public void XpsConvertsByItsExtensionOrItsContent(string name, bool openXps)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, Xps(openXps));

        using PdfDocument all = PdfConvert.FromFile(path);
        Assert.Equal(2, all.Pages.Count);
        Assert.Equal((144.0, 72.0), (all.Pages[0].MediaBox.Right, all.Pages[0].MediaBox.Top));

        using PdfDocument some = PdfConvert.FromFile(path, new PdfConvertOptions { Xps = new PdfXpsOptions { Pages = PdfPageRange.Parse("2") } });
        Assert.Single(some.Pages);
        using PdfDocument exported = PdfConvert.FromFile(path, new PdfConvertOptions
        {
            PageSize = PdfPageSize.A4,                                             // an XPS page keeps its own size
            Conformance = PdfAConformance.PdfA2b,
            Export = Isolated.Export! with { Pages = PdfPageRange.Parse("1"), Stamps = [PdfStamp.Text("DRAFT")] },
        });
        Assert.Equal(144, Assert.Single(exported.Pages).MediaBox.Right);
        Assert.Contains("DRAFT", exported.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.True(PdfAConverter.Check(exported, PdfAConformance.PdfA2b).Succeeded);
    }

    [Fact]
    public void APackageWithoutAFixedDocumentSequenceIsNotTakenForXps()
    {
        string path = Path.Combine(folder, "letter.bin");
        Document word = new();
        word.AddSection().Body.AddParagraph("From Word");
        DocxFormat.Save(word, path);

        Assert.False(PdfConvert.IsXps(path));
        File.WriteAllText(path, "PK\u0003\u0004 and then nothing of a package");
        Assert.False(PdfConvert.IsXps(path));
        Assert.False(PdfConvert.IsXps(Path.Combine(folder, "missing")));
    }

    [Fact]
    public void DocxAndImageFilesConvert()
    {
        Document word = new();
        word.AddSection().Body.AddParagraph("From Word");
        string docx = Path.Combine(folder, "letter.docx");
        DocxFormat.Save(word, docx);
        string png = Path.Combine(folder, "scan.png");
        File.WriteAllBytes(png, Png());

        using PdfDocument fromWord = Reopen(PdfConvert.FromFile(docx, Isolated with { Conformance = PdfAConformance.PdfA2b }));
        Assert.Contains("From Word", fromWord.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(PdfAConformance.PdfA2b, fromWord.Conformance);

        using PdfDocument fromImage = PdfConvert.FromFile(png, Isolated with { PageSize = PdfPageSize.A4 });
        Assert.Equal(PdfPageSize.A4.Width, fromImage.Pages[0].MediaBox.Right, 1);
        using PdfDocument fromImages = PdfConvert.FromImages([png, png]);
        Assert.Equal(2, fromImages.Pages.Count);
    }

    [Fact]
    public void AGeoTiffKeepsItsCoordinatesUnlessTurnedOff()
    {
        string tif = Path.Combine(folder, "map.tif");
        using (Raster<Rgb8> map = Raster.Create<Rgb8>(8, 8, new Rgb8(0, 128, 0)))
        {
            map.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 10, -10), GeoCrs.FromEpsg(32632));
            map.Save(tif);
        }

        using PdfDocument kept = PdfConvert.FromFile(tif);
        Assert.Equal(32632, Assert.Single(kept.Pages[0].GeoViewports).Epsg);
        using PdfDocument dropped = PdfConvert.FromFile(tif, new PdfConvertOptions { KeepGeoReference = false });
        Assert.Empty(dropped.Pages[0].GeoViewports);
    }

    [Fact]
    public void HtmlBandsAndFilesNameTheHtmlPackageWhenItIsMissing()
    {
        Document word = new();
        word.AddSection().Body.AddParagraph("From Word");
        string docx = Path.Combine(folder, "banded.docx");
        DocxFormat.Save(word, docx);
        string html = Path.Combine(folder, "page.html");
        File.WriteAllText(html, "<p>x</p>");

        NotSupportedException band = Assert.Throws<NotSupportedException>(() => PdfConvert.FromFile(docx, Isolated with { Header = PageBand.Html("<b>Head</b>") }));
        NotSupportedException file = Assert.Throws<NotSupportedException>(() => PdfConvert.FromFile(html, Isolated));

        Assert.Contains("HtmlFormat.Register()", band.Message, StringComparison.Ordinal);
        Assert.Contains("Egap.Documents.Html", file.Message, StringComparison.Ordinal);
    }

    private static PdfDocument Reopen(PdfDocument pdf)
    {
        using (pdf)
        {
            using MemoryStream saved = new();
            pdf.Save(saved);
            return PdfDocument.Open(saved.ToArray());
        }
    }

    private static byte[] Png()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8, new Rgb8(0, 128, 0));
        using MemoryStream png = new();
        raster.Save(png, "png");
        return png.ToArray();
    }

    [Fact]
    public void ATextFooterIsPutInEverySection()
    {
        Document word = new();
        word.AddSection().Body.AddParagraph("First");
        word.AddSection().Body.AddParagraph("Second");
        word.AddSection().Body.AddParagraph("Third");

        using PdfDocument pdf = Reopen(PdfConvert.FromDocument(word, Isolated with { Footer = PageBand.Text(center: "Page {page} of {total-pages}") }));

        Assert.Equal(3, pdf.Pages.Count);
        for (int i = 0; i < 3; i++)
        {
            Assert.Contains($"Page {i + 1} of 3", pdf.Pages[i].ExtractText(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(TableOfContentsMode.WithPageNumbers)]
    [InlineData(TableOfContentsMode.WithoutPageNumbers)]
    public void ATableOfContentsAtTheStartLeavesTheFirstHeadingAHeading(TableOfContentsMode mode)
    {
        Document word = new();
        Body body = word.AddSection().Body;
        body.AddParagraph("Report").Style = (ParagraphStyle)word.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        body.AddParagraph("Text");
        body.AddParagraph("Second").Style = (ParagraphStyle)word.Styles.AddBuiltIn(BuiltInStyle.Heading1);

        using PdfDocument pdf = Reopen(PdfConvert.FromDocument(word, Isolated with { TableOfContents = mode }));

        Assert.Equal(["Report", "Second"], pdf.Outline.Children.Select(i => i.Title));
    }

    [Fact]
    public void ShapesInTextBoxesAreTaggedOnce()
    {
        Document word = new();
        Paragraph paragraph = word.AddSection().Body.AddParagraph("Outer");
        for (int depth = 0; depth < 12; depth++)
        {
            Shape shape = paragraph.Inlines.Add(new Shape(word, ShapeKind.Rectangle, 300, 300));
            paragraph = shape.AddTextBox().AddParagraph("Inner");
        }

        using PdfDocument pdf = word.ToPdf(new PdfExportOptions { Tagged = true, Layout = Isolated.Export!.Layout });

        Assert.Equal(12, pdf.Structure.Root!.DescendantsAndSelf().Count(e => e.Type == new PdfStructureType("Div")));
    }

    [Theory]
    [InlineData("a\0.png")]
    [InlineData("\0")]
    public void APathThatNoFileCanHaveReadsAsNoFile(string path)
    {
        Assert.Null(PdfConvert.ReadInside(folder, path));
    }

    [Theory]
    [InlineData(@"\\server.invalid\share\a~1.png")]
    [InlineData("//server.invalid/share/a~1.png")]
    [InlineData(@"\/server.invalid\share\a~1.png")]
    [InlineData(@"/\server.invalid\share\a~1.png")]
    public void ALinkToAnotherShareIsRefusedAsWritten(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has shares.");
        List<string> asked = [];
        string Ask(string joined)
        {
            asked.Add(joined);
            return joined;
        }

        Assert.Null(PdfConvert.FullPathIn(folder, path, Ask));
        Assert.Null(FieldIncludes.PathUnder(Path.TrimEndingDirectorySeparator(folder), path, Ask));
        Assert.Empty(asked);
    }

    [Fact]
    public void ALinkInsideTheFoldersOwnShareIsFollowed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has shares.");

        Assert.Equal(@"\\server.invalid\share\docs\a.png", PdfConvert.FullPathIn(@"\\server.invalid\share\docs", "a.png", joined => joined));
        Assert.Equal(@"//server.invalid/share/docs/a.png", PdfConvert.FullPathIn(@"\\server.invalid\share\docs", "//server.invalid/share/docs/a.png", joined => joined));
    }
}
