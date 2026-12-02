using System.Text;

namespace Egap.Documents.Email.Tests;

public sealed class SmimeTests
{
    private static byte[] Sample(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Data", name));

    private static void SignedBy(EmailMessage message)
    {
        EmailSignature signature = Assert.Single(message.Signatures);
        Assert.Equal("Ada Example (Egap test)", signature.Name);
        Assert.Equal("ada@example.com", signature.Address);
        Assert.NotNull(signature.SigningTime);
        Assert.False(message.IsEncrypted);
    }

    [Theory]
    [InlineData("smime-signed.eml")]
    [InlineData("smime-opaque.eml")]
    public void SignedShowsItsContent(string name)
    {
        EmailMessage message = EmailFormat.ReadMessage(Sample(name));
        Assert.Equal("This message is signed.", message.TextBody?.TrimEnd());
        Assert.Equal("notes.txt", Assert.Single(message.Attachments).FileName);
        SignedBy(message);

        // Outlook prints the content and lists the content's attachments, not the signature.
        Document document = EmailFormat.Load(Sample(name), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Empty(warnings);
        string text = document.GetText();
        Assert.Contains("This message is signed.", text, StringComparison.Ordinal);
        Assert.Contains("notes.txt", text, StringComparison.Ordinal);
        Assert.DoesNotContain("smime.p7", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EncryptedIsLeftOutWithAWarning()
    {
        EmailMessage message = EmailFormat.ReadMessage(Sample("smime-encrypted.eml"));
        Assert.True(message.IsEncrypted);
        Assert.Empty(message.Attachments);
        Assert.Null(message.TextBody);

        Document document = EmailFormat.Load(Sample("smime-encrypted.eml"), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Equal(ConversionWarningKind.EncryptedContentDropped, Assert.Single(warnings).Kind);
        Assert.Contains("Encrypted", document.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void DamagedSignatureStillShowsTheContent()
    {
        string eml = Encoding.ASCII.GetString(Sample("smime-signed.eml"));
        int at = eml.IndexOf("MII", StringComparison.Ordinal);
        string broken = eml[..at] + "AAAA" + eml[(at + 4)..];
        EmailMessage message = EmailFormat.ReadMessage(Encoding.ASCII.GetBytes(broken));
        Assert.Equal("This message is signed.", message.TextBody?.TrimEnd());
        Assert.Empty(message.Signatures);
    }

    private static TestMsg Item(string messageClass) => new TestMsg()
        .Set(0x001A, messageClass)
        .Set(0x0037, "Signed in Outlook")
        .Set(0x0042, "Ada Example").Set(0x0065, "ada@example.com").Set(0x0064, "SMTP");

    [Fact]
    public void MsgMultipartSigned()
    {
        string eml = Encoding.ASCII.GetString(Sample("smime-signed.eml"));
        byte[] entity = Encoding.ASCII.GetBytes(eml[eml.IndexOf("Content-Type: multipart/signed", StringComparison.Ordinal)..]);
        byte[] msg = Item("IPM.Note.SMIME.MultipartSigned").Attach("smime.p7m", "multipart/signed", entity).Build();
        EmailMessage message = EmailFormat.ReadMessage(msg);
        Assert.Equal("This message is signed.", message.TextBody?.TrimEnd());
        Assert.Equal("notes.txt", Assert.Single(message.Attachments).FileName);
        SignedBy(message);
    }

    [Fact]
    public void MsgOpaqueSignedAndEncrypted()
    {
        static byte[] Der(string name)
        {
            string eml = Encoding.ASCII.GetString(Sample(name)).ReplaceLineEndings("\n");
            return Convert.FromBase64String(eml[(eml.IndexOf("\n\n", StringComparison.Ordinal) + 2)..]);
        }

        EmailMessage signed = EmailFormat.ReadMessage(Item("IPM.Note.SMIME").Attach("smime.p7m", "application/pkcs7-mime", Der("smime-opaque.eml")).Build());
        Assert.Equal("This message is signed.", signed.TextBody?.TrimEnd());
        SignedBy(signed);

        EmailMessage encrypted = EmailFormat.ReadMessage(Item("IPM.Note.SMIME").Attach("smime.p7m", "application/pkcs7-mime", Der("smime-encrypted.eml")).Build());
        Assert.True(encrypted.IsEncrypted);
        Assert.Empty(encrypted.Attachments);
    }
}
