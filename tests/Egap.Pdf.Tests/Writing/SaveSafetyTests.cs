using System.Security.Cryptography.X509Certificates;

using Egap.Pdf.Objects;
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

    [Fact]
    public void ASaveThatFailsLeavesTheFileThatWasThere()
    {
        string path = Path.Combine(folder, "there.pdf");
        File.WriteAllBytes(path, SignedFiles.Base);
        using PdfDocument pdf = PdfDocument.Create();

        // A linearized file needs a page.
        Assert.Throws<PdfException>(() => pdf.Save(path, new PdfSaveOptions { Linearize = true }));

        Assert.Equal(SignedFiles.Base, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public void TheTemporaryFileOfASaveIsTheOwnersAlone()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes.");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(folder, "private.pdf");
        File.WriteAllBytes(path, SignedFiles.Base);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        List<UnixFileMode> seen = [];
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfStream probe = new(new PdfDictionary());
        probe.ReplaceData(new Probe(() =>
        {
            foreach (string other in Directory.GetFiles(folder).Where(f => f != path))
            {
                if (!OperatingSystem.IsWindows())
                {
                    seen.Add(File.GetUnixFileMode(other));
                }
            }
        }));
        pdf.Catalog["Probe"] = pdf.Objects.Add(probe);

        pdf.Save(path);

        Assert.NotEmpty(seen);
        Assert.All(seen, mode => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode));
    }

    [Fact]
    public void AFileThatCannotBeReplacedIsWrittenInto()
    {
        string path = Path.Combine(folder, "there.pdf");
        File.WriteAllBytes(path, SignedFiles.Signed());
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();

        // Windows: a file another holds without letting it be deleted. Elsewhere: a folder nothing new can be made in.
        UnixFileMode mode = default;
        FileStream? held = null;
        if (OperatingSystem.IsWindows())
        {
            held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        else
        {
            mode = File.GetUnixFileMode(folder);
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        try
        {
            pdf.Save(path);
        }
        finally
        {
            held?.Dispose();
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(folder, mode);
            }
        }

        using PdfDocument saved = PdfDocument.Open(path, new PdfReadOptions { Strict = true });
        Assert.Single(saved.Pages);
        Assert.Empty(saved.Signatures);
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public void SavingOverAnotherFileKeepsItsPermissions()
    {
        string path = Path.Combine(folder, "private.pdf");
        File.WriteAllBytes(path, SignedFiles.Base);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        pdf.Save(path);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }

        using PdfDocument saved = PdfDocument.Open(path);
        Assert.Single(saved.Pages);
    }

    [Fact]
    public void AfterARewriteOverItselfLaterSavesStillWork()
    {
        string path = Path.Combine(folder, "a.pdf");
        PdfSaveOptions rewrite = new() { Mode = PdfSaveMode.Rewrite, Compression = PdfCompression.None, Deterministic = true };
        using (PdfDocument made = PdfDocument.Create())
        {
            made.Pages.AddBlank();
            made.Pages[0].Rotate = 90;
            made.Save(path, rewrite);
        }

        using PdfDocument pdf = PdfDocument.Open(path);
        pdf.Pages[0].Rotate = 270;
        pdf.Save(path, rewrite);
        pdf.Pages[0].Rotate = 180;
        pdf.Save(path);
        string other = Path.Combine(folder, "b.pdf");
        pdf.Save(other);

        using PdfDocument saved = PdfDocument.Open(other);
        Assert.Equal(180, saved.Pages[0].Rotate);
    }

    [Fact]
    public void AFileWhoseNameDiffersOnlyInCaseIsAnotherFile()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            return;
        }

        string path = Path.Combine(folder, "Report.pdf");
        File.WriteAllBytes(path, SignedFiles.Base);
        using PdfDocument pdf = PdfDocument.Open(path);
        pdf.Pages[0].Rotate = 90;

        pdf.Save(Path.Combine(folder, "report.pdf"));

        Assert.Equal(SignedFiles.Base, File.ReadAllBytes(path));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
    }

    /// <summary>Stream data that says when a save reads it.</summary>
    private sealed class Probe(Action onRead) : StreamData
    {
        public override long Length => 1;

        public override byte[] Read()
        {
            onRead();
            return [0];
        }
    }
}
