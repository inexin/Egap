using System.Buffers.Binary;
using System.Text;

using Egap.Documents.Doc;

namespace Egap.Presentations.Ppt;

/// <summary>
/// The parts of an encrypted PowerPoint 97-2003 file outside the PowerPoint Document stream ([MS-PPT] 2.3.7): the Pictures
/// stream's picture records, and the "EncryptedSummary" stream that holds the summary information ([MS-OFFCRYPTO] 2.3.5.4).
/// </summary>
internal static class PptCrypt
{
    private const int MaxDescriptors = 1024;

    /// <summary>
    /// Decrypts the Pictures stream in place ([MS-PPT] 2.3.7, the OfficeArtBStoreDelay of [MS-ODRAW] 2.2.21): each field
    /// of each OfficeArtFBSE or OfficeArtBlip record, its record header first, with a fresh run of the key of block 0.
    /// Stops at the first record that is neither.
    /// </summary>
    public static void DecryptPictures(byte[] pictures, DocEncryption.IDecryptor decryptor)
    {
        int at = 0;
        while (at <= pictures.Length - 8)
        {
            int end = Blip(pictures, at, pictures.Length, decryptor, embedded: false);
            if (end <= at)
            {
                return;
            }

            at = end;
        }
    }

    /// <summary>
    /// Decrypts the FBSE or BLIP record at <paramref name="at"/>; returns its end, or -1 when it is neither. The record an
    /// FBSE holds (<paramref name="embedded"/>) is a BLIP only.
    /// </summary>
    private static int Blip(byte[] data, int at, int limit, DocEncryption.IDecryptor decryptor, bool embedded)
    {
        if (at < 0 || at > limit - 8)
        {
            return -1;
        }

        Field(data, at, 8, decryptor);
        int instance = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) >> 4;
        int type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 2));
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4));
        int end = (int)Math.Min((long)at + 8 + length, limit);
        int position = at + 8;
        if (type == 0xF007 && !embedded)
        {
            // OfficeArtFBSE ([MS-ODRAW] 2.2.32): btWin32, btMacOS, rgbUid, tag, size, cRef, foDelay, unused1, cbName,
            // unused2, unused3, then the name and the embedded BLIP.
            foreach (int size in (ReadOnlySpan<int>)[1, 1, 16, 2, 4, 4, 4, 1, 1, 1, 1])
            {
                position = Field(data, position, Math.Min(size, end - position), decryptor);
            }

            int name = position == at + 8 + 36 ? data[position - 3] : 0;
            position = Field(data, position, Math.Min(name, end - position), decryptor);
            if (position <= end - 8)
            {
                Blip(data, position, end, decryptor, embedded: true);
            }

            return end;
        }

        if (type is < 0xF018 or > 0xF117)
        {
            return -1;
        }

        // OfficeArtBlip ([MS-ODRAW] 2.2.23): one UID, or two when the instance is odd, then a metafile's header fields
        // (EMF, WMF, PICT) or a bitmap's tag, then the picture's data.
        position = Field(data, position, Math.Min(16, end - position), decryptor);
        if ((instance & 1) != 0)
        {
            position = Field(data, position, Math.Min(16, end - position), decryptor);
        }

        ReadOnlySpan<int> header = type is 0xF01A or 0xF01B or 0xF01C ? [4, 16, 8, 4, 1, 1] : [1];
        foreach (int size in header)
        {
            position = Field(data, position, Math.Min(size, end - position), decryptor);
        }

        Field(data, position, end - position, decryptor);
        return end;
    }

    /// <summary>Decrypts one field with a fresh run of the key of block 0; returns its end.</summary>
    private static int Field(byte[] data, int at, int length, DocEncryption.IDecryptor decryptor)
    {
        if (length <= 0)
        {
            return at;
        }

        decryptor.Run(0)!.Apply(data.AsSpan(at, length));
        return at + length;
    }

    /// <summary>
    /// The summary information of an "EncryptedSummary" stream ([MS-OFFCRYPTO] 2.3.5.4): the stream descriptors' offset and
    /// size, the descriptors (one run of the key of block 0), then the "\u0005SummaryInformation" stream's bytes with the
    /// key of its descriptor's block. Null when the stream holds none or is damaged.
    /// </summary>
    public static byte[]? Summary(byte[] stream, DocEncryption.IDecryptor decryptor)
    {
        if (stream.Length < 8)
        {
            return null;
        }

        // The descriptors' offset and size: in clear, or encrypted with the key of block 0.
        for (int pass = 0; pass < 2; pass++)
        {
            byte[] head = stream[..8];
            if (pass == 1)
            {
                decryptor.Run(0)!.Apply(head);
            }

            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(head);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
            if (offset < 8 || size < 4 || offset > stream.Length || size > stream.Length - offset)
            {
                continue;
            }

            byte[] descriptors = stream.AsSpan((int)offset, (int)size).ToArray();
            decryptor.Run(0)!.Apply(descriptors);
            if (Find(stream, descriptors, decryptor) is { } summary)
            {
                return summary;
            }
        }

        return null;
    }

    /// <summary>The summary information stream an EncryptedStreamDescriptor array ([MS-OFFCRYPTO] 2.3.5.3) names, decrypted.</summary>
    private static byte[]? Find(byte[] stream, byte[] descriptors, DocEncryption.IDecryptor decryptor)
    {
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(descriptors);
        int at = 4;
        for (uint i = 0; i < Math.Min(count, MaxDescriptors) && at + 20 <= descriptors.Length; i++)
        {
            // StreamOffset, StreamSize, Block, NameSize, flags, Reserved2, then the name in UTF-16 and its terminator.
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(descriptors.AsSpan(at));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(descriptors.AsSpan(at + 4));
            int block = BinaryPrimitives.ReadUInt16LittleEndian(descriptors.AsSpan(at + 8));
            int nameSize = descriptors[at + 10];
            at += 16;
            if (at + (nameSize * 2) > descriptors.Length)
            {
                return null;
            }

            string name = Encoding.Unicode.GetString(descriptors, at, nameSize * 2);
            at += nameSize * 2;
            if (at + 2 <= descriptors.Length && descriptors[at] == 0 && descriptors[at + 1] == 0)
            {
                at += 2;
            }

            if (name.TrimStart('\u0005') == "SummaryInformation" && offset <= stream.Length && size <= stream.Length - offset)
            {
                byte[] summary = stream.AsSpan((int)offset, (int)size).ToArray();
                decryptor.Run((uint)block)!.Apply(summary);
                return summary;
            }
        }

        return null;
    }
}
