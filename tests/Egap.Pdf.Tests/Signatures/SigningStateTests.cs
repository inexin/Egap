using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egami.Drawing;

namespace Egap.Pdf.Tests.Signatures;

/// <summary>What signing leaves in the document and the file: where the look goes, what a lock writes and what a failed attempt leaves behind.</summary>
public sealed class SigningStateTests
{
    [Fact]
    public async Task TheLookGoesOnTheFieldsWidgets()
    {
        byte[] file = WithField(field: field => field["Kids"] = new PdfArray());
        (X509Certificate2 certificate, AsymmetricAlgorithm key) = CmsTests.SelfSigned("p256");
        using (certificate)
        using (key)
        {
            PdfSignOptions options = new() { Signer = PdfSigner.FromKey(key, certificate), Appearance = PdfSignatureAppearance.Default(0, new RectF(10, 10, 100, 40)) };
            using PdfDocument pdf = PdfDocument.Open(await SigningTests.Sign(file, "Sig", options));

            PdfSignature signature = Assert.Single(pdf.Signatures);
            Assert.NotNull(Assert.Single(signature.Field.Widgets).Dictionary.Get<PdfDictionary>("AP"));
            Assert.Null(signature.Field.Dictionary.Get("AP"));
        }
    }

    [Fact]
    public async Task ALocksLevelIsWritten()
    {
        (X509Certificate2 certificate, AsymmetricAlgorithm key) = CmsTests.SelfSigned("p256");
        using (certificate)
        using (key)
        {
            PdfSignOptions options = new() { Signer = PdfSigner.FromKey(key, certificate), FieldLock = new PdfFieldLock(PdfFieldLockAction.All, [], PdfCertification.NoChanges) };
            using PdfDocument pdf = PdfDocument.Open(await SigningTests.Sign(SignedFiles.Base, "Sig", options));

            Assert.Equal(PdfCertification.NoChanges, Assert.Single(pdf.Signatures).FieldLock!.Certification);
        }
    }

    [Fact]
    public async Task CertifyingKeepsAnIndirectPermissionsDictionary()
    {
        byte[] file;
        using (PdfDocument pdf = PdfDocument.Open(SignedFiles.Base))
        {
            pdf.Catalog["Perms"] = pdf.Objects.Add(new PdfDictionary());
            using MemoryStream output = new();
            pdf.Save(output, new PdfSaveOptions { Mode = PdfSaveMode.Incremental });
            file = output.ToArray();
        }

        (X509Certificate2 certificate, AsymmetricAlgorithm key) = CmsTests.SelfSigned("p256");
        using (certificate)
        using (key)
        {
            PdfSignOptions options = new() { Signer = PdfSigner.FromKey(key, certificate), Certification = PdfCertification.FormFillingAndSigning };
            using PdfDocument signed = PdfDocument.Open(await SigningTests.Sign(file, "Sig", options));

            Assert.IsType<PdfReference>(signed.Catalog["Perms"]);
            Assert.NotNull(signed.Catalog.Get<PdfDictionary>("Perms")!.Get<PdfDictionary>("DocMDP"));
        }
    }

    [Theory]
    [InlineData("Sig")]
    [InlineData("Other")]
    public async Task AFailedAttemptLeavesNoSignatureBehind(string secondField)
    {
        (X509Certificate2 certificate, AsymmetricAlgorithm key) = CmsTests.SelfSigned("p256");
        using (certificate)
        using (key)
        {
            PdfSignOptions options = new() { Signer = PdfSigner.FromKey(key, certificate), Certification = PdfCertification.FormFillingAndSigning };
            using PdfDocument pdf = PdfDocument.Open(SignedFiles.Base);
            using MemoryStream full = new(new byte[16], writable: true);
            await Assert.ThrowsAsync<NotSupportedException>(() => pdf.SignAsync("Sig", options, full, TestContext.Current.CancellationToken));
            Assert.False(pdf.IsReadOnly);
            Assert.Empty(pdf.Signatures);
            Assert.Null(pdf.Catalog.Get("Perms"));

            using MemoryStream output = new();
            await pdf.SignAsync(secondField, options, output, TestContext.Current.CancellationToken);

            using PdfDocument signed = PdfDocument.Open(output.ToArray());
            PdfSignature signature = Assert.Single(signed.Signatures);
            Assert.Equal(secondField, signature.Name);
            SigningTests.AssertVerifies(signature, certificate);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATimestampOrValidationDataThatCarriesABreakingChangeSaysSo(bool validationData)
    {
        using TestCertificateAuthority ca = new();
        using HttpClient http = new(ca, disposeHandler: false);
        using PdfDocument pdf = PdfDocument.Open(SignedFiles.PathOf("pyhanko-form-certify-1.pdf"), new PdfReadOptions { Strict = true });
        ((PdfTextField)pdf.Form.GetAllFields().First(f => f.FullName == "Name")).Value = "Ada";
        using MemoryStream output = new();

        PdfException e = await Assert.ThrowsAsync<PdfException>(() => validationData
            ? pdf.AddValidationDataAsync(PdfRevocationSource.Online(http), output, null, TestContext.Current.CancellationToken)
            : pdf.TimestampAsync(TestCertificateAuthority.Timestamps(http), output, null, TestContext.Current.CancellationToken));

        Assert.Equal(PdfWarningCode.SignatureInvalidated, e.Code);
        Assert.Equal(0, output.Length);
    }

    /// <summary>The base file with an unsigned signature field whose widget is a kid of its own.</summary>
    private static byte[] WithField(Action<PdfDictionary> field)
    {
        using PdfDocument pdf = PdfDocument.Open(SignedFiles.Base);
        PdfDictionary dictionary = new() { ["FT"] = PdfName.Get("Sig"), ["T"] = PdfString.FromText("Sig") };
        field(dictionary);
        PdfReference parent = pdf.Objects.Add(dictionary);
        PdfReference widget = pdf.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Annot"),
            ["Subtype"] = PdfName.Get("Widget"),
            ["Parent"] = parent,
            ["Rect"] = new PdfArray([new PdfInteger(10), new PdfInteger(10), new PdfInteger(110), new PdfInteger(50)]),
        });
        dictionary.Get<PdfArray>("Kids")!.Add(widget);
        pdf.Pages[0].Dictionary["Annots"] = new PdfArray([widget]);
        pdf.Catalog["AcroForm"] = new PdfDictionary { ["Fields"] = new PdfArray([parent]) };
        using MemoryStream output = new();
        pdf.Save(output, new PdfSaveOptions { Mode = PdfSaveMode.Incremental });
        return output.ToArray();
    }
}
