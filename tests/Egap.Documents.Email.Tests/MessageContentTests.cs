using System.Text;

using Egap.Documents.Email.Msg;
using Egap.Pdf;

namespace Egap.Documents.Email.Tests;

public sealed class MessageContentTests
{
    private static readonly EmailLoadOptions Drawn = new() { Attachments = EmailAttachmentOptions.Draw };

    private static string Part(string type, string name, byte[] data) =>
        $"--XX\r\nContent-Type: {type}\r\nContent-Disposition: attachment; filename={name}\r\nContent-Transfer-Encoding: base64\r\n\r\n"
        + Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks) + "\r\n";

    private static string Message(params string[] parts) => Mixed("XX", parts);

    private static string Mixed(string boundary, string[] parts) =>
        $"From: Ada <ada@example.com>\r\nSubject: Files\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary={boundary}\r\n\r\n"
        + $"--{boundary}\r\nContent-Type: text/plain\r\n\r\nSee the attachments.\r\n"
        + string.Concat(parts.Select(p => "--" + boundary + p[4..])) + $"--{boundary}--\r\n";

    private static Document Load(string eml, out IReadOnlyList<ConversionWarning> warnings) =>
        EmailFormat.Load(Encoding.ASCII.GetBytes(eml), out warnings, Drawn);

    private static IEnumerable<Paragraph> Paragraphs(Document document) => document.Sections.SelectMany(s => s.Body.Descendants<Paragraph>());

    private static Paragraph Find(Document document, string text) => Paragraphs(document).Single(p => p.GetText().Trim() == text);

    private static byte[] Docx(Document document)
    {
        using MemoryStream stream = new();
        document.SaveAsDocx(stream);
        return stream.ToArray();
    }

    private static byte[] Pdf(int pages)
    {
        using PdfDocument pdf = PdfDocument.Create();
        for (int i = 0; i < pages; i++)
        {
            pdf.Pages.AddBlank();
        }

        using MemoryStream stream = new();
        pdf.Save(stream);
        return stream.ToArray();
    }

    [Fact]
    public void PdfPagesAreCountedOverAllAttachedMessages()
    {
        byte[] pdf = Pdf(1001);
        static string Attached(string inner) => "--XX\r\nContent-Type: message/rfc822\r\n\r\n" + inner + "\r\n";

        string inner = Mixed("YY", [Part("application/pdf", "a.pdf", pdf)]);
        Load(Message(Attached(inner), Attached(inner)), out IReadOnlyList<ConversionWarning> warnings);
        ConversionWarning warning = Assert.Single(warnings, w => w.Kind == ConversionWarningKind.AttachmentNotShown);
        Assert.Contains("2000 PDF pages", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TextAttachmentsAreReadInTheirOwnEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding cyrillic = Encoding.GetEncoding(1251);
        byte[] meta = cyrillic.GetBytes("<html><head><meta charset=\"windows-1251\"></head><body><p>Привет</p></body></html>");
        byte[] named = Encoding.GetEncoding("koi8-r").GetBytes("Москва");
        byte[] unicode = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Unicode notes")];
        byte[] table = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("a,bøk")];
        byte[] page = cyrillic.GetBytes("<p>Казань</p>");

        string text = Load(Message(
            Part("text/html", "meta.html", meta),
            Part("text/plain; charset=koi8-r", "named.txt", named),
            Part("text/plain", "unicode.txt", unicode),
            Part("text/csv", "table.csv", table),
            Part("text/html; charset=windows-1251", "page.html", page)), out _).GetText();

        foreach (string expected in (string[])["Привет", "Москва", "Unicode notes", "a,bøk", "Казань"])
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ListRunsOnOverASectionBreakInADrawnDocument()
    {
        Document source = new();
        List list = source.Lists.AddNumbered();
        for (int section = 0; section < 2; section++)
        {
            Body body = source.AddSection().Body;
            for (int i = 1; i <= 3; i++)
            {
                body.AddParagraph($"item {section * 3 + i}").SetList(list);
            }
        }

        Document document = Load(Message(Part("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "a.docx", Docx(source))), out _);
        Assert.Equal(["1.", "2.", "3.", "4.", "5.", "6."],
            Paragraphs(document).Where(p => p.GetText().StartsWith("item", StringComparison.Ordinal)).Select(p => p.ListLabel!.Text));
    }

    [Fact]
    public void DrawnDocumentKeepsItsOwnStyles()
    {
        Document source = new();
        source.Styles.DefaultRunFormat.Size = 14;
        source.Styles.DefaultRunFormat.ThemeFontAscii = source.Styles.DefaultRunFormat.ThemeFontHighAnsi = null;
        source.Styles.DefaultRunFormat.FontAscii = source.Styles.DefaultRunFormat.FontHighAnsi = "Garamond";
        source.Styles.DefaultParagraphFormat.LineSpacing = 2;
        ParagraphStyle heading = (ParagraphStyle)source.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        heading.ParagraphFormat.Alignment = ParagraphAlignment.Center;
        heading.RunFormat.Color = DocumentColor.FromRgb(new Egami.Pixels.Rgba8(255, 0, 0, 255));
        Body body = source.AddSection().Body;
        body.AddParagraph("Title").Style = heading;
        body.AddParagraph("Letter text");

        Document document = Load(Message(Part("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "a.docx", Docx(source))), out _);

        Paragraph letter = Find(document, "Letter text");
        ResolvedRunFormat run = letter.Inlines.OfType<Run>().First().GetEffectiveFormat();
        Assert.Equal(14, run.Size);
        Assert.Equal("Garamond", run.FontAscii);
        Assert.Equal(2, letter.GetEffectiveFormat().LineSpacing);

        Paragraph title = Find(document, "Title");
        Assert.Equal(ParagraphAlignment.Center, title.GetEffectiveFormat().Alignment);
        Assert.Equal(DocumentColor.FromRgb(new Egami.Pixels.Rgba8(255, 0, 0, 255)), title.Inlines.OfType<Run>().First().GetEffectiveFormat().Color);
    }

    [Fact]
    public void DrawnDocumentsKeepADefaultStyleTheMessageDoesNotHave()
    {
        Document source = new();
        ParagraphStyle standard = source.Styles.AddParagraphStyle("Standard", "Standard");
        standard.ParagraphFormat.Alignment = ParagraphAlignment.Justify;
        source.Styles.SetDefault(standard);
        source.AddSection().Body.AddParagraph("Letter text");

        Document document = Load(Message(Part("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "a.docx", Docx(source))), out _);

        Assert.Equal(ParagraphAlignment.Justify, Find(document, "Letter text").GetEffectiveFormat().Alignment);
    }

    [Fact]
    public void DrawnDocumentsKeepStylesBasedOnAChangedStyle()
    {
        static byte[] Listed(double size, string text)
        {
            Document source = new();
            // A base of the documents' own, which the message has no style like until the first is copied.
            ParagraphStyle letter = source.Styles.AddParagraphStyle("Letter", "Letter");
            letter.RunFormat.Size = size;
            ParagraphStyle list = source.Styles.AddParagraphStyle("Listing", "Listing");
            list.BasedOn = letter;
            list.ParagraphFormat.LeftIndent = 36;
            source.AddSection().Body.AddParagraph(text).Style = list;
            return Docx(source);
        }

        const string Type = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        Document document = Load(Message(Part(Type, "a.docx", Listed(20, "First")), Part(Type, "b.docx", Listed(30, "Second"))), out _);

        Assert.Equal(20, Find(document, "First").Inlines.OfType<Run>().First().GetEffectiveFormat().Size);
        Assert.Equal(30, Find(document, "Second").Inlines.OfType<Run>().First().GetEffectiveFormat().Size);
    }

    [Fact]
    public void PartsAreMatchedByContentIdAndLocation()
    {
        List<(string?, string?)> parts = [("a1", null), ("a11", null), ("with space", null), (null, "images/b.png"), ("absent", "nowhere.png")];
        for (int i = 0; i < 40; i++)
        {
            parts.Add(($"other{i}", null));
        }

        bool[] linked = LinkedParts.Find("<img src=\"CID:A11\"><img src=\"cid:with%20space\"><img src=\"IMAGES/B.PNG\">", parts, default);

        // "cid:a1" is only the start of "cid:a11", which is another part.
        Assert.Equal([false, true, true, true, false], linked.Take(5));
        Assert.DoesNotContain(true, linked.Skip(5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    public void ANameInTextOrInsideALongerUrlIsNotALink(int others)
    {
        List<(string?, string?)> parts =
        [
            ("img1", null), ("img10", null), (null, "report.pdf"), (null, "a.png"), (null, "b.png"), (null, "c.png"), (null, "d.png"),
            .. Enumerable.Range(0, others).Select(i => ((string?)$"other{i}", (string?)null)),
        ];
        string html = "<p>See report.pdf and report.pdf.</p><img src=\"cid:img10\"><img src = 'a.png'><img srcset=\"x.png 1x, b.png 2x\">"
            + "<div style=\"background:url(&quot;./c.png&quot;)\"></div><p>d.png</p><img src=d.png>";

        Assert.Equal([false, true, false, true, true, true, true], LinkedParts.Find(html, parts, default).Take(7));
    }

    [Fact]
    public void AnAttachmentTheTextOnlyNamesIsListed()
    {
        EmailMessage message = Related("""
            Content-Type: multipart/related; boundary="r"

            --r
            Content-Type: text/html

            <p><a href="report.pdf">report.pdf</a></p>
            --r
            Content-Type: application/pdf
            Content-Disposition: attachment; filename=report.pdf
            Content-Location: report.pdf

            %PDF-1.7
            --r--
            """);

        Assert.Equal("report.pdf", Assert.Single(message.Attachments).FileName);
        Assert.Empty(message.Resources);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyRelatedPartsAreMatchedInOnePass()
    {
        List<(string?, string?)> parts = [.. Enumerable.Range(0, 3000).Select(i => ((string?)$"part{i}@example.com", (string?)null))];
        string html = new('x', 8_000_000);
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.DoesNotContain(true, LinkedParts.Find(html, parts, default));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData(3)]
    [InlineData(40)]
    public void ANameThatTurnsUpOftenAsTextIsStillFoundAsALink(int others)
    {
        List<(string?, string?)> parts =
        [
            (null, "a.png"), (null, new string('b', 600)),
            .. Enumerable.Range(0, others).Select(i => ((string?)$"other{i}", (string?)null)),
        ];
        string html = string.Concat(Enumerable.Repeat("a.png ", 200)) + "<img src=a.png><img src=\"" + new string('b', 600) + "\">";

        Assert.Equal([true, true], LinkedParts.Find(html, parts, default).Take(2));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ALongRepetitiveLocationIsSearchedForInOnePass()
    {
        List<(string?, string?)> parts = [(null, new string('a', 100_000))];
        string html = new string('a', 1_000_000) + "b";
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.DoesNotContain(true, LinkedParts.Find(html, parts, default));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), watch.Elapsed.ToString());
    }

    private static EmailMessage Related(string body) =>
        EmailFormat.ReadMessage(Encoding.ASCII.GetBytes("From: a@example.com\r\nSubject: s\r\nMIME-Version: 1.0\r\n" + body.ReplaceLineEndings("\r\n")));

    [Fact]
    public void NamedTextPartsOfAnAlternativeAreTheBody()
    {
        EmailMessage message = Related("""
            Content-Type: multipart/alternative; boundary=b

            --b
            Content-Type: text/plain; name="body.txt"

            Plain body
            --b
            Content-Type: text/html; name="body.html"

            <p>Rich body</p>
            --b--
            """);
        Assert.Contains("Rich body", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Plain body", message.TextBody, StringComparison.Ordinal);
        Assert.Empty(message.Attachments);
    }

    [Fact]
    public void AnAlternativeWithoutABodyIsListedAsAttachments()
    {
        EmailMessage message = Related("""
            Content-Type: multipart/alternative; boundary=b

            --b
            Content-Type: text/calendar

            BEGIN:VCALENDAR
            END:VCALENDAR
            --b--
            """);
        Assert.Null(message.HtmlBody);
        Assert.Equal("text/calendar", Assert.Single(message.Attachments).ContentType);
    }

    [Theory]
    [InlineData(@"{\rtf1\fromtext{\uc2\u26085\'93\'fa}\u8364?AB}", "日€AB")]
    [InlineData(@"{\rtf1\fromtext{\uc0\u8364}\u8364?A}", "€€A")]
    public void SkippedCharactersAfterUnicodeFollowTheirGroup(string rtf, string expected) =>
        Assert.Equal(expected, RtfUnwrap.Unwrap(Encoding.ASCII.GetBytes(rtf), html: false, new DocumentLimits()));

    [Theory]
    [InlineData("end}")]
    [InlineData("end")]
    [Trait("Category", "Timing")]
    public void ManyPlaceholdersPastTheAttachmentsArePlacedInLinearTime(string tail)
    {
        byte[] rtf = Encoding.ASCII.GetBytes(@"{\rtf1\ansi " + string.Concat(Enumerable.Repeat(@"\objattph ", 100_000)) + tail);
        byte[] msg = new TestMsg().Set(0x001A, "IPM.Note").Set(0x0037, "S").Set(0x1009, TestMsg.CompressRtf(rtf))
            .Attach("a.bin", "application/octet-stream", [1]).Build();
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Document document = EmailFormat.Load(new MemoryStream(msg), new EmailLoadOptions { IncludeHeader = false });
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), watch.Elapsed.ToString());
        Assert.Contains("end", document.GetText(), StringComparison.Ordinal);
    }
}
