using System.Buffers;
using System.Text;

using MimeKit;
using MimeKit.Encodings;
using MimeKit.IO;

namespace Egap.Documents.Html;

/// <summary>
/// MIME messages (RFC 2045, RFC 2046) parsed by MimeKit.Core within <see cref="DocumentLimits"/> (parts, nesting, part and
/// total sizes), and their bodies decoded straight from the message's bytes. MHTML (RFC 2557) and Egap.Documents.Email read
/// through it. It registers .NET's code-page encodings (<see cref="CodePagesEncodingProvider"/>) once, so that MimeKit
/// decodes encoded words in legacy charsets (KOI8-R, ISO-2022-JP, Big5 and the like) rather than reading them as Latin-1.
/// </summary>
internal static class MimeInput
{
    static MimeInput()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding.RegisterProvider(new Aliases());
    }

    /// <summary>
    /// Charset names some mailers write that .NET doesn't know: Python's email package labels GB2312 and Big5 by its own codec
    /// names, eucgb2312_cn and big5_tw, and Outlook reads them.
    /// </summary>
    private sealed class Aliases : EncodingProvider
    {
        public override Encoding? GetEncoding(int codepage) => null;

        public override Encoding? GetEncoding(string name) => name.ToLowerInvariant() switch
        {
            "eucgb2312_cn" => CodePagesEncodingProvider.Instance.GetEncoding(936),
            "big5_tw" => CodePagesEncodingProvider.Instance.GetEncoding(950),
            _ => null,
        };
    }

    /// <summary>
    /// Parses a whole message. The message keeps reading its bodies from <paramref name="bytes"/>, so the array must not change
    /// while the message is in use.
    /// </summary>
    /// <exception cref="DocumentException">The bytes are not a MIME message.</exception>
    /// <exception cref="DocumentLimitException">Past a limit.</exception>
    public static MimeMessage Parse(byte[] bytes, int offset, int count, DocumentLimits limits)
    {
        if (count > limits.MaxTotalSize)
        {
            throw new DocumentLimitException($"The message is {count} bytes, more than the limit of {limits.MaxTotalSize}.");
        }

        ParserOptions options = new()
        {
            // One deeper than allowed, so a message past the limit shows it and is refused below rather than cut short.
            MaxMimeDepth = (int)Math.Min(limits.MaxDepth + 1L, 1024),
            RespectContentLength = false,
        };

        MimeMessage message;
        try
        {
            MemoryStream stream = new(bytes, offset, count, writable: false, publiclyVisible: true);
            message = new LimitedMimeParser(options, stream, limits, 0).ParseMessage();
        }
        catch (FormatException e)
        {
            throw new DocumentException("The file is not a MIME message: " + e.Message, e);
        }

        if (message.Headers.Count == 0 && message.Body is null or { Headers.Count: 0 })
        {
            throw new DocumentException("The file is not a MIME message: it has no header fields.");
        }

        int entities = 0;
        Check(message.Body, limits, 0, ref entities);
        return message;
    }

    /// <summary>The leaf entities under <paramref name="root"/>, depth first; a message/rfc822 part is a leaf.</summary>
    public static IEnumerable<MimeEntity> Leaves(MimeEntity? root)
    {
        if (root is null)
        {
            yield break;
        }

        Stack<MimeEntity> work = new();
        work.Push(root);
        while (work.Count > 0)
        {
            MimeEntity entity = work.Pop();
            if (entity is Multipart multipart)
            {
                for (int i = multipart.Count - 1; i >= 0; i--)
                {
                    work.Push(multipart[i]);
                }
            }
            else
            {
                yield return entity;
            }
        }
    }

    /// <summary>The media type in lower case, such as text/html.</summary>
    public static string MediaType(MimeEntity entity) => entity.ContentType.MimeType.ToLowerInvariant();

    /// <summary>The Content-ID without its angle brackets, or null.</summary>
    public static string? ContentId(MimeEntity entity) =>
        entity.ContentId?.Trim().TrimStart('<').TrimEnd('>') is { Length: > 0 } id ? id : null;

    /// <summary>The Content-Location as written, or null.</summary>
    public static string? ContentLocation(MimeEntity entity)
    {
        int index = entity.Headers.IndexOf(HeaderId.ContentLocation);
        if (index < 0)
        {
            return null;
        }

        Header header = entity.Headers[index];
        string value = header.Value.Trim();

        // A long URL is folded over lines, and the white space the folding adds is no part of it (RFC 2557 4.4).
        ReadOnlySpan<byte> raw = header.RawValue.AsSpan().Trim(" \t\r\n"u8);
        if (raw.Contains((byte)'\n'))
        {
            string[] lines = Encoding.UTF8.GetString(raw).Split('\n', StringSplitOptions.TrimEntries);
            string joined = string.Concat(lines);
            value = joined.Contains("=?", StringComparison.Ordinal) ? string.Concat(value.Where(c => !char.IsWhiteSpace(c))) : joined;
        }

        return value.Length > 0 ? value : null;
    }

    /// <summary>The body of a part with its transfer encoding undone, read from the message's bytes.</summary>
    /// <exception cref="DocumentLimitException">The decoded part is larger than <see cref="DocumentLimits.MaxPartSize"/>.</exception>
    public static byte[] Body(MimePart part, DocumentLimits limits)
    {
        if (part.Content is not { } content)
        {
            return [];
        }

        IMimeDecoder? decoder = content.Encoding switch
        {
            ContentEncoding.Base64 => new Base64Decoder(),
            ContentEncoding.QuotedPrintable => new QuotedPrintableDecoder(),
            ContentEncoding.UUEncode => new UUDecoder(),
            _ => null,
        };

        byte[] decoded;
        if (content.Stream is BoundedStream { BaseStream: MemoryStream source } bound && source.TryGetBuffer(out ArraySegment<byte> buffer))
        {
            int start = buffer.Offset + (int)bound.StartBoundary;
            int length = (int)((bound.EndBoundary < 0 ? source.Length : bound.EndBoundary) - bound.StartBoundary);
            decoded = Decode(decoder, buffer.Array!, start, length);
        }
        else
        {
            using MemoryStream copy = new();
            content.DecodeTo(copy);
            decoded = copy.ToArray();
        }

        if (decoded.Length > limits.MaxPartSize)
        {
            throw new DocumentLimitException($"A part is {decoded.Length} bytes, more than the limit of {limits.MaxPartSize}.");
        }

        return decoded;
    }

    /// <summary>The body of a text part in the charset its Content-Type names (UTF-8 when none or an unknown one).</summary>
    public static string BodyText(MimePart part, DocumentLimits limits) => Decode(Body(part, limits), TextEncoding(part));

    /// <summary>Text in <paramref name="encoding"/>, or in what a byte order mark at its start says, the mark left out.</summary>
    public static string Decode(byte[] data, Encoding encoding)
    {
        (Encoding chosen, int mark) = data switch
        {
            [0xEF, 0xBB, 0xBF, ..] => (Encoding.UTF8, 3),
            [0xFF, 0xFE, ..] => (Encoding.Unicode, 2),
            [0xFE, 0xFF, ..] => (Encoding.BigEndianUnicode, 2),
            _ => (encoding, 0),
        };
        return chosen.GetString(data, mark, data.Length - mark);
    }

    /// <summary>The encoding a part's charset names, UTF-8 when it names none or one neither .NET nor its code pages know.</summary>
    public static Encoding TextEncoding(MimeEntity part) =>
        part.ContentType.Charset is { } charset && Charset(charset) is { } named ? named : Encoding.UTF8;

    /// <summary>
    /// The encoding a MIME charset names: .NET's own (UTF-8, UTF-16, ISO-8859-1, US-ASCII), else a code page such as
    /// windows-1252 or a CJK charset; null for one neither knows. ISO-8859-1 and US-ASCII and their other names are read as
    /// windows-1252, as the WHATWG Encoding Standard says.
    /// </summary>
    public static Encoding? Charset(string name)
    {
        name = name.Trim().Trim('"');
        try
        {
            Encoding encoding = Encoding.GetEncoding(name);
            return encoding.CodePage is 28591 or 20127 ? CodePage(1252) ?? encoding : encoding;
        }
        catch (ArgumentException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name);
        }
        catch (NotSupportedException)
        {
            // UTF-7, which .NET turns off for safety.
            return null;
        }
    }

    /// <summary>The encoding of a Windows code page, such as 1252 or 932 (Outlook's MSG files name theirs by number), or null.</summary>
    public static Encoding? CodePage(int codePage)
    {
        if (codePage is <= 0 or > 65535)
        {
            return null;
        }

        try
        {
            return Encoding.GetEncoding(codePage);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static byte[] Decode(IMimeDecoder? decoder, byte[] bytes, int start, int length)
    {
        if (decoder is null)
        {
            return bytes.AsSpan(start, length).ToArray();
        }

        // Room for the padding below as well.
        byte[] rented = ArrayPool<byte>.Shared.Rent(decoder.EstimateOutputLength(length) + 4);
        try
        {
            int written = decoder.Decode(bytes, start, length, rented);

            // Base64 cut short of its padding, as some mailers write it, keeps its last bytes, as mail readers show them.
            int rest = decoder is Base64Decoder ? Base64Length(bytes.AsSpan(start, length)) % 4 : 0;
            if (rest is 2 or 3)
            {
                byte[] padding = [(byte)'=', (byte)'='];
                byte[] tail = new byte[decoder.EstimateOutputLength(2) + 4];
                int more = decoder.Decode(padding, 0, 4 - rest, tail);
                tail.AsSpan(0, more).CopyTo(rented.AsSpan(written));
                written += more;
            }

            return rented.AsSpan(0, written).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>How many base64 characters, padding included, the text holds.</summary>
    private static int Base64Length(ReadOnlySpan<byte> text)
    {
        int count = 0;
        foreach (byte b in text)
        {
            if (b is (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9') or (byte)'+' or (byte)'/' or (byte)'=')
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Refuses a tree with more parts, or parts nested deeper, than the limits allow: <paramref name="entities"/> counts them
    /// on from the trees checked before, and <paramref name="depth"/> is what <paramref name="root"/> already sits inside.
    /// </summary>
    public static void Check(MimeEntity? root, DocumentLimits limits, int depth, ref int entities)
    {
        Stack<(MimeEntity Entity, int Depth)> work = new();
        if (root is not null)
        {
            work.Push((root, depth));
        }

        while (work.Count > 0)
        {
            (MimeEntity entity, int level) = work.Pop();
            if (++entities > limits.MaxEntries)
            {
                throw new DocumentLimitException($"The message has more than the limit of {limits.MaxEntries} parts.");
            }

            if (level > limits.MaxDepth)
            {
                throw new DocumentLimitException($"The message's parts nest deeper than the limit of {limits.MaxDepth}.");
            }

            if (entity is Multipart multipart)
            {
                foreach (MimeEntity part in multipart)
                {
                    work.Push((part, level + 1));
                }
            }
            else if (entity is MessagePart { Message.Body: { } inner })
            {
                work.Push((inner, level + 1));
            }
        }
    }
}
