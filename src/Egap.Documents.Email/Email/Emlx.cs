namespace Egap.Documents.Email;

/// <summary>
/// Apple Mail's EMLX files: a line with the message's length in bytes, the message (RFC 5322) itself, then a property list of
/// Mail's flags, which is left out.
/// </summary>
internal static class Emlx
{
    /// <summary>Where the message starts and how long it is: inside the framing for EMLX, the whole file otherwise.</summary>
    public static (int Offset, int Count) Message(byte[] bytes, int offset, int count)
    {
        ReadOnlySpan<byte> data = bytes.AsSpan(offset, count);
        if (Length(data, out int headerLength) is { } length)
        {
            return (offset + headerLength, (int)Math.Min(length, count - headerLength));
        }

        return (offset, count);
    }

    /// <summary>Whether the bytes start as an EMLX file does: digits, maybe padded with spaces, and a line break.</summary>
    public static bool IsEmlx(ReadOnlySpan<byte> data) => Length(data, out _) is not null;

    private static long? Length(ReadOnlySpan<byte> data, out int headerLength)
    {
        headerLength = 0;
        int i = 0;
        while (i < data.Length && data[i] == (byte)' ')
        {
            i++;
        }

        long length = 0;
        int digits = 0;
        while (i < data.Length && data[i] is >= (byte)'0' and <= (byte)'9' && digits < 12)
        {
            length = length * 10 + (data[i] - '0');
            digits++;
            i++;
        }

        while (i < data.Length && data[i] == (byte)' ')
        {
            i++;
        }

        if (digits == 0 || i >= data.Length)
        {
            return null;
        }

        if (data[i] == (byte)'\r' && i + 1 < data.Length && data[i + 1] == (byte)'\n')
        {
            i++;
        }

        if (data[i] != (byte)'\n')
        {
            return null;
        }

        headerLength = i + 1;
        return length;
    }
}
