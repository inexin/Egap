using System.Globalization;
using System.Text;

using Egap.Documents.Email.Msg;

namespace Egap.Documents.Email.Tests;

public sealed class MsgReaderTests
{
    private static readonly EmailLoadOptions Norwegian = new()
    {
        Culture = CultureInfo.GetCultureInfo("nb-NO"),
        TimeZone = TimeZoneInfo.Utc,
    };

    private static readonly DateTime Sent = new(2026, 11, 10, 14, 0, 0, DateTimeKind.Utc);

    private static TestMsg Mail(Encoding? ansi = null)
    {
        TestMsg msg = new() { Ansi = ansi };
        return msg.Set(0x001A, "IPM.Note")
            .Set(0x0037, "Meeting moved")
            .Set(0x0039, Sent)
            .Set(0x0042, "Alice Example").Set(0x0065, "alice@example.com").Set(0x0064, "SMTP")
            .Set(0x0C1A, "Alice Example").Set(0x0C1F, "alice@example.com").Set(0x0C1E, "SMTP")
            .Set(0x0E04, "Bob Builder; carol@example.com")
            .Set(0x0E03, "Dave Doe")
            .Recipient(1, "Bob Builder", "bob@example.org")
            .Recipient(1, "carol@example.com", "carol@example.com")
            .Recipient(2, "Dave Doe", "dave@example.com")
            .Recipient(3, "Eve", "eve@example.com");
    }

    private static string Text(byte[] msg, EmailLoadOptions? options = null) =>
        EmailFormat.Load(msg, out _, options ?? Norwegian).GetText().ReplaceLineEndings("\n");

    [Fact]
    public void Fields()
    {
        EmailMessage message = EmailFormat.ReadMessage(Mail().Set(0x1000, "The meeting moved to Thursday.").Set(0x0017, 2).Build());
        Assert.Equal("IPM.Note", message.MessageClass);
        Assert.Equal([new EmailAddress("Alice Example", "alice@example.com")], message.From);
        Assert.Null(message.Sender);
        Assert.Equal([new EmailAddress("Bob Builder", "bob@example.org"), new EmailAddress(null, "carol@example.com")], message.To);
        Assert.Equal("Dave Doe", Assert.Single(message.Cc).Name);
        Assert.Equal("eve@example.com", Assert.Single(message.Bcc).Address);
        Assert.Equal("Meeting moved", message.Subject);
        Assert.Equal(new DateTimeOffset(Sent), message.Date);
        Assert.Equal(EmailImportance.High, message.Importance);
        Assert.Equal("The meeting moved to Thursday.", message.TextBody);
        Assert.Null(message.Appointment);
    }

    [Fact]
    public void HeaderBlockLikeOutlooksMemo()
    {
        string[] lines = Text(Mail().Set(0x1000, "The meeting moved to Thursday.").Build()).Split('\n');
        Assert.Equal("Alice Example", lines[0]);
        Assert.Equal("From:\tAlice Example <alice@example.com>", lines[1]);
        Assert.Equal("Sent:\ttirsdag 10. november 2026 14:00", lines[2]);
        Assert.Equal("To:\tBob Builder; carol@example.com", lines[3]);
        Assert.Equal("Cc:\tDave Doe", lines[4]);
        Assert.Equal("Bcc:\tEve", lines[5]);
        Assert.Equal("Subject:\tMeeting moved", lines[6]);
        Assert.Contains("The meeting moved to Thursday.", lines);
    }

    [Fact]
    public void AnsiStringsInTheMessageCodePage()
    {
        Encoding cyrillic = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
        TestMsg msg = Mail(cyrillic).Set(0x3FFD, 1251).Set(0x0037, "Встреча перенесена").Set(0x1000, "Привет");
        EmailMessage message = EmailFormat.ReadMessage(msg.Build());
        Assert.Equal("Встреча перенесена", message.Subject);
        Assert.Equal("Привет", message.TextBody);
    }

    [Fact]
    public void HtmlBodyWithCidPicture()
    {
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        TestMsg msg = Mail().Set(0x3FDE, 65001)
            .Set(0x1013, Encoding.UTF8.GetBytes("<html><body><p>Hei på deg</p><img src=\"cid:logo@x\"></body></html>"))
            .Set(0x1000, "Hei på deg")
            .Attach("logo.png", "image/png", png, "logo@x")
            .Attach("report.pdf", "application/pdf", [1, 2, 3]);
        EmailMessage message = EmailFormat.ReadMessage(msg.Build());
        Assert.Contains("Hei på deg", message.HtmlBody);
        Assert.Equal("Hei på deg", message.TextBody);
        EmailAttachment attachment = Assert.Single(message.Attachments);
        Assert.Equal("report.pdf", attachment.FileName);
        Assert.Equal(3, attachment.Size);
        Document document = EmailFormat.ToDocument(message, Norwegian);
        Assert.Contains("Attachments:\treport.pdf", document.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void CompressedRtfPrefixAndRoundTrip()
    {
        Assert.Equal(207, CompressedRtf.Prefix.Length);
        foreach (int length in new[] { 0, 1, 7, 8, 9, 300, 5000 })
        {
            byte[] rtf = [.. Enumerable.Range(0, length).Select(i => (byte)('a' + i % 26))];
            Assert.Equal(rtf, CompressedRtf.Decompress(TestMsg.CompressRtf(rtf), 1 << 20));
        }
    }

    [Theory]
    [InlineData("outlook-rtf-plain-1.lzfu", 364, "Rtf", "The meeting moved to Thursday at ten.")]
    [InlineData("outlook-rtf-html-table.lzfu", 5966, "Rtf", "Squares")]
    [InlineData("outlook-ansi-lang-russian.lzfu", 0, "Text", "Погода сегодня хорошая. Встретимся у метро в шесть часов вечера.")]
    [InlineData("outlook-newsletter-1.lzfu", 0, "Html", "<a href=\"https://example.com/unsubscribe\">Unsubscribe</a> from these letters.")]
    public void OutlooksCompressedRtf(string file, int size, string kindName, string text)
    {
        RtfBodyKind kind = Enum.Parse<RtfBodyKind>(kindName);
        // Outlook's own compressed RTF, with back references and its CRC: decompressed whole, then unwrapped.
        byte[] rtf = CompressedRtf.Decompress(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Data", file)), 1 << 20);
        if (size > 0)
        {
            Assert.Equal(size, rtf.Length);
        }

        Assert.StartsWith("{\\rtf1", Encoding.ASCII.GetString(rtf), StringComparison.Ordinal);
        Assert.Equal('}', (char)rtf[^1]);
        Assert.Equal(kind, RtfUnwrap.Kind(rtf));
        string unwrapped = kind == RtfBodyKind.Rtf ? Encoding.ASCII.GetString(rtf) : RtfUnwrap.Unwrap(rtf, kind == RtfBodyKind.Html, new DocumentLimits());
        Assert.Contains(text, unwrapped.ReplaceLineEndings(" "), StringComparison.Ordinal);
    }

    [Fact]
    public void CompressedRtfChecks()
    {
        byte[] compressed = TestMsg.CompressRtf("{\\rtf1 hello}"u8.ToArray());
        compressed[^1] ^= 0x55;
        Assert.Throws<DocumentException>(() => CompressedRtf.Decompress(compressed, 1 << 20));
        Assert.Throws<DocumentLimitException>(() => CompressedRtf.Decompress(TestMsg.CompressRtf(new byte[100]), 10));

        // MELA: the RTF as it is, after the header.
        byte[] raw = [0x0F, 0, 0, 0, 3, 0, 0, 0, 0x4D, 0x45, 0x4C, 0x41, 0, 0, 0, 0, (byte)'{', (byte)'x', (byte)'}'];
        Assert.Equal("{x}"u8.ToArray(), CompressedRtf.Decompress(raw, 100));
    }

    [Fact]
    public void HtmlWrappedInRtf()
    {
        string rtf = "{\\rtf1\\ansi\\ansicpg1252\\fromhtml1 \\deff0{\\fonttbl{\\f0\\fswiss Arial;}{\\f1\\fnil\\fcharset204 Courier;}}"
            + "{\\*\\htmltag19 <html>}{\\*\\htmltag34 <head>}{\\*\\htmltag41 </head>}{\\*\\htmltag50 <body>}\r\n"
            + "\\htmlrtf {\\f0 RTF only\\par }\\htmlrtf0 "
            + "{\\*\\htmltag64 <p>}Bl\\'e5b\\'e6r \\u8364?{\\*\\htmltag72 </p>}\r\n"
            + "{\\*\\htmltag64 <p>}{\\f1 \\'cf\\'f0\\'e8}{\\*\\htmltag72 </p>}"
            + "{\\*\\mhtmltag84 <img src=\"x\">}{\\*\\htmltag58 </body>}{\\*\\htmltag27 </html>}}";
        Assert.Equal(RtfBodyKind.Html, RtfUnwrap.Kind(Encoding.ASCII.GetBytes(rtf)));
        string html = RtfUnwrap.Unwrap(Encoding.ASCII.GetBytes(rtf), html: true, new DocumentLimits());
        Assert.Equal("<html><head></head><body><p>Blåbær €</p><p>При</p></body></html>", html);

        EmailMessage message = EmailFormat.ReadMessage(Mail().Set(0x1009, TestMsg.CompressRtf(Encoding.ASCII.GetBytes(rtf))).Build());
        Assert.Equal(html, message.HtmlBody);
        Assert.Contains("Blåbær €", Text(Mail().Set(0x1009, TestMsg.CompressRtf(Encoding.ASCII.GetBytes(rtf))).Build()), StringComparison.Ordinal);
    }

    [Fact]
    public void TextWrappedInRtf()
    {
        string rtf = "{\\rtf1\\ansi\\ansicpg1252\\fromtext \\deff0{\\fonttbl{\\f0\\fswiss Arial;}}\\f0 First line\\par Second\\tab line\\par}";
        Assert.Equal(RtfBodyKind.Text, RtfUnwrap.Kind(Encoding.ASCII.GetBytes(rtf)));
        EmailMessage message = EmailFormat.ReadMessage(Mail().Set(0x1009, TestMsg.CompressRtf(Encoding.ASCII.GetBytes(rtf))).Build());
        Assert.Equal("First line\r\nSecond\tline\r\n", message.TextBody);
    }

    [Fact]
    public void RtfBodyThroughTheRtfReader()
    {
        string rtf = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Calibri;}}\\f0 Dear team,\\par This memo is {\\b bold}.\\par}";
        byte[] msg = Mail().Set(0x1009, TestMsg.CompressRtf(Encoding.ASCII.GetBytes(rtf))).Set(0x1000, "Dear team, plain").Build();
        EmailMessage message = EmailFormat.ReadMessage(msg);
        Assert.Null(message.HtmlBody);
        Assert.Equal("Dear team, plain", message.TextBody);
        string text = Text(msg);
        Assert.Contains("This memo is bold.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Dear team, plain", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RtfBodyShowsAttachmentsAsIcons()
    {
        string rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}}\f0 See the attachments.\par}";
        byte[] msg = Mail().Set(0x1009, TestMsg.CompressRtf(Encoding.ASCII.GetBytes(rtf)))
            .Attach("photo-1.png", "image/png", [1, 2, 3]).Attach("notes.txt", "text/plain", "x"u8.ToArray())
            .Attach("hidden.png", "image/png", [1], more: a => a.Set(0x7FFE, true))
            .Build();
        Document document = EmailFormat.Load(msg, out _, Norwegian);
        Paragraph last = document.Sections[^1].Body.Blocks.OfType<Paragraph>().Last();
        Assert.Equal("See the attachments.", Assert.IsType<Run>(last.Inlines[0]).Text);
        Assert.Equal(2, last.Inlines.OfType<Picture>().Count());
        Assert.All(last.Inlines.OfType<Picture>(), p => Assert.Equal("image/svg+xml", p.Image.ContentType));
        Assert.Contains("photo-1.png", Encoding.UTF8.GetString(last.Inlines.OfType<Picture>().First().Image.Bytes.Span), StringComparison.Ordinal);

        // Outlook names the attachments in the text, not in the header.
        Assert.DoesNotContain("Attachments", Text(msg), StringComparison.Ordinal);
        Assert.Empty(EmailFormat.Load(msg, out _, new EmailLoadOptions { Attachments = EmailAttachmentOptions.None }).Descendants<Picture>());
    }

    [Fact]
    public void RtfPlaceholdersTakeTheIconsInRenderingOrder()
    {
        string rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}}\f0 First {\*\objattph  } then {\*\objattph  } done.\par Last {\*\objattph }\par}";
        byte[] msg = Mail().Set(0x1009, TestMsg.CompressRtf(Encoding.ASCII.GetBytes(rtf)))
            .Attach("b.txt", "text/plain", "b"u8.ToArray(), more: a => a.Set(0x370B, 20))
            .Attach("a.txt", "text/plain", "a"u8.ToArray(), more: a => a.Set(0x370B, 6))
            .Build();
        Document document = EmailFormat.Load(msg, out _, Norwegian);
        List<Paragraph> paragraphs = [.. document.Sections[^1].Body.Blocks.OfType<Paragraph>()];
        Paragraph first = paragraphs[^2];
        Assert.Equal(["First ", "a.txt", " then ", "b.txt", " done."], first.Inlines.Select(i => i switch
        {
            Run run => run.Text,
            Picture picture => Encoding.UTF8.GetString(picture.Image.Bytes.Span) is { } svg && svg.Contains("a.txt", StringComparison.Ordinal) ? "a.txt" : "b.txt",
            _ => "?",
        }));

        // The third placeholder has no attachment left and goes.
        Assert.Equal("Last ", string.Concat(paragraphs[^1].Inlines.OfType<Run>().Select(r => r.Text)));
        Assert.Empty(paragraphs[^1].Inlines.OfType<Picture>());
    }

    [Fact]
    public void DamagedRtfFallsBackToTheTextBody()
    {
        byte[] compressed = TestMsg.CompressRtf("{\\rtf1\\fromtext hello}"u8.ToArray());
        compressed[20] ^= 0x10;
        EmailMessage message = EmailFormat.ReadMessage(Mail().Set(0x1009, compressed).Set(0x1000, "plain text").Build());
        Assert.Equal("plain text", message.TextBody);
    }

    [Fact]
    public void PlainItemReadsTheTextBody()
    {
        byte[] compressed = TestMsg.CompressRtf("{\\rtf1 RTF text}"u8.ToArray());
        EmailMessage message = EmailFormat.ReadMessage(Mail().Set(0x1016, 1).Set(0x1009, compressed).Set(0x1000, "plain text").Build());
        Assert.Equal("plain text", message.TextBody);
        Assert.Null(message.RtfBody);
    }

    [Fact]
    public void EmbeddedMessage()
    {
        TestMsg inner = new();
        inner.Set(0x001A, "IPM.Note").Set(0x0037, "The question").Set(0x1000, "What time?")
            .Set(0x0042, "Carol").Set(0x0065, "carol@example.com");
        byte[] msg = Mail().Set(0x1000, "See below.").AttachMessage("The question", inner).Build();
        EmailMessage message = EmailFormat.ReadMessage(msg);
        EmailAttachment attachment = Assert.Single(message.Attachments);
        Assert.Equal("The question", attachment.FileName);
        Assert.Equal("application/vnd.ms-outlook", attachment.ContentType);
        Assert.Equal("What time?", attachment.Message!.TextBody);
        Assert.Equal("carol@example.com", attachment.Message.From[0].Address);

        // The attached message's bytes are an MSG file of their own.
        EmailMessage saved = EmailFormat.ReadMessage(attachment.Data.Span);
        Assert.Equal("The question", saved.Subject);
        Assert.Equal("What time?", saved.TextBody);
    }

    [Fact]
    public void AppointmentLikeOutlooksMemo()
    {
        TestMsg msg = new();
        msg.Set(0x001A, "IPM.Appointment").Set(0x0037, "Dentist").Set(0x1000, "Bring the card.").Set(0x0042, "Ada Lovelace")
            .SetNamed(TestMsg.Appointment, 0x820D, new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc))
            .SetNamed(TestMsg.Appointment, 0x820E, new DateTime(2026, 12, 3, 10, 30, 0, DateTimeKind.Utc))
            .SetNamed(TestMsg.Appointment, 0x8208, "Main Street 5")
            .SetNamed(TestMsg.Appointment, 0x8205, 2);
        EmailMessage message = EmailFormat.ReadMessage(msg.Build());
        EmailAppointment appointment = message.Appointment!;
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), appointment.Start);
        Assert.Equal("Main Street 5", appointment.Location);
        Assert.False(appointment.IsMeeting);
        Assert.Equal(
            "Ada Lovelace\nSubject:\tDentist\nLocation:\tMain Street 5\n\nStart:\ttor. 03.12.2026 09:00\nEnd:\ttor. 03.12.2026 10:30\n\n"
            + "Recurrence:\t(none)\n\nOrganizer:\tAda Lovelace\n\nBring the card.",
            Text(msg.Build()).Trim());
    }

    [Fact]
    public void MeetingRequest()
    {
        TestMsg msg = new();
        msg.Set(0x001A, "IPM.Schedule.Meeting.Request").Set(0x0037, "Planning").Set(0x0042, "Alice Example").Set(0x1000, "Agenda.")
            .SetNamed(TestMsg.Appointment, 0x820D, new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc))
            .SetNamed(TestMsg.Appointment, 0x820E, new DateTime(2026, 12, 4, 13, 0, 0, DateTimeKind.Utc))
            .SetNamed(TestMsg.Appointment, 0x8205, 1)
            .SetNamed(TestMsg.Appointment, 0x8217, 3)
            .SetNamed(TestMsg.Appointment, 0x8218, 5)
            .SetNamed(TestMsg.Appointment, 0x8223, true)
            .SetNamed(TestMsg.Appointment, 0x8232, "every Friday from 13:00 to 14:00")
            .SetNamed(TestMsg.Appointment, 0x8216, new byte[] { 4, 0x30, 4, 0x30, 0x0B, 0x20, 1, 0 });
        string[] lines = Text(msg.Build()).Split('\n');
        Assert.Contains("Show Time As:\tTentative", lines);
        Assert.Contains("Recurrence:\tWeekly", lines);
        Assert.Contains("Recurrence Pattern:\tevery Friday from 13:00 to 14:00", lines);
        Assert.Contains("Meeting Status:\tNot yet responded", lines);
        Assert.Contains("Organizer:\tAlice Example", lines);
        EmailAppointment appointment = EmailFormat.ReadMessage(msg.Build()).Appointment!;
        Assert.True(appointment.IsMeeting);
        Assert.Equal(EmailBusyStatus.Tentative, appointment.ShowTimeAs);
        Assert.Equal(EmailMeetingStatus.NotResponded, appointment.MeetingStatus);
    }

    [Fact]
    public void AllDayEventFromMidnightToMidnight()
    {
        TestMsg msg = new();
        msg.Set(0x001A, "IPM.Appointment").Set(0x0037, "Holiday")
            .SetNamed(TestMsg.Appointment, 0x820D, new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc))
            .SetNamed(TestMsg.Appointment, 0x820E, new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc))
            .SetNamed(TestMsg.Appointment, 0x8215, true);
        string[] lines = Text(msg.Build()).Split('\n');
        Assert.Contains("Start:\ttor. 24.12.2026 00:00", lines);
        Assert.Contains("End:\tfre. 25.12.2026 00:00", lines);
        Assert.True(EmailFormat.ReadMessage(msg.Build()).Appointment!.IsAllDay);
    }

    [Fact]
    public void IdentifyAndRegister()
    {
        EmailFormat.Register();
        byte[] msg = Mail().Set(0x1000, "Body text").Build();
        Assert.Equal(DocumentFormatKind.Msg, Document.Identify(new MemoryStream(msg)));
        Assert.Equal(DocumentFormatKind.Msg, Document.Identify(new MemoryStream(msg), "mail.msg"));
        Document document = Document.Load(new MemoryStream(msg));
        Assert.Contains("Body text", document.GetText(), StringComparison.Ordinal);
        Assert.Equal(DocumentFormatKind.Msg, document.SourceFormat);

        // A compound file without Outlook's property stream is no message.
        using MemoryStream other = new();
        Office.CompoundFileWriter.Write(other, [("Something", [1, 2, 3])]);
        Assert.NotEqual(DocumentFormatKind.Msg, Document.Identify(new MemoryStream(other.ToArray())));
        Assert.Throws<DocumentException>(() => EmailFormat.ReadMessage(other.ToArray()));
    }

    [Fact]
    public void Limits()
    {
        TestMsg inner = new();
        inner.Set(0x0037, "Deep");
        TestMsg outer = new();
        outer.Set(0x0037, "Middle").AttachMessage("Deep", inner);
        byte[] msg = Mail().AttachMessage("Middle", outer).Build();
        Assert.Throws<DocumentLimitException>(() => EmailFormat.ReadMessage(msg, new EmailLoadOptions { Limits = new DocumentLimits { MaxDepth = 2 } }));
        Assert.NotNull(EmailFormat.ReadMessage(msg, new EmailLoadOptions { Limits = new DocumentLimits { MaxDepth = 8 } }));

        byte[] big = Mail().Attach("big.bin", "application/octet-stream", new byte[5000]).Build();
        Assert.Throws<DocumentLimitException>(() => EmailFormat.ReadMessage(big, new EmailLoadOptions { Limits = new DocumentLimits { MaxTotalSize = 4000 } }));
    }
}
