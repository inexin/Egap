namespace Egap.Documents.Email;

/// <summary>
/// Which of a message's parts its HTML links to, by cid: URL (RFC 2392) or by Content-Location (RFC 2557): those are the
/// body's pictures, the others attachments. Many parts are looked for in one pass over the HTML, so the work does not grow
/// with their number times the body's size.
/// </summary>
internal static class LinkedParts
{
    /// <summary>Up to this many parts, each is searched for on its own, which needs no table of what to look for.</summary>
    private const int FewParts = 16;

    /// <summary>The most characters of Content-IDs and Content-Locations searched for together; parts past it are attachments.</summary>
    private const int MaxSearched = 1 << 20;

    /// <summary>For each part, whether the HTML names it, compared without regard to case.</summary>
    public static bool[] Find(string html, IReadOnlyList<(string? ContentId, string? Location)> parts, CancellationToken cancellation)
    {
        bool[] linked = new bool[parts.Count];
        if (parts.Count <= FewParts)
        {
            for (int i = 0; i < parts.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                (string? id, string? location) = parts[i];
                linked[i] = (id is not null && (html.Contains("cid:" + id, StringComparison.OrdinalIgnoreCase)
                        || html.Contains("cid:" + Uri.EscapeDataString(id), StringComparison.OrdinalIgnoreCase)))
                    || (location is not null && html.Contains(location, StringComparison.OrdinalIgnoreCase));
            }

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

    /// <summary>Many strings looked for at once (Aho and Corasick's machine): a tree of their characters with links back.</summary>
    private sealed class Search
    {
        private readonly Dictionary<(int Node, char Next), int> edges = [];
        private readonly List<(int Parent, char Character, int Depth)> nodes = [(0, '\0', 0)];
        private readonly Dictionary<int, List<int>> ends = [];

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

            if (!ends.TryGetValue(node, out List<int>? found))
            {
                ends.Add(node, found = []);
            }

            found.Add(part);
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
            for (int i = 0; i < text.Length; i++)
            {
                if ((i & 0xFFFF) == 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                }

                state = Step(fail, state, char.ToUpperInvariant(text[i]));

                // Once a node is seen, so is every one its links lead to.
                for (int node = state; node != 0 && !seen[node]; node = next[node])
                {
                    seen[node] = true;
                    if (ends.TryGetValue(node, out List<int>? parts))
                    {
                        foreach (int part in parts)
                        {
                            linked[part] = true;
                        }
                    }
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
