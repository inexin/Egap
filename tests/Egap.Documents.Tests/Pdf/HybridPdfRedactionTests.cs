using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>Redacting a hybrid PDF takes its embedded source copy out of the file.</summary>
public sealed class HybridPdfRedactionTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static Document Sample()
    {
        Document document = new();
        document.Properties.Title = "Report";
        document.Styles.DefaultRunFormat.Language = "en-US";
        document.AddSection().Body.AddParagraph("The code is SECRET today");
        return document;
    }

    private static byte[] Export(PdfAConformance conformance = PdfAConformance.None, bool formFields = false)
    {
        Document document = Sample();
        if (formFields)
        {
            InlineContentControl control = new(document);
            control.Properties.Kind = ContentControlKind.PlainText;
            control.Properties.Tag = "city";
            control.AddRun("Oslo");
            document.Sections[0].Body.AddParagraph("City: ").Inlines.Add(control);
        }

        using MemoryStream stream = new();
        document.SaveAsPdf(stream, new PdfExportOptions { EmbedSource = true, Conformance = conformance, FormFields = formFields, Layout = Isolated });
        return stream.ToArray();
    }

    /// <summary>The copy's data as the file stores it.</summary>
    private static byte[] CopyData(PdfDocument pdf)
    {
        PdfAttachment copy = Assert.Single(pdf.Attachments, a => a.FileSpecification.Get("EgapSource") is not null);
        return copy.FileSpecification.Get<PdfDictionary>("EF")!.Get<PdfStream>("F")!.GetEncodedBytes();
    }

    private static byte[] Save(PdfDocument pdf, PdfSaveMode mode = PdfSaveMode.Incremental)
    {
        using MemoryStream saved = new();
        pdf.Save(saved, PdfSaveOptions.Default with { Mode = mode });
        return saved.ToArray();
    }

    private static void AssertGone(byte[] saved, byte[] data)
    {
        Assert.Equal(-1, saved.AsSpan().IndexOf(data));
        using PdfDocument pdf = PdfDocument.Open(saved);
        Assert.DoesNotContain(pdf.Attachments, a => a.FileSpecification.Get("EgapSource") is not null);
        PdfArray? associated = pdf.Catalog.Get<PdfArray>("AF");
        for (int i = 0; i < (associated?.Count ?? 0); i++)
        {
            Assert.Null(Assert.IsType<PdfDictionary>(associated!.Get(i)).Get("EgapSource"));
        }
    }

    [Theory]
    [InlineData(PdfAConformance.None)]
    [InlineData(PdfAConformance.PdfA3b)]
    public void RedactedTextTakesTheSourceCopyOutOfTheSavedFile(PdfAConformance conformance)
    {
        using PdfDocument pdf = PdfDocument.Open(Export(conformance));
        byte[] data = CopyData(pdf);
        pdf.Attachments.Add("notes.txt", "Kept"u8.ToArray());

        Assert.NotEqual(0, pdf.RedactText("SECRET").Glyphs);
        byte[] saved = Save(pdf);

        AssertGone(saved, data);
        using PdfDocument after = PdfDocument.Open(saved);
        Assert.Equal("Kept"u8.ToArray(), Assert.Single(after.Attachments).GetBytes());
    }

    [Theory]
    [InlineData(PdfAConformance.None)]
    [InlineData(PdfAConformance.PdfA3b)]
    [InlineData(PdfAConformance.PdfA4f)]
    public void APdfRedactedBeforeItsFirstSaveHoldsNoSourceCopy(PdfAConformance conformance)
    {
        using PdfDocument pdf = Sample().ToPdf(new PdfExportOptions { EmbedSource = true, Conformance = conformance, Layout = Isolated });
        byte[] data = CopyData(pdf);
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(pdf.Pages[0].CropBox));
        pdf.ApplyRedactions();

        AssertGone(Save(pdf), data);
    }

    [Fact]
    public void ARedactedPdfA4fWithNoAttachmentLeftClaimsPdfA4()
    {
        using PdfDocument alone = PdfDocument.Open(Export(PdfAConformance.PdfA4f));
        using PdfDocument among = PdfDocument.Open(Export(PdfAConformance.PdfA4f));
        among.Attachments.Add("notes.txt", "Kept"u8.ToArray(), PdfAttachmentRelationship.Data, "text/plain");

        alone.RedactText("SECRET");
        among.RedactText("SECRET");

        using PdfDocument first = PdfDocument.Open(Save(alone));
        using PdfDocument second = PdfDocument.Open(Save(among));
        Assert.Equal(PdfAConformance.PdfA4, first.Conformance);
        Assert.Equal(PdfAConformance.PdfA4f, second.Conformance);
    }

    [Fact]
    public void ReplacedTextTakesTheSourceCopyOutToo()
    {
        using PdfDocument pdf = PdfDocument.Open(Export());
        byte[] data = CopyData(pdf);

        Assert.Single(pdf.ReplaceText("SECRET", "TERCES").Replaced);

        AssertGone(Save(pdf, PdfSaveMode.Rewrite), data);
    }

    [Fact]
    public void ACopyImportedIntoAnotherPdfGoesWhenThatPdfIsRedacted()
    {
        using PdfDocument first = PdfDocument.Open(Export());
        byte[] data = CopyData(first);
        using PdfDocument merged = PdfDocument.Create();
        merged.Pages.Import(first);

        merged.RedactText("SECRET");

        AssertGone(Save(merged), data);
    }

    [Fact]
    public void ARedactionWithNothingToRedactKeepsTheSourceCopy()
    {
        using PdfDocument pdf = PdfDocument.Open(Export());

        pdf.ApplyRedactions();
        pdf.RedactText("absent");
        pdf.ReplaceText("absent", "present");

        CopyData(pdf);
    }

    [Fact]
    public void FormFieldsDoNotCostANewHybridPdfItsSourceCopy()
    {
        using PdfDocument pdf = PdfDocument.Open(Export(formFields: true));

        CopyData(pdf);
        Assert.Single(pdf.Form.GetTerminalFields());
    }
}
