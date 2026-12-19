using System.Globalization;

namespace Egap.Pdf.PostScript;

/// <summary>The kind of a <see cref="PostScriptScanner"/> token.</summary>
internal enum PostScriptTokenKind : byte
{
    /// <summary>No more tokens: the end of the data.</summary>
    EndOfData,

    /// <summary>An integer that fits 32 bits, in <see cref="PostScriptScanner.Integer"/>.</summary>
    Integer,

    /// <summary>A real number, or an integer too big for 32 bits, in <see cref="PostScriptScanner.Real"/>.</summary>
    Real,

    /// <summary>An executable name, <c>[</c>, <c>]</c>, <c>&lt;&lt;</c> and <c>&gt;&gt;</c> included; its bytes in <see cref="PostScriptScanner.Bytes"/>.</summary>
    Name,

    /// <summary>A literal name, <c>/name</c>; its bytes (without the slash) in <see cref="PostScriptScanner.Bytes"/>.</summary>
    LiteralName,

    /// <summary>An immediately evaluated name, <c>//name</c>; its bytes in <see cref="PostScriptScanner.Bytes"/>.</summary>
    ImmediateName,

    /// <summary>A string: literal <c>(…)</c>, hexadecimal <c>&lt;…&gt;</c> or ASCII base-85 <c>&lt;~…~&gt;</c>, decoded into <see cref="PostScriptScanner.Bytes"/>.</summary>
    String,

    /// <summary><c>{</c>: a procedure begins.</summary>
    ProcedureBegin,

    /// <summary><c>}</c>: a procedure ends.</summary>
    ProcedureEnd,

    /// <summary>
    /// A comment that starts with <c>%%</c> or <c>%!</c> (a DSC comment or the header line), reported only when
    /// <see cref="PostScriptScanner.ReportComments"/> is set; its bytes from the first <c>%</c> to the end of the line, without
    /// the line end.
    /// </summary>
    Comment,

    /// <summary>
    /// A byte from 128 to 159 that begins a binary token (PLRM 3.14), reported only when
    /// <see cref="PostScriptScanner.BinaryTokens"/> is set; the position is after that byte, and the reader moves it on.
    /// </summary>
    Binary,

    /// <summary>A malformed token; <see cref="PostScriptScanner.ErrorName"/> says which PostScript error it raises.</summary>
    Error,
}

/// <summary>
/// Splits PostScript into tokens (PostScript Language Reference, third edition, 3.2): numbers with radix and real forms, names
/// (literal <c>/name</c> and immediate <c>//name</c>), literal strings with escapes and balanced parentheses, hexadecimal and
/// ASCII base-85 strings, procedure brackets and comments. One scanner serves every reader of PostScript syntax: the
/// interpreter, the DSC reader, and the CMaps, Type 1 fonts and Type 4 functions that PDF files carry.
/// </summary>
/// <remarks>
/// <para>
/// The scanner works on bytes in memory and never throws on malformed input: it returns a <see cref="PostScriptTokenKind.Error"/>
/// token, after which <see cref="Position"/> is past the bad bytes. Like a PostScript interpreter, it consumes the one
/// whitespace character (a CR LF pair counts as one) that ends a name or number token, so data read through
/// <c>currentfile</c> starts right after it.
/// </para>
/// <para>
/// Binary tokens (bytes 128 to 159 in Level 2 and later) are only found, when <see cref="BinaryTokens"/> is set: the reader
/// takes what follows from <see cref="Data"/>. Else those bytes are regular characters.
/// </para>
/// </remarks>
internal sealed class PostScriptScanner
{
    private byte[] buffer = new byte[64];
    private int length;
    private int nameStart;
    private bool bytesInBuffer;

    /// <summary>Creates a scanner over <paramref name="data"/>, starting at its first byte.</summary>
    public PostScriptScanner(ReadOnlyMemory<byte> data)
    {
        Data = data;
    }

    /// <summary>The bytes being scanned.</summary>
    public ReadOnlyMemory<byte> Data { get; set; }

    /// <summary>The position of the next byte to read, which a caller may move (to read data through <c>currentfile</c>).</summary>
    public int Position { get; set; }

    /// <summary>The longest string a token may decode to; a longer one is a <c>limitcheck</c> error. The default is 64 MiB.</summary>
    public int MaxStringLength { get; init; } = 64 << 20;

    /// <summary>Whether comments that start with <c>%%</c> or <c>%!</c> come back as <see cref="PostScriptTokenKind.Comment"/> tokens.</summary>
    public bool ReportComments { get; init; }

    /// <summary>Whether a byte from 128 to 159 begins a binary token, and ends a name or number before it.</summary>
    public bool BinaryTokens { get; set; }

    /// <summary>
    /// Whether strings are read as PDF files get them wrong: a string the data ends in is what there is of it, a hexadecimal
    /// string skips what is no digit (so there are no base-85 strings, which PDF files do not write there), and an end of line
    /// in a literal string stays the bytes it is, as the string may be a character code.
    /// </summary>
    public bool Lenient { get; init; }

    /// <summary>
    /// Whether reals are double precision, as the numbers of PDF files are, and none is out of range. Else they are single
    /// precision, as PostScript's are (3.3.1).
    /// </summary>
    public bool DoublePrecision { get; init; }

    /// <summary>The kind of the last token.</summary>
    public PostScriptTokenKind Kind { get; private set; }

    /// <summary>Where the last token started.</summary>
    public int TokenStart { get; private set; }

    /// <summary>The value of the last <see cref="PostScriptTokenKind.Integer"/> token.</summary>
    public int Integer { get; private set; }

    /// <summary>The value of the last <see cref="PostScriptTokenKind.Real"/> token.</summary>
    public double Real { get; private set; }

    /// <summary>The PostScript error the last <see cref="PostScriptTokenKind.Error"/> token raises: <c>syntaxerror</c> or <c>limitcheck</c>.</summary>
    public string ErrorName { get; private set; } = "";

    /// <summary>What was wrong with the last <see cref="PostScriptTokenKind.Error"/> token.</summary>
    public string ErrorMessage { get; private set; } = "";

    /// <summary>
    /// The bytes of the last name, string or comment token: a name's characters, a string decoded. Valid until the next call to
    /// <see cref="Next"/>.
    /// </summary>
    public ReadOnlySpan<byte> Bytes => bytesInBuffer ? buffer.AsSpan(0, length) : Data.Span.Slice(nameStart, length);

    /// <summary>Whether <paramref name="b"/> is PostScript whitespace: NUL, tab, LF, FF, CR or space.</summary>
    public static bool IsWhitespace(byte b)
    {
        return b is 0 or (byte)'\t' or (byte)'\n' or 0x0c or (byte)'\r' or (byte)' ';
    }

    /// <summary>Whether <paramref name="b"/> is one of the ten PostScript delimiters.</summary>
    public static bool IsDelimiter(byte b)
    {
        return b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
    }

    /// <summary>Reads the next token; its kind is returned and kept in <see cref="Kind"/>.</summary>
    public PostScriptTokenKind Next()
    {
        ReadOnlySpan<byte> data = Data.Span;
        int at = Position;
        while (true)
        {
            while (at < data.Length && IsWhitespace(data[at]))
            {
                at++;
            }

            if (at >= data.Length)
            {
                Position = at;
                TokenStart = at;
                return Kind = PostScriptTokenKind.EndOfData;
            }

            if (data[at] != '%')
            {
                break;
            }

            int start = at;
            while (at < data.Length && data[at] is not ((byte)'\r' or (byte)'\n' or 0x0c))
            {
                at++;
            }

            if (ReportComments && start + 1 < data.Length && data[start + 1] is (byte)'%' or (byte)'!')
            {
                Position = at;
                TokenStart = start;
                SetSlice(start, at - start);
                return Kind = PostScriptTokenKind.Comment;
            }
        }

        TokenStart = at;
        byte b = data[at];
        switch (b)
        {
            case (byte)'(':
                return LiteralString(data, at + 1);
            case (byte)')':
                Position = at + 1;
                return Error("syntaxerror", "an unbalanced ')'");
            case (byte)'<':
                if (at + 1 < data.Length && data[at + 1] == '<')
                {
                    Position = at + 2;
                    SetSlice(at, 2);
                    return Kind = PostScriptTokenKind.Name;
                }

                if (!Lenient && at + 1 < data.Length && data[at + 1] == '~')
                {
                    return Ascii85String(data, at + 2);
                }

                return HexString(data, at + 1);
            case (byte)'>':
                if (at + 1 < data.Length && data[at + 1] == '>')
                {
                    Position = at + 2;
                    SetSlice(at, 2);
                    return Kind = PostScriptTokenKind.Name;
                }

                Position = at + 1;
                return Error("syntaxerror", "a '>' that ends nothing");
            case (byte)'[' or (byte)']':
                Position = at + 1;
                SetSlice(at, 1);
                return Kind = PostScriptTokenKind.Name;
            case (byte)'{':
                Position = at + 1;
                return Kind = PostScriptTokenKind.ProcedureBegin;
            case (byte)'}':
                Position = at + 1;
                return Kind = PostScriptTokenKind.ProcedureEnd;
            case (byte)'/':
                if (at + 1 < data.Length && data[at + 1] == '/')
                {
                    ReadName(data, at + 2);
                    return Kind = PostScriptTokenKind.ImmediateName;
                }

                ReadName(data, at + 1);
                return Kind = PostScriptTokenKind.LiteralName;
            case >= 128 and <= 159 when BinaryTokens:
                Position = at + 1;
                return Kind = PostScriptTokenKind.Binary;
            default:
                ReadName(data, at);
                return Kind = Number(data.Slice(nameStart, length));
        }
    }

    /// <summary>
    /// Parses <paramref name="text"/> as a PostScript number: an integer, a real or a radix number. Returns
    /// <see cref="PostScriptTokenKind.Integer"/> or <see cref="PostScriptTokenKind.Real"/> with the value in
    /// <see cref="Integer"/> or <see cref="Real"/>, <see cref="PostScriptTokenKind.Name"/> when the text is not a number, or
    /// <see cref="PostScriptTokenKind.Error"/> for a radix number too big for 32 bits or a real out of range.
    /// </summary>
    private PostScriptTokenKind Number(ReadOnlySpan<byte> text)
    {
        if (text.IsEmpty)
        {
            return PostScriptTokenKind.Name;
        }

        int i = 0;
        bool negative = false;
        if (text[0] is (byte)'+' or (byte)'-')
        {
            negative = text[0] == '-';
            i = 1;
        }

        int digitsStart = i;
        long whole = 0;
        bool overflow = false;
        while (i < text.Length && char.IsAsciiDigit((char)text[i]))
        {
            if (whole < 1L << 40)
            {
                whole = (whole * 10) + (text[i] - '0');
            }
            else
            {
                overflow = true;
            }

            i++;
        }

        int intDigits = i - digitsStart;
        if (i == text.Length)
        {
            if (intDigits == 0)
            {
                return PostScriptTokenKind.Name;
            }

            long value = negative ? -whole : whole;
            if (!overflow && value is >= int.MinValue and <= int.MaxValue)
            {
                Integer = (int)value;
                return PostScriptTokenKind.Integer;
            }

            return RealFrom(text);
        }

        if (text[i] == '#' && !negative && digitsStart == 0 && intDigits is 1 or 2)
        {
            return Radix(text, (int)whole, i + 1);
        }

        // A real: digits, an optional fraction and an optional exponent, at least one digit before the exponent.
        int fracDigits = 0;
        if (text[i] == '.')
        {
            i++;
            int fracStart = i;
            while (i < text.Length && char.IsAsciiDigit((char)text[i]))
            {
                i++;
            }

            fracDigits = i - fracStart;
        }

        if (intDigits + fracDigits == 0)
        {
            return PostScriptTokenKind.Name;
        }

        if (i < text.Length && text[i] is (byte)'e' or (byte)'E')
        {
            i++;
            if (i < text.Length && text[i] is (byte)'+' or (byte)'-')
            {
                i++;
            }

            int expStart = i;
            while (i < text.Length && char.IsAsciiDigit((char)text[i]))
            {
                i++;
            }

            if (i == expStart)
            {
                return PostScriptTokenKind.Name;
            }
        }

        return i == text.Length ? RealFrom(text) : PostScriptTokenKind.Name;
    }

    private PostScriptTokenKind RealFrom(ReadOnlySpan<byte> text)
    {
        Span<char> chars = text.Length <= 128 ? stackalloc char[text.Length] : new char[text.Length];
        for (int k = 0; k < text.Length; k++)
        {
            chars[k] = (char)text[k];
        }

        if (!double.TryParse(chars, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            return PostScriptTokenKind.Name;
        }

        if (DoublePrecision)
        {
            Real = value;
            return PostScriptTokenKind.Real;
        }

        // Reals are single precision (3.3.1): one that a float cannot hold is a limitcheck.
        float single = (float)value;
        if (float.IsInfinity(single))
        {
            return Error("limitcheck", "a real number out of range");
        }

        Real = single;
        return PostScriptTokenKind.Real;
    }

    private PostScriptTokenKind Radix(ReadOnlySpan<byte> text, int radix, int start)
    {
        if (radix is < 2 or > 36 || start == text.Length)
        {
            return PostScriptTokenKind.Name;
        }

        ulong value = 0;
        for (int i = start; i < text.Length; i++)
        {
            int digit = text[i] switch
            {
                >= (byte)'0' and <= (byte)'9' => text[i] - '0',
                >= (byte)'a' and <= (byte)'z' => text[i] - 'a' + 10,
                >= (byte)'A' and <= (byte)'Z' => text[i] - 'A' + 10,
                _ => 99,
            };
            if (digit >= radix)
            {
                return PostScriptTokenKind.Name;
            }

            value = Math.Min((value * (ulong)radix) + (ulong)digit, (ulong)uint.MaxValue + 1);
        }

        // Only a token that is a radix number all through is one: a bad digit after many makes it a name, not a limitcheck.
        if (value > uint.MaxValue)
        {
            return Error("limitcheck", "a radix number too big for 32 bits");
        }

        // The digits are an unsigned 32-bit pattern: 16#FFFFFFFF is -1.
        Integer = unchecked((int)(uint)value);
        return PostScriptTokenKind.Integer;
    }

    private void ReadName(ReadOnlySpan<byte> data, int start)
    {
        int at = start;
        while (at < data.Length && !IsWhitespace(data[at]) && !IsDelimiter(data[at]) && !(data[at] is >= 128 and <= 159 && BinaryTokens))
        {
            at++;
        }

        SetSlice(start, at - start);
        Position = SkipTerminator(data, at);
    }

    /// <summary>After a name or number, the one whitespace character that ends it is consumed (CR LF as one).</summary>
    private static int SkipTerminator(ReadOnlySpan<byte> data, int at)
    {
        if (at < data.Length && IsWhitespace(data[at]))
        {
            if (data[at] == '\r' && at + 1 < data.Length && data[at + 1] == '\n')
            {
                return at + 2;
            }

            return at + 1;
        }

        return at;
    }

    private PostScriptTokenKind LiteralString(ReadOnlySpan<byte> data, int at)
    {
        length = 0;
        bytesInBuffer = true;
        int depth = 1;
        while (at < data.Length)
        {
            byte b = data[at++];
            switch (b)
            {
                case (byte)'(':
                    depth++;
                    break;
                case (byte)')':
                    if (--depth == 0)
                    {
                        Position = at;
                        return Kind = PostScriptTokenKind.String;
                    }

                    break;
                case (byte)'\r' when !Lenient:
                    // An end of line inside a string is a newline, whatever its form (3.2.2).
                    if (at < data.Length && data[at] == '\n')
                    {
                        at++;
                    }

                    b = (byte)'\n';
                    break;
                case (byte)'\\':
                    if (at >= data.Length)
                    {
                        continue;
                    }

                    byte e = data[at++];
                    switch (e)
                    {
                        case (byte)'n': b = (byte)'\n'; break;
                        case (byte)'r': b = (byte)'\r'; break;
                        case (byte)'t': b = (byte)'\t'; break;
                        case (byte)'b': b = 8; break;
                        case (byte)'f': b = 12; break;
                        case (byte)'\r':
                            if (at < data.Length && data[at] == '\n')
                            {
                                at++;
                            }

                            continue;
                        case (byte)'\n':
                            continue;
                        case >= (byte)'0' and <= (byte)'7':
                            int code = e - '0';
                            for (int k = 0; k < 2 && at < data.Length && data[at] is >= (byte)'0' and <= (byte)'7'; k++)
                            {
                                code = (code * 8) + (data[at++] - '0');
                            }

                            // A code over 255 keeps its low eight bits.
                            b = (byte)code;
                            break;
                        default:
                            // \\, \( and \) stand for the character; any other escaped character is the character itself.
                            b = e;
                            break;
                    }

                    break;
            }

            if (!Append(b))
            {
                Position = at;
                return Error("limitcheck", "a string longer than the limit");
            }
        }

        Position = at;
        return Lenient ? Kind = PostScriptTokenKind.String : Error("syntaxerror", "a string that does not end");
    }

    private PostScriptTokenKind HexString(ReadOnlySpan<byte> data, int at)
    {
        length = 0;
        bytesInBuffer = true;
        int high = -1;
        while (at < data.Length)
        {
            byte b = data[at++];
            if (b == '>')
            {
                if (high >= 0 && !Append((byte)(high << 4)))
                {
                    Position = at;
                    return Error("limitcheck", "a string longer than the limit");
                }

                Position = at;
                return Kind = PostScriptTokenKind.String;
            }

            if (IsWhitespace(b))
            {
                continue;
            }

            int nibble = HexValue(b);
            if (nibble < 0)
            {
                if (Lenient)
                {
                    continue;
                }

                Position = at;
                return Error("syntaxerror", "a hexadecimal string with a character that is not a hex digit");
            }

            if (high < 0)
            {
                high = nibble;
            }
            else
            {
                if (!Append((byte)((high << 4) | nibble)))
                {
                    Position = at;
                    return Error("limitcheck", "a string longer than the limit");
                }

                high = -1;
            }
        }

        Position = at;
        if (!Lenient)
        {
            return Error("syntaxerror", "a hexadecimal string that does not end");
        }

        return high >= 0 && !Append((byte)(high << 4)) ? Error("limitcheck", "a string longer than the limit") : Kind = PostScriptTokenKind.String;
    }

    private PostScriptTokenKind Ascii85String(ReadOnlySpan<byte> data, int at)
    {
        length = 0;
        bytesInBuffer = true;
        uint group = 0;
        int count = 0;
        while (at < data.Length)
        {
            byte b = data[at++];
            if (IsWhitespace(b))
            {
                continue;
            }

            if (b == '~')
            {
                if (at >= data.Length || data[at] != '>')
                {
                    Position = at;
                    return Error("syntaxerror", "an ASCII base-85 string with a '~' not followed by '>'");
                }

                at++;
                if (count == 1)
                {
                    Position = at;
                    return Error("syntaxerror", "an ASCII base-85 string that ends with one character of a group");
                }

                if (count > 1)
                {
                    // Pad the last group with 'u' (84) and keep count - 1 bytes.
                    ulong padded = group;
                    for (int k = count; k < 5; k++)
                    {
                        padded = (padded * 85) + 84;
                    }

                    if (padded > uint.MaxValue)
                    {
                        Position = at;
                        return Error("syntaxerror", "an ASCII base-85 group out of range");
                    }

                    for (int k = 0; k < count - 1; k++)
                    {
                        if (!Append((byte)(padded >> (24 - (8 * k)))))
                        {
                            Position = at;
                            return Error("limitcheck", "a string longer than the limit");
                        }
                    }
                }

                Position = at;
                return Kind = PostScriptTokenKind.String;
            }

            if (b == 'z' && count == 0)
            {
                for (int k = 0; k < 4; k++)
                {
                    if (!Append(0))
                    {
                        Position = at;
                        return Error("limitcheck", "a string longer than the limit");
                    }
                }

                continue;
            }

            if (b is < (byte)'!' or > (byte)'u')
            {
                Position = at;
                return Error("syntaxerror", "an ASCII base-85 string with a character out of range");
            }

            ulong next = ((ulong)group * 85) + (ulong)(b - '!');
            if (next > uint.MaxValue)
            {
                Position = at;
                return Error("syntaxerror", "an ASCII base-85 group out of range");
            }

            group = (uint)next;
            if (++count == 5)
            {
                for (int k = 0; k < 4; k++)
                {
                    if (!Append((byte)(group >> (24 - (8 * k)))))
                    {
                        Position = at;
                        return Error("limitcheck", "a string longer than the limit");
                    }
                }

                group = 0;
                count = 0;
            }
        }

        Position = at;
        return Error("syntaxerror", "an ASCII base-85 string that does not end");
    }

    /// <summary>The value of a hexadecimal digit, or -1.</summary>
    public static int HexValue(byte b)
    {
        return b switch
        {
            >= (byte)'0' and <= (byte)'9' => b - '0',
            >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
            >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
            _ => -1,
        };
    }

    private bool Append(byte b)
    {
        if (length >= MaxStringLength)
        {
            return false;
        }

        if (length == buffer.Length)
        {
            Array.Resize(ref buffer, (int)Math.Min((long)buffer.Length * 2, MaxStringLength));
        }

        buffer[length++] = b;
        return true;
    }

    private void SetSlice(int start, int count)
    {
        bytesInBuffer = false;
        nameStart = start;
        length = count;
    }

    private PostScriptTokenKind Error(string name, string message)
    {
        ErrorName = name;
        ErrorMessage = message;
        length = 0;
        bytesInBuffer = true;
        return Kind = PostScriptTokenKind.Error;
    }
}
