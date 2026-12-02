using System.Globalization;
using System.Text;

namespace Egap.Documents.Email.Tests;

public sealed class EmailReaderTests
{
    private static readonly EmailLoadOptions Norwegian = new()
    {
        Culture = CultureInfo.GetCultureInfo("nb-NO"),
        TimeZone = TimeZoneInfo.Utc,
    };

    private static byte[] Eml(string text) => Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n"));

    private static EmailMessage Read(string text) => EmailFormat.ReadMessage(Eml(text));

    private static string Text(string text, EmailLoadOptions? options = null) =>
        EmailFormat.Load(Eml(text), out _, options ?? Norwegian).GetText().ReplaceLineEndings("\n");

    private const string Plain = """
        From: Alice Example <alice@example.com>
        To: Bob Builder <bob@example.org>, carol@example.com
        Cc: "Dave, Doe" <dave@example.com>
        Subject: Meeting moved
        Date: Tue, 10 Nov 2026 14:00:00 +0000
        Message-ID: <a1@example.com>
        MIME-Version: 1.0
        Content-Type: text/plain; charset=utf-8

        The meeting moved to Thursday.
        """;

    [Fact]
    public void InvariantCultureWritesDatesAsUsEnglish()
    {
        // As the egap tool, which runs without culture data, gets them: Outlook's US English, not the invariant ISO-like form.
        string text = Text(Plain, new EmailLoadOptions { Culture = CultureInfo.InvariantCulture, TimeZone = TimeZoneInfo.Utc });
        Assert.Contains("Sent:	Tuesday, November 10, 2026 2:00 PM", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Fields()
    {
        EmailMessage message = Read(Plain);
        Assert.Equal([new EmailAddress("Alice Example", "alice@example.com")], message.From);
        Assert.Equal([new EmailAddress("Bob Builder", "bob@example.org"), new EmailAddress(null, "carol@example.com")], message.To);
        Assert.Equal("Dave, Doe", Assert.Single(message.Cc).Name);
        Assert.Equal("Meeting moved", message.Subject);
        Assert.Equal(new DateTimeOffset(2026, 11, 10, 14, 0, 0, TimeSpan.Zero), message.Date);
        Assert.Equal("a1@example.com", message.MessageId);
        Assert.Equal("Thursday.", message.TextBody!.Trim()[^9..]);
        Assert.Null(message.HtmlBody);
        Assert.Equal("Meeting moved", message.GetHeader("subject"));
        Assert.Equal("Alice Example <alice@example.com>", message.From[0].ToString());
    }

    [Fact]
    public void HeaderBlockLikeOutlooksMemo()
    {
        string[] lines = Text(Plain).Split('\n');
        Assert.Equal("Alice Example", lines[0]);
        Assert.Equal("From:\tAlice Example <alice@example.com>", lines[1]);
        Assert.Equal("Sent:\ttirsdag 10. november 2026 14:00", lines[2]);
        Assert.Equal("To:\tBob Builder; carol@example.com", lines[3]);
        Assert.Equal("Cc:\tDave, Doe", lines[4]);
        Assert.Equal("Subject:\tMeeting moved", lines[5]);
        Assert.Contains("The meeting moved to Thursday.", lines);
    }

    [Fact]
    public void HeaderCanBeLeftOut()
    {
        string text = Text(Plain, new EmailLoadOptions { IncludeHeader = false });
        Assert.DoesNotContain("Subject:", text);
        Assert.Contains("The meeting moved to Thursday.", text);
    }

    [Fact]
    public void SentInTheChosenZoneAndCulture()
    {
        var options = new EmailLoadOptions
        {
            Culture = CultureInfo.GetCultureInfo("en-US"),
            TimeZone = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2"),
        };
        // 14:00 UTC is 16:00 at +2. The expected text comes from the culture's own patterns: ICU (Linux) puts a narrow
        // no-break space before "PM" where Windows puts a space.
        var local = new DateTime(2026, 11, 10, 16, 0, 0);
        string sent = local.ToString("D", options.Culture) + " " + local.ToString("t", options.Culture);
        Assert.Contains("Sent:\t" + sent, Text(Plain, options));
        Assert.StartsWith("Tuesday, November 10, 2026 4:00", sent);
    }

    [Fact]
    public void EncodedWordsAndImportance()
    {
        EmailMessage message = Read("""
            From: =?iso-8859-1?q?=D8ystein_=C6rlig?= <o@example.no>
            To: =?utf-8?b?w4VzZSDDmGRlZ8OlcmQ=?= <a@example.no>
            Subject: =?utf-8?q?S=C3=B8knad?= =?utf-8?q?_om_forlengelse?=
            Date: Fri, 20 Nov 2026 16:10:00 +0100
            X-Priority: 1 (Highest)
            Content-Type: text/plain; charset=utf-8

            Body.
            """);
        Assert.Equal("Øystein Ærlig", message.From[0].Name);
        Assert.Equal("Åse Ødegård", message.To[0].Name);
        Assert.Equal("Søknad om forlengelse", message.Subject);
        Assert.Equal(EmailImportance.High, message.Importance);
    }

    [Theory]
    [InlineData("Importance: low", EmailImportance.Low)]
    [InlineData("X-Priority: 5", EmailImportance.Low)]
    [InlineData("X-MSMail-Priority: High", EmailImportance.High)]
    [InlineData("Priority: urgent", EmailImportance.High)]
    [InlineData("Importance: normal", EmailImportance.Normal)]
    public void ImportanceHeaders(string header, EmailImportance expected)
    {
        EmailMessage message = Read($"From: a@example.com\nTo: b@example.com\n{header}\nContent-Type: text/plain\n\nx\n");
        Assert.Equal(expected, message.Importance);
    }

    [Fact]
    public void HighImportanceIsARow() =>
        Assert.Contains("Importance:\tHigh", Text("From: a@example.com\nTo: b@example.com\nSubject: s\nImportance: high\n\nx\n"));

    [Fact]
    public void LegacyCharsetBody()
    {
        byte[] bytes = [.. Eml("From: a@example.com\nTo: b@example.com\nSubject: koi\nContent-Type: text/plain; charset=koi8-r\n\n"),
            .. CodePagesEncodingProvider.Instance.GetEncoding("koi8-r")!.GetBytes("Привет из Москвы\r\n")];
        Assert.Equal("Привет из Москвы", EmailFormat.ReadMessage(bytes).TextBody!.Trim());
    }

    [Fact]
    public void UnlabelledEightBitIsUtf8WhenValidElseWindows1252()
    {
        byte[] head = Eml("From: a@example.com\nTo: b@example.com\nSubject: s\n\n");
        Assert.Equal("blåbær", EmailFormat.ReadMessage([.. head, .. Encoding.UTF8.GetBytes("blåbær")]).TextBody!.Trim());
        Assert.Equal("blåbær", EmailFormat.ReadMessage([.. head, .. Encoding.Latin1.GetBytes("blåbær")]).TextBody!.Trim());
    }

    [Fact]
    public void HtmlBeatsTextInAlternative()
    {
        EmailMessage message = Read("""
            From: a@example.com
            To: b@example.com
            Subject: alt
            MIME-Version: 1.0
            Content-Type: multipart/alternative; boundary="b"

            --b
            Content-Type: text/plain

            Plain version.
            --b
            Content-Type: text/html

            <p>HTML <b>version</b>.</p>
            --b--
            """);
        Assert.Contains("<b>version</b>", message.HtmlBody);
        Assert.Contains("Plain version.", message.TextBody);
        Assert.Empty(message.Attachments);
        string text = EmailFormat.ToDocument(message, Norwegian).GetText();
        Assert.Contains("HTML version.", text);
        Assert.DoesNotContain("Plain version.", text);
    }

    [Fact]
    public void FlowedTextIsJoined()
    {
        EmailMessage message = Read("""
            From: a@example.com
            To: b@example.com
            Subject: flowed
            Content-Type: text/plain; charset=utf-8; format=flowed

            This line was wrapped
            by the sender.

            Next.
            """.Replace("wrapped\n", "wrapped \n").Replace("wrapped\r\n", "wrapped \r\n"));
        Assert.Contains("This line was wrapped by the sender.", message.TextBody);
        Assert.Contains("Next.", message.TextBody);
    }

    [Fact]
    public void FlowedDelSp()
    {
        EmailMessage message = Read("""
            From: a@example.com
            To: b@example.com
            Subject: flowed
            Content-Type: text/plain; charset=utf-8; format=flowed; delsp=yes

            Hyphen
            ated words join.
            """.Replace("Hyphen\n", "Hyphen \n").Replace("Hyphen\r\n", "Hyphen \r\n"));
        Assert.Contains("Hyphenated words join.", message.TextBody);
    }

    [Fact]
    public void EnrichedTextBecomesHtml()
    {
        EmailMessage message = Read("""
            From: a@example.com
            To: b@example.com
            Subject: enriched
            Content-Type: text/enriched

            <bold>Hello</bold> Bob,

            Use <<angle brackets>.
            """);
        Assert.Null(message.TextBody);
        Assert.Contains("<b>Hello</b>", message.HtmlBody);
        Assert.Contains("&lt;angle brackets", message.HtmlBody);
        Assert.Contains("Use <angle brackets>.", EmailFormat.ToDocument(message, Norwegian).GetText());
    }

    private const string Related = """
        From: a@example.com
        To: b@example.com
        Subject: pictures
        MIME-Version: 1.0
        Content-Type: multipart/mixed; boundary="m"

        --m
        Content-Type: multipart/related; boundary="r"

        --r
        Content-Type: text/html

        <p>Logo:</p><img src="cid:logo@x" width="4" height="2"><img src="pic.png">
        --r
        Content-Type: image/png
        Content-ID: <logo@x>
        Content-Transfer-Encoding: base64

        iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAAASFvFNAAAAEklEQVR4nGP4z8DAwMDAxMDAAAANCgEBjZ0F8QAAAABJRU5ErkJggg==
        --r
        Content-Type: image/png
        Content-Location: pic.png
        Content-Transfer-Encoding: base64

        iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAAASFvFNAAAAEklEQVR4nGP4z8DAwMDAxMDAAAANCgEBjZ0F8QAAAABJRU5ErkJggg==
        --r--
        --m
        Content-Type: application/pdf; name="report.pdf"
        Content-Disposition: attachment; filename="report.pdf"
        Content-Transfer-Encoding: base64

        JVBERi0xLjQK
        --m
        Content-Type: text/csv
        Content-Disposition: attachment; filename*=utf-8''M%C3%A5ned%20%E2%80%93%20oversikt.csv

        a,b
        --m--
        """;

    [Fact]
    public void CidAndLocationPicturesAreResourcesNotAttachments()
    {
        EmailMessage message = Read(Related);
        Assert.Equal(["report.pdf", "Måned – oversikt.csv"], message.Attachments.Select(a => a.FileName));
        EmailAttachment pdf = message.Attachments[0];
        Assert.Equal("application/pdf", pdf.ContentType);
        Assert.Equal(9, pdf.Size);
        Assert.Equal("%PDF-1.4\n"u8.ToArray(), pdf.Data.ToArray());
        Assert.Equal(2, message.Resources.Count);

        Document document = EmailFormat.ToDocument(message, Norwegian);
        Assert.Equal(2, document.Sections.SelectMany(s => s.Body.Blocks).SelectMany(Pictures).Count());
        Assert.Contains("Attachments:\treport.pdf; Måned – oversikt.csv", document.GetText());
    }

    private static IEnumerable<Picture> Pictures(Block block) => block switch
    {
        Paragraph p => p.Inlines.OfType<Picture>(),
        Table t => t.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks).SelectMany(Pictures),
        _ => [],
    };

    [Fact]
    public void AttachmentListCanBeOffOrSized()
    {
        Assert.DoesNotContain("Attachments:", Text(Related, new EmailLoadOptions { Culture = Norwegian.Culture, TimeZone = Norwegian.TimeZone, Attachments = EmailAttachmentOptions.None }));
        Assert.Contains("report.pdf (9 B)", Text(Related, new EmailLoadOptions { Culture = Norwegian.Culture, TimeZone = Norwegian.TimeZone, AttachmentSizes = true }));
    }

    [Fact]
    public void NestedMessageIsListedAndRead()
    {
        EmailMessage message = Read("""
            From: a@example.com
            To: c@example.com
            Subject: Fw: question
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="m"

            --m
            Content-Type: text/plain

            Forwarding.
            --m
            Content-Type: message/rfc822

            From: b@example.com
            To: a@example.com
            Subject: The question
            Content-Type: text/plain

            Can you send the plans?
            --m--
            """);
        EmailAttachment attached = Assert.Single(message.Attachments);
        Assert.Equal("message/rfc822", attached.ContentType);
        Assert.Equal("The question", attached.Message!.Subject);
        Assert.Contains("plans", attached.Message.TextBody);
        Assert.Equal("The question", attached.FileName); // as Outlook names an attached message: by its subject
    }

    [Fact]
    public void Emlx()
    {
        byte[] eml = Eml(Plain);
        byte[] emlx = [.. Encoding.ASCII.GetBytes(eml.Length + "\n"), .. eml,
            .. "<?xml version=\"1.0\"?>\n<plist version=\"1.0\"><dict/></plist>\n"u8];
        Assert.Equal("Meeting moved", EmailFormat.ReadMessage(emlx).Subject);
        EmailFormat.Register();
        Assert.Equal(DocumentFormatKind.Eml, Document.Identify(new MemoryStream(emlx)));
    }

    [Fact]
    public void ConditionalCommentsForOutlookAreSkipped()
    {
        string text = Text("""
            From: a@example.com
            To: b@example.com
            Subject: mso
            Content-Type: text/html

            <p>Everywhere.</p><!--[if mso]><p>Outlook only.</p><![endif]--><!--[if !mso]><!--><p>Not Outlook.</p><!--<![endif]-->
            """);
        Assert.Contains("Everywhere.", text);
        Assert.Contains("Not Outlook.", text);
        Assert.DoesNotContain("Outlook only.", text);
    }

    [Fact]
    public void RemoteResourcesGoOnlyThroughTheResolver()
    {
        const string Remote = "From: a@example.com\nTo: b@example.com\nSubject: r\nContent-Type: text/html\n\n<img src=\"https://example.com/a.png\">\n";
        var asked = new List<Uri>();
        EmailFormat.Load(Eml(Remote), out _, new EmailLoadOptions { ResourceResolver = uri => { asked.Add(uri); return null; } });
        Assert.Equal([new Uri("https://example.com/a.png")], asked);
    }

    [Fact]
    public void NotAMessage()
    {
        Assert.Throws<DocumentException>(() => EmailFormat.ReadMessage("Just some text\nwithout headers.\n"u8));
        Assert.Throws<DocumentException>(() => EmailFormat.ReadMessage("X-Thing: 1\n\nbody\n"u8));
    }

    [Fact]
    public void LimitsHold()
    {
        var limits = new EmailLoadOptions { Limits = new DocumentLimits { MaxTotalSize = 100 } };
        Assert.ThrowsAny<DocumentException>(() => EmailFormat.ReadMessage(Eml(Related), limits));
        var depth = new EmailLoadOptions { Limits = new DocumentLimits { MaxDepth = 1 } };
        Assert.ThrowsAny<DocumentException>(() => EmailFormat.ReadMessage(Eml(Related), depth));
    }

    [Fact]
    public void RegisterLetsDocumentLoadReadMessages()
    {
        EmailFormat.Register();
        string path = Path.Combine(Path.GetTempPath(), $"egap-email-{Guid.NewGuid():N}.eml");
        try
        {
            File.WriteAllBytes(path, Eml(Plain));
            Assert.Equal(DocumentFormatKind.Eml, Document.Identify(path));
            Assert.Contains("The meeting moved to Thursday.", Document.Load(path).GetText());
            Assert.Contains("Subject:\tMeeting moved", Document.LoadEml(path).GetText());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IdentifyKeepsOtherFormats()
    {
        EmailFormat.Register();
        Assert.Equal(DocumentFormatKind.Eml, Document.Identify(new MemoryStream(Eml(Plain))));
        byte[] chromium = Eml("""
            From: <Saved by Blink>
            Snapshot-Content-Location: https://example.com/
            Subject: page
            Date: Tue, 10 Nov 2026 14:00:00 -0000
            MIME-Version: 1.0
            Content-Type: multipart/related; type="text/html"; boundary="b"

            --b
            Content-Type: text/html

            <p>x</p>
            --b--
            """);
        Assert.Equal(DocumentFormatKind.Mhtml, Document.Identify(new MemoryStream(chromium)));
        Assert.NotEqual(DocumentFormatKind.Eml, Document.Identify(new MemoryStream("Title: not mail\n\nSome text.\n"u8.ToArray())));
    }

    [Fact]
    public void RightToLeftPlainText()
    {
        string html = EmailDocument.TextAsHtml("Hello\nשלום מירושלים\n");
        Assert.Contains("<div style=\"white-space: pre-wrap\">Hello</div>", html);
        Assert.Contains("<div dir=\"rtl\" style=\"white-space: pre-wrap\">שלום", html);
    }

    [Fact]
    public void GroupsAndEmptySubjectAsOutlookShowsThem()
    {
        string[] lines = Text("""
            From: a@example.com
            To: Team: carol@example.com, Dave Doe <dave@example.com>;
            Cc: Undisclosed recipients:;
            Date: Fri, 13 Nov 2026 09:00:00 +0000

            x
            """).Split('\n');
        Assert.Equal("a@example.com", lines[0]);
        Assert.Contains("To:\tTeam: carol@example.com; Dave Doe", lines);
        Assert.Contains("Cc:\tUndisclosed recipients:", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("Subject:", StringComparison.Ordinal));
    }

    [Fact]
    public void ImportanceRowFollowsAnEmptyRow()
    {
        string[] lines = Text("From: a@example.com\nTo: b@example.com\nSubject: s\nImportance: low\n\nx\n").Split('\n');
        int row = Array.IndexOf(lines, "Importance:\tLow");
        Assert.Equal("", lines[row - 1]);
        Assert.Equal("Subject:\ts", lines[row - 2]);
    }

    [Theory]
    [InlineData("eucgb2312_cn", "wLTX1LGxvqm1xM7KuvI=", "来自北京的问候")]
    [InlineData("big5_tw", "qNOm26V4pV+qurDdrdQ=", "來自台北的問候")]
    [InlineData("iso-2022-jp", "GyRCRWw1fiQrJGkkTiQqQ04kaSQ7GyhC", "東京からのお知らせ")]
    public void EncodedWordsInLegacyAsianCharsets(string charset, string base64, string subject) =>
        Assert.Equal(subject, Read($"From: a@example.com\nTo: b@example.com\nSubject: =?{charset}?b?{base64}?=\n\nx\n").Subject);
}
