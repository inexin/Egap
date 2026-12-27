using System.Text;

using Egami;
using Egami.Formats.Png;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Email.Tests;

public sealed class AttachmentTests
{
    private static readonly EmailLoadOptions Drawn = new() { Attachments = EmailAttachmentOptions.List | EmailAttachmentOptions.Draw };

    private static readonly EmailLoadOptions Embedded = new() { Attachments = EmailAttachmentOptions.List | EmailAttachmentOptions.Embed };

    private static Document Pages(string title, int count)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < count; i++)
        {
            Paragraph paragraph = body.AddParagraph($"{title}, page {i + 1}");
            paragraph.Format.PageBreakBefore = i > 0;
        }

        return document;
    }

    private static byte[] Pdf(string title, int pages)
    {
        using MemoryStream stream = new();
        Pages(title, pages).SaveAsPdf(stream);
        return stream.ToArray();
    }

    private static byte[] Docx(string title)
    {
        using MemoryStream stream = new();
        Pages(title, 1).SaveAsDocx(stream);
        return stream.ToArray();
    }

    private static byte[] Png()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(40, 30);
        using MemoryStream stream = new();
        raster.Save(stream, PngFormat.Info);
        return stream.ToArray();
    }

    private static string Part(string type, string name, byte[] data) =>
        $"--XX\r\nContent-Type: {type}; name={name}\r\nContent-Disposition: attachment; filename={name}\r\nContent-Transfer-Encoding: base64\r\n\r\n"
        + Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks) + "\r\n";

    private static string Message(string subject, params string[] parts) =>
        $"From: Ada <ada@example.com>\r\nTo: Bob <bob@example.com>\r\nSubject: {subject}\r\nDate: Tue, 01 Dec 2026 11:15:00 +0000\r\n"
        + "MIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=XX\r\n\r\n--XX\r\nContent-Type: text/plain\r\n\r\nSee the attachments.\r\n"
        + string.Concat(parts) + "--XX--\r\n";

    private static string Mixed() => Message(
        "Attachments",
        Part("application/pdf", "report.pdf", Pdf("A PDF attachment", 3)),
        Part("image/png", "chart.png", Png()),
        Part("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "letter.docx", Docx("A Word attachment")),
        "--XX\r\nContent-Type: text/plain; name=notes.txt\r\nContent-Disposition: attachment; filename=notes.txt\r\n\r\nLine one\r\nLine two\r\n",
        Part("application/zip", "data.zip", [0x50, 0x4B, 0x05, 0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        "--XX\r\nContent-Type: message/rfc822\r\n\r\nFrom: Inner <inner@example.com>\r\nSubject: Inner message\r\nContent-Type: text/plain\r\n\r\nInner body text.\r\n");

    private static Document Load(string eml, EmailLoadOptions options, out IReadOnlyList<ConversionWarning> warnings) =>
        EmailFormat.Load(Encoding.ASCII.GetBytes(eml), out warnings, options);

    [Fact]
    public void ListedOnlyByDefault()
    {
        Document document = Load(Mixed(), new EmailLoadOptions(), out _);
        Assert.Single(document.Sections);
        Assert.Empty(document.Attachments);
    }

    [Fact]
    public void DrawnAfterTheBody()
    {
        Document document = Load(Mixed(), Drawn, out IReadOnlyList<ConversionWarning> warnings);
        ConversionWarning warning = Assert.Single(warnings, w => w.Kind == ConversionWarningKind.AttachmentNotShown);
        Assert.Contains("data.zip", warning.Message, StringComparison.Ordinal);

        string text = document.GetText();
        foreach (string expected in (string[])["report.pdf", "chart.png", "letter.docx", "A Word attachment, page 1", "notes.txt", "Line two", "Inner body text."])
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        // The body, the PDF's three pages (the first under its heading), the picture, the letter, the text and the message.
        using MemoryStream saved = new();
        document.SaveAsPdf(saved);
        using PdfDocument pdf = PdfDocument.Open(saved.ToArray());
        Assert.Equal(8, pdf.Pages.Count);
        Assert.Contains("report.pdf", pdf.Pages[1].ExtractText(), StringComparison.Ordinal);
        for (int i = 0; i < 3; i++)
        {
            // Drawn as vector content, so its text is still text.
            Assert.Contains($"A PDF attachment, page {i + 1}", pdf.Pages[1 + i].ExtractText(), StringComparison.Ordinal);
        }

        Assert.Empty(pdf.Attachments);
    }

    [Fact]
    public void DrawnPdfPagesRasterOutsidePdf()
    {
        Document document = Load(Message("One PDF", Part("application/pdf", "report.pdf", Pdf("Only page", 1))), Drawn, out _);
        DocumentLayout layout = document.Layout();
        Assert.Equal(2, layout.Pages.Count);
        using Raster<Rgba8> page = layout.Pages[1].Render(72);

        // The PDF page's text is drawn below the heading, from a raster of the page.
        bool inked = false;
        for (int y = page.Height / 6; y < page.Height && !inked; y++)
        {
            foreach (Rgba8 pixel in page.Row(y))
            {
                inked |= pixel.R < 128;
            }
        }

        Assert.True(inked);
    }

    [Fact]
    public void DrawnPdfPagesKeepTheirPdfInDocx()
    {
        Document document = Load(Message("One PDF", Part("application/pdf", "report.pdf", Pdf("Only page", 2))), Drawn, out _);
        using MemoryStream docx = new();
        document.SaveAsDocx(docx);
        docx.Position = 0;
        Document reread = Document.Load(docx);
        List<Picture> pictures = [.. reread.Sections.SelectMany(s => s.Body.Blocks).OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Picture>()];
        Assert.Equal(2, pictures.Count);
        Assert.Equal(["application/pdf", "application/pdf; page=2"], pictures.Select(p => p.Image.ContentType));
        Assert.All(pictures, p => Assert.Equal("image/png", p.Fallback?.ContentType));
    }

    [Fact]
    public void EmbeddedInThePdf()
    {
        Document document = Load(Mixed(), Embedded, out _);
        Assert.Single(document.Sections);
        Assert.Equal(["report.pdf", "chart.png", "letter.docx", "notes.txt", "data.zip", "Inner message.eml"], document.Attachments.Select(a => a.Name));
        Assert.Equal("application/pdf", document.Attachments[0].ContentType);

        using PdfDocument pdf = document.ToPdf();
        Assert.Equal(6, pdf.Attachments.Count);
        Assert.Equal(document.Attachments[2].Data.ToArray(), pdf.Attachments.Single(a => a.Name == "letter.docx").GetBytes());
    }

    [Fact]
    public void EmbeddedUnderPdfA3()
    {
        Document document = Load(Mixed(), Embedded, out _);
        List<LayoutWarning> warnings = [];
        using PdfDocument pdf = document.ToPdf(new PdfExportOptions
        {
            Conformance = PdfAConformance.PdfA3b,
            Layout = new LayoutOptions { OnWarning = warnings.Add },
        });
        Assert.Equal(6, pdf.Attachments.Count);
        Assert.DoesNotContain(warnings, w => w.Kind == LayoutWarningKind.AttachmentNotEmbedded);
    }

    [Fact]
    public void NotEmbeddedUnderPdfA2()
    {
        Document document = Load(Mixed(), Embedded, out _);
        List<LayoutWarning> warnings = [];
        using PdfDocument pdf = document.ToPdf(new PdfExportOptions
        {
            Conformance = PdfAConformance.PdfA2b,
            Layout = new LayoutOptions { OnWarning = warnings.Add },
        });
        Assert.Empty(pdf.Attachments);
        Assert.Equal(6, warnings.Count(w => w.Kind == LayoutWarningKind.AttachmentNotEmbedded));
    }

    [Fact]
    public void SameNamesKeptApart()
    {
        Document document = Load(Message("Twice", Part("image/png", "a.png", Png()), Part("image/png", "a.png", Png())), Embedded, out _);
        using PdfDocument pdf = document.ToPdf();
        Assert.Equal(["a (2).png", "a.png"], pdf.Attachments.Select(a => a.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void DrawnAttachmentsKeepTheirOwnHeadersAndFooters()
    {
        Document headed = Pages("A headed document", 1);
        headed.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("Its header");
        headed.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.FooterPrimary).AddParagraph("Its footer");
        using MemoryStream stream = new();
        headed.SaveAsDocx(stream);

        const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        Document document = Load(
            Message("Headers", Part(Docx, "headed.docx", stream.ToArray()), Part("image/png", "chart.png", Png()),
                Part(Docx, "plain.docx", AttachmentTests.Docx("A plain document"))),
            Drawn,
            out _);

        Assert.Equal(4, document.Sections.Count);
        foreach (Section section in document.Sections.Skip(2))
        {
            Assert.Equal(string.Empty, section.HeadersFooters[HeaderFooterKind.HeaderPrimary]!.GetText().Trim());
            Assert.Equal(string.Empty, section.HeadersFooters[HeaderFooterKind.FooterPrimary]!.GetText().Trim());
        }
    }

    [Fact]
    public void NestedMessagesStopAtTheDepthLimit()
    {
        string eml = "From: Deepest <d@example.com>\r\nSubject: Level 12\r\nContent-Type: text/plain\r\n\r\nThe bottom.\r\n";
        for (int level = 11; level >= 0; level--)
        {
            eml = $"From: Ada <ada@example.com>\r\nSubject: Level {level}\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=L{level}\r\n\r\n"
                + $"--L{level}\r\nContent-Type: text/plain\r\n\r\nLevel {level}.\r\n--L{level}\r\nContent-Type: message/rfc822\r\n\r\n{eml}\r\n--L{level}--\r\n";
        }

        Document document = Load(eml, Drawn, out IReadOnlyList<ConversionWarning> warnings);
        string text = document.GetText();
        Assert.Contains("Level 8.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Level 9.", text, StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.AttachmentNotShown && w.Message.Contains("deep", StringComparison.Ordinal));
    }

    [Fact]
    public void BrokenAttachmentsAreWarnings()
    {
        byte[] broken = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << /Type /Catalog >> endobj\n");
        byte[] docx = [0x50, 0x4B, 0x03, 0x04, 1, 2, 3];
        Document document = Load(
            Message("Broken", Part("application/pdf", "broken.pdf", broken), Part("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "broken.docx", docx)),
            Drawn,
            out IReadOnlyList<ConversionWarning> warnings);
        Assert.Single(document.Sections);
        Assert.Equal(2, warnings.Count(w => w.Kind == ConversionWarningKind.AttachmentNotShown));
    }
}
