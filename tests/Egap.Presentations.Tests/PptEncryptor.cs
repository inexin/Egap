using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Egap.Presentations.Tests;

/// <summary>
/// RC4 CryptoAPI encryption for test files, written from [MS-OFFCRYPTO] 2.3.5 apart from Egap's decryption so that the two
/// check each other: the encryption header and password verifier a CryptSession10Container holds ([MS-PPT] 2.3.7), and the
/// key of a block number.
/// </summary>
[SuppressMessage("Security", "CA5350", Justification = "PowerPoint 97-2003 encryption is defined with SHA-1; this writes test files for the reader.")]
internal sealed class PptEncryptor
{
    private readonly byte[] passwordHash;
    private readonly int keyBits;

    public PptEncryptor(string password, int keyBits, byte[] salt)
    {
        this.keyBits = keyBits;
        Salt = salt;

        // [MS-OFFCRYPTO] 2.3.5.2: H0 = SHA-1(salt + password as UTF-16LE).
        passwordHash = SHA1.HashData([.. salt, .. Encoding.Unicode.GetBytes(password)]);
    }

    public byte[] Salt { get; }

    /// <summary>The key of a block: SHA-1(H0 + block), cut to the key size; a 40-bit key is padded with zeros to 128 bits.</summary>
    public byte[] Key(uint block)
    {
        byte[] input = new byte[passwordHash.Length + 4];
        passwordHash.CopyTo(input, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(passwordHash.Length), block);
        byte[] final = SHA1.HashData(input);
        byte[] key = new byte[keyBits == 40 ? 16 : keyBits / 8];
        final.AsSpan(0, keyBits / 8).CopyTo(key);
        return key;
    }

    /// <summary>Encrypts <paramref name="data"/> in place with one RC4 run of the key of <paramref name="block"/>.</summary>
    public void Encrypt(Span<byte> data, uint block) => Rc4(Key(block), data);

    /// <summary>
    /// The EncryptionInfo of [MS-OFFCRYPTO] 2.3.5.1: version 4.2, flags (fCryptoAPI, and fDocProps when the summary
    /// information is left in clear), the EncryptionHeader (RC4, SHA-1, the key size, a provider name) and the
    /// EncryptionVerifier: the salt, then a random verifier and its SHA-1 hash, both in one run of the key of block 0.
    /// </summary>
    public byte[] Info(bool clearProperties)
    {
        uint flags = 0x04u | (clearProperties ? 0x08u : 0);
        byte[] provider = Encoding.Unicode.GetBytes("Microsoft Enhanced Cryptographic Provider v1.0\0");
        byte[] header = new byte[32 + provider.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(header, flags);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 0x6801);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), 0x8004);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), keyBits);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 1);
        provider.CopyTo(header, 32);

        byte[] verifier = [.. Enumerable.Range(0, 16).Select(i => (byte)(i * 37 + 11))];
        byte[] secret = [.. verifier, .. SHA1.HashData(verifier)];
        Rc4(Key(0), secret);

        using MemoryStream info = new();
        using BinaryWriter writer = new(info);
        writer.Write((ushort)4);
        writer.Write((ushort)2);
        writer.Write(flags);
        writer.Write(header.Length);
        writer.Write(header);
        writer.Write(16);
        writer.Write(Salt);
        writer.Write(secret.AsSpan(0, 16));
        writer.Write(20);
        writer.Write(secret.AsSpan(16, 20));
        writer.Flush();
        return info.ToArray();
    }

    /// <summary>The RC4 stream cipher.</summary>
    private static void Rc4(byte[] key, Span<byte> data)
    {
        byte[] s = [.. Enumerable.Range(0, 256).Select(i => (byte)i)];
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }

        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        {
            i = (i + 1) & 0xFF;
            j = (j + s[i]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
            data[n] ^= s[(s[i] + s[j]) & 0xFF];
        }
    }
}
