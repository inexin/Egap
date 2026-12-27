# Signatures

Egap signs with .NET's own cryptography: PAdES baseline levels B-B to B-LTA, with approval and certification signatures,
timestamps and visible appearances. Signing always writes to a new stream, as an incremental update.

```csharp
using System.Security.Cryptography.X509Certificates;
using Egap.Pdf;

using HttpClient http = new();
using PdfDocument pdf = PdfDocument.Open("in.pdf");
using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile("me.pfx", "password");
await using (FileStream signed = File.Create("signed.pdf"))
{
    await pdf.SignAsync("Signature1", new PdfSignOptions             // PAdES, incremental, written to a new stream
    {
        Signer = PdfSigner.FromCertificate(certificate),
        Level = PadesLevel.BaselineT,
        Timestamp = new PdfTimestampClient(new Uri("https://tsa.example.com"), http),  // Egap opens no connection itself
    }, signed);
}
```

Egap never opens a network connection on its own. Timestamps and revocation data come through the `HttpClient` you pass.
Keys that live elsewhere (a smart card, an HSM, a cloud service) sign through any `RSA` or `ECDsa` object, or through deferred
signing.

## Verifying

```csharp
using System.Security.Cryptography.X509Certificates;
using Egap.Pdf;

X509Certificate2 root = X509CertificateLoader.LoadCertificateFromFile("root.cer");
using PdfDocument check = PdfDocument.Open("signed.pdf");
foreach (PdfSignature signature in check.Signatures)
{
    PdfSignatureReport report = signature.Verify(new PdfVerifyOptions { TrustAnchors = [root] });
    Console.WriteLine($"{signature.Name}: {report.Integrity} {report.Chain} {report.Timestamp} {report.ChangesSince}");
}
```

The report gives a verdict for integrity, the certificate chain, revocation and the timestamp, and lists every change made
after signing, each one rated allowed, suspicious or disallowed. Trust anchors always come from you.
Anything but white space after a file's last `%%EOF` counts as one more revision, so a signature before it does not
cover the whole file and what was added there is judged like any other change.

A change is judged against the certification level and the fields a signature or a signed field locks: filling in forms,
annotating (which includes new annotations, their appearances and new empty signature fields) or nothing.
A revision too large to compare in full does not count as valid. A new document timestamp counts as validation data only
when its field shows nothing and has no action; one that shows on a page is judged as a new signature.

Revocation data is taken from the file first. A revocation by the time the signature is known to exist wins over any good
status; when the file holds no answer that is current at that time, the `Revocation` source of the options is asked. A
delta CRL, an indirect CRL, or one whose issuing distribution point leaves the certificate out says nothing about it.
A good answer that names no next update counts only when issued at most 24 hours before that time.
An offline source gives an answer that knows the certificate before a newer OCSP answer that does not.
A good answer issued after the certificate expired counts only when it says it still covers expired certificates (a CRL's
`expiredCertsOnCRL`, an OCSP archive cutoff). When an issuer's
certificate is not at hand, revocation is indeterminate.

Signing a field with seed values (`/SV`) fails when a required one is not met, such as the certificate's subject name.
It also fails for required values Egap cannot honour: a legal attestation, `/LockDocument true`, a named appearance
filter or a version above 2.

A timestamp authority's certificates are checked for revocation too: a revoked one makes the timestamp invalid, and
missing revocation data only adds a warning. A signature may carry several timestamps; the report takes the best.

## Smart cards and HSMs (PKCS#11)

A key on a smart card, a USB token or an HSM is reached through its PKCS#11 library. Egap does not load native libraries,
so the PKCS#11 calls come from a library you choose, such as [Pkcs11Interop](https://github.com/Pkcs11Interop/Pkcs11Interop)
(Apache-2.0). Wrap the token's signing call in an `RSA` (or `ECDsa`) whose `SignHash` asks the token, and pass it to
`PdfSigner.FromKey` with the certificate read from the token. The private key never leaves the device.

```csharp
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Egap.Pdf;

// signOnToken stands for the PKCS#11 call: with Pkcs11Interop, session.Sign(new Mechanism(CKM.CKM_RSA_PKCS), key, digestInfo).
Func<byte[], byte[]> signOnToken = digestInfo => throw new NotImplementedException("call the token here");
X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(File.ReadAllBytes("token-certificate.cer"));

using PdfDocument pdf = PdfDocument.Open("contract.pdf");
using RSA tokenKey = new TokenRsa(certificate, signOnToken);
await using FileStream output = File.Create("contract-signed.pdf");
await pdf.SignAsync("Signature1", new PdfSignOptions { Signer = PdfSigner.FromKey(tokenKey, certificate) }, output);

/// <summary>An RSA key whose private operation runs on a PKCS#11 token; it signs SHA-256 digests with PKCS#1 v1.5 padding.</summary>
sealed class TokenRsa : RSA
{
    // The DER prefix of a SHA-256 DigestInfo (RFC 8017 9.2), which CKM_RSA_PKCS expects in front of the digest.
    private static readonly byte[] Sha256Prefix = [0x30, 0x31, 0x30, 0x0d, 0x06, 0x09, 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x02, 0x01, 0x05, 0x00, 0x04, 0x20];
    private readonly X509Certificate2 certificate;
    private readonly Func<byte[], byte[]> signOnToken;

    public TokenRsa(X509Certificate2 certificate, Func<byte[], byte[]> signOnToken)
    {
        this.certificate = certificate;
        this.signOnToken = signOnToken;
        using RSA publicKey = certificate.GetRSAPublicKey()!;
        KeySizeValue = publicKey.KeySize;               // the size of the signatures it makes
        LegalKeySizesValue = [new KeySizes(KeySizeValue, KeySizeValue, 0)];
    }

    public override byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding)
    {
        if (hashAlgorithm != HashAlgorithmName.SHA256 || padding != RSASignaturePadding.Pkcs1)
        {
            throw new CryptographicException("The token signs SHA-256 with PKCS#1 v1.5 padding.");
        }

        return signOnToken([.. Sha256Prefix, .. hash]);
    }

    public override RSAParameters ExportParameters(bool includePrivateParameters)
    {
        using RSA publicKey = certificate.GetRSAPublicKey()!;
        return includePrivateParameters ? throw new CryptographicException("The private key stays on the token.") : publicKey.ExportParameters(false);
    }

    public override void ImportParameters(RSAParameters parameters) => throw new NotSupportedException();
}
```

Egap signs with SHA-256 and PKCS#1 v1.5 padding by default, so this is all a token has to do. For a token reached
over a network, or a signing service with its own API, deferred signing (`PrepareSignatureAsync`) hands out the bytes to
sign and takes the signature back later.

## Recipes

Short answers to common tasks in this area. Each one is complete: open, change, save.

### Sign a document

```csharp
using System.Security.Cryptography.X509Certificates;
using Egap.Pdf;

using PdfDocument pdf = PdfDocument.Open("contract.pdf");
using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile("me.pfx", "password");
await using FileStream signed = File.Create("contract-signed.pdf");
await pdf.SignAsync("Signature1", new PdfSignOptions { Signer = PdfSigner.FromCertificate(certificate) }, signed);
```

A key on a smart card or an HSM signs the same way, through an `RSA` that calls the device; see
[Smart cards and HSMs](#smart-cards-and-hsms-pkcs11).
