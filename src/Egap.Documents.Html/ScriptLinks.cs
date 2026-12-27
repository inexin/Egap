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
            return markup;
        }

        // What <style>, <textarea> and their like hold is text in HTML, and markup inside <svg> and <math>. Without
        // knowing where the markup lands, both readings are made and a link either one finds loses its address.
        string kept = Read(Read(markup, holdsText: true, ref removed), holdsText: false, ref removed);

        // Markup that goes into <svg> or <math> and out again needs some of each reading. A link the HTML parser still finds
        // then has the whole of it written as text.
        if ((kept.Contains("<svg", StringComparison.OrdinalIgnoreCase) || kept.Contains("<math", StringComparison.OrdinalIgnoreCase)) && LinksToScript(kept))
        {
            removed = true;
            return kept.Replace("<", "&lt;", StringComparison.Ordinal);
        }

        return kept;
    }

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

    private static string Read(string markup, bool holdsText, ref bool removed)
    {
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

            // An SVG image or a style sheet link is not a hyperlink.
            if (token is not HtmlTagToken { Type: HtmlTokenType.StartTag, Name: not ("image" or "use" or "feimage" or "link" or "base") } tag)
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
