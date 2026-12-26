using Egami;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Documents.XslFo;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>What an export and a conversion keep: the file in place, the caller's document, links, attachments and tags.</summary>
public sealed class PdfExportFidelityTests : IDisposable
{
    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    private readonly string folder = Path.Combine(Path.GetTempPath(), "egap-export-" + Guid.NewGuid().ToString("N"));

    public PdfExportFidelityTests()
    {
        Directory.CreateDirectory(folder);
    }

    public void Dispose()
    {
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void ConvertingWithOptionsLeavesTheDocumentAsItWas()
    {
        Document document = new();
        Section section = document.AddSection();
        section.Body.AddParagraph("Heading").Format.OutlineLevel = 0;
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("Own header");
        double? width = section.PageSetup.PageWidth;
        PdfConvertOptions options = new()
        {
            PageSize = PdfPageSize.A5,
            Header = PageBand.Text(center: "Set on conversion"),
            TableOfContents = TableOfContentsMode.WithPageNumbers,
            Export = new PdfExportOptions { Layout = Isolated },
        };

        using PdfDocument pdf = Saved(PdfConvert.FromDocument(document, options));

        Assert.Contains("Set on conversion", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(width, section.PageSetup.PageWidth);
        Assert.Single(section.Body.Blocks);
        Assert.Equal("Own header", section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).GetText().Trim());
    }

    [Fact]
    public void ACopyConvertedKeepsTheRolesItWasReadWith()
    {
        Document document = XslFoFormat.Parse("""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="page"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="page"><fo:flow flow-name="xsl-region-body"><fo:block role="H2">Chapter</fo:block></fo:flow></fo:page-sequence>
            </fo:root>
            """);

        using PdfDocument pdf = Saved(PdfConvert.FromDocument(document, new PdfConvertOptions { PageSize = PdfPageSize.A5, Tagged = true, Export = new PdfExportOptions { Layout = Isolated } }));

        Assert.Contains("H2", Types(pdf));
    }

    [Fact]
    public async Task AFailedAsyncSaveLeavesTheFileThatWasThere()
    {
        string path = Path.Combine(folder, "report.pdf");
        File.WriteAllText(path, "what was there");
        Document document = new();
        document.AddSection().Body.AddParagraph("New");

        await Assert.ThrowsAnyAsync<Exception>(() => document.SaveAsPdfAsync(path,
            new PdfExportOptions { Layout = Isolated, Save = new PdfSaveOptions { Linearize = true, Encryption = PdfEncryption.Aes256("a", "b") } }, TestContext.Current.CancellationToken));

        Assert.Equal("what was there", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(folder));
    }

    [Theory]
    [InlineData("HYPERLINK \"\\\\\\\\server\\\\share\\\\plan.docx\"", "\\\\server\\share\\plan.docx", null)]
    [InlineData("HYPERLINK \"C:\\\\dir\\\\f.docx\" \\l \"part\"", "C:\\dir\\f.docx", "part")]
    [InlineData("HYPERLINK https://example.com/ \\o \"a tip\"", "https://example.com/", null)]
    [InlineData("HYPERLINK \\l \"part\"", null, "part")]
    public void AHyperlinkFieldGivesItsAddressAsWritten(string code, string? address, string? anchor)
    {
        Assert.Equal((address, anchor), PdfExporter.ParseHyperlink(code));
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA3a)]
    [InlineData(PdfAConformance.PdfA3b)]
    public void AttachmentsGoIntoEveryPdfA3Level(PdfAConformance level)
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("With a file.");
        document.Properties.Title = "Files";
        document.Styles.DefaultRunFormat.Language = "en-US";
        document.Attachments.Add(new DocumentAttachment("data.csv", "a;b"u8.ToArray()) { ContentType = "text/csv" });

        using PdfDocument pdf = Reopen(document, new PdfExportOptions { Conformance = level });

        Assert.Equal("data.csv", Assert.Single(pdf.Attachments).Name);
    }

    [Fact]
    public void ANumberedHeadingIsTaggedAsAHeading()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        List list = document.Lists.AddNumbered();
        Paragraph heading = body.AddParagraph("Introduction");
        heading.Format.OutlineLevel = 0;
        heading.SetList(list);
        body.AddParagraph("first item").SetList(list, 1);

        using PdfDocument pdf = Reopen(document, new PdfExportOptions { Tagged = true });

        Assert.Equal(["H1", "L"], Assert.IsType<PdfStructureElement>(pdf.Structure.Root).Elements.Select(e => e.Type.Name));
    }

    [Fact]
    public void MergedAndHeaderCellsSayWhatTheyCover()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(3, 3);
        table.Rows[0].Format.IsHeader = true;
        table.Rows[0].Cells[0].Format.GridSpan = 2;
        table.Rows[0].Cells[1].Remove();
        table.Rows[1].Cells[0].Format.VerticalMerge = VerticalMerge.Restart;
        table.Rows[2].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;
        foreach (Cell cell in table.Rows.SelectMany(r => r.Cells))
        {
            cell.Paragraphs.First().AddRun("x");
        }

        using PdfDocument pdf = Reopen(document, new PdfExportOptions { Tagged = true });

        PdfStructureElement[] rows = [.. Assert.IsType<PdfStructureElement>(pdf.Structure.Root).DescendantsAndSelf().Where(e => e.Type == PdfStructureType.TR)];
        Assert.Equal([2, 3, 2], rows.Select(r => r.Elements.Count()));
        PdfStructureElement[] head = [.. rows[0].Elements];
        Assert.Equal(2, Entry(head[0], "ColSpan").Get<PdfInteger>("ColSpan")!.Value);
        Assert.All(head, h => Assert.Equal("Column", Entry(h, "Scope").GetName("Scope")?.Value));
        Assert.Equal(2, Entry(rows[1].Elements.First(), "RowSpan").Get<PdfInteger>("RowSpan")!.Value);
    }

    [Fact]
    public void ASourceIsEmbeddedOnlyWithEveryPage()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("First page");
        body.AddParagraph("Second page").Format.PageBreakBefore = true;
        PdfExportOptions options = new() { EmbedSource = true, Pages = PdfPageRange.Parse("1") };

        Assert.Throws<ArgumentException>(() => Reopen(document, options));
        Assert.Throws<ArgumentException>(() => PdfConvert.FromDocument(document, new PdfConvertOptions { EmbedSource = true, Export = options with { EmbedSource = false, Layout = Isolated } }));
        using PdfDocument pdf = Reopen(document, options with { Pages = PdfPageRange.Parse("2,1") });
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Single(pdf.Attachments);
    }

    [Fact]
    public void PagesFromPicturesGetWhatTheExportAsksFor()
    {
        using MemoryStream picture = new();
        using (Raster<Rgba8> raster = Raster.Create<Rgba8>(20, 10, new Rgba8(200, 30, 30, 255)))
        {
            raster.Save(picture, "png");
        }

        string[] paths = [Path.Combine(folder, "a.png"), Path.Combine(folder, "b.png")];
        Array.ForEach(paths, p => File.WriteAllBytes(p, picture.ToArray()));

        using PdfDocument pdf = Saved(PdfConvert.FromImages(paths, new PdfConvertOptions
        {
            Conformance = PdfAConformance.PdfA2b,
            Export = new PdfExportOptions { Layout = Isolated, Pages = PdfPageRange.Parse("2"), Stamps = [PdfStamp.Text("DRAFT")] },
        }));

        Assert.Equal(PdfAConformance.PdfA2b, pdf.Conformance);
        Assert.Contains("DRAFT", Assert.Single(pdf.Pages).ExtractText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("notes.txt")]
    public void ATextThatStartsLikeABitmapIsReadAsText(string name)
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, "BMW,3\nBMI,21\n");

        using PdfDocument pdf = Saved(PdfConvert.FromFile(path, new PdfConvertOptions { Export = new PdfExportOptions { Layout = Isolated } }));

        Assert.Contains("BMW", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task TheCommentPaneStaysQuickOverManyRepliedComments()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 2000; i++)
        {
            Paragraph paragraph = body.AddParagraph("A line of the document that carries a comment.");
            if (i % 5 == 0)
            {
                Comment comment = new(document, "Ann", DateTimeOffset.UnixEpoch);
                comment.AddParagraph("Is this right?");
                paragraph.Inlines.Add(comment);
                comment.AddReply("Ben", "Yes.", DateTimeOffset.UnixEpoch);
            }
        }

        Task export = Task.Run(() => document.SaveAsPdf(new MemoryStream(), new PdfExportOptions { Comments = PdfCommentMode.Margin, Layout = Isolated }), TestContext.Current.CancellationToken);

        await export.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
    }

    private static PdfDocument Reopen(Document document, PdfExportOptions options)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, options with { Layout = Isolated });
        return PdfDocument.Open(stream.ToArray());
    }

    /// <summary>The converted PDF as it is read back: its fonts are written when it is saved.</summary>
    private static PdfDocument Saved(PdfDocument converted)
    {
        using (converted)
        {
            using MemoryStream stream = new();
            converted.Save(stream);
            return PdfDocument.Open(stream.ToArray());
        }
    }

    private static IEnumerable<string> Types(PdfDocument pdf)
    {
        return Assert.IsType<PdfStructureElement>(pdf.Structure.Root).DescendantsAndSelf().Select(e => e.Type.Name);
    }

    private static PdfDictionary Entry(PdfStructureElement element, string key)
    {
        return element.Attributes.Single(a => a.Get(key) is not null);
    }
}
