using System.Text;

namespace Egap.Documents.Html;

/// <summary>
/// Keeps hostile nesting from costing time: the HTML tree builder checks scopes up the whole stack of open elements, so a page
/// of 100,000 nested elements takes minutes. A light scan estimates the nesting; only when it passes <see cref="MaxDepth"/>
/// are the start tags deeper than that left out (with their end tags), keeping all text. The reader keeps no structure that
/// deep anyway (<see cref="DocumentLimits.MaxDepth"/>), so a real page is never changed.
/// <para>
/// The tree builder also opens the formatting elements left unclosed (b, font and the like) again in every block after them,
/// so their number is kept to <see cref="MaxUnclosedFormatting"/>: start tags past it are left out, keeping their text.
/// </para>
/// </summary>
internal static class HtmlNestingGuard
{
    /// <summary>The deepest nesting passed on as it is.</summary>
    public const int MaxDepth = 4096;

    /// <summary>The most formatting elements open at once in one table cell or the page around the tables.</summary>
    public const int MaxUnclosedFormatting = 16;

    private static readonly HashSet<string> Formatting = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "b", "big", "code", "em", "font", "i", "nobr", "s", "small", "strike", "strong", "tt", "u",
    };

    // Formatting left unclosed inside one of these does not reach past it.
    private static readonly HashSet<string> Markers = new(StringComparer.OrdinalIgnoreCase)
    {
        "applet", "caption", "marquee", "object", "td", "template", "th",
    };

    private static readonly HashSet<string> Void = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr", "image", "img", "input", "keygen", "link",
        "meta", "param", "source", "track", "wbr",
    };

    private static readonly HashSet<string> RawText = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "textarea", "title", "xmp", "iframe", "noembed", "noframes", "plaintext",
    };

    // Elements whose end tag may be left out: a start tag closes the open ones it cannot be inside, so a long list or table
    // without end tags is not deep. Each with what it closes, and where the search for that stops.
    private static readonly Dictionary<string, (string[] Closes, string[] Within)> Implied = new(StringComparer.OrdinalIgnoreCase)
    {
        ["li"] = (["li", "p"], ["ul", "ol", "menu", "dir", "table", "td", "th"]),
        ["p"] = (["p"], ["div", "li", "dd", "table", "td", "th", "blockquote"]),
        ["dt"] = (["dt", "dd", "p"], ["dl", "table", "td", "th"]),
        ["dd"] = (["dt", "dd", "p"], ["dl", "table", "td", "th"]),
        ["option"] = (["option"], ["select", "optgroup", "datalist"]),
        ["optgroup"] = (["option", "optgroup"], ["select"]),
        ["tr"] = (["tr", "td", "th", "caption"], ["table", "thead", "tbody", "tfoot"]),
        ["td"] = (["td", "th", "caption"], ["table", "tr"]),
        ["th"] = (["td", "th", "caption"], ["table", "tr"]),
        ["thead"] = (["thead", "tbody", "tfoot", "tr", "td", "th", "caption"], ["table"]),
        ["tbody"] = (["thead", "tbody", "tfoot", "tr", "td", "th", "caption"], ["table"]),
        ["tfoot"] = (["thead", "tbody", "tfoot", "tr", "td", "th", "caption"], ["table"]),
        ["rb"] = (["rb", "rt", "rp", "rtc"], ["ruby"]),
        ["rt"] = (["rb", "rt", "rp"], ["ruby", "rtc"]),
        ["rp"] = (["rb", "rt", "rp"], ["ruby", "rtc"]),
        ["rtc"] = (["rb", "rt", "rp", "rtc"], ["ruby"]),
    };

    // An end tag looks this far down the open elements, and so does an implied one.
    private const int Window = 64;

    /// <summary>The page, with tags past <see cref="MaxDepth"/> left out when it nests that deep; otherwise the same string.</summary>
    public static string Limit(string html)
    {
        return Scan(html, rewrite: null) ? Rewrite(html) : html;
    }

    /// <summary>
    /// Bytes in any encoding whose tags are ASCII (UTF-8 and the single-byte ones), as <see cref="Limit(string)"/> treats text:
    /// each byte read as the Latin-1 character of the same value, so the bytes come back unchanged apart from tags left out.
    /// </summary>
    public static byte[] Limit(ReadOnlySpan<byte> html)
    {
        string text = Encoding.Latin1.GetString(html);
        string limited = Limit(text);
        return ReferenceEquals(limited, text) ? html.ToArray() : Encoding.Latin1.GetBytes(limited);
    }

    private static string Rewrite(string html)
    {
        StringBuilder output = new(html.Length);
        Scan(html, output);
        return output.ToString();
    }

    /// <summary>Whether the page passes a limit; with <paramref name="rewrite"/>, the page is written there without the tags past it.</summary>
    private static bool Scan(string html, StringBuilder? rewrite)
    {
        List<(string Name, bool Kept)> open = [];
        int kept = 0;
        bool over = false;

        // The formatting elements not yet closed by an end tag of their own, as the tree builder lists them; a null name
        // marks where a cell or the like began.
        List<(string? Name, int Start, int Length, bool Kept)> formatting = [];
        int foreign = 0;
        int copied = 0;
        int i = 0;
        while (i < html.Length)
        {
            int lt = html.IndexOf('<', i);
            if (lt < 0 || lt + 1 >= html.Length)
            {
                break;
            }

            i = lt + 1;
            char next = html[i];
            if (next == '!' && string.CompareOrdinal(html, i, "!--", 0, 3) == 0)
            {
                int end = html.IndexOf("-->", i + 3, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3;
                continue;
            }

            if (next is '!' or '?')
            {
                int end = html.IndexOf('>', i);
                i = end < 0 ? html.Length : end + 1;
                continue;
            }

            bool closing = next == '/';
            int nameStart = closing ? i + 1 : i;
            if (nameStart >= html.Length || !char.IsAsciiLetter(html[nameStart]))
            {
                continue;
            }

            int nameEnd = nameStart;
            while (nameEnd < html.Length && html[nameEnd] is not (' ' or '\t' or '\n' or '\r' or '\f' or '/' or '>'))
            {
                nameEnd++;
            }

            string name = html[nameStart..nameEnd];
            int tagEnd = TagEnd(html, nameEnd);
            bool slashed = tagEnd > 1 && html[tagEnd - 2] == '/';
            bool root = name.Equals("svg", StringComparison.OrdinalIgnoreCase) || name.Equals("math", StringComparison.OrdinalIgnoreCase);

            // HTML ignores the slash of <div/>; SVG and MathML close the element with it.
            bool selfClosing = slashed && (foreign > 0 || root);
            bool keep = true;
            if (closing)
            {
                if (root && foreign > 0)
                {
                    foreign--;
                }

                // Only near the top: an end tag for nothing open must not cost the whole stack.
                int at = LastOpen(name);
                if (at >= 0)
                {
                    keep = open[at].Kept;
                    Close(at);
                }

                if (Formatting.Contains(name))
                {
                    // The end tag of a formatting element takes the last of its name off the list.
                    int listed = LastListed(name);
                    if (listed >= 0)
                    {
                        keep = formatting[listed].Kept;
                        formatting.RemoveAt(listed);
                    }
                }
            }
            else if (!selfClosing && !Void.Contains(name))
            {
                if (root)
                {
                    foreign++;
                }

                if (Implied.TryGetValue(name, out (string[] Closes, string[] Within) implied))
                {
                    int lowest = -1;
                    for (int k = open.Count - 1; k >= 0 && k >= open.Count - Window; k--)
                    {
                        if (Contains(implied.Within, open[k].Name))
                        {
                            break;
                        }

                        if (Contains(implied.Closes, open[k].Name))
                        {
                            lowest = k;
                        }
                    }

                    if (lowest >= 0)
                    {
                        Close(lowest);
                    }
                }

                // A link or a nobr in another of its kind closes that one.
                if (name.Equals("a", StringComparison.OrdinalIgnoreCase) || name.Equals("nobr", StringComparison.OrdinalIgnoreCase))
                {
                    int same = LastOpen(name);
                    if (same >= 0)
                    {
                        kept -= open[same].Kept ? 1 : 0;
                        open.RemoveAt(same);
                    }

                    int listed = LastListed(name);
                    if (listed >= 0)
                    {
                        formatting.RemoveAt(listed);
                    }
                }

                keep = kept < MaxDepth;
                if (Formatting.Contains(name) && foreign == 0)
                {
                    keep = ListFormatting(name, lt, tagEnd - lt) && keep;
                }

                over |= !keep;
                open.Add((name, keep));
                kept += keep ? 1 : 0;
                if (Markers.Contains(name))
                {
                    formatting.Add((null, 0, 0, true));
                }
            }

            if (!keep && rewrite is not null)
            {
                rewrite.Append(html, copied, lt - copied);
                copied = tagEnd;
            }

            i = tagEnd;
            if (!closing && keep && RawText.Contains(name))
            {
                // Raw text runs to its end tag: no tags inside it count.
                int end = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                i = end < 0 ? html.Length : end;
            }
        }

        rewrite?.Append(html, copied, html.Length - copied);
        return over;

        // Closes the open elements from at on; what was listed inside a closed cell goes with it.
        void Close(int at)
        {
            for (int k = open.Count - 1; k >= at; k--)
            {
                kept -= open[k].Kept ? 1 : 0;
                if (Markers.Contains(open[k].Name))
                {
                    int marker = formatting.FindLastIndex(f => f.Name is null);
                    if (marker >= 0)
                    {
                        formatting.RemoveRange(marker, formatting.Count - marker);
                    }
                }
            }

            open.RemoveRange(at, open.Count - at);
        }

        // Where the last element of a name is open near the top, or -1.
        int LastOpen(string name)
        {
            for (int k = open.Count - 1; k >= 0 && k >= open.Count - Window; k--)
            {
                if (string.Equals(open[k].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return k;
                }
            }

            return -1;
        }

        // Where the last of a name is listed since the last marker, or -1.
        int LastListed(string name)
        {
            for (int k = formatting.Count - 1; k >= 0 && formatting[k].Name is not null; k--)
            {
                if (string.Equals(formatting[k].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return k;
                }
            }

            return -1;
        }

        // Lists a formatting start tag; false when it is one too many. Of equal tags the builder keeps three (WHATWG
        // 13.2.4.3, the Noah's Ark clause).
        bool ListFormatting(string name, int start, int length)
        {
            int count = 0, equal = 0, earliest = -1;
            for (int k = formatting.Count - 1; k >= 0 && formatting[k].Name is not null; k--)
            {
                if (formatting[k].Kept)
                {
                    count++;
                    if (html.AsSpan(formatting[k].Start, formatting[k].Length).SequenceEqual(html.AsSpan(start, length)))
                    {
                        equal++;
                        earliest = k;
                    }
                }
            }

            if (equal >= 3)
            {
                formatting.RemoveAt(earliest);
                count--;
            }

            bool fits = count < MaxUnclosedFormatting;
            formatting.Add((name, start, length, fits));
            return fits;
        }

        static bool Contains(string[] names, string name)
        {
            foreach (string candidate in names)
            {
                if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Where a tag ends: past its '>', skipping attribute values quoted right after their '='.</summary>
    private static int TagEnd(string html, int from)
    {
        char quote = '\0';
        char previous = ' ';
        for (int i = from; i < html.Length; i++)
        {
            char c = html[i];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
                continue;
            }

            if (c is '"' or '\'' && previous == '=')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i + 1;
            }

            if (!char.IsWhiteSpace(c))
            {
                previous = c;
            }
        }

        return html.Length;
    }
}
