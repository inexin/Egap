using System.Text;

namespace Egap.Documents.Html;

/// <summary>
/// Quoted-printable (RFC 2045 6.7) as Egap writes MHTML pages. MimeKit.Core decodes; its encoder wraps lines differently, and
/// Egap's MHTML output keeps its own shape.
/// </summary>
internal static class QuotedPrintable
{
    private const int LineLength = 76;

    /// <summary>
    /// Encodes text bytes as quoted-printable with CRLF line breaks: printable ASCII kept, everything else and = as =XX, line
    /// breaks in the text kept as hard breaks, lines at most 76 characters with soft breaks.
    /// </summary>
    public static string Encode(ReadOnlySpan<byte> bytes)
    {
        StringBuilder output = new(bytes.Length + bytes.Length / 8);
        int column = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (b == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n')
            {
                continue;
            }

            if (b == (byte)'\n')
            {
                output.Append("\r\n");
                column = 0;
                continue;
            }

            bool atLineEnd = i + 1 == bytes.Length || bytes[i + 1] == (byte)'\n' || (bytes[i + 1] == (byte)'\r' && i + 2 < bytes.Length && bytes[i + 2] == (byte)'\n');
            bool literal = (b is >= 33 and <= 126 && b != (byte)'=') || (b is (byte)' ' or (byte)'\t' && !atLineEnd);
            int width = literal ? 1 : 3;
            if (column + width > LineLength - 1)
            {
                output.Append("=\r\n");
                column = 0;
            }

            if (literal)
            {
                output.Append((char)b);
            }
            else
            {
                output.Append('=').Append("0123456789ABCDEF"[b >> 4]).Append("0123456789ABCDEF"[b & 15]);
            }

            column += width;
        }

        return output.ToString();
    }
}
