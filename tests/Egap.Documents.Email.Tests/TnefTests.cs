using System.Text;

namespace Egap.Documents.Email.Tests;

public sealed class TnefTests
{
    private static byte[] Eml(byte[] winmail, string body = "--XX\r\nContent-Type: text/plain\r\n\r\nPlain copy of the body.\r\n") => Encoding.ASCII.GetBytes(
        "From: Ada <ada@example.com>\r\nTo: Bob <bob@example.com>\r\nSubject: From Outlook\r\nMIME-Version: 1.0\r\n"
        + "Content-Type: multipart/mixed; boundary=XX\r\n\r\n" + body
        + "--XX\r\nContent-Type: application/ms-tnef; name=winmail.dat\r\nContent-Disposition: attachment; filename=winmail.dat\r\n"
        + "Content-Transfer-Encoding: base64\r\n\r\n" + Convert.ToBase64String(winmail, Base64FormattingOptions.InsertLineBreaks) + "\r\n--XX--\r\n");

    private static byte[] Rtf(string rtf) => TestMsg.CompressRtf(Encoding.ASCII.GetBytes(rtf));

    [Fact]
    public void AttachmentsReplaceWinmailDat()
    {
        byte[] winmail = new TestTnef { PlainBody = "Plain body" }
            .Attach("report.txt", "hello"u8.ToArray(), "text/plain")
            .Attach("photo.png", [1, 2, 3])
            .Build();
        EmailMessage message = EmailFormat.ReadMessage(Eml(winmail));
        Assert.Equal(["report.txt", "photo.png"], message.Attachments.Select(a => a.FileName));
        Assert.Equal("hello"u8.ToArray(), message.Attachments[0].Data.ToArray());

        // The MIME body stays, the TNEF one being no richer.
        Assert.Equal("Plain copy of the body.", message.TextBody);
    }

    [Fact]
    public void RtfBodyReplacesThePlainCopy()
    {
        byte[] winmail = new TestTnef { PlainBody = "Plain body" }
            .Set(0x1009, Rtf(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}}\f0 Rich {\b bold} body.\par}"))
            .Attach("notes.txt", "notes"u8.ToArray(), "text/plain")
            .Build();
        byte[] eml = Eml(winmail);
        Document document = EmailFormat.Load(eml, out _);
        string text = document.GetText();
        Assert.Contains("Rich bold body.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Plain copy", text, StringComparison.Ordinal);
        Assert.Contains(document.Descendants<Run>(), r => r.Text == "bold" && r.Format.Bold == true);

        // A rich-text body shows its attachments as icons in the text.
        Assert.Single(document.Descendants<Picture>());
    }

    [Fact]
    public void HtmlWrappedInRtf()
    {
        string rtf = @"{\rtf1\ansi\ansicpg1252\fromhtml1 \deff0{\fonttbl{\f0\fswiss Arial;}}"
            + @"{\*\htmltag19 <html>}{\*\htmltag50 <body>}{\*\htmltag64 <p>}From HTML{\*\htmltag72 </p>}{\*\htmltag58 </body>}{\*\htmltag27 </html>}}";
        EmailMessage message = EmailFormat.ReadMessage(Eml(new TestTnef().Set(0x1009, Rtf(rtf)).Build()));
        Assert.Equal("<html><body><p>From HTML</p></body></html>", message.HtmlBody);
        Assert.Empty(message.Attachments);
    }

    [Fact]
    public void OnlyWinmailDat()
    {
        // The message is nothing but the file, as some servers pass Outlook's mail on.
        byte[] winmail = new TestTnef { PlainBody = "Only in TNEF." }.Attach("a.txt", "a"u8.ToArray()).Build();
        EmailMessage message = EmailFormat.ReadMessage(Eml(winmail, body: ""));
        Assert.Equal("Only in TNEF.", message.TextBody?.TrimEnd());
        Assert.Equal("a.txt", Assert.Single(message.Attachments).FileName);
    }

    [Fact]
    public void BrokenWinmailDatStaysAnAttachment()
    {
        byte[] broken = new TestTnef().Attach("a.txt", "a"u8.ToArray()).Build()[..30];
        EmailMessage message = EmailFormat.ReadMessage(Eml(broken));
        Assert.Equal("winmail.dat", Assert.Single(message.Attachments).FileName);

        byte[] garbage = [0x78, 0x9F, 0x3E, 0x22, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
        Assert.Equal("winmail.dat", Assert.Single(EmailFormat.ReadMessage(Eml(garbage)).Attachments).FileName);
    }
}
