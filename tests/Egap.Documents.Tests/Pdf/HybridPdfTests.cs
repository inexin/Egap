using Egami;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Pdf.Optimizing;

namespace Egap.Documents.Tests.Pdf;

/// <summary>Hybrid PDFs: a DOCX of the document embedded as the PDF's source, and read back instead of the pages.</summary>
public sealed class HybridPdfTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static Document Sample()
    {
        Document document = new();
        document.Properties.Title = "Quarterly report";
        document.Properties.SetCustom("Origin", "model");
        Body body = document.AddSection().Body;
        Paragraph heading = body.AddParagraph("Quarterly report");
        heading.Style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        Run bold = body.AddParagraph("Sales rose by ").AddRun("a tenth");
        bold.Format.Bold = true;
        return document;
    }

    private static byte[] Export(Document document, PdfExportOptions options)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, options with { Layout = Isolated });
        return stream.ToArray();
    }

    [Fact]
    public void TheSourceIsAnAssociatedDocxFile()
    {
        using PdfDocument pdf = PdfDocument.Open(Export(Sample(), new PdfExportOptions { EmbedSource = true }));

        PdfAttachment source = Assert.Single(pdf.Attachments);
        Assert.Equal("Quarterly report.docx", source.Name);
        Assert.Equal("Source", source.Relationship);
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", source.MimeType);
        Assert.Single(pdf.Catalog.Get<PdfArray>("AF")!);
        Assert.Equal(DocumentFormatKind.Docx, Document.Identify(new MemoryStream(source.GetBytes()!)));
    }

    [Fact]
    public void LoadingAHybridPdfGivesTheDocumentBack()
    {
        List<PdfToDocumentWarning> warnings = [];
        Document back = Document.LoadPdf(new MemoryStream(Export(Sample(), new PdfExportOptions { EmbedSource = true })), new PdfToDocumentOptions { OnWarning = warnings.Add });

        Paragraph[] paragraphs = [.. back.Sections[0].Body.Paragraphs];
        Assert.Equal("model", back.Properties.GetCustom("Origin"));
        Assert.Equal("Heading1", paragraphs[0].Style!.Id);
        Assert.True(paragraphs[1].Runs.Last().Format.Bold);
        Assert.Empty(warnings);
    }

    [Fact]
    public void IgnoreAnalysesThePages()
    {
        Document back = Document.LoadPdf(new MemoryStream(Export(Sample(), new PdfExportOptions { EmbedSource = true })), new PdfToDocumentOptions { EmbeddedSource = EmbeddedSourceMode.Ignore });

        Assert.Contains("Sales rose", string.Concat(back.Descendants<Run>().Select(r => r.Text)), StringComparison.Ordinal);
        Assert.Null(back.Properties.GetCustom("Origin"));
    }

    [Fact]
    public void APdfChangedAfterExportIsAnalysedWithAWarning()
    {
        byte[] hybrid = Export(Sample(), new PdfExportOptions { EmbedSource = true });
        using MemoryStream edited = new();
        using (PdfDocument pdf = PdfDocument.Open(hybrid))
        {
            pdf.Metadata.Title = "Edited";
            pdf.Save(edited, PdfSaveOptions.Default with { Mode = PdfSaveMode.Incremental });
        }

        List<PdfToDocumentWarning> warnings = [];
        Document back = Document.LoadPdf(new MemoryStream(edited.ToArray()), new PdfToDocumentOptions { OnWarning = warnings.Add });

        PdfToDocumentWarning warning = Assert.Single(warnings, w => w.Kind == PdfToDocumentWarningKind.EmbeddedSourceSkipped);
        Assert.Contains("changed or signed", warning.Message, StringComparison.Ordinal);
        Assert.Null(back.Properties.GetCustom("Origin"));
        Assert.Throws<DocumentException>(() => Document.LoadPdf(new MemoryStream(edited.ToArray()), new PdfToDocumentOptions { EmbeddedSource = EmbeddedSourceMode.Require }));
    }

    [Fact]
    public void ASourceSomeoneElseAttachedIsNotTrusted()
    {
        using MemoryStream crafted = new();
        using (PdfDocument pdf = PdfDocument.Open(Export(Sample(), new PdfExportOptions())))
        {
            using MemoryStream other = new();
            Document different = new();
            different.AddSection().Body.AddParagraph("Something else entirely");
            DocxFormat.Save(different, other);
            pdf.Attachments.Add("report.docx", other.ToArray(), PdfAttachmentRelationship.Source, "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
            pdf.Save(crafted, PdfSaveOptions.Default with { Mode = PdfSaveMode.Rewrite });
        }

        List<PdfToDocumentWarning> warnings = [];
        Document back = Document.LoadPdf(new MemoryStream(crafted.ToArray()), new PdfToDocumentOptions { OnWarning = warnings.Add });

        Assert.Contains(warnings, w => w.Kind == PdfToDocumentWarningKind.EmbeddedSourceSkipped && w.Message.Contains("not embedded by Egap", StringComparison.Ordinal));
        Assert.DoesNotContain("Something else", string.Concat(back.Descendants<Run>().Select(r => r.Text)), StringComparison.Ordinal);
    }

    [Fact]
    public void RequireThrowsWithoutASource()
    {
        Assert.Throws<DocumentException>(() => Document.LoadPdf(new MemoryStream(Export(Sample(), new PdfExportOptions())), new PdfToDocumentOptions { EmbeddedSource = EmbeddedSourceMode.Require }));
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1b)]
    [InlineData(PdfAConformance.PdfA2b)]
    [InlineData(PdfAConformance.PdfA2u)]
    public void PdfA1And2Refuse(PdfAConformance conformance)
    {
        ArgumentException e = Assert.Throws<ArgumentException>(() => Export(Sample(), new PdfExportOptions { EmbedSource = true, Conformance = conformance }));
        Assert.Contains("PDF/A-3", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfA3Allows()
    {
        Document document = Sample();
        document.Styles.DefaultRunFormat.Language = "en-US";
        using PdfDocument pdf = PdfDocument.Open(Export(document, new PdfExportOptions { EmbedSource = true, Conformance = PdfAConformance.PdfA3b }));

        PdfAReport report = PdfAConverter.Check(pdf, PdfAConformance.PdfA3b);
        Assert.True(report.Succeeded, string.Join("\n", report.Unmet.Select(i => i.Clause + " " + i.Description)));
    }

    [Fact]
    public void ConvertOptionsEmbedToo()
    {
        string path = Path.Combine(Path.GetTempPath(), "egap-hybrid-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "# Title\n\nText.");
        try
        {
            using PdfDocument pdf = PdfConvert.FromFile(path, new PdfConvertOptions { EmbedSource = true });
            Assert.Equal("Source", Assert.Single(pdf.Attachments).Relationship);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Document TwoPages()
    {
        Document document = Sample();
        Paragraph second = document.Sections[0].Body.AddParagraph("Second page SECRET");
        second.Format.PageBreakBefore = true;
        return document;
    }

    private static void AssertSkipped(PdfDocument pdf, PdfSaveMode mode = PdfSaveMode.Rewrite)
    {
        using MemoryStream saved = new();
        pdf.Save(saved, PdfSaveOptions.Default with { Mode = mode });
        List<PdfToDocumentWarning> warnings = [];
        Document back = Document.LoadPdf(new MemoryStream(saved.ToArray()), new PdfToDocumentOptions { OnWarning = warnings.Add });

        Assert.Contains(warnings, w => w.Kind == PdfToDocumentWarningKind.EmbeddedSourceSkipped);
        Assert.Null(back.Properties.GetCustom("Origin"));
    }

    private static void AssertUsed(byte[] file)
    {
        List<PdfToDocumentWarning> warnings = [];
        Document back = Document.LoadPdf(new MemoryStream(file), new PdfToDocumentOptions { OnWarning = warnings.Add });

        Assert.Empty(warnings);
        Assert.Equal("model", back.Properties.GetCustom("Origin"));
    }

    /// <summary>The file as Egap 2.4.0 wrote it: without the record of the pages.</summary>
    private static byte[] AsWrittenBefore(Document document)
    {
        using PdfDocument pdf = document.ToPdf(new PdfExportOptions { EmbedSource = true, Layout = Isolated });
        Assert.Single(pdf.Attachments).FileSpecification.Remove("EgapPages");
        using MemoryStream saved = new();
        pdf.Save(saved);
        return saved.ToArray();
    }

    [Theory]
    [InlineData(PdfAConformance.None)]
    [InlineData(PdfAConformance.PdfA3a)]
    [InlineData(PdfAConformance.PdfA4f)]
    public void AnUnchangedHybridPdfGivesTheSourceHoweverItWasSaved(PdfAConformance conformance)
    {
        Document document = TwoPages();
        document.Styles.DefaultRunFormat.Language = "en-US";
        using (Egami.Raster<Egami.Pixels.Rgba8> raster = Egami.Raster.Create(40, 30, new Egami.Pixels.Rgba8(200, 30, 30, 128)))
        {
            using MemoryStream png = new();
            raster.Save(png, "png");
            new DocumentBuilder(document).InsertImage(new ImageData(png.ToArray(), "image/png"), 40, 30).Description = "A red square";
        }

        PdfExportOptions options = new() { EmbedSource = true, Conformance = conformance };

        AssertUsed(Export(document, options));
        AssertUsed(Export(document, options with { Optimize = new PdfOptimizeOptions() }));
        AssertUsed(Export(document, options with { Save = PdfSaveOptions.Default with { Linearize = true } }));
        AssertUsed(Export(document, options with { UniversalAccessibility = conformance == PdfAConformance.PdfA3a }));
        if (conformance == PdfAConformance.None)
        {
            AssertUsed(Export(document, options with { Save = PdfSaveOptions.Default with { Compression = PdfCompression.Compact } }));
            AssertUsed(Export(document, options with { Save = PdfSaveOptions.Default with { Compression = PdfCompression.None } }));
            AssertUsed(Export(document, options with { Save = PdfSaveOptions.Default with { Deterministic = true } }));
            AssertUsed(Export(document, options with { Save = PdfSaveOptions.Default with { Encryption = PdfEncryption.Aes256("", "owner") } }));
        }
    }

    [Fact]
    public void AHybridPdfIsMadeWithoutDecodingThePicturesItHolds()
    {
        // A picture the placed page holds but does not draw, in a filter nothing decodes.
        string path = Path.Combine(Path.GetTempPath(), "egap-hybrid-" + Guid.NewGuid().ToString("N") + ".pdf");
        using (PdfDocument source = PdfDocument.Create())
        {
            PdfPage page = source.Pages.AddBlank(new PdfRectangle(0, 0, 200, 200));
            PdfStream picture = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Image"),
                ["Width"] = new PdfInteger(1),
                ["Height"] = new PdfInteger(1),
                ["Filter"] = PdfName.Get("UnknownDecode"),
            });
            picture.SetEncodedBytes([1, 2, 3]);
            PdfStream content = new();
            content.SetDecodedBytes("q Q"u8);
            page.Dictionary["Resources"] = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im0"] = source.Objects.Add(picture) } };
            page.Dictionary["Contents"] = source.Objects.Add(content);
            source.Save(path);
        }

        try
        {
            Document document = Sample();
            new DocumentBuilder(document).AppendPdf(path);

            AssertUsed(Export(document, new PdfExportOptions { EmbedSource = true }));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AnUnchangedPdfOfAnEarlierVersionStillGivesTheSource()
    {
        AssertUsed(AsWrittenBefore(TwoPages()));
    }

    [Fact]
    public void APageRemovedBeforeTheFirstSaveLeavesTheSourceUnused()
    {
        using PdfDocument pdf = TwoPages().ToPdf(new PdfExportOptions { EmbedSource = true, Layout = Isolated });
        pdf.Pages.RemoveAt(1);

        AssertSkipped(pdf);
    }

    [Fact]
    public void TextRedactedBeforeTheFirstSaveLeavesNoSourceToUse()
    {
        using PdfDocument pdf = TwoPages().ToPdf(new PdfExportOptions { EmbedSource = true, Layout = Isolated });
        pdf.Pages[1].Annotations.Add(new PdfRedactAnnotation(pdf.Pages[1].CropBox));
        pdf.ApplyRedactions();

        using MemoryStream saved = new();
        pdf.Save(saved);
        List<PdfToDocumentWarning> warnings = [];
        Document back = Document.LoadPdf(new MemoryStream(saved.ToArray()), new PdfToDocumentOptions { OnWarning = warnings.Add });

        // The redaction took the copy out, so there is none to warn about.
        Assert.Empty(warnings);
        Assert.Null(back.Properties.GetCustom("Origin"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APdfRewrittenAfterAnEditLeavesTheSourceUnused(bool before)
    {
        byte[] hybrid = before ? AsWrittenBefore(TwoPages()) : Export(TwoPages(), new PdfExportOptions { EmbedSource = true });
        using PdfDocument pdf = PdfDocument.Open(hybrid);
        pdf.Pages.RemoveAt(1);

        AssertSkipped(pdf);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PagesImportedIntoANewPdfLeaveTheSourceUnused(bool before)
    {
        byte[] hybrid = before ? AsWrittenBefore(Sample()) : Export(Sample(), new PdfExportOptions { EmbedSource = true });
        using PdfDocument first = PdfDocument.Open(hybrid);
        using PdfDocument other = PdfDocument.Open(Export(TwoPages(), new PdfExportOptions()));
        using PdfDocument merged = PdfDocument.Create();
        merged.Pages.Import(first);
        merged.Pages.Import(other);

        AssertSkipped(merged);
    }
}
