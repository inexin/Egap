using System.Text;

using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary><see cref="Document.Load(Stream)"/> answers a file it cannot read with <see cref="DocumentException"/>.</summary>
public class LoadErrorTests
{
    [Theory]
    [InlineData("{\"schema_name\": \"DoclingDocument\", ")]
    [InlineData("{\"schema_name\": \"DoclingDocument\", \"body\": 3}")]
    [InlineData("{\"schema_name\": \"DoclingDocument\", \"body\": {\"children\": [{\"$ref\": 3}]}}")]
    [InlineData("%PDF-1.7 and nothing else")]
    public void ADamagedFileThrowsDocumentException(string content)
    {
        Assert.ThrowsAny<DocumentException>(() => Document.Load(new MemoryStream(Encoding.UTF8.GetBytes(content))));
    }

    [Fact]
    public void AnEncryptedPdfTakesThePasswordFromTheOptions()
    {
        byte[] bytes = Encrypted("secret");

        DocumentPasswordException none = Assert.Throws<DocumentPasswordException>(() => Document.Load(new MemoryStream(bytes)));
        Assert.False(none.WrongPassword);
        DocumentPasswordException wrong = Assert.Throws<DocumentPasswordException>(() => Load(bytes, new DocumentLoadOptions { Password = "other" }));
        Assert.True(wrong.WrongPassword);
        Assert.Contains("Hello", Load(bytes, new DocumentLoadOptions { Password = "secret" }).GetText(), StringComparison.Ordinal);
        Assert.Contains("Hello", Load(bytes, new DocumentLoadOptions { PasswordCallback = attempt => attempt == 1 ? "other" : "secret" }).GetText(), StringComparison.Ordinal);
    }

    private static Document Load(byte[] bytes, DocumentLoadOptions options)
    {
        return Document.Load(new MemoryStream(bytes), options);
    }

    private static byte[] Encrypted(string password)
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("Hello");
        MemoryStream plain = new();
        document.SaveAsPdf(plain);
        using PdfDocument pdf = PdfDocument.Open(plain.ToArray());
        MemoryStream encrypted = new();
        pdf.Save(encrypted, new PdfSaveOptions { Encryption = PdfEncryption.Aes256(password, password + "-owner") });
        return encrypted.ToArray();
    }
}
