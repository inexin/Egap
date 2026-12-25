using System.Security.Cryptography.X509Certificates;

using Egap.Pdf.Tests.Parsing;
using Egap.Pdf.Tests.Signatures;

namespace Egap.Pdf.Tests.Writing;

public sealed class SaveSafetyTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("egap-save-").FullName;

    public void Dispose()
    {
        Directory.Delete(folder, recursive: true);
    }

    [Theory]
    [InlineData(PdfSaveMode.Incremental)]
    [InlineData(PdfSaveMode.Rewrite)]
    public void SavingThroughAnotherNameOfTheOpenedFileKeepsItsContent(PdfSaveMode mode)
    {
        // Larger than what reading keeps cached, so the save has to read the file while writing.
        byte[] payload = new byte[2 * 1024 * 1024];
        new Random(1).NextBytes(payload);
        string path = Path.Combine(folder, "original.pdf");
        using (PdfDocument made = PdfDocument.Create())
        {
            made.Pages.AddBlank();
            made.Attachments.Add("data.bin", payload);
            made.Save(path);
        }

        // Another name for the same file that needs no special rights: the long-path prefix on Windows, a link elsewhere.
        string other = @"\\?\" + path;
        if (!OperatingSystem.IsWindows())
        {
            other = Path.Combine(folder, "link.pdf");
            File.CreateSymbolicLink(other, path);
        }

        using (PdfDocument pdf = PdfDocument.Open(path))
        {
            pdf.Pages.AddBlank();
            pdf.Save(other, new PdfSaveOptions { Mode = mode });
        }

        using PdfDocument saved = PdfDocument.Open(path);
        Assert.Equal(2, saved.Pages.Count);
        Assert.Equal(payload, Assert.Single(saved.Attachments).GetBytes());
        if (!OperatingSystem.IsWindows())
        {
            Assert.NotNull(new FileInfo(other).LinkTarget);
        }
    }

    [Fact]
    public void AnInPlaceSaveIsANewRevision()
    {
        string path = Path.Combine(folder, "signed.pdf");
        File.WriteAllBytes(path, SignedFiles.Signed());
        using PdfDocument pdf = PdfDocument.Open(path);
        Assert.True(Assert.Single(pdf.Signatures).CoversWholeFile);
        int revisions = pdf.Revisions.Count;

        pdf.Pages[0].Rotate = 90;
        pdf.Save(path);

        Assert.Equal(revisions + 1, pdf.Revisions.Count);
        Assert.False(Assert.Single(pdf.Signatures).CoversWholeFile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NothingIsAppendedAsAnUpdateAfterContentWasRemoved(bool sanitize)
    {
        using PdfDocument pdf = PdfDocument.Open(SignedFiles.Base);
        if (sanitize)
        {
            pdf.Sanitize();
        }
        else
        {
            pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(0, 0, 595, 842)));
            pdf.ApplyRedactions();
        }

        (X509Certificate2 certificate, _) = CmsTests.SelfSigned("rsa", "CN=Egap Signer");
        using (certificate)
        {
            PdfSignOptions options = new() { Signer = PdfSigner.FromCertificate(certificate) };
            using MemoryStream output = new();

            await Assert.ThrowsAsync<PdfException>(() => pdf.SignAsync("Signature1", options, output, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<PdfException>(() => pdf.PrepareSignatureAsync("Signature1", options, output, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<PdfException>(() => pdf.AddValidationDataAsync(PdfRevocationSource.Offline(), output, cancellationToken: TestContext.Current.CancellationToken));

            Assert.Equal(0, output.Length);
        }
    }

    [Fact]
    public void ACompactSaveKeepsLayersThatShareAName()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [3 0 R 4 0 R] /D << /ON [3 0 R] /OFF [4 0 R] >> >> >>")
            .Object(2, "<< /Type /Pages /Kids [] /Count 0 >>")
            .Object(3, "<< /Type /OCG /Name (Layer 1) >>")
            .Object(4, "<< /Type /OCG /Name (Layer 1) >>");
        file.StartXref(file.XrefTable("/Size 5 /Root 1 0 R"));
        using MemoryStream output = new();
        using (PdfDocument pdf = PdfDocument.Open(file.ToArray()))
        {
            pdf.Save(output, new PdfSaveOptions { Compression = PdfCompression.Compact, MergeIdenticalObjects = true });
        }

        using PdfDocument saved = PdfDocument.Open(output.ToArray());

        Assert.Equal([true, false], saved.Layers.Select(l => l.IsVisible));
    }
}
