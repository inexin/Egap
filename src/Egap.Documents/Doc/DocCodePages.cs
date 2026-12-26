using System.Collections.Concurrent;
using System.Text;

using Egap.Documents.Rtf;

namespace Egap.Documents.Doc;

/// <summary>
/// The code pages of a Word 6 or Word 95 file's 8-bit characters: each font names a character set, and the language of
/// the program that wrote the file stands in where a font does not.
/// </summary>
internal static class DocCodePages
{
    public const int Western = 1252;
    public const int MacRoman = 10000;

    /// <summary>The code page whose bytes are their own characters, for a symbol font.</summary>
    public const int Symbol = 28591;

    private static readonly ConcurrentDictionary<int, char[]> Tables = new();

    /// <summary>The ANSI code page of a language (LID), 1252 when it has no other.</summary>
    public static int OfLanguage(int lid)
    {
        return (lid & 0x3FF) switch
        {
            0x02 or 0x19 or 0x22 or 0x23 or 0x2F => 1251,
            0x05 or 0x0E or 0x15 or 0x18 or 0x1B or 0x1C or 0x24 => 1250,
            // Croatian, and Serbian in its Latin and Cyrillic forms, share the primary language.
            0x1A => lid is 0x0C1A or 0x1C1A or 0x281A or 0x301A ? 1251 : 1250,
            0x08 => 1253,
            0x1F => 1254,
            0x0D => 1255,
            0x01 or 0x20 or 0x29 => 1256,
            0x25 or 0x26 or 0x27 => 1257,
            0x2A => 1258,
            0x1E => 874,
            0x11 => 932,
            0x12 => 949,
            0x04 => lid is 0x0804 or 0x1004 ? 936 : 950,
            _ => Western,
        };
    }

    /// <summary>
    /// The code page of a font's character set (chs), or <paramref name="fallback"/> when it names none. The Macintosh
    /// sets (77 to 89) name none either: Word for Windows keeps such a font's text in its own code page.
    /// </summary>
    public static int OfCharset(int charset, int fallback) => charset is >= 77 and <= 89 ? fallback : RtfReader.CodePageOf(charset) ?? fallback;

    /// <summary>Whether the code page has characters of two bytes, the first of which <paramref name="value"/> may be.</summary>
    public static bool IsLeadByte(int codePage, byte value) => codePage switch
    {
        932 => value is >= 0x81 and <= 0x9F or >= 0xE0 and <= 0xFC,
        936 or 949 or 950 => value is >= 0x81 and <= 0xFE,
        _ => false,
    };

    /// <summary>The character of each byte of a single-byte code page; a byte it leaves out stays itself.</summary>
    public static char[] Table(int codePage) => Tables.GetOrAdd(codePage, static page =>
    {
        char[] table = new char[256];
        Encoding? encoding = EncodingOf(page);
        byte[] one = new byte[1];
        for (int i = 0; i < 256; i++)
        {
            one[0] = (byte)i;
            string decoded = i < 0x80 || encoding is null ? ((char)i).ToString() : encoding.GetString(one);
            table[i] = decoded.Length == 1 && decoded[0] != '\uFFFD' ? decoded[0] : (char)i;
        }

        return table;
    });

    /// <summary>The character a two-byte pair makes, or null when it makes none.</summary>
    public static char? Pair(int codePage, ReadOnlySpan<byte> pair)
    {
        Span<char> decoded = stackalloc char[4];
        return EncodingOf(codePage) is { } encoding && encoding.GetChars(pair, decoded) == 1 && decoded[0] != '\uFFFD' ? decoded[0] : null;
    }

    /// <summary>The bytes as text in the code page.</summary>
    public static string Decode(int codePage, ReadOnlySpan<byte> bytes)
    {
        if (codePage is 932 or 936 or 949 or 950)
        {
            return EncodingOf(codePage)?.GetString(bytes) ?? Encoding.Latin1.GetString(bytes);
        }

        char[] table = Table(codePage);
        StringBuilder text = new(bytes.Length);
        foreach (byte value in bytes)
        {
            text.Append(table[value]);
        }

        return text.ToString();
    }

    private static Encoding? EncodingOf(int codePage) => CodePagesEncodingProvider.Instance.GetEncoding(codePage);
}
