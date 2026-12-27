using System.Buffers;
using System.IO.Compression;
using System.Runtime.CompilerServices;

using Egap.Pdf.Content;
using Egap.Pdf.IO;

namespace Egap.Pdf.Pages;

/// <summary>
/// How a page's content streams leave the graphics state stack: the <c>Q</c> that have no <c>q</c> of their own, and the
/// <c>q</c> left open. Each stream is read once, and again only when its data is replaced.
/// </summary>
internal static class GraphicsStateBalance
{
    /// <summary>
    /// The most of either count. It is far past what any reader nests, and keeps what is written to balance it small, however
    /// often a page names one stream.
    /// </summary>
    private const int Most = 1 << 20;

    private static readonly ConditionalWeakTable<PdfStream, Counted> Cache = [];

    private static readonly SearchValues<byte> Marks = SearchValues.Create("qQB(%</"u8);

    private sealed record Counted(StreamData Data, int Stray, int Open);

    /// <summary>The balance of content streams read one after another.</summary>
    public static (int Stray, int Open) Of(List<PdfObject> contents, PdfDocument document)
    {
        int stray = 0, open = 0;
        foreach (PdfObject entry in contents)
        {
            if (entry.Resolve() is not PdfStream stream)
            {
                continue;
            }

            if (!Cache.TryGetValue(stream, out Counted? counted) || !ReferenceEquals(counted.Data, stream.Data))
            {
                (int closes, int opens) = Read(stream, document);
                counted = new Counted(stream.Data, closes, opens);
                Cache.AddOrUpdate(stream, counted);
            }

            stray = (int)Math.Min(Most, (long)stray + Math.Max(0, counted.Stray - open));
            open = (int)Math.Min(Most, (long)Math.Max(0, open - counted.Stray) + counted.Open);
        }

        return (stray, open);
    }

    private static (int Stray, int Open) Read(PdfStream stream, PdfDocument document)
    {
        byte[]? pooled = Inflated(stream, document, out int length);
        if (pooled is not null)
        {
            try
            {
                return Of(pooled, length, document);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(pooled);
            }
        }

        byte[] bytes = [];
        try
        {
            bytes = stream.GetDecodedBytes();
        }
        catch (PdfException)
        {
            // A stream that cannot be decoded draws nothing.
        }

        return Of(bytes, bytes.Length, document);
    }

    /// <summary>
    /// A plain Flate stream's data in a rented buffer, so that looking at a page's content costs next to nothing; null for
    /// any other stream, and for data that is damaged or large, which the filters decode with their repairs and limits.
    /// </summary>
    private static byte[]? Inflated(PdfStream stream, PdfDocument document, out int length)
    {
        const int Largest = 16 * 1024 * 1024;
        length = 0;
        if (stream.Dictionary.Get("Filter") is not PdfName { Value: "FlateDecode" } || stream.Dictionary.Get("DecodeParms") is not null)
        {
            return null;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using MemoryStream encoded = new(stream.Data is BytesData held ? held.Array : stream.Data.Read(), writable: false);
            using ZLibStream inflater = new(encoded, CompressionMode.Decompress);
            for (int read; (read = inflater.Read(buffer.AsSpan(length))) > 0;)
            {
                length += read;
                if (length == buffer.Length)
                {
                    if (length >= Largest || length >= document.Options.MaxDecodedStreamBytes)
                    {
                        break;
                    }

                    byte[] larger = ArrayPool<byte>.Shared.Rent(length * 2);
                    buffer.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }
            }

            if (length > 0 && length < buffer.Length)
            {
                return buffer;
            }
        }
        catch (InvalidDataException)
        {
            // Damaged: the filters keep what they can.
        }

        ArrayPool<byte>.Shared.Return(buffer);
        return null;
    }

    /// <summary>The balance of one run of content.</summary>
    public static (int Stray, int Open) Of(byte[] content, PdfDocument document) => Of(content, content.Length, document);

    private static (int Stray, int Open) Of(byte[] content, int length, PdfDocument document)
    {
        int stray = 0, open = 0;
        int at = 0;
        while (at < length)
        {
            // Only these bytes can matter; the rest is skipped many at a time.
            int next = content.AsSpan(at, length - at).IndexOfAny(Marks);
            if (next < 0)
            {
                break;
            }

            at += next;
            byte b = content[at++];
            switch (b)
            {
                case (byte)'%':
                    int end = content.AsSpan(at, length - at).IndexOfAny((byte)'\n', (byte)'\r');
                    at = end < 0 ? length : at + end;
                    break;
                case (byte)'(':
                    for (int depth = 1; at < length && depth > 0; at++)
                    {
                        if (content[at] == '\\')
                        {
                            at++;
                        }
                        else
                        {
                            depth += content[at] == '(' ? 1 : content[at] == ')' ? -1 : 0;
                        }
                    }

                    break;
                case (byte)'<' when at < length && content[at] == '<':
                    at++;
                    break;
                case (byte)'<':
                    int close = content.AsSpan(at, length - at).IndexOf((byte)'>');
                    at = close < 0 ? length : at + close + 1;
                    break;
                case (byte)'/':
                    at = EndOfToken(content, length, at);
                    break;
                default:
                    // q, Q or B: an operator only where a token starts.
                    int start = at - 1;
                    bool within = start > 0 && IsRegular(content[start - 1]);
                    at = EndOfToken(content, length, at);
                    if (within)
                    {
                        break;
                    }

                    ReadOnlySpan<byte> token = content.AsSpan(start, at - start);
                    if (token.SequenceEqual("q"u8))
                    {
                        open++;
                    }
                    else if (token.SequenceEqual("Q"u8))
                    {
                        if (open > 0)
                        {
                            open--;
                        }
                        else
                        {
                            stray++;
                        }
                    }
                    else if (token.SequenceEqual("BI"u8))
                    {
                        // Where an inline image's data ends takes the content parser to tell.
                        return Parsed(content, length, document);
                    }

                    break;
            }
        }

        return (stray, open);
    }

    private static (int Stray, int Open) Parsed(byte[] content, int length, PdfDocument document)
    {
        ContentParser parser = new(content, length, document.Options, new WarningLog(strict: false));
        int stray = 0, open = 0;
        while (parser.Next() is PdfOperation operation)
        {
            if (operation.Operator == "q")
            {
                open++;
            }
            else if (operation.Operator == "Q")
            {
                if (open > 0)
                {
                    open--;
                }
                else
                {
                    stray++;
                }
            }
        }

        return (stray, open);
    }

    private static int EndOfToken(byte[] content, int length, int at)
    {
        while (at < length && IsRegular(content[at]))
        {
            at++;
        }

        return at;
    }

    private static bool IsRegular(byte b) => b is not (0 or 9 or 10 or 12 or 13 or 32
        or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%');
}
