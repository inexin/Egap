using System.Text;

using Egap.Documents.Html;

namespace Egap.Documents.Email.Msg;

/// <summary>What an RTF body holds: HTML or plain text wrapped in RTF ([MS-OXRTFEX]), or RTF of its own.</summary>
internal enum RtfBodyKind
{
    /// <summary>RTF written as RTF, to be read as such.</summary>
    Rtf,

    /// <summary>HTML wrapped in RTF (\fromhtml1).</summary>
    Html,

    /// <summary>Plain text wrapped in RTF (\fromtext).</summary>
    Text,
}

/// <summary>
/// Takes HTML or plain text back out of the RTF Outlook wraps it in ([MS-OXRTFEX] 2.1.3): the HTML is the text of the
/// <c>\*\htmltag</c> destinations and the text outside them that no <c>\htmlrtf</c> switches off; plain text is the document's
/// text. Other destinations (font and color tables, pictures, <c>\*\mhtmltag</c>) are left out; <c>\'hh</c> bytes are read in
/// the code page of the font in use, or <c>\ansicpg</c>'s, and <c>\u</c> characters as Unicode.
/// </summary>
internal sealed class RtfUnwrap
{
    private static readonly HashSet<string> Skipped =
    [
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "header", "footer", "headerl", "headerr", "headerf",
        "footerl", "footerr", "footerf", "listtable", "listoverridetable", "revtbl", "rsidtbl", "generator", "xmlnstbl",
        "filetbl", "themedata", "colorschememapping", "latentstyles", "datastore", "pgdsctbl", "nonshppict", "shp", "fldinst",
    ];

    private readonly byte[] rtf;
    private readonly bool html;
    private readonly StringBuilder output = new();
    private readonly List<byte> pending = [];
    private readonly Dictionary<int, int> fontCodePages = [];
    private int defaultCodePage = 1252;
    private int pendingCodePage = 1252;
    private int position;

    private RtfUnwrap(byte[] rtf, bool html)
    {
        this.rtf = rtf;
        this.html = html;
    }

    private struct State
    {
        public bool Skip;
        public bool HtmlTag;
        public bool HtmlRtf;
        public int SkipAfterUnicode;
        public int CodePage;

        /// <summary>How many fallback characters follow a \u (\uc), in this group and those inside it.</summary>
        public int UnicodeSkip;
    }

    /// <summary>Which kind of body the RTF is, from the \fromhtml1 or \fromtext in its header.</summary>
    public static RtfBodyKind Kind(ReadOnlySpan<byte> rtf)
    {
        // The words come in the header, before the document's text; the first kilobytes hold them.
        ReadOnlySpan<byte> head = rtf[..Math.Min(rtf.Length, 2048)];
        if (HasWord(head, "\\fromhtml1"u8))
        {
            return RtfBodyKind.Html;
        }

        return HasWord(head, "\\fromtext"u8) ? RtfBodyKind.Text : RtfBodyKind.Rtf;
    }

    private static bool HasWord(ReadOnlySpan<byte> text, ReadOnlySpan<byte> word)
    {
        int at = text.IndexOf(word);
        return at >= 0 && (at + word.Length == text.Length || !char.IsAsciiLetter((char)text[at + word.Length]));
    }

    /// <summary>The HTML (<paramref name="html"/>) or plain text wrapped in <paramref name="rtf"/>.</summary>
    /// <exception cref="DocumentLimitException">The groups nest deeper than <paramref name="limits"/>' depth.</exception>
    public static string Unwrap(byte[] rtf, bool html, DocumentLimits limits)
    {
        RtfUnwrap unwrap = new(rtf, html);
        unwrap.Run(limits.MaxDepth);
        return unwrap.output.ToString();
    }

    private void Run(int maxDepth)
    {
        Stack<State> stack = new();
        State state = new() { CodePage = 0, UnicodeSkip = 1 };
        bool sawFirstGroup = false;
        while (position < rtf.Length)
        {
            byte c = rtf[position++];
            switch (c)
            {
                case (byte)'{':
                    stack.Push(state);
                    if (stack.Count > maxDepth)
                    {
                        throw new DocumentLimitException($"The RTF body's groups nest more than {maxDepth} deep.");
                    }

                    if (sawFirstGroup && Peek("\\*"u8))
                    {
                        position += 2;
                        while (position < rtf.Length && rtf[position] is (byte)'\r' or (byte)'\n' or (byte)' ')
                        {
                            position++;
                        }

                        string destination = "";
                        if (position < rtf.Length && rtf[position] == '\\')
                        {
                            position++;
                            destination = Word(out _, out _);
                        }

                        if (destination == "htmltag" && html)
                        {
                            state.HtmlTag = true;
                            state.HtmlRtf = false;
                        }
                        else
                        {
                            state.Skip = true;
                        }
                    }

                    sawFirstGroup = true;
                    break;

                case (byte)'}':
                    if (stack.Count == 0)
                    {
                        Flush();
                        return;
                    }

                    State outer = stack.Pop();
                    if (state.CodePage != outer.CodePage)
                    {
                        Flush();
                    }

                    state = outer;
                    break;

                case (byte)'\\':
                    ControlWord(ref state);
                    break;

                case (byte)'\r' or (byte)'\n' or 0:
                    break;

                default:
                    if (state.SkipAfterUnicode > 0)
                    {
                        state.SkipAfterUnicode--;
                    }
                    else
                    {
                        Byte(state, c);
                    }

                    break;
            }
        }

        Flush();
    }

    private bool Peek(ReadOnlySpan<byte> text) => rtf.AsSpan(position).StartsWith(text);

    /// <summary>A control word's letters, its numeric parameter and whether it had one; the delimiting space is taken.</summary>
    private string Word(out int parameter, out bool hasParameter)
    {
        int start = position;
        while (position < rtf.Length && char.IsAsciiLetter((char)rtf[position]))
        {
            position++;
        }

        string word = Encoding.ASCII.GetString(rtf, start, Math.Min(position - start, 32));
        parameter = 0;
        hasParameter = false;
        bool negative = position < rtf.Length && rtf[position] == '-';
        if (negative)
        {
            position++;
        }

        long value = 0;
        while (position < rtf.Length && char.IsAsciiDigit((char)rtf[position]))
        {
            value = Math.Min(value * 10 + (rtf[position] - '0'), int.MaxValue);
            hasParameter = true;
            position++;
        }

        parameter = (int)(negative ? -value : value);
        if (position < rtf.Length && rtf[position] == ' ')
        {
            position++;
        }

        return word;
    }

    private void ControlWord(ref State state)
    {
        if (position >= rtf.Length)
        {
            return;
        }

        byte next = rtf[position];
        if (!char.IsAsciiLetter((char)next))
        {
            position++;
            switch (next)
            {
                case (byte)'\'':
                    if (position + 1 < rtf.Length && byte.TryParse(Encoding.ASCII.GetString(rtf, position, 2), System.Globalization.NumberStyles.HexNumber, null, out byte value))
                    {
                        position += 2;
                        if (state.SkipAfterUnicode > 0)
                        {
                            state.SkipAfterUnicode--;
                        }
                        else
                        {
                            Byte(state, value);
                        }
                    }

                    break;
                case (byte)'\\' or (byte)'{' or (byte)'}':
                    Byte(state, next);
                    break;
                case (byte)'~':
                    Text(state, " ");
                    break;
                case (byte)'_':
                    Text(state, "‑");
                    break;
                case (byte)'\r' or (byte)'\n':
                    Text(state, "\r\n");
                    break;
            }

            return;
        }

        string word = Word(out int parameter, out bool hasParameter);
        switch (word)
        {
            case "par" or "line":
                Text(state, "\r\n");
                break;
            case "tab":
                Text(state, "\t");
                break;
            case "lquote":
                Text(state, "‘");
                break;
            case "rquote":
                Text(state, "’");
                break;
            case "ldblquote":
                Text(state, "“");
                break;
            case "rdblquote":
                Text(state, "”");
                break;
            case "bullet":
                Text(state, "•");
                break;
            case "endash":
                Text(state, "–");
                break;
            case "emdash":
                Text(state, "—");
                break;
            case "emspace" or "enspace" or "qmspace":
                Text(state, " ");
                break;
            case "u" when hasParameter:
                Text(state, ((char)(ushort)(short)parameter).ToString());
                state.SkipAfterUnicode = state.UnicodeSkip;
                break;
            case "uc":
                state.UnicodeSkip = Math.Clamp(parameter, 0, 8);
                break;
            case "htmlrtf":
                state.HtmlRtf = !hasParameter || parameter != 0;
                break;
            case "ansicpg" when hasParameter:
                defaultCodePage = parameter;
                break;
            case "f" when hasParameter:
                if (fonts)
                {
                    currentFont = parameter;
                }
                else
                {
                    state.CodePage = fontCodePages.TryGetValue(parameter, out int codePage) ? codePage : 0;
                }

                break;
            case "fcharset" when fonts && hasParameter:
                if (CharsetCodePage(parameter) is int charsetCodePage)
                {
                    fontCodePages[currentFont] = charsetCodePage;
                }

                break;
            case "fonttbl" when !fonts:
                ReadFontTable();
                break;
            case "bin" when hasParameter:
                position = (int)Math.Min(rtf.Length, (long)position + Math.Max(parameter, 0));
                break;
            default:
                if (Skipped.Contains(word))
                {
                    state.Skip = true;
                }

                break;
        }
    }

    private bool fonts;
    private int currentFont;

    /// <summary>Reads the font table's group to its end, noting each font's code page from its \fcharset.</summary>
    private void ReadFontTable()
    {
        fonts = true;
        int depth = 1;
        State ignored = new() { Skip = true };
        while (position < rtf.Length && depth > 0)
        {
            byte c = rtf[position++];
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
            }
            else if (c == '\\')
            {
                ControlWord(ref ignored);
            }
        }

        // The table's group has ended with it.
        position--;
        fonts = false;
    }

    private static int? CharsetCodePage(int charset) => charset switch
    {
        0 => null,
        77 => 10000,
        128 => 932,
        129 => 949,
        130 => 1361,
        134 => 936,
        136 => 950,
        161 => 1253,
        162 => 1254,
        163 => 1258,
        177 => 1255,
        178 => 1256,
        186 => 1257,
        204 => 1251,
        222 => 874,
        238 => 1250,
        _ => null,
    };

    private static bool Shows(State state) => !state.Skip && (state.HtmlTag || !state.HtmlRtf);

    private void Byte(State state, byte value)
    {
        if (!Shows(state))
        {
            return;
        }

        int codePage = state.CodePage != 0 ? state.CodePage : defaultCodePage;
        if (codePage != pendingCodePage && pending.Count > 0)
        {
            Flush();
        }

        pendingCodePage = codePage;
        pending.Add(value);
    }

    private void Text(State state, string text)
    {
        if (!Shows(state))
        {
            return;
        }

        Flush();
        output.Append(text);
    }

    private void Flush()
    {
        if (pending.Count == 0)
        {
            return;
        }

        Encoding encoding = MimeInput.CodePage(pendingCodePage) ?? MimeInput.CodePage(1252) ?? Encoding.Latin1;
        output.Append(encoding.GetString([.. pending]));
        pending.Clear();
    }
}
