using System.Text;

using AngleSharp.Dom;
using AngleSharp.Html;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using AngleSharp.Html.Parser.Tokens;
using AngleSharp.Text;

namespace Egap.Documents.Html;

/// <summary>
/// Link addresses that run script when followed (<c>javascript:</c>, <c>vbscript:</c>, and <c>data:</c> of a type that
/// can), which the writers leave out: the link stays, without its address.
/// </summary>
internal static class ScriptLinks
{
    /// <summary>
    /// Whether <paramref name="address"/> is a script address, read as a browser reads a URL (WHATWG URL Standard):
    /// case does not count, leading spaces and control characters are ignored, and so are tabs and line breaks. The other
    /// control characters the writer leaves out of an attribute are ignored too.
    /// </summary>
    public static bool IsScript(string address)
    {
        int at = 0;
        while (at < address.Length && (address[at] == ' ' || Ignored(address[at])))
        {
            at++;
        }

        if (at == address.Length)
        {
            return false;
        }

        return (address[at] | 0x20) switch
        {
            'j' => After(address, at, "javascript:") >= 0,
            'v' => After(address, at, "vbscript:") >= 0,
            'd' => After(address, at, "data:") is >= 0 and var type && ScriptType(address, type),
            _ => false,
        };
    }

    /// <summary>
    /// <paramref name="markup"/>, raw HTML that is written as it is, with the script addresses taken off its links.
    /// </summary>
    public static string Remove(string markup, out bool removed)
    {
        removed = false;
        if (!markup.Contains("href", StringComparison.OrdinalIgnoreCase))
        {
            // A link tag that does not end here could still get an address.
            return OffAnyStart(markup, href: false, ref removed);
        }

        // What <style>, <textarea> and their like hold is text in HTML, and markup inside <svg> and <math>. Without
        // knowing where the markup lands, both readings are made and a link either one finds loses its address.
        string kept = Read(Read(markup, holdsText: true, ref removed, out _), holdsText: false, ref removed, out int tags);

        // Markup that goes into <svg> or <math> and out again needs some of each reading. A link the HTML parser still finds
        // then has the whole of it written as text.
        if ((kept.Contains("<svg", StringComparison.OrdinalIgnoreCase) || kept.Contains("<math", StringComparison.OrdinalIgnoreCase)) && LinksToScript(kept))
        {
            removed = true;
            return AsText(kept);
        }

        // A tag can start elsewhere only at a "<" that the last reading did not take for one.
        return TagStarts(kept) > tags ? OffAnyStart(kept, href: true, ref removed) : kept;
    }

    private static int TagStarts(string markup)
    {
        int starts = 0;
        for (int at = markup.IndexOf('<', StringComparison.Ordinal); at >= 0; at = markup.IndexOf('<', at + 1))
        {
            if (at + 1 < markup.Length && char.IsAsciiLetter(markup[at + 1]))
            {
                starts++;
            }
        }

        return starts;
    }

    private static string AsText(string markup) => markup.Replace("<", "&lt;", StringComparison.Ordinal);

    // A piece of raw markup is written among other content, so its tags are looked for at every "<", not only where reading
    // it alone finds them: one with a link to a script, or a link tag that does not end here, has its "<" written as "&lt;".
    private static string OffAnyStart(string markup, bool href, ref bool removed)
    {
        StringBuilder? kept = null;
        int copied = 0;

        // Tags read from every "<" can overlap; past this the whole of it is written as text.
        long left = (32L * markup.Length) + 4096;
        for (int at = markup.IndexOf('<', StringComparison.Ordinal); at >= 0; at = markup.IndexOf('<', at + 1))
        {
            // Without an href in the markup only a link tag that does not end here is of interest.
            if (at + 1 == markup.Length || !(href ? char.IsAsciiLetter(markup[at + 1]) : markup[at + 1] is 'a' or 'A' or 'm' or 'M'))
            {
                continue;
            }

            int end = TagEnd(markup, at, out bool link, out bool script);
            left -= (end < 0 ? markup.Length : end) - at;
            if (left < 0)
            {
                removed = true;
                return AsText(markup);
            }

            if (!script && !(end < 0 && link))
            {
                continue;
            }

            removed |= script;
            (kept ??= new()).Append(markup, copied, at - copied).Append("&lt;");
            copied = at + 1;
        }

        return kept is null ? markup : kept.Append(markup, copied, markup.Length - copied).ToString();
    }

    // Reads the start tag at the "<" as the HTML tokenizer reads one (WHATWG HTML, 13.2.5): where it ends, or -1 when the
    // markup ends inside it; whether it is one that can be a link, an <a>, an <area> or (by its "m") a MathML element; and
    // whether it has a link to a script.
    private static int TagEnd(string markup, int start, out bool link, out bool script)
    {
        script = false;
        int at = start + 1;
        while (at < markup.Length && markup[at] is not ('/' or '>') && !Space(markup[at]))
        {
            at++;
        }

        ReadOnlySpan<char> tag = markup.AsSpan(start + 1, at - start - 1);
        link = Is(tag, "a") || Is(tag, "area") || tag is ['m' or 'M', ..];
        bool hyperlink = !(Is(tag, "image") || Is(tag, "use") || Is(tag, "feimage") || Is(tag, "link") || Is(tag, "base"));
        while (true)
        {
            while (at < markup.Length && (markup[at] == '/' || Space(markup[at])))
            {
                at++;
            }

            if (at >= markup.Length)
            {
                return -1;
            }

            if (markup[at] == '>')
            {
                return at + 1;
            }

            // A name may start with "=".
            int name = at++;
            while (at < markup.Length && markup[at] is not ('/' or '>' or '=') && !Space(markup[at]))
            {
                at++;
            }

            bool href = hyperlink && markup.AsSpan(name, at - name) is var written && (Is(written, "href") || Is(written, "xlink:href"));
            while (at < markup.Length && Space(markup[at]))
            {
                at++;
            }

            if (at >= markup.Length || markup[at] != '=')
            {
                continue;
            }

            at++;
            while (at < markup.Length && Space(markup[at]))
            {
                at++;
            }

            if (at >= markup.Length)
            {
                return -1;
            }

            int value;
            if (markup[at] is '"' or '\'')
            {
                value = at + 1;
                at = markup.IndexOf(markup[at], value);
                if (at < 0)
                {
                    return -1;
                }
            }
            else
            {
                value = at;
                while (at < markup.Length && markup[at] != '>' && !Space(markup[at]))
                {
                    at++;
                }
            }

            script |= href && IsScriptReferenced(markup.AsSpan(value, at - value));
            if (at < markup.Length && markup[at] is '"' or '\'')
            {
                at++;
            }
        }
    }

    // Whether an attribute's value, as written and so with its character references, is a script address.
    private static bool IsScriptReferenced(ReadOnlySpan<char> value)
    {
        int at = 0;
        while (at < value.Length && (value[at] <= ' ' || Ignored(value[at])))
        {
            at++;
        }

        if (at == value.Length || (value[at] | 0x20) is not ('j' or 'v' or 'd') && value[at] != '&')
        {
            return false;
        }

        if (!value.Contains('&'))
        {
            return IsScriptAsWritten(value.ToString());
        }

        // The tokenizer resolves the references. No quote comes before the end of a scheme, so either kind will do.
        char quote = value.Contains('"') ? '\'' : '"';
        using TextSource source = new($"<a href={quote}{value}{quote}>");
        using HtmlTokenizer tokenizer = new(source, HtmlEntityProvider.Resolver);
        return tokenizer.Get() is HtmlTagToken { Attributes: [var address, ..] } && IsScriptAsWritten(address.Value);
    }

    private static bool Is(ReadOnlySpan<char> written, string name) => written.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static bool Space(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    // Whether the markup, parsed as the content of a page's body, holds a hyperlink to a script.
    private static bool LinksToScript(string markup)
    {
        HtmlParser parser = new();
        using IHtmlDocument page = parser.ParseDocument("");
        foreach (INode node in parser.ParseFragment(markup, page.Body!))
        {
            if (node is not IElement root)
            {
                continue;
            }

            foreach (IElement element in root.QuerySelectorAll("*").Prepend(root))
            {
                if (element.LocalName is not ("image" or "use" or "feimage" or "link" or "base")
                    && element.Attributes.Any(a => a.LocalName is "href" or "xlink:href" && IsScriptAsWritten(a.Value)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string Read(string markup, bool holdsText, ref bool removed, out int tags)
    {
        tags = 0;
        using TextSource source = new(markup);
        using HtmlTokenizer tokenizer = new(source, HtmlEntityProvider.Resolver);
        StringBuilder? kept = null;
        int copied = 0;
        while (true)
        {
            HtmlToken token = tokenizer.Get();
            if (token.Type == HtmlTokenType.EndOfFile)
            {
                // A tag the markup leaves open could be closed by what follows it on the page: it is written as text.
                int open = token.Position.Index;
                if (open < markup.Length && markup[open] == '<' && markup.AsSpan(open).Contains("href", StringComparison.OrdinalIgnoreCase))
                {
                    (kept ??= new()).Append(markup, copied, open - copied).Append("&lt;");
                    copied = open + 1;
                    removed = true;
                }

                break;
            }

            if (token is not HtmlTagToken { Type: HtmlTokenType.StartTag } tag)
            {
                continue;
            }

            tags++;

            // An SVG image or a style sheet link is not a hyperlink.
            if (tag.Name is "image" or "use" or "feimage" or "link" or "base")
            {
                continue;
            }

            if (holdsText)
            {
                tokenizer.State = tag.Name switch
                {
                    "title" or "textarea" => HtmlParseMode.RCData,
                    "style" or "xmp" or "iframe" or "noembed" or "noframes" or "noscript" => HtmlParseMode.Rawtext,
                    "script" => HtmlParseMode.Script,
                    _ => tokenizer.State,
                };
            }

            List<HtmlAttributeToken> attributes = tag.Attributes;
            for (int i = 0; i < attributes.Count; i++)
            {
                if (attributes[i].Name is not ("href" or "xlink:href") || !IsScriptAsWritten(attributes[i].Value))
                {
                    continue;
                }

                // The attribute runs to the next one, or to the tag's end.
                int end = i + 1 < attributes.Count ? attributes[i + 1].Position.Index : source.Index - (tag.IsSelfClosing ? 2 : 1);
                (kept ??= new()).Append(markup, copied, attributes[i].Position.Index - copied);
                copied = end;
                removed = true;
            }
        }

        return kept is null ? markup : kept.Append(markup, copied, markup.Length - copied).ToString();
    }

    // A browser drops every control character and space before an address. IsScript keeps two of them, which a writer's
    // own attributes show as hyphens; markup that is copied as it is has no such change.
    private static bool IsScriptAsWritten(string address)
    {
        int at = 0;
        while (at < address.Length && address[at] <= ' ')
        {
            at++;
        }

        return IsScript(address[at..]);
    }

    private static bool Ignored(char c) => char.IsControl(c) && c is not ('\u001E' or '\u001F');

    // Where what follows the scheme starts, or -1 when the address has another one.
    private static int After(string address, int at, string scheme)
    {
        int matched = 0;
        for (; at < address.Length; at++)
        {
            char c = address[at];
            if (Ignored(c))
            {
                continue;
            }

            if (!char.IsAscii(c) || char.ToLowerInvariant(c) != scheme[matched])
            {
                return -1;
            }

            if (++matched == scheme.Length)
            {
                return at + 1;
            }
        }

        return -1;
    }

    // A data: address's media type: HTML and every kind of XML (XHTML and SVG among them) can run script.
    private static bool ScriptType(string address, int at)
    {
        StringBuilder type = new();
        for (; at < address.Length && address[at] is not (';' or ','); at++)
        {
            if (!Ignored(address[at]))
            {
                type.Append(char.ToLowerInvariant(address[at]));
            }
        }

        string essence = type.ToString().Trim();
        return essence is "text/html" or "text/xml" or "application/xml" || essence.EndsWith("+xml", StringComparison.Ordinal);
    }
}
