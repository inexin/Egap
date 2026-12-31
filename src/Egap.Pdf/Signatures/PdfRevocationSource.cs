using System.Formats.Asn1;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egap.Pdf.Signatures.Cms;

namespace Egap.Pdf;

/// <summary>
/// Where revocation data (OCSP responses and CRLs) comes from (Phase 5 design Q5): <see cref="Online"/> asks each
/// certificate's OCSP responder, then its CRL distribution point, through the caller's <see cref="HttpClient"/>;
/// <see cref="Offline"/> uses responses the caller already has. Egap never opens a connection on its own.
/// </summary>
/// <example>
/// <code>
/// using HttpClient http = new();
/// PdfSignOptions options = new()
/// {
///     Signer = signer,
///     Level = PadesLevel.BaselineLT,
///     Timestamp = new PdfTimestampClient(tsaUri, http),
///     Revocation = PdfRevocationSource.Online(http),
/// };
/// </code>
/// </example>
public abstract class PdfRevocationSource
{
    private protected PdfRevocationSource()
    {
    }

    /// <summary>Asks the OCSP responder each certificate names (AIA), then its CRL distribution point, through <paramref name="http"/>.</summary>
    public static PdfRevocationSource Online(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return new OnlineSource(http);
    }

    /// <summary>Uses OCSP responses and CRLs (DER) the caller already has; nothing is fetched.</summary>
    public static PdfRevocationSource Offline(IEnumerable<ReadOnlyMemory<byte>>? ocspResponses = null, IEnumerable<ReadOnlyMemory<byte>>? crls = null)
    {
        return new OfflineSource([.. ocspResponses ?? []], [.. crls ?? []]);
    }

    /// <summary>Revocation data for one certificate: the raw OCSP response or CRL, and what it says; null when there is none.</summary>
    internal Task<RevocationData?> GetAsync(X509Certificate2 certificate, X509Certificate2 issuer, CancellationToken cancellationToken)
    {
        return GetAsync(certificate, issuer, DateTimeOffset.UtcNow, cancellationToken);
    }

    /// <summary>As above, for a certificate that has to have been good at <paramref name="time"/>.</summary>
    internal abstract Task<RevocationData?> GetAsync(X509Certificate2 certificate, X509Certificate2 issuer, DateTimeOffset time, CancellationToken cancellationToken);

    /// <summary>Every candidate that answers for the certificate, OCSP responses before CRLs.</summary>
    internal static IEnumerable<RevocationData> Answers(IEnumerable<ReadOnlyMemory<byte>> ocsps, IEnumerable<ReadOnlyMemory<byte>> crls, X509Certificate2 certificate, X509Certificate2 issuer)
    {
        foreach (ReadOnlyMemory<byte> response in ocsps)
        {
            if (Ocsp.Read(response, certificate, issuer, out X509Certificate2? responder) is { } answer)
            {
                yield return new RevocationData(response.ToArray(), null, answer, responder);
            }
        }

        foreach (ReadOnlyMemory<byte> crl in crls)
        {
            if (Crl.Read(crl, certificate, issuer) is { } answer)
            {
                yield return new RevocationData(null, crl.ToArray(), answer, issuer);
            }
        }
    }

    /// <summary>
    /// The answer that decides at <paramref name="time"/>: a revocation by then; else one later; else the newest good status
    /// that is not out of date, else the newest unknown that is not, else the newest of any.
    /// </summary>
    internal static RevocationData? Best(IEnumerable<RevocationData> answers, DateTimeOffset time)
    {
        RevocationData? revoked = null, good = null, unknown = null, stale = null;
        foreach (RevocationData data in answers)
        {
            RevocationAnswer answer = data.Answer;
            if (answer.Status == RevocationStatus.Revoked)
            {
                if (answer.RevokedAt <= time)
                {
                    return data;
                }

                revoked ??= data;
            }
            else if (!Covers(answer, time))
            {
                stale = Newer(data, stale);
            }
            else if (answer.Status == RevocationStatus.Good)
            {
                good = Newer(data, good);
            }
            else
            {
                unknown = Newer(data, unknown);
            }
        }

        return revoked ?? good ?? unknown ?? stale;
    }

    /// <summary>How long before the time checked an answer that names no next update may have been issued.</summary>
    private static readonly TimeSpan MaxAgeWithoutNextUpdate = TimeSpan.FromHours(24);

    /// <summary>Whether the answer is not out of date at <paramref name="time"/>.</summary>
    internal static bool Covers(RevocationAnswer answer, DateTimeOffset time)
    {
        return answer.NextUpdate is { } next
            ? !(next < time && answer.ThisUpdate < time)
            : answer.ThisUpdate >= time - MaxAgeWithoutNextUpdate;
    }

    private static RevocationData Newer(RevocationData data, RevocationData? other)
    {
        return other is null || data.Answer.ThisUpdate > other.Answer.ThisUpdate ? data : other;
    }

    private sealed class OfflineSource(List<ReadOnlyMemory<byte>> ocsps, List<ReadOnlyMemory<byte>> crls) : PdfRevocationSource
    {
        internal override Task<RevocationData?> GetAsync(X509Certificate2 certificate, X509Certificate2 issuer, DateTimeOffset time, CancellationToken cancellationToken)
        {
            // The time the answer is needed for is not known here, so an unknown status gives way to any that knows.
            List<RevocationData> answers = [.. Answers(ocsps, crls, certificate, issuer)];
            return Task.FromResult(Best(answers.Where(a => a.Answer.Status != RevocationStatus.Unknown), DateTimeOffset.MaxValue)
                ?? Best(answers, DateTimeOffset.MaxValue));
        }
    }

    private sealed class OnlineSource(HttpClient http) : PdfRevocationSource
    {
        internal override async Task<RevocationData?> GetAsync(X509Certificate2 certificate, X509Certificate2 issuer, DateTimeOffset time, CancellationToken cancellationToken)
        {
            // Answers that do not settle it, an unknown or out of date one, in case no other source does better.
            List<RevocationData> others = [];
            foreach (string url in OcspUrls(certificate))
            {
                byte[] nonce = RandomNumberGenerator.GetBytes(16);
                using ByteArrayContent body = new(Ocsp.Request(certificate, issuer, nonce));
                body.Headers.ContentType = new MediaTypeHeaderValue("application/ocsp-request");
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? responderUri))
                {
                    continue;
                }

                try
                {
                    using HttpResponseMessage response = await http.PostAsync(responderUri, body, cancellationToken).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                        if (Ocsp.Read(bytes, certificate, issuer, out X509Certificate2? responder) is { } answer)
                        {
                            RevocationData data = new(bytes, null, answer, responder);
                            if (Settles(answer, time))
                            {
                                return data;
                            }

                            others.Add(data);
                        }
                    }
                }
                catch (Exception e) when (IsUnreachable(e, cancellationToken))
                {
                    // An unreachable responder: try the CRL.
                }
            }

            foreach (string url in CrlUrls(certificate))
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? listUri))
                {
                    continue;
                }

                try
                {
                    byte[] bytes = await http.GetByteArrayAsync(listUri, cancellationToken).ConfigureAwait(false);
                    if (Crl.Read(bytes, certificate, issuer) is { } answer)
                    {
                        RevocationData data = new(null, bytes, answer, issuer);
                        if (Settles(answer, time))
                        {
                            return data;
                        }

                        others.Add(data);
                    }
                }
                catch (Exception e) when (IsUnreachable(e, cancellationToken))
                {
                }
            }

            return Best(others, time);
        }

        private static bool Settles(RevocationAnswer answer, DateTimeOffset time)
        {
            return answer.Status == RevocationStatus.Revoked || (answer.Status == RevocationStatus.Good && Covers(answer, time));
        }

        /// <summary>A request that failed or ran out of time, not one the caller canceled.</summary>
        private static bool IsUnreachable(Exception e, CancellationToken cancellationToken)
        {
            return e is HttpRequestException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested);
        }
    }

    /// <summary>The OCSP responder URLs of the certificate's authority information access extension.</summary>
    internal static IEnumerable<string> OcspUrls(X509Certificate2 certificate)
    {
        try
        {
            return certificate.Extensions.OfType<X509AuthorityInformationAccessExtension>().FirstOrDefault()?.EnumerateOcspUris().Where(IsHttp).ToList() ?? [];
        }
        catch (CryptographicException)
        {
            return [];
        }
    }

    /// <summary>The http URLs of the certificate's CRL distribution points (RFC 5280, 4.2.1.13).</summary>
    internal static List<string> CrlUrls(X509Certificate2 certificate)
    {
        List<string> urls = [];
        if (certificate.Extensions["2.5.29.31"] is not { } extension)
        {
            return urls;
        }

        try
        {
            AsnReader points = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
            while (points.HasData)
            {
                AsnReader point = points.ReadSequence();
                if (!point.HasData || !point.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                {
                    continue;
                }

                AsnReader name = point.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
                if (!name.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
                {
                    continue;
                }

                AsnReader generalNames = name.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0));
                while (generalNames.HasData)
                {
                    Asn1Tag tag = generalNames.PeekTag();
                    if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 6)))
                    {
                        string url = generalNames.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 6));
                        if (IsHttp(url))
                        {
                            urls.Add(url);
                        }
                    }
                    else
                    {
                        generalNames.ReadEncodedValue();
                    }
                }
            }
        }
        catch (AsnContentException)
        {
        }

        return urls;
    }

    private static bool IsHttp(string url)
    {
        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>One certificate's revocation data: the raw response or CRL, what it says, and who signed it.</summary>
internal sealed record RevocationData(byte[]? Ocsp, byte[]? Crl, RevocationAnswer Answer, X509Certificate2? Responder);
