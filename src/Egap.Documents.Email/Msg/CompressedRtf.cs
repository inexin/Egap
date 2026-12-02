using System.Buffers.Binary;

namespace Egap.Documents.Email.Msg;

/// <summary>
/// Compressed RTF ([MS-OXRTFCP]), in which Outlook keeps a message's RTF body (PidTagRtfCompressed): a 16-byte header, then
/// either the RTF as it is ("MELA") or LZ77-style runs over a 4096-byte dictionary that starts out holding a fixed RTF prefix
/// ("LZFu"), whose CRC the header carries.
/// </summary>
internal static class CompressedRtf
{
    private const uint Compressed = 0x75465A4C; // "LZFu"
    private const uint Uncompressed = 0x414C454D; // "MELA"
    private const int HeaderSize = 16;
    private const int DictionarySize = 4096;

    /// <summary>The dictionary's first bytes ([MS-OXRTFCP] 2.1.3.1.1), 207 of them.</summary>
    internal static ReadOnlySpan<byte> Prefix =>
        "{\\rtf1\\ansi\\mac\\deff0\\deftab720{\\fonttbl;}{\\f0\\fnil \\froman \\fswiss \\fmodern \\fscript \\fdecor MS Sans SerifSymbolArialTimes New RomanCourier{\\colortbl\\red0\\green0\\blue0\r\n\\par \\pard\\plain\\f0\\fs20\\b\\i\\u\\tab\\tx"u8;

    private static readonly uint[] CrcTable = MakeCrcTable();

    /// <summary>The RTF in <paramref name="data"/>.</summary>
    /// <exception cref="DocumentException">The header is not compressed RTF's, or the CRC does not match.</exception>
    /// <exception cref="DocumentLimitException">The RTF is larger than <paramref name="maxSize"/>.</exception>
    public static byte[] Decompress(ReadOnlySpan<byte> data, long maxSize)
    {
        if (data.Length < HeaderSize)
        {
            throw new DocumentException("The compressed RTF is shorter than its header.");
        }

        uint compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(data);
        uint rawSize = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        if (rawSize > maxSize)
        {
            throw new DocumentLimitException($"The message's RTF body is {rawSize} bytes, more than the limit of {maxSize}.");
        }

        // The compressed size counts the bytes after its own field.
        int end = (int)Math.Min(data.Length, Math.Max(HeaderSize, (long)compressedSize + 4));
        ReadOnlySpan<byte> body = data[HeaderSize..end];
        if (type == Uncompressed)
        {
            return body[..(int)Math.Min(body.Length, rawSize)].ToArray();
        }

        if (type != Compressed)
        {
            throw new DocumentException("The compressed RTF's header names neither LZFu nor MELA.");
        }

        if (Crc(body) != crc)
        {
            throw new DocumentException("The compressed RTF is damaged: its CRC does not match.");
        }

        return Expand(body, (int)rawSize);
    }

    private static byte[] Expand(ReadOnlySpan<byte> body, int rawSize)
    {
        Span<byte> dictionary = stackalloc byte[DictionarySize];
        Prefix.CopyTo(dictionary);
        int write = Prefix.Length;

        // Two bytes and a control bit give at most 17, so a header that claims more than that cannot be believed.
        rawSize = (int)Math.Min(rawSize, (long)body.Length * 9 + 16);
        byte[] output = new byte[rawSize];
        int count = 0;
        int position = 0;
        while (position < body.Length && count < rawSize)
        {
            int control = body[position++];
            for (int bit = 0; bit < 8 && count < rawSize; bit++)
            {
                if ((control & (1 << bit)) == 0)
                {
                    if (position >= body.Length)
                    {
                        return output[..count];
                    }

                    byte literal = body[position++];
                    output[count++] = literal;
                    dictionary[write] = literal;
                    write = (write + 1) & (DictionarySize - 1);
                    continue;
                }

                if (position + 1 >= body.Length)
                {
                    return output[..count];
                }

                // A reference: 12 bits of dictionary offset, 4 bits of length less 2. One that points at the write position ends
                // the data.
                int reference = (body[position] << 8) | body[position + 1];
                position += 2;
                int offset = reference >> 4;
                int length = (reference & 0xF) + 2;
                if (offset == write)
                {
                    return output[..count];
                }

                for (int i = 0; i < length && count < rawSize; i++)
                {
                    byte value = dictionary[(offset + i) & (DictionarySize - 1)];
                    output[count++] = value;
                    dictionary[write] = value;
                    write = (write + 1) & (DictionarySize - 1);
                }
            }
        }

        return count == rawSize ? output : output[..count];
    }

    /// <summary>The CRC of [MS-OXRTFCP] 2.1.3.2: CRC-32's table, started at zero and not inverted at the end.</summary>
    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = 0;
        foreach (byte b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] MakeCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
