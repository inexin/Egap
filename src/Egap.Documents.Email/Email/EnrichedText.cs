using System.Globalization;
using System.Net;
using System.Text;

namespace Egap.Documents.Email;

/// <summary>
/// text/enriched (RFC 1896) and its forerunner text/richtext (RFC 1341 7.1.3) as HTML, so the body is laid out as HTML bodies
/// are: the formatting commands become elements, parameters set fonts, colours and indents, and line breaks follow each
/// format's rule. Commands neither format defines are skipped with their text kept, as the RFCs ask.
/// </summary>
internal static class EnrichedText
{
    public static string ToHtml(string text, bool richtext)
    {
        StringBuilder html = new("<html><body><div>");
        Stack<string> open = new();
        int noFill = 0;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '<')
            {
                // "<<" is a literal "<" in text/enriched.
                if (!richtext && i + 1 < text.Length && text[i + 1] == '<')
                {
                    html.Append("&lt;");
                    i += 2;
                    continue;
                }

                int end = text.IndexOf('>', i + 1);
                if (end < 0 || end - i > 62)
                {
                    html.Append("&lt;");
                    i++;
                    continue;
                }

                string token = text[(i + 1)..end].Trim().ToLowerInvariant();
                i = end + 1;
                bool closing = token.StartsWith('/');
                string name = closing ? token[1..] : token;
                if (name == "param")
                {
                    // A parameter belongs to the command before it; text/enriched readers that do not use it skip it.
                    int close = text.IndexOf("</param>", i, StringComparison.OrdinalIgnoreCase);
                    string value = close < 0 ? "" : text[i..close];
                    i = close < 0 ? text.Length : close + "</param>".Length;
                    if (!closing)
                    {
                        Parameter(html, open, value);
                    }

                    continue;
                }

                if (richtext && !closing && name is "lt" or "nl" or "np")
                {
                    html.Append(name == "lt" ? "&lt;" : "<br>");
                    continue;
                }

                if (name == "nofill")
                {
                    noFill = Math.Max(0, noFill + (closing ? -1 : 1));
                }

                if (Element(name) is not { } element)
                {
                    continue;
                }

                if (closing)
                {
                    if (open.Contains(name))
                    {
                        while (open.Count > 0)
                        {
                            string top = open.Pop();
                            html.Append("</").Append(Element(top)!.Value.Tag).Append('>');
                            if (top == name)
                            {
                                break;
                            }
                        }
                    }
                }
                else
                {
                    open.Push(name);
                    html.Append('<').Append(element.Tag);
                    if (element.Style is { } style)
                    {
                        html.Append(" style=\"").Append(style).Append('"');
                    }

                    html.Append('>');
                }

                continue;
            }

            if (c is '\r' or '\n')
            {
                // A line break: CRLF, LF or a lone CR.
                int breaks = 0;
                while (i < text.Length && text[i] is '\r' or '\n')
                {
                    if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }

                    breaks++;
                    i++;
                }

                if (noFill > 0)
                {
                    html.Insert(html.Length, "<br>", breaks);
                }
                else if (richtext)
                {
                    // text/richtext: line breaks in the text are spaces; only <nl> breaks a line.
                    html.Append(' ');
                }
                else
                {
                    // text/enriched: one line break is a space, n of them are n - 1 line breaks (RFC 1896 2).
                    if (breaks == 1)
                    {
                        html.Append(' ');
                    }
                    else
                    {
                        html.Insert(html.Length, "<br>", breaks - 1);
                    }
                }

                continue;
            }

            int run = i;
            while (i < text.Length && text[i] is not ('<' or '\r' or '\n'))
            {
                i++;
            }

            string chunk = WebUtility.HtmlEncode(text[run..i]);
            html.Append(noFill > 0 ? chunk.Replace("  ", " &nbsp;", StringComparison.Ordinal) : chunk);
        }

        while (open.Count > 0)
        {
            html.Append("</").Append(Element(open.Pop())!.Value.Tag).Append('>');
        }

        return html.Append("</div></body></html>").ToString();
    }

    private static (string Tag, string? Style)? Element(string name) => name switch
    {
        "bold" => ("b", null),
        "italic" => ("i", null),
        "underline" => ("u", null),
        "fixed" => ("tt", null),
        "smaller" => ("small", null),
        "bigger" => ("big", null),
        "center" => ("div", "text-align: center"),
        "flushleft" => ("div", "text-align: left"),
        "flushright" => ("div", "text-align: right"),
        "flushboth" => ("div", "text-align: justify"),
        "excerpt" => ("blockquote", null),
        "nofill" => ("div", "white-space: pre-wrap"),
        "paraindent" or "indent" => ("div", "margin-left: 2em"),
        "indentright" => ("div", "margin-right: 2em"),
        "fontfamily" or "color" or "lang" => ("span", null),
        "subscript" => ("sub", null),
        "superscript" => ("sup", null),
        _ => null,
    };

    /// <summary>Applies a &lt;param&gt; to the element the command before it opened.</summary>
    private static void Parameter(StringBuilder html, Stack<string> open, string value)
    {
        if (open.Count == 0)
        {
            return;
        }

        string style = open.Peek() switch
        {
            "fontfamily" => "font-family: " + Quoted(value.Trim()),
            "color" => "color: " + Color(value.Trim()),
            "paraindent" => Indent(value),
            _ => "",
        };

        if (style.Length == 0)
        {
            return;
        }

        // The element was written just before its parameter: put the style into its opening tag.
        int tagEnd = html.Length - 1;
        if (tagEnd >= 0 && html[tagEnd] == '>')
        {
            int at = html.ToString().LastIndexOf('<', tagEnd);
            string tag = html.ToString(at, tagEnd - at);
            if (tag.Contains("style=\"", StringComparison.Ordinal))
            {
                html.Remove(tagEnd - 1, 2).Append("; ").Append(WebUtility.HtmlEncode(style)).Append("\">");
            }
            else
            {
                html.Remove(tagEnd, 1).Append(" style=\"").Append(WebUtility.HtmlEncode(style)).Append("\">");
            }
        }
    }

    private static string Quoted(string family) => "\"" + family.Replace("\"", "", StringComparison.Ordinal) + "\"";

    /// <summary>A colour name, or RRRR,GGGG,BBBB in 16-bit hex as RFC 1896 writes it.</summary>
    private static string Color(string value)
    {
        string[] parts = value.Split(',');
        if (parts.Length == 3 && parts.All(p => p.Trim().Length is > 0 and <= 4 && p.Trim().All(char.IsAsciiHexDigit)))
        {
            return "#" + string.Concat(parts.Select(p => (int.Parse(p.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture) >> 8).ToString("X2", CultureInfo.InvariantCulture)));
        }

        return value.All(char.IsAsciiLetter) ? value : "inherit";
    }

    private static string Indent(string value)
    {
        StringBuilder style = new();
        foreach (string word in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            style.Append(word.ToLowerInvariant() switch
            {
                "left" => "margin-left: 2em; ",
                "right" => "margin-right: 2em; ",
                "in" => "text-indent: 2em; ",
                "out" => "text-indent: -2em; margin-left: 2em; ",
                _ => "",
            });
        }

        return style.ToString().TrimEnd(' ', ';');
    }
}
