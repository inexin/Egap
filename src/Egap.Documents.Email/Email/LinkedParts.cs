namespace Egap.Documents.Email;

/// <summary>
/// Which of a message's parts its HTML links to, by cid: URL (RFC 2392) or by Content-Location (RFC 2557): those are the
/// body's pictures, the others attachments. A URL counts only where it stands as one: a cid: URL ends there, and a location
/// also starts where an address can, so a name in running text or inside a longer id is not a link. Many parts are looked for
/// in one pass over the HTML, so the work does not grow with their number times the body's size.
/// </summary>
internal static class LinkedParts
{
    /// <summary>Up to this many parts, each is searched for on its own, which needs no table of what to look for.</summary>
    private const int FewParts = 16;

    // A search on its own starts again after each occurrence that does not stand as a URL, so it is only for short names that
    // turn up so few times; the others are looked for in the one pass.
    private const int LongestAlone = 512;
    private const int MostLooks = 64;

    /// <summary>The most characters of Content-IDs and Content-Locations searched for together; parts past it are attachments.</summary>
    private const int MaxSearched = 1 << 20;

    /// <summary>For each part, whether the HTML names it, compared without regard to case.</summary>
    public static bool[] Find(string html, IReadOnlyList<(string? ContentId, string? Location)> parts, CancellationToken cancellation)
    {
        bool[] linked = new bool[parts.Count];
        if (parts.Count <= FewParts && FindEach(html, parts, linked, cancellation))
        {
            return linked;
        }

        Search search = new();
        long searched = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            (string? id, string? location) = parts[i];
            if (id is not null)
            {
                Add("cid:" + id, i);
                string escaped = Uri.EscapeDataString(id);
                if (!escaped.Equals(id, StringComparison.Ordinal))
                {
                    Add("cid:" + escaped, i);
                }
            }

            if (location is not null)
            {
                Add(location, i);
            }
        }

        search.Run(html, linked, cancellation);
        return linked;

        void Add(string text, int part)
        {
            if (text.Length <= html.Length && searched + text.Length <= MaxSearched)
            {
                searched += text.Length;
                search.Add(text, part);
            }
        }
    }

    /// <summary>Searches for each part on its own; false where that is not for these names and this body.</summary>
    private static bool FindEach(string html, IReadOnlyList<(string? ContentId, string? Location)> parts, bool[] linked, CancellationToken cancellation)
    {
        foreach ((string? id, string? location) in parts)
        {
            if (id?.Length > LongestAlone || location?.Length > LongestAlone)
            {
                return false;
            }
        }

        for (int i = 0; i < parts.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            (string? id, string? location) = parts[i];
            bool? found = false;
            if (id is not null)
            {
                found = Stands(html, "cid:" + id);
                if (found == false)
                {
                    found = Stands(html, "cid:" + Uri.EscapeDataString(id));
                }
            }

            if (found == false && location is not null)
            {
                found = Stands(html, location);
            }

            if (found is null)
            {
                return false;
            }

            linked[i] = found.Value;
        }

        return true;
    }

    /// <summary>
    /// Whether the HTML holds <paramref name="url"/> somewhere as a URL of its own; null when it turns up too often otherwise
    /// to go on looking this way.
    /// </summary>
    private static bool? Stands(string html, string url)
    {
        if (url.Length == 0)
        {
            return false;
        }

        bool cid = IsCid(url);
        int looks = MostLooks;
        for (int at = html.IndexOf(url, StringComparison.OrdinalIgnoreCase); at >= 0; at = html.IndexOf(url, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (Ends(html, at + url.Length) && (cid || Starts(html, at)))
            {
                return true;
            }

            if (--looks == 0)
            {
                return null;
            }
        }

        return false;
    }

    private static bool IsCid(string url) => url.StartsWith("cid:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a URL can end before the character at <paramref name="at"/>.</summary>
    private static bool Ends(string html, int at) => at >= html.Length || html[at] is '"' or '\'' or '<' or '>' or ')' or '&' or '#' or ';' or ',' or '\\'
        || char.IsWhiteSpace(html[at]);

    /// <summary>
    /// Whether an address can start at <paramref name="at"/>: after a quote (or the entity for one), an equals sign, a
    /// parenthesis, a comma of a srcset or the slash of a longer path.
    /// </summary>
    private static bool Starts(string html, int at)
    {
        int before = at - 1;
        while (before >= 0 && char.IsWhiteSpace(html[before]))
        {
            before--;
        }

        return before >= 0 && (html[before] is '"' or '\'' or '=' or '(' or ',' or ';' || (html[before] == '/' && before == at - 1));
    }

    /// <summary>Many strings looked for at once (Aho and Corasick's machine): a tree of their characters with links back.</summary>
    private sealed class Search
    {
        private readonly Dictionary<(int Node, char Next), int> edges = [];
        private readonly List<(int Parent, char Character, int Depth)> nodes = [(0, '\0', 0)];
        private readonly Dictionary<int, (bool Cid, List<int> Parts)> ends = [];

        public void Add(string text, int part)
        {
            int node = 0;
            foreach (char c in text)
            {
                char folded = char.ToUpperInvariant(c);
                if (!edges.TryGetValue((node, folded), out int next))
                {
                    next = nodes.Count;
                    nodes.Add((node, folded, nodes[node].Depth + 1));
                    edges.Add((node, folded), next);
                }

                node = next;
            }

            if (!ends.TryGetValue(node, out (bool Cid, List<int> Parts) found))
            {
                ends.Add(node, found = (IsCid(text), []));
            }

            found.Parts.Add(part);
        }

        public void Run(string text, bool[] linked, CancellationToken cancellation)
        {
            // Each node's link to the longest ending of its string that is also in the tree, and the nearest node along those
            // links where a searched string ends. Shallower nodes come first, so the links they follow are set.
            int[] fail = new int[nodes.Count];
            int[] next = new int[nodes.Count];
            int[] order = [.. Enumerable.Range(1, nodes.Count - 1)];
            Array.Sort(order, (a, b) => nodes[a].Depth.CompareTo(nodes[b].Depth));
            foreach (int node in order)
            {
                (int parent, char c, _) = nodes[node];
                if (parent != 0)
                {
                    fail[node] = Step(fail, fail[parent], c);
                }

                next[node] = ends.ContainsKey(fail[node]) ? fail[node] : next[fail[node]];
            }

            bool[] seen = new bool[nodes.Count];
            int state = 0;

            // Occurrences that do not stand as URLs are looked at again where they recur; past this many such looks, which no
            // real message comes near, an occurrence counts as it is, so the pass stays linear.
            long looks = (16L * text.Length) + (1 << 20);
            for (int i = 0; i < text.Length; i++)
            {
                if ((i & 0xFFFF) == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                state = Step(fail, state, char.ToUpperInvariant(text[i]));

                if (!Ends(text, i + 1))
                {
                    continue;
                }

                int last = 0;
                for (int node = ends.ContainsKey(state) ? state : next[state]; node != 0;)
                {
                    int shorter = next[node];
                    if (!seen[node])
                    {
                        (bool cid, List<int> parts) = ends[node];
                        if (cid || looks-- <= 0 || Starts(text, i + 1 - nodes[node].Depth))
                        {
                            seen[node] = true;
                            foreach (int part in parts)
                            {
                                linked[part] = true;
                            }
                        }
                    }

                    // A node that is done is left out of the links that led to it, so it is passed only once.
                    if (!seen[node])
                    {
                        last = node;
                    }
                    else if (last != 0)
                    {
                        next[last] = shorter;
                    }
                    else if (node != state)
                    {
                        next[state] = shorter;
                    }

                    node = shorter;
                }
            }
        }

        private int Step(int[] fail, int state, char c)
        {
            while (true)
            {
                if (edges.TryGetValue((state, c), out int next))
                {
                    return next;
                }

                if (state == 0)
                {
                    return 0;
                }

                state = fail[state];
            }
        }
    }
}
