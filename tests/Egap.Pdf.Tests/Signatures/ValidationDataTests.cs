using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

using Egap.Pdf.Signatures;
using Egap.Pdf.Signatures.Cms;

namespace Egap.Pdf.Tests.Signatures;

/// <summary>Certificates, revocation data and the security store: what is accepted as an answer, and that damaged data is skipped.</summary>
public sealed class ValidationDataTests
{
    private const string Delta = "2.5.29.27";
    private const string Scope = "2.5.29.28";

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public void ACertificateWithAnUnreadableKeyIdentifierMatchesNone()
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=Odd", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509Extension("2.5.29.14", [0x05, 0x00], false));
        using X509Certificate2 certificate = request.CreateSelfSigned(Now.AddDays(-1), Now.AddDays(1));

        Assert.False(new CmsSignerId(null, null, new byte[] { 1, 2, 3 }).Matches(certificate));
    }

    [Theory]
    [InlineData("none", RevocationStatus.Good)]
    [InlineData("delta", null)]
    [InlineData("unknown critical", null)]
    [InlineData("authorities only", null)]
    [InlineData("end entities only", RevocationStatus.Good)]
    [InlineData("indirect", null)]
    [InlineData("some reasons", null)]
    [InlineData("same point", RevocationStatus.Good)]
    [InlineData("other point", null)]
    public void ACrlSpeaksOnlyForWhatItCovers(string kind, object? expected)
    {
        using Pki pki = new();
        byte[] crl = pki.Crl(Now.AddDays(-1), Now.AddDays(1), revoked: false, Extensions(kind));

        Assert.Equal((RevocationStatus?)expected, Crl.Read(crl, pki.Leaf, pki.Root)?.Status);
    }

    [Fact]
    public void APartialCrlThatListsTheCertificateStillRevokesIt()
    {
        using Pki pki = new();
        byte[] crl = pki.Crl(Now.AddDays(-1), Now.AddDays(1), revoked: true, Extensions("some reasons"));

        Assert.Equal(RevocationStatus.Revoked, Crl.Read(crl, pki.Leaf, pki.Root)!.Status);
    }

    [Fact]
    public void ARevocationWinsOverAnEarlierGoodAnswer()
    {
        using Pki pki = new();
        byte[] good = pki.Crl(Now.AddDays(-20), Now.AddDays(10), revoked: false);
        byte[] revoked = pki.Crl(Now.AddDays(-1), Now.AddDays(10), revoked: true);

        Assert.Equal(PdfVerdict.Invalid, pki.Check([good, revoked], new PdfVerifyOptions()));
    }

    [Fact]
    public void TheSourceIsAskedWhenTheFilesAnswerIsOutOfDate()
    {
        using Pki pki = new();
        byte[] expired = pki.Crl(Now.AddDays(-20), Now.AddDays(-10), revoked: false);
        byte[] fresh = pki.Crl(Now.AddDays(-1), Now.AddDays(10), revoked: false);

        Assert.Equal(PdfVerdict.Indeterminate, pki.Check([expired], new PdfVerifyOptions()));
        Assert.Equal(PdfVerdict.Valid, pki.Check([expired], new PdfVerifyOptions { Revocation = PdfRevocationSource.Offline(crls: [fresh]) }));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(-10, RevocationStatus.Good)]
    [InlineData(25, null)]
    public void ACrlIssuedAfterTheCertificateExpiredSaysItIsGoodOnlyWhenItKeepsExpiredOnes(int? keptFromDays, object? expected)
    {
        using Pki pki = new();
        // The leaf expires in 20 days.
        (string, bool, byte[])[] kept = keptFromDays is int days ? [("2.5.29.60", false, Time(Now.AddDays(days)))] : [];
        byte[] crl = pki.Crl(Now.AddDays(21), Now.AddDays(28), revoked: false, kept);

        Assert.Equal((RevocationStatus?)expected, Crl.Read(crl, pki.Leaf, pki.Root)?.Status);
        Assert.Equal(RevocationStatus.Revoked, Crl.Read(pki.Crl(Now.AddDays(21), Now.AddDays(28), revoked: true), pki.Leaf, pki.Root)!.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCrlIsAskedWhenTheResponderDoesNotKnow(bool listed)
    {
        using Pki pki = new(ocsp: "http://ca.test/ocsp");
        byte[] unknown = pki.OcspUnknown(Now);
        byte[] crl = pki.Crl(Now.AddDays(-1), Now.AddDays(10), revoked: listed);
        using HttpClient http = new(new ByPath(path => path == "/ocsp" ? unknown : crl));

        RevocationData? data = await PdfRevocationSource.Online(http).GetAsync(pki.Leaf, pki.Root, TestContext.Current.CancellationToken);

        Assert.Equal(listed ? RevocationStatus.Revoked : RevocationStatus.Good, data!.Answer.Status);
    }

    [Fact]
    public async Task AnUnknownAnswerIsKeptWhenThereIsNoOther()
    {
        using Pki pki = new(ocsp: "http://ca.test/ocsp");
        byte[] unknown = pki.OcspUnknown(Now);
        using HttpClient http = new(new ByPath(path => path == "/ocsp" ? unknown : []));

        RevocationData? data = await PdfRevocationSource.Online(http).GetAsync(pki.Leaf, pki.Root, TestContext.Current.CancellationToken);

        Assert.Equal(RevocationStatus.Unknown, data!.Answer.Status);
    }

    [Theory]
    [InlineData(-240, PdfVerdict.Indeterminate)]
    [InlineData(-25, PdfVerdict.Indeterminate)]
    [InlineData(-23, PdfVerdict.Valid)]
    public void AnAnswerWithoutANextUpdateDoesNotLast(int issuedHoursAgo, PdfVerdict expected)
    {
        using Pki pki = new();
        byte[] crl = pki.Crl(Now.AddHours(issuedHoursAgo), null, revoked: false);

        Assert.Equal(expected, pki.Check([crl], new PdfVerifyOptions()));
    }

    [Fact]
    public void RevocationWithoutTheIssuerAtHandIsNotKnown()
    {
        using TestCertificateAuthority ca = new();
        SignedCms cms = new(new ContentInfo([1, 2, 3]), detached: true);
        cms.ComputeSignature(new CmsSigner(ca.Signer) { IncludeOption = X509IncludeOption.EndCertOnly });
        using PdfDocument pdf = PdfDocument.Open(SignedFiles.Signed(contents: cms.Encode()));

        PdfSignatureReport report = Assert.Single(pdf.Signatures).Verify(new PdfVerifyOptions());

        Assert.Equal(PdfVerdict.Indeterminate, report.Revocation);
        Assert.Contains(report.Problems, p => p.Contains("issuer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(new byte[] { 0x30, 0x03, 0x02, 0x01, 0x05 })]
    [InlineData(new byte[] { 0x30, 0x05, 0xA7, 0x03, 0x02, 0x01, 0x05 })]
    public void RevocationInformationOfAnUnknownKindIsSkipped(byte[] attribute)
    {
        using TestCertificateAuthority ca = new();
        SignedCms cms = new(new ContentInfo([1, 2, 3]), detached: true);
        CmsSigner signer = new(ca.Signer) { IncludeOption = X509IncludeOption.EndCertOnly };
        signer.Certificates.Add(ca.Root);
        signer.SignedAttributes.Add(new AsnEncodedData("1.2.840.113583.1.1.8", attribute));
        cms.ComputeSignature(signer);
        using PdfDocument pdf = PdfDocument.Open(SignedFiles.Signed(contents: cms.Encode()));

        PdfSignatureReport report = Assert.Single(pdf.Signatures).Verify(new PdfVerifyOptions { TrustAnchors = [ca.Root] });

        Assert.Equal(PdfVerdict.Indeterminate, report.Revocation);
    }

    [Fact]
    public void AStreamTheStoreListsOftenIsReadOnce()
    {
        byte[] file;
        using (PdfDocument pdf = PdfDocument.Open(SignedFiles.Base))
        {
            PdfStream stream = new(new PdfDictionary());
            stream.SetDecodedBytes(new byte[1 << 20]);
            PdfReference reference = pdf.Objects.Add(stream);
            pdf.Catalog["DSS"] = new PdfDictionary { ["CRLs"] = new PdfArray(Enumerable.Repeat<PdfObject>(reference, 200)) };
            using MemoryStream output = new();
            pdf.Save(output, new PdfSaveOptions { Mode = PdfSaveMode.Incremental });
            file = output.ToArray();
        }

        using PdfDocument saved = PdfDocument.Open(file);
        long before = GC.GetAllocatedBytesForCurrentThread();
        RevocationCheck.Store store = RevocationCheck.ReadDss(saved);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Single(store.Crls);
        Assert.InRange(allocated, 0, 16 << 20);
    }

    [Theory]
    [InlineData("http://", "http://[", null)]
    [InlineData(null, null, "broken")]
    [InlineData("http://ca.test/slow", "http://ca.test/slow", null)]
    public async Task AResponderThatCannotBeAskedGivesNoAnswer(string? ocsp, string? crl, string? broken)
    {
        using Pki pki = new(ocsp, crl, broken is not null);
        using HttpClient http = new(new TimingOut());

        RevocationData? data = await PdfRevocationSource.Online(http).GetAsync(pki.Leaf, pki.Root, TestContext.Current.CancellationToken);

        Assert.Null(data);
    }

    [Fact]
    public async Task ValidationDataAlreadyThereStillGivesTheFileAndItsTimestamp()
    {
        using TestCertificateAuthority ca = new();
        using HttpClient http = new(ca, disposeHandler: false);
        byte[] once = await Upgrade(await Signed(ca, http), ca, http, timestamp: false);

        byte[] copy = await Upgrade(once, ca, http, timestamp: false);
        byte[] stamped = await Upgrade(once, ca, http, timestamp: true);

        Assert.Equal(once, copy);
        using PdfDocument pdf = PdfDocument.Open(stamped);
        Assert.Equal([PdfSignatureKind.Approval, PdfSignatureKind.DocumentTimestamp], pdf.Signatures.Select(s => s.Kind));
        Assert.True(pdf.Signatures[1].CoversWholeFile);
    }

    [Fact]
    public async Task AStoreWithIndirectArraysIsAddedTo()
    {
        using TestCertificateAuthority ca = new();
        using HttpClient http = new(ca, disposeHandler: false);
        byte[] file;
        using (PdfDocument pdf = PdfDocument.Open(await Signed(ca, http)))
        {
            pdf.Catalog["DSS"] = pdf.Objects.Add(new PdfDictionary
            {
                ["Certs"] = pdf.Objects.Add(new PdfArray()),
                ["OCSPs"] = pdf.Objects.Add(new PdfArray()),
                ["VRI"] = pdf.Objects.Add(new PdfDictionary()),
            });
            using MemoryStream output = new();
            pdf.Save(output, new PdfSaveOptions { Mode = PdfSaveMode.Incremental });
            file = output.ToArray();
        }

        using PdfDocument upgraded = PdfDocument.Open(await Upgrade(file, ca, http, timestamp: false));

        PdfDictionary dss = upgraded.Catalog.Get<PdfDictionary>("DSS")!;
        Assert.NotEmpty(dss.Get<PdfArray>("Certs")!);
        Assert.NotEmpty(dss.Get<PdfArray>("OCSPs")!);
        Assert.NotEmpty(dss.Get<PdfDictionary>("VRI")!);
    }

    private static Task<byte[]> Signed(TestCertificateAuthority ca, HttpClient http)
    {
        PdfSignOptions options = new() { Signer = PdfSigner.FromKey(ca.SignerKey, ca.Signer, [ca.Root]), Level = PadesLevel.BaselineT, Timestamp = TestCertificateAuthority.Timestamps(http) };
        return SigningTests.Sign(SignedFiles.Base, "Sig", options);
    }

    private static async Task<byte[]> Upgrade(byte[] file, TestCertificateAuthority ca, HttpClient http, bool timestamp)
    {
        // The same responses each time, so a second upgrade finds exactly what the first one wrote.
        using HttpClient cached = new(new Cached(ca));
        using PdfDocument pdf = PdfDocument.Open(file);
        using MemoryStream output = new();
        await pdf.AddValidationDataAsync(PdfRevocationSource.Online(cached), output, timestamp ? TestCertificateAuthority.Timestamps(http) : null, TestContext.Current.CancellationToken);
        return output.ToArray();
    }

    private static (string Oid, bool Critical, byte[] Value)[] Extensions(string kind)
    {
        return kind switch
        {
            "none" => [],
            "delta" => [(Delta, true, [0x02, 0x01, 0x01])],
            "unknown critical" => [("1.3.6.1.4.1.99999.1", true, [0x05, 0x00])],
            "authorities only" => [(Scope, true, [0x30, 0x03, 0x82, 0x01, 0xFF])],
            "end entities only" => [(Scope, true, [0x30, 0x03, 0x81, 0x01, 0xFF])],
            "indirect" => [(Scope, true, [0x30, 0x03, 0x84, 0x01, 0xFF])],
            "some reasons" => [(Scope, true, [0x30, 0x04, 0x83, 0x02, 0x06, 0x40])],
            "same point" => [(Scope, true, Point(Pki.Point))],
            _ => [(Scope, true, Point("http://ca.test/other"))],
        };
    }

    private static byte[] Time(DateTimeOffset time)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        writer.WriteGeneralizedTime(time, omitFractionalSeconds: true);
        return writer.Encode();
    }

    /// <summary>An IssuingDistributionPoint naming one URI.</summary>
    private static byte[] Point(string uri)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
        using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            writer.WriteCharacterString(UniversalTagNumber.IA5String, uri, new Asn1Tag(TagClass.ContextSpecific, 6));
        }

        return writer.Encode();
    }

    /// <summary>A root and an end-entity certificate, and CRLs with whatever extensions a test wants.</summary>
    private sealed class Pki : IDisposable
    {
        public const string Point = "http://ca.test/crl";

        private readonly RSA rootKey = RSA.Create(2048);

        public Pki(string? ocsp = null, string? crl = Point, bool brokenAccess = false, string? secondCrl = null)
        {
            CertificateRequest root = new("CN=Scope Root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            Root = root.CreateSelfSigned(Now.AddDays(-30), Now.AddDays(30));
            using RSA key = RSA.Create(2048);
            CertificateRequest leaf = new("CN=Scope Leaf", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (crl is not null)
            {
                leaf.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(secondCrl is null ? [crl] : [crl, secondCrl]));
            }

            if (brokenAccess)
            {
                leaf.CertificateExtensions.Add(new X509Extension("1.3.6.1.5.5.7.1.1", [0x05, 0x00], false));
            }
            else if (ocsp is not null)
            {
                leaf.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension([ocsp], null));
            }

            Leaf = leaf.Create(Root, Now.AddDays(-20), Now.AddDays(20), [0x11]);
        }

        public X509Certificate2 Root { get; }

        public X509Certificate2 Leaf { get; }

        public byte[] Crl(DateTimeOffset thisUpdate, DateTimeOffset? nextUpdate, bool revoked, params (string Oid, bool Critical, byte[] Value)[] extensions)
        {
            AsnWriter tbs = new(AsnEncodingRules.DER);
            using (tbs.PushSequence())
            {
                tbs.WriteInteger(1);
                WriteAlgorithm(tbs);
                tbs.WriteEncodedValue(Root.SubjectName.RawData);
                tbs.WriteUtcTime(thisUpdate);
                if (nextUpdate is { } next)
                {
                    tbs.WriteUtcTime(next);
                }

                if (revoked)
                {
                    using (tbs.PushSequence())
                    using (tbs.PushSequence())
                    {
                        tbs.WriteInteger(new BigInteger(0x11));
                        tbs.WriteUtcTime(Now.AddDays(-5));
                    }
                }

                if (extensions.Length > 0)
                {
                    using (tbs.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                    using (tbs.PushSequence())
                    {
                        foreach ((string oid, bool critical, byte[] value) in extensions)
                        {
                            using (tbs.PushSequence())
                            {
                                tbs.WriteObjectIdentifier(oid);
                                if (critical)
                                {
                                    tbs.WriteBoolean(true);
                                }

                                tbs.WriteOctetString(value);
                            }
                        }
                    }
                }
            }

            byte[] signed = tbs.Encode();
            AsnWriter list = new(AsnEncodingRules.DER);
            using (list.PushSequence())
            {
                list.WriteEncodedValue(signed);
                WriteAlgorithm(list);
                list.WriteBitString(rootKey.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            }

            return list.Encode();
        }

        /// <summary>A response, signed by the root, that does not know the leaf.</summary>
        public byte[] OcspUnknown(DateTimeOffset now)
        {
            AsnReader single = new AsnReader(Ocsp.Request(Leaf, Root), AsnEncodingRules.DER).ReadSequence().ReadSequence().ReadSequence().ReadSequence();
            AsnWriter data = new(AsnEncodingRules.DER);
            using (data.PushSequence())
            {
                using (data.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2)))
                {
                    data.WriteOctetString(new byte[20]);
                }

                data.WriteGeneralizedTime(now, omitFractionalSeconds: true);
                using (data.PushSequence())
                using (data.PushSequence())
                {
                    data.WriteEncodedValue(single.ReadEncodedValue().Span);
                    data.WriteNull(new Asn1Tag(TagClass.ContextSpecific, 2));
                    data.WriteGeneralizedTime(now.AddMinutes(-1), omitFractionalSeconds: true);
                }
            }

            byte[] tbs = data.Encode();
            AsnWriter basic = new(AsnEncodingRules.DER);
            using (basic.PushSequence())
            {
                basic.WriteEncodedValue(tbs);
                WriteAlgorithm(basic);
                basic.WriteBitString(rootKey.SignData(tbs, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            }

            AsnWriter response = new(AsnEncodingRules.DER);
            using (response.PushSequence())
            {
                response.WriteEnumeratedValue(Status.Successful);
                using (response.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
                using (response.PushSequence())
                {
                    response.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.1");
                    response.WriteOctetString(basic.Encode());
                }
            }

            return response.Encode();
        }

        public PdfVerdict Check(byte[][] crls, PdfVerifyOptions options)
        {
            RevocationCheck.Store store = new([], [], [.. crls.Select(c => (ReadOnlyMemory<byte>)c)]);
            using PdfDocument pdf = PdfDocument.Open(SignedFiles.Signed());
            return RevocationCheck.Check([Leaf, Root], null, null, store, options, Now, new PdfSignatureReport(Assert.Single(pdf.Signatures)));
        }

        public void Dispose()
        {
            Root.Dispose();
            Leaf.Dispose();
            rootKey.Dispose();
        }

        private static void WriteAlgorithm(AsnWriter writer)
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.1.11");
                writer.WriteNull();
            }
        }
    }

    private enum Status
    {
        Successful = 0,
    }

    private sealed class ByPath(Func<string, byte[]> content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(content(request.RequestUri!.AbsolutePath)) });
        }
    }

    private sealed class TimingOut : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            throw new TaskCanceledException("The request timed out.");
        }
    }

    /// <summary>One response per URL, so two upgrades of a file collect the same bytes.</summary>
    private sealed class Cached(TestCertificateAuthority ca) : HttpMessageHandler
    {
        private static readonly Dictionary<(TestCertificateAuthority, Uri), byte[]> Responses = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (TestCertificateAuthority, Uri) key = (ca, request.RequestUri!);
            if (!Responses.TryGetValue(key, out byte[]? bytes))
            {
                using HttpClient inner = new(ca, disposeHandler: false);
                using HttpRequestMessage copy = new(request.Method, request.RequestUri) { Content = request.Content };
                using HttpResponseMessage response = await inner.SendAsync(copy, cancellationToken);
                bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                Responses[key] = bytes;
            }

            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }
    }

    [Fact]
    public async Task AListThatCoversTheTimeAskedAboutSettlesIt()
    {
        using Pki pki = new(secondCrl: Pki.Point + "2");
        byte[] then = pki.Crl(Now.AddDays(-20), Now.AddDays(-10), revoked: false);
        byte[] today = pki.Crl(Now.AddDays(-1), Now.AddDays(5), revoked: false);
        List<string> asked = [];
        using HttpClient http = new(new ByPath(path =>
        {
            asked.Add(path);
            return path == "/crl" ? then : today;
        }));

        RevocationData? data = await PdfRevocationSource.Online(http).GetAsync(pki.Leaf, pki.Root, Now.AddDays(-15), TestContext.Current.CancellationToken);

        Assert.Equal(RevocationStatus.Good, data!.Answer.Status);
        Assert.Equal(["/crl"], asked);
    }

    [Fact]
    public async Task AListThatCoversTheTimeAskedAboutIsChosenOfflineToo()
    {
        using Pki pki = new();
        byte[] covering = pki.Crl(Now.AddDays(-20), Now.AddDays(5), revoked: false);
        byte[] shortLived = pki.Crl(Now.AddDays(-18), Now.AddDays(-16), revoked: false);

        RevocationData? data = await PdfRevocationSource.Offline(crls: [covering, shortLived]).GetAsync(pki.Leaf, pki.Root, Now.AddDays(-15), TestContext.Current.CancellationToken);

        Assert.True(data!.Answer.NextUpdate > Now);
    }
}
