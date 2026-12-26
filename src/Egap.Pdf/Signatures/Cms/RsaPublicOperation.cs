using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;

namespace Egap.Pdf.Signatures.Cms;

/// <summary>
/// The RSA public key operation and what .NET does not offer on top of it (RFC 8017): verifying RSASSA-PSS with a salt of any
/// length, and reading which digest a PKCS #1 v1.5 signature names. Only public values go in, so timing tells nothing.
/// </summary>
internal static class RsaPublicOperation
{
    private const int MaxModulusBytes = 16384 / 8;

    /// <summary>EMSA-PSS-VERIFY (RFC 8017, 9.1.2) of the signature over <paramref name="hash"/>, with MGF1 over the same hash.</summary>
    public static bool VerifyPss(RSA rsa, ReadOnlySpan<byte> hash, ReadOnlySpan<byte> signature, HashAlgorithmName algorithm, int salt)
    {
        if (Apply(rsa, signature) is not (byte[] message, int modulusBits))
        {
            return false;
        }

        int bits = modulusBits - 1;
        int length = (bits + 7) / 8;
        int hashLength = hash.Length;

        // The encoded message is one byte shorter than the modulus when the modulus has one bit over a whole number of bytes.
        if (length < message.Length && message[0] != 0)
        {
            return false;
        }

        ReadOnlySpan<byte> encoded = message.AsSpan(message.Length - length);
        if (length < hashLength + salt + 2 || encoded[^1] != 0xBC)
        {
            return false;
        }

        int dataLength = length - hashLength - 1;
        int unused = (8 * length) - bits;
        if (unused > 0 && encoded[0] >> (8 - unused) != 0)
        {
            return false;
        }

        ReadOnlySpan<byte> digest = encoded.Slice(dataLength, hashLength);
        byte[] data = encoded[..dataLength].ToArray();
        byte[] seed = new byte[hashLength + 4];
        digest.CopyTo(seed);
        for (int counter = 0, at = 0; at < data.Length; counter++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(seed.AsSpan(hashLength), counter);
            byte[] mask = CmsAlgorithms.Hash(algorithm, seed);
            for (int i = 0; i < mask.Length && at < data.Length; i++, at++)
            {
                data[at] ^= mask[i];
            }
        }

        data[0] &= (byte)(0xFF >> unused);
        int padding = dataLength - salt - 1;
        if (data.AsSpan(0, padding).ContainsAnyExcept((byte)0) || data[padding] != 1)
        {
            return false;
        }

        byte[] prefixed = new byte[8 + hashLength + salt];
        hash.CopyTo(prefixed.AsSpan(8));
        data.AsSpan(dataLength - salt).CopyTo(prefixed.AsSpan(8 + hashLength));
        return digest.SequenceEqual(CmsAlgorithms.Hash(algorithm, prefixed));
    }

    /// <summary>The digest the DigestInfo of a PKCS #1 v1.5 signature names (RFC 8017, 9.2), or null when none can be read.</summary>
    public static HashAlgorithmName? Pkcs1Digest(RSA rsa, ReadOnlySpan<byte> signature)
    {
        if (Apply(rsa, signature) is not (byte[] message, _) || message.Length < 11 || message[0] != 0 || message[1] != 1)
        {
            return null;
        }

        int end = message.AsSpan(2).IndexOfAnyExcept((byte)0xFF);
        if (end < 0 || message[2 + end] != 0)
        {
            return null;
        }

        try
        {
            AsnReader info = new AsnReader(message.AsMemory(3 + end), AsnEncodingRules.DER).ReadSequence();
            return CmsAlgorithms.HashFromDigestOid(CmsAlgorithm.Read(info).Oid);
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    /// <summary>The signature raised to the public exponent, as long as the modulus (RFC 8017, 5.2.2), and the modulus size in bits.</summary>
    private static (byte[] Message, int ModulusBits)? Apply(RSA rsa, ReadOnlySpan<byte> signature)
    {
        RSAParameters key = rsa.ExportParameters(false);
        if (key.Modulus is not { Length: > 0 and <= MaxModulusBytes } modulusBytes || key.Exponent is not { Length: > 0 and <= 32 } exponentBytes
            || signature.Length != modulusBytes.Length)
        {
            return null;
        }

        BigInteger modulus = new(modulusBytes, isUnsigned: true, isBigEndian: true);
        BigInteger value = new(signature, isUnsigned: true, isBigEndian: true);
        if (value >= modulus)
        {
            return null;
        }

        byte[] result = BigInteger.ModPow(value, new BigInteger(exponentBytes, isUnsigned: true, isBigEndian: true), modulus).ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] message = new byte[modulusBytes.Length];
        result.CopyTo(message.AsSpan(message.Length - result.Length));
        return (message, (int)modulus.GetBitLength());
    }
}
