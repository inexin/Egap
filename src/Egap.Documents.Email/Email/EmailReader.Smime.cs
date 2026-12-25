using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egap.Documents.Html;
using Egap.Pdf;
using Egap.Pdf.Signatures.Cms;

using MimeKit;

namespace Egap.Documents.Email;

/// <summary>
/// S/MIME (RFC 8551) as a mail reader shows it: a signed message as its content, the signers named but nothing checked; an
/// opaque signed message (application/pkcs7-mime, signed-data) unwrapped with Egap.Pdf's CMS reader; an encrypted one
/// (enveloped-data) left out, since Egap does not decrypt.
/// </summary>
internal sealed partial class EmailReader
{
    private const string EnvelopedData = "1.2.840.113549.1.7.3";
    private const string AuthEnvelopedData = "1.2.840.113549.1.9.16.1.23";

    /// <summary>How deep signed content is unwrapped inside other signed content.</summary>
    private const int MaxSmimeDepth = 8;

    /// <summary>How many opaque signed parts the content being read is inside, attached messages between them or not.</summary>
    private int opaque;

    /// <summary>The most of <see cref="opaque"/> met in the message being unwrapped.</summary>
    private int deepest;

    /// <summary>The entities of signed content parsed so far, counted toward <see cref="DocumentLimits.MaxEntries"/>.</summary>
    private int parts;

    /// <summary>
    /// The body and attachments of an MSG S/MIME item's one attachment: a whole multipart/signed entity, headers first, or a
    /// CMS file (smime.p7m). Null when it is neither.
    /// </summary>
    public static EmailMessage? ReadSmime(byte[] data, bool multipartSigned, DocumentLimits limits, int depth)
    {
        EmailReader reader = new(limits, depth);
        MimeEntity? entity;
        if (multipartSigned)
        {
            entity = reader.ParseEntity(data);
        }
        else
        {
            MimePart part = new("application", "pkcs7-mime") { Content = new MimeContent(new MemoryStream(data, writable: false)) };
            entity = CmsType(data) is not null ? part : null;
        }

        if (entity is null)
        {
            return null;
        }

        MimeMessage message = new() { Body = entity };
        return reader.Message(message);
    }

    /// <summary>
    /// The entity a mail reader shows for <paramref name="entity"/>: the content of a signed part, an opaque signed part's
    /// content parsed as MIME, an encrypted part taken out; the signers go into <paramref name="signatures"/>.
    /// </summary>
    private MimeEntity? Unsigned(MimeEntity? entity, List<EmailSignature> signatures, EmailMessage email,
        List<(Multipart Parent, int Index, MimeEntity Child)> changes, int level = 0)
    {
        if (entity is null || level > MaxSmimeDepth)
        {
            return entity;
        }

        switch (entity)
        {
            case Multipart signed when MimeInput.MediaType(signed) == "multipart/signed" && signed.Count >= 1:
                {
                    // RFC 1847: the content, then the signature.
                    if (signed.Count >= 2 && signed[1] is MimePart signature && IsPkcs7(signature))
                    {
                        Signers(MimeInput.Body(signature, limits), signatures);
                    }

                    return Unsigned(signed[0], signatures, email, changes, level + 1);
                }

            case Multipart multipart:
                for (int i = 0; i < multipart.Count; i++)
                {
                    MimeEntity? part = Unsigned(multipart[i], signatures, email, changes, level + 1);
                    if (part is null)
                    {
                        changes.Add((multipart, i, multipart[i]));
                        multipart.RemoveAt(i--);
                    }
                    else if (!ReferenceEquals(part, multipart[i]))
                    {
                        changes.Add((multipart, i, multipart[i]));
                        multipart[i] = part;
                    }
                }

                return multipart;

            case MimePart part when IsPkcs7Mime(part):
                {
                    byte[] bytes = MimeInput.Body(part, limits);
                    switch (CmsType(bytes))
                    {
                        case CmsOids.SignedData:
                            {
                                CmsSignedData data;
                                try
                                {
                                    data = CmsSignedData.Decode(bytes);
                                }
                                catch (PdfException)
                                {
                                    return part;
                                }

                                // Each unwrapping copies what is inside, so how many go inside each other is bounded.
                                if (data.Content is not { } content || opaque >= MaxSmimeDepth)
                                {
                                    return part;
                                }

                                Signers(data, signatures);
                                Count(content.Length);
                                if (ParseEntity(content.ToArray()) is not { } inner)
                                {
                                    return part;
                                }

                                opaque++;
                                deepest = Math.Max(deepest, opaque);
                                MimeEntity? shown = Unsigned(inner, signatures, email, changes, level + 1);
                                opaque--;
                                return shown;
                            }

                        case EnvelopedData or AuthEnvelopedData:
                            email.IsEncrypted = true;
                            return null;

                        default:
                            return part;
                    }
                }

            default:
                return entity;
        }
    }

    private static bool IsPkcs7(MimePart part) =>
        MimeInput.MediaType(part) is "application/pkcs7-signature" or "application/x-pkcs7-signature";

    /// <summary>Whether a part <see cref="Unsigned"/> takes out as encrypted, rather than puts its content in place of.</summary>
    private bool IsEncryptedPart(MimePart part) => IsPkcs7Mime(part) && CmsType(MimeInput.Body(part, limits)) is EnvelopedData or AuthEnvelopedData;

    private static bool IsPkcs7Mime(MimePart part) =>
        MimeInput.MediaType(part) is "application/pkcs7-mime" or "application/x-pkcs7-mime"
        || (MimeInput.MediaType(part) == "application/octet-stream" && part.FileName?.EndsWith(".p7m", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>The CMS content type a ContentInfo starts with, or null when the bytes are not one.</summary>
    private static string? CmsType(byte[] bytes)
    {
        try
        {
            return new AsnReader(bytes, AsnEncodingRules.BER).ReadSequence().ReadObjectIdentifier();
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    private static void Signers(byte[] signature, List<EmailSignature> signatures)
    {
        try
        {
            Signers(CmsSignedData.Decode(signature), signatures);
        }
        catch (PdfException)
        {
            // A signature Egap cannot read names no one; the content is shown all the same.
        }
    }

    private static void Signers(CmsSignedData data, List<EmailSignature> signatures)
    {
        List<X509Certificate2> certificates = data.LoadCertificates();
        try
        {
            foreach (CmsSignerInfo signer in data.Signers)
            {
                string? name = null, address = null;
                try
                {
                    X509Certificate2? certificate = signer.FindCertificate(certificates);
                    name = certificate?.GetNameInfo(X509NameType.SimpleName, forIssuer: false) is { Length: > 0 } simple ? simple : null;
                    address = certificate?.GetNameInfo(X509NameType.EmailName, forIssuer: false) is { Length: > 0 } mail ? mail : null;
                }
                catch (CryptographicException)
                {
                    // A certificate whose fields do not decode names no one.
                }

                signatures.Add(new EmailSignature(name, address, signer.SigningTime));
            }
        }
        finally
        {
            foreach (X509Certificate2 certificate in certificates)
            {
                certificate.Dispose();
            }
        }
    }

    /// <summary>A MIME entity, headers and body, as signed content holds it; null when it is not one.</summary>
    private MimeEntity? ParseEntity(byte[] bytes)
    {
        ParserOptions options = new() { MaxMimeDepth = (int)Math.Min(limits.MaxDepth + 1L, 1024), RespectContentLength = false };
        try
        {
            MemoryStream stream = new(bytes, writable: false);
            MimeEntity entity = new LimitedMimeParser(options, stream, limits, parts).ParseEntity();

            // Its parts nest inside the attached messages around it, which counts toward the depth as they do.
            MimeInput.Check(entity, limits, depth, ref parts);
            return entity;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
