using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

using Egap.Documents.Email.Msg;

namespace Egap.Documents.Email.Tests;

/// <summary>Limits and bounds on what a message makes the reader do, and what it lists of unusual layouts.</summary>
public sealed class LimitTests
{
    private const string Headers = "From: a@example.com\r\nMIME-Version: 1.0\r\n";

    private static byte[] Latin(string text) => Encoding.Latin1.GetBytes(text);

    private static string Multi(string subtype, string boundary, params string[] parts) =>
        $"Content-Type: multipart/{subtype}; boundary={boundary}\r\n\r\n" + string.Concat(parts.Select(p => $"--{boundary}\r\n{p}\r\n")) + $"--{boundary}--\r\n";

    private static string Part(string type, string body, string? disposition = null) =>
        $"Content-Type: {type}\r\n{(disposition is null ? "" : $"Content-Disposition: {disposition}\r\n")}\r\n{body}";

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    /// <summary>An opaque signed entity (a SignedData without signers, unless given one) around <paramref name="content"/>.</summary>
    private static byte[] Signed(byte[] content, byte[]? certificate = null, byte[]? keyIdentifier = null)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            using (writer.PushSequence())
            {
                writer.WriteInteger(keyIdentifier is null ? 1 : 3);
                using (writer.PushSetOf())
                {
                }

                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("1.2.840.113549.1.7.1");
                    using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    {
                        writer.WriteOctetString(content);
                    }
                }

                if (certificate is not null)
                {
                    using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    {
                        writer.WriteEncodedValue(certificate);
                    }
                }

                using (writer.PushSetOf())
                {
                    if (keyIdentifier is not null)
                    {
                        using (writer.PushSequence())
                        {
                            writer.WriteInteger(3);
                            writer.WriteOctetString(keyIdentifier, new Asn1Tag(TagClass.ContextSpecific, 0));
                            using (writer.PushSequence())
                            {
                                writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                            }

                            using (writer.PushSequence())
                            {
                                writer.WriteObjectIdentifier("1.2.840.113549.1.1.1");
                                writer.WriteNull();
                            }

                            writer.WriteOctetString(new byte[256]);
                        }
                    }
                }
            }
        }

        return [.. Latin("Content-Type: application/pkcs7-mime; smime-type=signed-data\r\nContent-Transfer-Encoding: binary\r\n\r\n"), .. writer.Encode()];
    }

    /// <summary>Signed content holding an attached message holding signed content, <paramref name="levels"/> times.</summary>
    private static byte[] SignedMessages(int levels)
    {
        byte[] entity = Latin("Content-Type: text/plain\r\n\r\nx");
        for (int i = 0; i < levels; i++)
        {
            entity = Signed([.. Latin("Content-Type: message/rfc822\r\n\r\n"), .. entity]);
        }

        return [.. Latin(Headers), .. entity];
    }

    [Fact]
    public void SignedContentInAttachedMessagesIsUnwrappedToABoundedDepth()
    {
        EmailMessage message = EmailFormat.ReadMessage(SignedMessages(14));
        int unwrapped = 0;
        for (EmailMessage? m = message; m?.Attachments is [{ Message: { } inner }]; m = inner)
        {
            unwrapped++;
        }

        Assert.Equal(8, unwrapped);
        Assert.Throws<DocumentLimitException>(() => EmailFormat.ReadMessage(SignedMessages(6),
            new EmailLoadOptions { Limits = new DocumentLimits { MaxDepth = 4 } }));
    }

    /// <summary>
    /// A signed entity whose content is encrypted: <paramref name="opaque"/> signed data, or multipart/signed. Only the
    /// content type of the CMS structure is there, which is all that is read.
    /// </summary>
    private static string SignedEncrypted(bool opaque)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.3");
        }

        string encrypted = "Content-Type: application/pkcs7-mime; smime-type=enveloped-data\r\nContent-Transfer-Encoding: binary\r\n\r\n"
            + Encoding.Latin1.GetString(writer.Encode());
        return opaque ? Encoding.Latin1.GetString(Signed(Latin(encrypted))) : Multi("signed", "SS", encrypted, Part("application/pkcs7-signature", "x"));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void SignedEncryptedContentLeavesAnAttachedMessageAsItWas(bool opaque, bool last)
    {
        List<string> parts = [Part("text/plain", "body"), SignedEncrypted(opaque)];
        if (!last)
        {
            parts.Add(Part("text/plain", "kept", "attachment; filename=after.txt"));
        }

        string inner = Headers + "Subject: inner\r\n" + Multi("mixed", "IN", [.. parts]);
        EmailMessage message = EmailFormat.ReadMessage(Latin(Headers + Multi("mixed", "OUT", Part("message/rfc822", inner))));

        EmailAttachment attached = Assert.Single(message.Attachments);
        EmailMessage read = attached.Message!;
        Assert.True(read.IsEncrypted);
        Assert.Equal("body", read.TextBody);
        string bytes = Encoding.Latin1.GetString(attached.Data.ToArray());
        Assert.Contains("enveloped-data", bytes, StringComparison.Ordinal);
        EmailMessage again = EmailFormat.ReadMessage(attached.Data.ToArray());
        Assert.True(again.IsEncrypted);
        Assert.Equal(last ? [] : ["after.txt"], again.Attachments.Select(a => a.FileName));
        Assert.Equal(attached.Size, attached.Data.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SignedEncryptedContentAsTheWholeMessageReadsAsEncrypted(bool opaque)
    {
        EmailMessage message = EmailFormat.ReadMessage(Latin(Headers + SignedEncrypted(opaque)));
        Assert.True(message.IsEncrypted);
        Assert.Empty(message.Attachments);
    }

    [Fact]
    public void SignerWhoseKeyIdentifierDoesNotDecodeHasNoName()
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=x", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509Extension("2.5.29.14", [2, 1, 5], false));
        using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        byte[] eml = [.. Latin(Headers), .. Signed(Latin("Content-Type: text/plain\r\n\r\nx"), certificate.RawData, [1, 2, 3])];

        EmailMessage message = EmailFormat.ReadMessage(eml);
        Assert.Equal("x", message.TextBody);
        Assert.Null(Assert.Single(message.Signatures).Name);
    }

    [Fact]
    public void FilesInAnAlternativeBranchAreAttachments()
    {
        string eml = Headers + Multi("alternative", "AA",
            Part("text/plain", "Hi"),
            Multi("mixed", "BB", Part("text/html", "<p>Before"), Part("application/pdf; name=report.pdf", "x", "attachment"), Part("text/html", "<p>After")));
        EmailMessage message = EmailFormat.ReadMessage(Latin(eml));
        Assert.Contains("Before", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("report.pdf", message.Attachments.Select(a => a.FileName));
        Assert.Equal(2, message.Attachments.Count);

        string related = Headers + Multi("alternative", "AA",
            Part("text/plain", "Hi"),
            Multi("related", "BB", Part("text/html", "<p>Before"), Part("image/png; name=pic.png", "x")));
        Assert.Equal("pic.png", Assert.Single(EmailFormat.ReadMessage(Latin(related)).Attachments).FileName);

        // A passed-over branch's file is listed too; its body and the calendar are not.
        string passed = Headers + Multi("alternative", "AA",
            Multi("mixed", "BB", Part("text/plain", "Hi"), Part("application/pdf; name=a.pdf", "x")),
            Part("text/html", "<p>Shown"),
            Part("text/calendar", "BEGIN:VCALENDAR"));
        Assert.Equal("a.pdf", Assert.Single(EmailFormat.ReadMessage(Latin(passed)).Attachments).FileName);
    }

    [Fact]
    public void AttachedMessagesAreNotCopiedAtEveryLevel()
    {
        const int Levels = 50;
        string eml = Headers + string.Concat(Enumerable.Repeat("MIME-Version: 1.0\r\nContent-Type: message/rfc822\r\n\r\n", Levels))
            + "Content-Type: text/plain\r\n\r\n" + string.Concat(Enumerable.Repeat("0123456789012345678901234567890123456789012345678901234567890\r\n", 16_000));
        byte[] bytes = Latin(eml);
        EmailMessage? message = null;
        Assert.True(Allocated(() => message = EmailFormat.ReadMessage(bytes)) < 20_000_000);

        // The levels still count toward the total, as their bytes did when each was kept.
        Assert.Throws<DocumentLimitException>(() => EmailFormat.ReadMessage(bytes, new EmailLoadOptions { Limits = new DocumentLimits { MaxTotalSize = 10_000_000 } }));

        // Each level's bytes are there when asked for.
        EmailAttachment attachment = Assert.Single(message!.Attachments);
        // Written with the platform's line endings, so at least the lines without theirs.
        Assert.InRange(attachment.Size, 16_000 * 62, bytes.Length);
        Assert.Equal(attachment.Data.Length, attachment.Size);
        Assert.Single(EmailFormat.ReadMessage(attachment.Data.ToArray()).Attachments);
    }

    [Fact]
    public void AttachedSignedMessageKeepsItsBytes()
    {
        string signed = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Data", "smime-signed.eml")));
        string eml = Headers + Multi("mixed", "OUTER", Part("text/plain", "See attached"), "Content-Type: message/rfc822\r\n\r\n" + signed);
        EmailAttachment attachment = Assert.Single(EmailFormat.ReadMessage(Latin(eml)).Attachments);
        EmailMessage again = EmailFormat.ReadMessage(attachment.Data.ToArray());
        Assert.Single(again.Signatures);
        Assert.Equal("notes.txt", Assert.Single(again.Attachments).FileName);
    }

    [Fact]
    public void PartsPastTheLimitAreNotParsed()
    {
        byte[] bytes = Latin(Headers + "Content-Type: multipart/mixed; boundary=b\r\n\r\n" + string.Concat(Enumerable.Repeat("--b\r\n\r\n\r\n", 100_000)) + "--b--\r\n");
        EmailLoadOptions options = new() { Limits = new DocumentLimits { MaxEntries = 100 } };
        Assert.True(Allocated(() => Assert.Throws<DocumentLimitException>(() => EmailFormat.ReadMessage(bytes, options))) < 5_000_000);
    }

    [Fact]
    public void EnrichedParametersDoNotCopyTheBodyEachTime()
    {
        byte[] bytes = Latin(Headers + "Content-Type: text/enriched\r\n\r\n" + string.Concat(Enumerable.Repeat("<color><param>red</param>x</color>", 3000)));
        EmailMessage? message = null;
        Assert.True(Allocated(() => message = EmailFormat.ReadMessage(bytes)) < 40_000_000);
        Assert.Equal(3000, message!.HtmlBody!.Split("<span style=\"color: red\">x</span>").Length - 1);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void EnrichedTextReadsInLinearTime()
    {
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (string body in new[] { string.Concat(Enumerable.Repeat("<a", 1_000_000)), string.Concat(Enumerable.Repeat("<bold>", 100_000)) + string.Concat(Enumerable.Repeat("</italic>", 100_000)) })
        {
            EmailFormat.ReadMessage(Latin(Headers + "Content-Type: text/enriched\r\n\r\n" + body));
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData(@"{\rtf1\ansi First \objattph\'20 then done.\par}", "First", "then done.")]
    [InlineData(@"{\rtf1\ansi A {\b see \objattph  the file} B\par}", "A see", "the file B")]
    [InlineData(@"{\rtf1\ansi First {\*\objattph\'20} then done.\par}", "First", "then done.")]
    public void PlaceholderTakesOnlyItsOwnGroup(string rtf, string before, string after)
    {
        byte[] msg = new TestMsg().Set(0x001A, "IPM.Note").Set(0x0037, "S").Set(0x1009, TestMsg.CompressRtf(Latin(rtf)))
            .Attach("a.bin", "application/octet-stream", [1]).Build();
        string text = EmailFormat.Load(new MemoryStream(msg), new EmailLoadOptions { IncludeHeader = false }).GetText();
        Assert.Contains(before, text, StringComparison.Ordinal);
        Assert.Contains(after, text, StringComparison.Ordinal);
    }

    private static TestMsg Note() => new TestMsg().Set(0x001A, "IPM.Note").Set(0x0037, "S");

    [Fact]
    public void RecipientStringsCountTowardTheTotalAndAreCut()
    {
        TestMsg msg = Note();
        for (int i = 0; i < 100; i++)
        {
            msg.Recipient(1, new string('n', 1000) + i, $"n{i}@example.com");
        }

        byte[] bytes = msg.Build();
        Assert.Throws<DocumentLimitException>(() => EmailFormat.ReadMessage(bytes, new EmailLoadOptions { Limits = new DocumentLimits { MaxTotalSize = 100_000 } }));
        Assert.Equal(100, EmailFormat.ReadMessage(bytes).To.Count);

        byte[] wide = Note().Recipient(1, new string('n', 100_000), "a@example.com").Build();
        Assert.Equal(4096, EmailFormat.ReadMessage(wide).To[0].Name!.Length);
    }

    [Fact]
    public void EmbeddedMessagesAreNotCopiedAtEveryLevel()
    {
        TestMsg msg = Note().Attach("big.bin", "application/octet-stream", new byte[1 << 20]);
        for (int i = 0; i < 40; i++)
        {
            msg = Note().AttachMessage("m", msg);
        }

        byte[] bytes = msg.Build();
        EmailMessage? message = null;
        Assert.True(Allocated(() => message = EmailFormat.ReadMessage(bytes)) < 20_000_000);

        Assert.Throws<DocumentLimitException>(() => EmailFormat.ReadMessage(bytes, new EmailLoadOptions { Limits = new DocumentLimits { MaxTotalSize = 10_000_000 } }));

        EmailAttachment attachment = Assert.Single(message!.Attachments);
        Assert.True(attachment.Size > 1 << 20);
        Assert.Single(EmailFormat.ReadMessage(attachment.Data.ToArray()).Attachments);
    }

    [Fact]
    public void RepeatedFontTableWordsDoNotRecurse() => ChildProcess.Run(typeof(LimitTests), nameof(RepeatedFontTableWordsDoNotRecurse), () =>
    {
        string rtf = @"{\rtf1\ansi\fromhtml1 " + string.Concat(Enumerable.Repeat(@"\fonttbl", 200_000)) + "}";
        EmailFormat.ReadMessage(Note().Set(0x1009, TestMsg.CompressRtf(Latin(rtf))).Build());
    });
}
