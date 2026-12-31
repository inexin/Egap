using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egap.Pdf.Signatures.Cms;

namespace Egap.Pdf.Signatures;

/// <summary>
/// The revocation verdict (Phase 5 design Q8): every certificate of the signer's chain below the trust anchor needs an OCSP
/// response or CRL saying it was not revoked at the time the signature is known to exist (its timestamp, else the
/// verification time). Data comes from the file first (the DSS, the CMS's CRLs and Adobe's revocation attribute), then
/// from the options' revocation source, which is the only way anything is fetched. A timestamp authority's chain is checked
/// too: there a revocation of any date is final, and what cannot be found out is only a warning.
/// </summary>
internal static class RevocationCheck
{
    private const string OcspNoCheck = "1.3.6.1.5.5.7.48.1.5";

    /// <summary>What the file's Document Security Store holds: certificates, OCSP responses and CRLs.</summary>
    internal sealed record Store(List<X509Certificate2> Certificates, List<ReadOnlyMemory<byte>> Ocsps, List<ReadOnlyMemory<byte>> Crls);

    public static Store ReadDss(PdfDocument document)
    {
        Store store = new([], [], []);
        if (document.Catalog.Get<PdfDictionary>("DSS") is not { } dss)
        {
            return store;
        }

        DssStreams streams = new();
        foreach ((_, byte[] bytes) in streams.Read(dss.Get<PdfArray>("Certs")))
        {
            try
            {
                store.Certificates.Add(X509CertificateLoader.LoadCertificate(bytes));
            }
            catch (CryptographicException)
            {
            }
        }

        store.Ocsps.AddRange(streams.Read(dss.Get<PdfArray>("OCSPs")).Select(s => (ReadOnlyMemory<byte>)s.Bytes));
        store.Crls.AddRange(streams.Read(dss.Get<PdfArray>("CRLs")).Select(s => (ReadOnlyMemory<byte>)s.Bytes));
        return store;
    }

    public static PdfVerdict Check(IReadOnlyList<X509Certificate2> chain, CmsSignedData? cms, CmsSignerInfo? signer, Store dss, PdfVerifyOptions options, DateTimeOffset time, PdfSignatureReport report, bool authority = false)
    {
        // What leaves a signer's certificate undecided is only worth a warning for a timestamp authority's.
        Action<string> undecided = authority ? report.Warning : report.Problem;
        PdfVerdict missing = authority ? PdfVerdict.Valid : PdfVerdict.Indeterminate;
        if (chain.Count == 0)
        {
            undecided("Revocation was not checked: no certificate chain was built.");
            return missing;
        }

        List<ReadOnlyMemory<byte>> ocsps = [.. dss.Ocsps];
        List<ReadOnlyMemory<byte>> crls = [.. dss.Crls];
        if (cms is not null)
        {
            crls.AddRange(cms.Crls.Select(c => (ReadOnlyMemory<byte>)c));
        }

        if (signer is not null)
        {
            ReadArchival(signer, ocsps, crls);
        }

        PdfVerdict verdict = PdfVerdict.Valid;
        for (int i = 0; i + 1 < chain.Count; i++)
        {
            X509Certificate2 certificate = chain[i], issuer = chain[i + 1];
            if (LongTermWriter.IsSelfIssued(certificate) || certificate.Extensions[OcspNoCheck] is not null)
            {
                continue;
            }

            RevocationData? data = PdfRevocationSource.Best(PdfRevocationSource.Answers(ocsps, crls, certificate, issuer), time);
            if ((data is null || !Settles(data.Answer, time)) && options.Revocation is { } source)
            {
                try
                {
                    if (source.GetAsync(certificate, issuer, time, CancellationToken.None).GetAwaiter().GetResult() is { } asked)
                    {
                        data = PdfRevocationSource.Best(data is null ? [asked] : [data, asked], time);
                    }
                }
                catch (HttpRequestException e)
                {
                    undecided($"Revocation data for {certificate.Subject} could not be fetched: {e.Message}");
                }
            }

            string who = certificate.GetNameInfo(X509NameType.SimpleName, false);
            if (data is null)
            {
                undecided($"There is no revocation data for {who}.");
                verdict = Worse(verdict, missing);
                continue;
            }

            RevocationAnswer answer = data.Answer;
            switch (answer.Status)
            {
                case RevocationStatus.Revoked when authority:
                    report.Problem($"{who}, of the timestamp authority's chain, has been revoked ({answer.Source}).");
                    verdict = PdfVerdict.Invalid;
                    break;
                case RevocationStatus.Revoked when answer.RevokedAt is { } revoked && revoked <= time:
                    report.Problem($"{who} was revoked on {revoked:yyyy-MM-dd HH:mm} UTC ({answer.Source}), before the signature is known to exist.");
                    verdict = PdfVerdict.Invalid;
                    break;
                case RevocationStatus.Revoked:
                    report.Warning($"{who} was revoked after the time its timestamp proves ({answer.Source}).");
                    break;
                case RevocationStatus.Unknown:
                    undecided($"The OCSP responder does not know {who}.");
                    verdict = Worse(verdict, missing);
                    break;
                default:
                    if (!PdfRevocationSource.Covers(answer, time))
                    {
                        undecided(answer.NextUpdate is null
                            ? $"The {answer.Source} data for {who} names no next update and is too old to say anything about the time the signature is known to exist."
                            : $"The {answer.Source} data for {who} expired before the signature is known to exist.");
                        verdict = Worse(verdict, missing);
                    }

                    break;
            }
        }

        // A chain that stops short of a root or an anchor leaves its last certificate unchecked: its issuer is not at hand.
        X509Certificate2 last = chain[^1];
        if (!LongTermWriter.IsSelfIssued(last) && last.Extensions[OcspNoCheck] is null && !options.TrustAnchors.Any(a => a.RawData.AsSpan().SequenceEqual(last.RawData)))
        {
            undecided($"Revocation of {last.GetNameInfo(X509NameType.SimpleName, false)} was not checked: its issuer's certificate is not at hand.");
            verdict = Worse(verdict, missing);
        }

        return verdict;
    }

    /// <summary>Whether no other answer is needed: a revocation, or a good status that is not out of date at <paramref name="time"/>.</summary>
    private static bool Settles(RevocationAnswer answer, DateTimeOffset time)
    {
        return answer.Status == RevocationStatus.Revoked || (answer.Status == RevocationStatus.Good && PdfRevocationSource.Covers(answer, time));
    }

    private static PdfVerdict Worse(PdfVerdict a, PdfVerdict b)
    {
        return a == PdfVerdict.Invalid || b == PdfVerdict.Invalid ? PdfVerdict.Invalid : a == PdfVerdict.Indeterminate || b == PdfVerdict.Indeterminate ? PdfVerdict.Indeterminate : PdfVerdict.Valid;
    }

    /// <summary>Adobe's revocation information in a signed attribute (ISO 32000-2, 12.8.3.3.2): CRLs [0] and OCSP responses [1].</summary>
    private static void ReadArchival(CmsSignerInfo signer, List<ReadOnlyMemory<byte>> ocsps, List<ReadOnlyMemory<byte>> crls)
    {
        foreach (CmsAttribute attribute in signer.SignedAttributes.Where(a => a.Oid == CmsOids.AdobeRevocationInfoArchival))
        {
            foreach (ReadOnlyMemory<byte> value in attribute.Values)
            {
                try
                {
                    AsnReader archival = new AsnReader(value, AsnEncodingRules.BER).ReadSequence();
                    while (archival.HasData)
                    {
                        Asn1Tag tag = archival.PeekTag();
                        if (tag.TagClass != TagClass.ContextSpecific || tag.TagValue > 1)
                        {
                            archival.ReadEncodedValue();
                            continue;
                        }

                        AsnReader items = archival.ReadSequence(tag).ReadSequence();
                        while (items.HasData)
                        {
                            (tag.TagValue == 0 ? crls : ocsps).Add(items.ReadEncodedValue());
                        }
                    }
                }
                catch (Exception e) when (e is AsnContentException or ArgumentException)
                {
                }
            }
        }
    }
}

/// <summary>
/// Reads the streams a Document Security Store lists, each once: the store is not signed, so how many there are and what they
/// decode to in all is limited, far above what validation data takes.
/// </summary>
internal sealed class DssStreams
{
    internal const int MaxEntries = 4096;
    internal const long MaxBytes = 256 << 20;

    private readonly HashSet<PdfReference> read = [];
    private long bytes;

    public IEnumerable<(PdfReference Reference, byte[] Bytes)> Read(PdfArray? array)
    {
        foreach (PdfObject item in array ?? [])
        {
            if (read.Count >= MaxEntries || bytes >= MaxBytes)
            {
                yield break;
            }

            if (item is not PdfReference reference || !read.Add(reference) || reference.Resolve() is not PdfStream stream)
            {
                continue;
            }

            byte[] decoded;
            try
            {
                decoded = stream.GetDecodedBytes();
            }
            catch (PdfException)
            {
                continue;
            }

            bytes += decoded.Length;
            if (bytes <= MaxBytes)
            {
                yield return (reference, decoded);
            }
        }
    }
}
