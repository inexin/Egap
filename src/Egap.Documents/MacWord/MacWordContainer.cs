using System.Buffers.Binary;

namespace Egap.Documents.MacWord;

/// <summary>
/// The wrappers a Macintosh file travels in: MacBinary I, II and III, AppleSingle and AppleDouble. Word 4 and 5 keep
/// everything in the data fork, so the fork is all that is taken out; a bare data fork is its own wrapper.
/// </summary>
/// <remarks>
/// MacBinary: a 128-byte header (a name of 1 to 63 bytes, the type and creator, the fork lengths at +83 and +87, and from
/// MacBinary II on a CRC-16 at +124 and the secondary header's length at +120), then the secondary header, the data fork
/// and the resource fork, each padded to 128 bytes. AppleSingle and AppleDouble (RFC 1740): a header and a table of
/// entries (ID, offset, length), the data fork being entry 1; an AppleDouble header file holds no data fork, which is a
/// file of its own.
/// </remarks>
internal static class MacWordContainer
{
    private const int HeaderLength = 128;
    private const uint SingleMagic = 0x00051600;
    private const uint DoubleMagic = 0x00051607;
    private const uint AppleVersion1 = 0x00010000;
    private const uint AppleVersion2 = 0x00020000;
    private const long MaxFork = 0x7FFFFF;

    /// <summary>What a file is wrapped in.</summary>
    public enum Wrapper
    {
        /// <summary>The bytes are the data fork itself.</summary>
        None,

        /// <summary>MacBinary I, II or III.</summary>
        MacBinary,

        /// <summary>AppleSingle.</summary>
        AppleSingle,

        /// <summary>An AppleDouble header file, which has no data fork of its own.</summary>
        AppleDouble,
    }

    /// <summary>Whether the bytes start a Word for the Macintosh data fork, of any version ($FE32, $FE34 or $FE37).</summary>
    public static bool IsDataFork(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 4 && bytes[0] == 0xFE && bytes[1] is 0x32 or 0x34 or 0x37 && bytes[2] == 0;

    /// <summary>
    /// Whether the bytes, which may be only a file's first ones, are a Word for the Macintosh file: a data fork, or a
    /// MacBinary, AppleSingle or AppleDouble wrapper of one.
    /// </summary>
    public static bool IsMacWord(ReadOnlySpan<byte> head)
    {
        if (IsDataFork(head))
        {
            return true;
        }

        return Find(head, head.Length, complete: false, out Wrapper wrapper, out long offset, out _) && wrapper switch
        {
            // The fork's signature, when the head reaches it; a file type of 'WDBN' otherwise.
            Wrapper.MacBinary => offset + 2 <= head.Length ? IsDataFork(head[(int)offset..]) : head[65..69].SequenceEqual("WDBN"u8),
            Wrapper.AppleSingle => offset >= 0 && offset + 2 <= head.Length ? IsDataFork(head[(int)offset..]) : FinderType(head) is { } t && t.SequenceEqual("WDBN"u8),
            Wrapper.AppleDouble => FinderType(head) is { } d && d.SequenceEqual("WDBN"u8),
            _ => false,
        };
    }

    /// <summary>
    /// The data fork of a file: the bytes themselves, or what the wrapper holds, cut to the file when the wrapper says
    /// more than there is (<paramref name="truncated"/>).
    /// </summary>
    /// <exception cref="DocumentException">An AppleDouble header file, which has no data fork, or a wrapper with none.</exception>
    public static ReadOnlyMemory<byte> DataFork(byte[] bytes, out Wrapper wrapper, out bool truncated, out string? name)
    {
        truncated = false;
        name = null;
        if (IsDataFork(bytes))
        {
            wrapper = Wrapper.None;
            return bytes;
        }

        if (!Find(bytes, bytes.Length, complete: true, out wrapper, out long offset, out long length))
        {
            wrapper = Wrapper.None;
            return bytes;
        }

        if (wrapper == Wrapper.MacBinary)
        {
            name = Name(bytes);
        }

        if (wrapper == Wrapper.AppleDouble)
        {
            throw new DocumentException("The file is an AppleDouble header file, which holds the Macintosh file's information and no data fork: open the file beside it, which holds the document.");
        }

        if (offset < 0 || length <= 0)
        {
            throw new DocumentException("The wrapped Macintosh file has no data fork, which is where Word keeps its document.");
        }

        long available = Math.Max(0, bytes.Length - offset);
        if (length > available)
        {
            truncated = true;
            length = available;
        }

        return new ReadOnlyMemory<byte>(bytes, (int)offset, (int)length);
    }

    /// <summary>
    /// Where the data fork of a MacBinary or AppleSingle file starts, or -1 when the bytes (which may be only a file's first
    /// ones) are anything else or the wrapper names no data fork. The fork may lie past the bytes given.
    /// </summary>
    public static long ForkOffset(ReadOnlySpan<byte> head, bool complete = false)
    {
        if (head.Length < HeaderLength || IsDataFork(head) || !Find(head, head.Length, complete, out Wrapper wrapper, out long offset, out _)
            || wrapper is not (Wrapper.MacBinary or Wrapper.AppleSingle))
        {
            return -1;
        }

        return offset;
    }

    /// <summary>
    /// Where the data fork of a MacBinary or AppleSingle file starts when that fork is a compound file (Word 6 and Word 98 for
    /// the Macintosh keep their document in one), or -1 when the bytes are anything else. <paramref name="bytes"/> must be
    /// the whole file, or reach the fork's first four bytes.
    /// </summary>
    public static long CompoundOffset(ReadOnlySpan<byte> bytes, bool complete = false)
    {
        long offset = ForkOffset(bytes, complete);
        return offset >= 0 && offset + 4 <= bytes.Length && bytes.Slice((int)offset, 4) is [0xD0, 0xCF, 0x11, 0xE0] ? offset : -1;
    }

    /// <summary>The compound file inside a MacBinary or AppleSingle wrapper, or the bytes as they are when they hold none.</summary>
    public static byte[] UnwrapCompound(byte[] bytes)
    {
        if (CompoundOffset(bytes, complete: true) < 0)
        {
            return bytes;
        }

        ReadOnlyMemory<byte> fork = DataFork(bytes, out _, out _, out _);
        return fork.ToArray();
    }

    private static string? Name(byte[] bytes)
    {
        int length = Math.Min((int)bytes[1], 63);
        char[] chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            byte b = bytes[2 + i];
            chars[i] = b is >= 0x20 and < 0x7F ? (char)b : '_';
        }

        return length == 0 ? null : new string(chars);
    }

    /// <summary>
    /// Finds a wrapper in <paramref name="head"/> and where its data fork is. <paramref name="complete"/> says the span
    /// is the whole file, so a MacBinary I header may be checked against the file's length.
    /// </summary>
    private static bool Find(ReadOnlySpan<byte> head, int totalLength, bool complete, out Wrapper wrapper, out long offset, out long length)
    {
        wrapper = Wrapper.None;
        offset = -1;
        length = 0;
        if (head.Length >= 26 && BinaryPrimitives.ReadUInt32BigEndian(head) is SingleMagic or DoubleMagic
            && BinaryPrimitives.ReadUInt32BigEndian(head[4..]) is AppleVersion1 or AppleVersion2)
        {
            wrapper = BinaryPrimitives.ReadUInt32BigEndian(head) == SingleMagic ? Wrapper.AppleSingle : Wrapper.AppleDouble;
            int count = BinaryPrimitives.ReadUInt16BigEndian(head[24..]);
            for (int i = 0; i < count && 26 + (12 * (i + 1)) <= head.Length; i++)
            {
                ReadOnlySpan<byte> entry = head.Slice(26 + (12 * i), 12);
                if (BinaryPrimitives.ReadUInt32BigEndian(entry) == 1)
                {
                    offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
                    length = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
                    break;
                }
            }

            return true;
        }

        if (!LooksLikeMacBinary(head, totalLength, complete))
        {
            return false;
        }

        wrapper = Wrapper.MacBinary;
        long secondary = BinaryPrimitives.ReadUInt16BigEndian(head[120..]);
        offset = HeaderLength + Padded(secondary);
        length = BinaryPrimitives.ReadUInt32BigEndian(head[83..]);
        return true;
    }

    // MacBinary's "must be zero" bytes and limits (bytes 0, 74 and 82 zero, a name of 1 to 63 bytes with no ':' or NUL, forks
    // up to $7FFFFF); then the CRC says II or III, and without one (I) bytes 99-125 are zero and the file's length is what the
    // header says, forks padded to 128. A header that fails only the length is taken when it names type 'WDBN', as a file a
    // transfer cut short or one that gained trailing bytes.
    private static bool LooksLikeMacBinary(ReadOnlySpan<byte> head, int totalLength, bool complete)
    {
        if (head.Length < HeaderLength || head[0] != 0 || head[74] != 0 || head[82] != 0 || head[1] is < 1 or > 63)
        {
            return false;
        }

        if (head.Slice(2, head[1]).IndexOfAny((byte)':', (byte)0) >= 0)
        {
            return false;
        }

        long data = BinaryPrimitives.ReadUInt32BigEndian(head[83..]);
        long resource = BinaryPrimitives.ReadUInt32BigEndian(head[87..]);
        if (data > MaxFork || resource > MaxFork)
        {
            return false;
        }

        if (Crc16(head[..124]) == BinaryPrimitives.ReadUInt16BigEndian(head[124..]))
        {
            return true;
        }

        if (head[99..126].IndexOfAnyExcept((byte)0) >= 0)
        {
            return false;
        }

        if (!complete)
        {
            return head[65..69].SequenceEqual("WDBN"u8);
        }

        long padded = HeaderLength + Padded(data) + Padded(resource);
        long unpadded = resource > 0 ? HeaderLength + Padded(data) + resource : HeaderLength + data;
        return totalLength == padded || totalLength == unpadded || head[65..69].SequenceEqual("WDBN"u8);
    }

    // The 4-byte type in an AppleSingle or AppleDouble's Finder Info entry (ID 9), when it lies in the head.
    private static ReadOnlySpan<byte> FinderType(ReadOnlySpan<byte> head)
    {
        if (head.Length < 26)
        {
            return default;
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(head[24..]);
        for (int i = 0; i < count && 26 + (12 * (i + 1)) <= head.Length; i++)
        {
            ReadOnlySpan<byte> entry = head.Slice(26 + (12 * i), 12);
            if (BinaryPrimitives.ReadUInt32BigEndian(entry) == 9)
            {
                long at = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
                long size = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
                return size >= 4 && at + 4 <= head.Length ? head.Slice((int)at, 4) : default;
            }
        }

        return default;
    }

    private static long Padded(long length) => (length + HeaderLength - 1) / HeaderLength * HeaderLength;

    // CRC-16/XMODEM (polynomial $1021, start 0), which MacBinary II and III put at +124.
    private static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        int crc = 0;
        foreach (byte b in bytes)
        {
            crc ^= b << 8;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
            }
        }

        return (ushort)crc;
    }
}
