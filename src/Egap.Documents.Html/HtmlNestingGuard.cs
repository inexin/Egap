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

    // Start tags that end SVG or MathML content and go on as HTML (WHATWG 13.2.6.5), as font does with color, face or size.
    private static readonly HashSet<string> Breakout = new(StringComparer.OrdinalIgnoreCase)
    {
        "b", "big", "blockquote", "body", "br", "center", "code", "dd", "div", "dl", "dt", "em", "embed", "h1", "h2", "h3", "h4",
        "h5", "h6", "head", "hr", "i", "img", "li", "listing", "menu", "meta", "nobr", "ol", "p", "pre", "ruby", "s", "small",
        "span", "strong", "strike", "sub", "sup", "table", "tt", "u", "ul", "var",
    };

    /// <summary>What the content of an element is read as.</summary>
    private enum Content
    {
        Html,
        Svg,
        MathML,
    }

    // An end tag looks this far down the open elements, and so does an implied one.
    private const int Window = 64;

    /// <summary>The page, with tags past <see cref="MaxDepth"/> left out when it nests that deep; otherwise the same string.</summary>
    public static string Limit(string html)
    {
        return Scan(html, rewrite: null) ? Rewrite(html) : html;
    }

    /// <summary>
    /// The bytes of a page, as <see cref="Limit(string)"/> treats text: UTF-16 (by its byte order mark, or as
    /// <paramref name="fallback"/> says) decoded to be read; else each byte read as the Latin-1 character of the same value,
    /// which serves every encoding whose tags are ASCII. The bytes come back unchanged apart from tags left out.
    /// </summary>
    public static byte[] Limit(ReadOnlySpan<byte> html, Encoding? fallback = null)
    {
        Encoding? wide = html is [0xFF, 0xFE, ..] ? Encoding.Unicode : html is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode : null;
        int mark = wide is null ? 0 : 2;
        if (wide is null && fallback?.CodePage is 1200 or 1201)
        {
            wide = fallback;
        }

        if (wide is not null)
        {
            string decoded = wide.GetString(html[mark..]);
            string left = Limit(decoded);
            if (!ReferenceEquals(left, decoded))
            {
                return [.. html[..mark], .. wide.GetBytes(left)];
            }

            // Without a mark the page may yet say it is something else.
            if (mark > 0)
            {
                return html.ToArray();
            }
        }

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
        List<(string Name, bool Kept, Content Holds)> open = [];
        int kept = 0;
        bool over = false;

        // The formatting elements not yet closed by an end tag of their own, as the tree builder lists them, one part for
        // the page and one more for each open cell or the like.
        List<Listed?> formatting = [null];
        Listed? spare = null;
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
            Content current = open.Count > 0 ? open[^1].Holds : Content.Html;
            if (next == '!' && string.CompareOrdinal(html, i, "!--", 0, 3) == 0)
            {
                i = CommentEnd(html, i + 3);
                continue;
            }

            if (current != Content.Html && string.CompareOrdinal(html, i, "![CDATA[", 0, 8) == 0)
            {
                int end = html.IndexOf("]]>", i + 8, StringComparison.Ordinal);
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
            int tagEnd = TagEnd(html, nameEnd, out bool slashed);
            bool keep = true, foreign = false;
            if (closing)
            {
                // Only near the top: an end tag for nothing open must not cost the whole stack.
                int at = LastOpen(name);
                if (at >= 0)
                {
                    keep = open[at].Kept;
                    Close(at);
                }

                if (Formatting.Contains(name))
                {
                    Unlist(name, ref keep);
                }
            }
            else
            {
                if (current != Content.Html && BreaksOut(name, html.AsSpan(nameEnd, tagEnd - nameEnd)))
                {
                    int above = open.Count;
                    while (above > 0 && open[above - 1].Holds != Content.Html)
                    {
                        above--;
                    }

                    Close(above);
                    current = Content.Html;
                }

                Content element = name.Equals("svg", StringComparison.OrdinalIgnoreCase) ? Content.Svg
                    : name.Equals("math", StringComparison.OrdinalIgnoreCase) ? Content.MathML : current;
                foreign = element != Content.Html;

                // HTML ignores the slash of <div/>; SVG and MathML close the element with it.
                if (foreign ? !slashed : !Void.Contains(name))
                {
                    if (!foreign && Implied.TryGetValue(name, out (string[] Closes, string[] Within) implied))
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
                    if (!foreign && (name.Equals("a", StringComparison.OrdinalIgnoreCase) || name.Equals("nobr", StringComparison.OrdinalIgnoreCase)))
                    {
                        int same = LastOpen(name);
                        if (same >= 0)
                        {
                            kept -= open[same].Kept ? 1 : 0;
                            open.RemoveAt(same);
                        }

                        bool unused = true;
                        Unlist(name, ref unused);
                    }

                    keep = kept < MaxDepth;
                    if (!foreign && Formatting.Contains(name))
                    {
                        keep = ListFormatting(name, lt, tagEnd - lt) && keep;
                    }

                    over |= !keep;
                    open.Add((name, keep, foreign && !HoldsHtml(element, name, html.AsSpan(nameEnd, tagEnd - nameEnd)) ? element : Content.Html));
                    kept += keep ? 1 : 0;
                    if (!foreign && Markers.Contains(name))
                    {
                        formatting.Add(null);
                    }
                }
            }

            if (!keep && rewrite is not null)
            {
                rewrite.Append(html, copied, lt - copied);
                copied = tagEnd;
            }

            i = tagEnd;
            if (!closing && !foreign && keep && RawText.Contains(name))
            {
                // Raw text runs to its end tag: no tags inside it count. Nothing ends plain text.
                i = name.Equals("plaintext", StringComparison.OrdinalIgnoreCase) ? html.Length : RawEnd(html, name, i);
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
                if (Markers.Contains(open[k].Name) && formatting.Count > 1)
                {
                    // A part closed is kept for the next one, so that a table of many cells does not make one each.
                    if (formatting[^1] is { } closed)
                    {
                        closed.Clear();
                        spare = closed;
                    }

                    formatting.RemoveAt(formatting.Count - 1);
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

        // The end tag of a formatting element takes the last of its name off the list since the last marker; kept says
        // whether that start tag was kept, and is left as it is when none is listed.
        void Unlist(string name, ref bool kept)
        {
            if (formatting[^1] is not { } scope || !scope.Names.TryGetValue(name, out List<(int Start, int Length, int Dropped)>? entries) || entries.Count == 0)
            {
                return;
            }

            (int start, int length, int dropped) = entries[^1];
            kept = dropped == 0;
            if (dropped > 1)
            {
                entries[^1] = (start, length, dropped - 1);
                return;
            }

            entries.RemoveAt(entries.Count - 1);
            scope.Count -= dropped == 0 ? 1 : 0;
        }

        // Lists a formatting start tag; false when it is one too many. Of equal tags the builder keeps three (WHATWG
        // 13.2.4.3, the Noah's Ark clause).
        bool ListFormatting(string name, int start, int length)
        {
            if (formatting[^1] is not { } scope)
            {
                formatting[^1] = scope = spare ?? new();
                spare = null;
            }

            if (!scope.Names.TryGetValue(name, out List<(int Start, int Length, int Dropped)>? entries))
            {
                scope.Names[name] = entries = [];
            }

            int equal = 0, earliest = -1;
            for (int k = entries.Count - 1; k >= 0; k--)
            {
                if (entries[k].Dropped == 0 && html.AsSpan(entries[k].Start, entries[k].Length).SequenceEqual(html.AsSpan(start, length)))
                {
                    equal++;
                    earliest = k;
                }
            }

            if (equal >= 3)
            {
                entries.RemoveAt(earliest);
                scope.Count--;

                // The runs of tags left out on either side of it are one run now.
                if (earliest > 0 && earliest < entries.Count && entries[earliest - 1].Dropped > 0 && entries[earliest].Dropped > 0)
                {
                    entries[earliest - 1] = (0, 0, entries[earliest - 1].Dropped + entries[earliest].Dropped);
                    entries.RemoveAt(earliest);
                }
            }

            if (scope.Count < MaxUnclosedFormatting)
            {
                entries.Add((start, length, 0));
                scope.Count++;
                return true;
            }

            // Tags left out one after another are counted, not listed, so the list stays short however many there are.
            if (entries.Count > 0 && entries[^1].Dropped > 0)
            {
                entries[^1] = (0, 0, entries[^1].Dropped + 1);
            }
            else
            {
                entries.Add((0, 0, 1));
            }

            return false;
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

    // The formatting elements listed since a marker, by name, the last one at the end. An entry is one kept start tag
    // (Dropped 0, its place in the page) or a run of start tags left out.
    private sealed class Listed
    {
        public Dictionary<string, List<(int Start, int Length, int Dropped)>> Names { get; } = new(StringComparer.OrdinalIgnoreCase);

        // How many of the entries are kept ones.
        public int Count;

        public void Clear()
        {
            foreach (List<(int Start, int Length, int Dropped)> entries in Names.Values)
            {
                entries.Clear();
            }

            Count = 0;
        }
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    /// <summary>Where a comment ends: at once for <c>&lt;!--&gt;</c> and <c>&lt;!---&gt;</c>, else at <c>--&gt;</c> or <c>--!&gt;</c>.</summary>
    private static int CommentEnd(string html, int from)
    {
        if (from < html.Length && html[from] == '>')
        {
            return from + 1;
        }

        if (from + 1 < html.Length && html[from] == '-' && html[from + 1] == '>')
        {
            return from + 2;
        }

        for (int at = html.IndexOf("--", from, StringComparison.Ordinal); at >= 0; at = html.IndexOf("--", at + 1, StringComparison.Ordinal))
        {
            if (at + 2 < html.Length && html[at + 2] == '>')
            {
                return at + 3;
            }

            if (at + 3 < html.Length && html[at + 2] == '!' && html[at + 3] == '>')
            {
                return at + 4;
            }
        }

        return html.Length;
    }

    /// <summary>Where raw text ends: the end tag of its own name.</summary>
    private static int RawEnd(string html, string name, int from)
    {
        string close = "</" + name;
        for (int at = html.IndexOf(close, from, StringComparison.OrdinalIgnoreCase); at >= 0; at = html.IndexOf(close, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            int after = at + close.Length;
            if (after < html.Length && (IsSpace(html[after]) || html[after] is '/' or '>'))
            {
                return at;
            }
        }

        return html.Length;
    }

    private static bool BreaksOut(string name, ReadOnlySpan<char> attributes) => Breakout.Contains(name)
        || (name.Equals("font", StringComparison.OrdinalIgnoreCase) && (attributes.Contains("color", StringComparison.OrdinalIgnoreCase)
            || attributes.Contains("face", StringComparison.OrdinalIgnoreCase) || attributes.Contains("size", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether an SVG or MathML element's content is read as HTML again (an integration point, WHATWG 13.2.6).</summary>
    private static bool HoldsHtml(Content element, string name, ReadOnlySpan<char> attributes) => element == Content.Svg
        ? name.ToLowerInvariant() is "foreignobject" or "desc" or "title"
        : name.ToLowerInvariant() is "mi" or "mo" or "mn" or "ms" or "mtext"
            || (name.Equals("annotation-xml", StringComparison.OrdinalIgnoreCase)
                && (attributes.Contains("text/html", StringComparison.OrdinalIgnoreCase) || attributes.Contains("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Where a tag ends: past its '>', its attributes read as the tokenizer reads them (WHATWG 13.2.5), so that a quote opens
    /// a value only where one starts. <paramref name="slashed"/> is whether it ends in "/>".
    /// </summary>
    private static int TagEnd(string html, int from, out bool slashed)
    {
        slashed = false;
        int i = from;
        while (i < html.Length)
        {
            char c = html[i++];
            if (c == '>')
            {
                return i;
            }

            if (c == '/')
            {
                if (i < html.Length && html[i] == '>')
                {
                    slashed = true;
                    return i + 1;
                }

                continue;
            }

            if (IsSpace(c))
            {
                continue;
            }

            // An attribute's name (which may begin with '='), then its value if an '=' follows.
            while (i < html.Length && html[i] is not ('/' or '>' or '=') && !IsSpace(html[i]))
            {
                i++;
            }

            while (i < html.Length && IsSpace(html[i]))
            {
                i++;
            }

            if (i >= html.Length || html[i] != '=')
            {
                continue;
            }

            i++;
            while (i < html.Length && IsSpace(html[i]))
            {
                i++;
            }

            if (i < html.Length && html[i] is '"' or '\'')
            {
                int close = html.IndexOf(html[i], i + 1);
                i = close < 0 ? html.Length : close + 1;
            }
            else
            {
                while (i < html.Length && html[i] != '>' && !IsSpace(html[i]))
                {
                    i++;
                }
            }
        }

        return html.Length;
    }
}
