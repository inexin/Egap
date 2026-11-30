using System.Buffers.Binary;
using System.Text;

namespace Egap.Documents.Office;

/// <summary>
/// The first property set of a property set stream ([MS-OLEPS] 2.20 PropertySetStream, such as "\u0005SummaryInformation"):
/// its properties by id, with strings (code-page or UTF-16), integers and file times read; other types are left out.
/// </summary>
internal static class OlePropertySet
{
    private const int MaxProperties = 4096;

    /// <summary>
    /// The summary information's well-known property ids ([MS-OLEPS] 2.25.1 PIDSI): title, subject, author, keywords,
    /// comments, last author, created and last saved.
    /// </summary>
    public const int Title = 2, Subject = 3, Author = 4, Keywords = 5, Comments = 6, LastAuthor = 8, Created = 12, Saved = 13;

    /// <summary>The properties of the stream's first set (a string, an int or a UTC DateTime each); empty when the stream is not one.</summary>
    public static Dictionary<int, object> Read(byte[]? stream)
    {
        Dictionary<int, object> properties = [];
        if (stream is not { Length: >= 48 } || BinaryPrimitives.ReadUInt16LittleEndian(stream) != 0xFFFE)
        {
            return properties;
        }

        int set = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(44)), int.MaxValue);
        if (set < 0 || set + 8 > stream.Length)
        {
            return properties;
        }

        int size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(set)), (uint)(stream.Length - set));
        int count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(set + 4)), MaxProperties);
        ReadOnlySpan<byte> data = stream.AsSpan(set, size);
        Encoding encoding = Encoding.Latin1;

        // The code page first: the strings' encoding.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < count && 8 + ((i + 1) * 8) <= data.Length; i++)
            {
                int id = BinaryPrimitives.ReadInt32LittleEndian(data[(8 + (i * 8))..]);
                int offset = BinaryPrimitives.ReadInt32LittleEndian(data[(12 + (i * 8))..]);
                if (offset < 8 || offset + 4 > data.Length || (pass == 0) != (id == 1))
                {
                    continue;
                }

                if (Value(data[offset..], encoding) is not { } value)
                {
                    continue;
                }

                if (id == 1 && value is int codePage)
                {
                    encoding = EncodingOf(codePage);
                }
                else
                {
                    properties[id] = value;
                }
            }
        }

        return properties;
    }

    /// <summary>A TypedPropertyValue: VT_I2, VT_I4, VT_LPSTR, VT_LPWSTR or VT_FILETIME; null for other types.</summary>
    private static object? Value(ReadOnlySpan<byte> data, Encoding encoding)
    {
        int type = BinaryPrimitives.ReadUInt16LittleEndian(data);
        ReadOnlySpan<byte> value = data[4..];
        switch (type)
        {
            case 0x02 when value.Length >= 2:
                return (int)BinaryPrimitives.ReadInt16LittleEndian(value);
            case 0x03 when value.Length >= 4:
                return BinaryPrimitives.ReadInt32LittleEndian(value);
            case 0x1E when value.Length >= 4:
                {
                    int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(value), (uint)(value.Length - 4));
                    string text = encoding.GetString(value.Slice(4, length));
                    return text.TrimEnd('\0');
                }

            case 0x1F when value.Length >= 4:
                {
                    long characters = BinaryPrimitives.ReadUInt32LittleEndian(value);
                    int length = (int)Math.Min(characters * 2, value.Length - 4) & ~1;
                    return Encoding.Unicode.GetString(value.Slice(4, length)).TrimEnd('\0');
                }

            case 0x40 when value.Length >= 8:
                {
                    long ticks = BinaryPrimitives.ReadInt64LittleEndian(value);
                    return ticks > 0 && ticks < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(ticks) : null;
                }

            default:
                return null;
        }
    }

    private static Encoding EncodingOf(int codePage)
    {
        codePage &= 0xFFFF;
        if (codePage == 1200)
        {
            return Encoding.Unicode;
        }

        if (codePage == 65001)
        {
            return Encoding.UTF8;
        }

        return CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.Latin1;
    }
}
