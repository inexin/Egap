namespace Egap.Pdf.Comparing;

/// <summary>
/// A shortest edit script between two sequences (E. W. Myers, "An O(ND) Difference Algorithm and Its Variations", 1986):
/// the linear-space version that finds the middle snake of each part and recurses on both sides, after the common head and
/// tail are cut off. Items are compared as integers (words interned to ids), so the work is O((N + M) D) with D edits.
/// D is bounded for long inputs: items only one side has are set aside first (they can be in no common subsequence), and a
/// search for a middle snake stops after <see cref="MaxEdits"/> rounds and splits at the point that got furthest, which gives
/// a script that may be longer than the shortest.
/// </summary>
internal static class WordDiff
{
    /// <summary>The kinds of step in an edit script.</summary>
    internal enum Step
    {
        Equal,
        Delete,
        Insert,
    }

    /// <summary>
    /// The most rounds of one middle snake search, each an edit from either end: parts that differ by up to twice this many
    /// edits are diffed exactly.
    /// </summary>
    internal const int MaxEdits = 4096;

    /// <summary>The edit script from <paramref name="a"/> to <paramref name="b"/>: each step and how many items it covers.</summary>
    public static List<(Step Step, int Count)> Diff(int[] a, int[] b, int maxEdits = MaxEdits, CancellationToken cancellationToken = default)
    {
        // Shorter inputs are searched as they are: with the search capped, that is bounded work whatever they hold.
        if ((long)a.Length + b.Length <= 8L * maxEdits)
        {
            return Search(a, b, maxEdits, cancellationToken);
        }

        (int[] keptA, int[] atA) = Shared(a, b);
        (int[] keptB, int[] atB) = Shared(b, a);
        List<(Step, int)> script = [];
        int x = 0, y = 0, nextA = 0, nextB = 0;
        void Equal(int i, int j)
        {
            script.Add((Step.Delete, i - nextA));
            script.Add((Step.Insert, j - nextB));
            script.Add((Step.Equal, 1));
            (nextA, nextB) = (i + 1, j + 1);
        }

        foreach ((Step step, int count) in Search(keptA, keptB, maxEdits, cancellationToken))
        {
            if (step == Step.Equal)
            {
                for (int k = 0; k < count; k++)
                {
                    Equal(atA[x++], atB[y++]);
                }
            }
            else if (step == Step.Delete)
            {
                x += count;
            }
            else
            {
                y += count;
            }
        }

        script.Add((Step.Delete, a.Length - nextA));
        script.Add((Step.Insert, b.Length - nextB));
        return Merge(script);
    }

    /// <summary>The items of <paramref name="items"/> that <paramref name="other"/> also has, and where each was.</summary>
    private static (int[] Items, int[] At) Shared(int[] items, int[] other)
    {
        HashSet<int> set = [.. other];
        List<int> kept = [], at = [];
        for (int i = 0; i < items.Length; i++)
        {
            if (set.Contains(items[i]))
            {
                kept.Add(items[i]);
                at.Add(i);
            }
        }

        return ([.. kept], [.. at]);
    }

    private static List<(Step, int)> Search(int[] a, int[] b, int maxEdits, CancellationToken cancellationToken)
    {
        List<(Step, int)> script = [];
        int size = (2 * (int)Math.Min(((long)a.Length + b.Length + 1) / 2, maxEdits)) + 3;
        Recurse(a, 0, a.Length, b, 0, b.Length, script, new int[size], new int[size], maxEdits, cancellationToken);
        return Merge(script);
    }

    private static void Recurse(int[] a, int a0, int a1, int[] b, int b0, int b1, List<(Step, int)> script, int[] forward, int[] backward, int maxEdits, CancellationToken cancellationToken)
    {
        // The common head and tail are equal steps.
        int head = 0;
        while (a0 + head < a1 && b0 + head < b1 && a[a0 + head] == b[b0 + head])
        {
            head++;
        }

        int tail = 0;
        while (a1 - tail > a0 + head && b1 - tail > b0 + head && a[a1 - tail - 1] == b[b1 - tail - 1])
        {
            tail++;
        }

        if (head > 0)
        {
            script.Add((Step.Equal, head));
        }

        a0 += head;
        b0 += head;
        a1 -= tail;
        b1 -= tail;
        if (a0 == a1)
        {
            if (b1 > b0)
            {
                script.Add((Step.Insert, b1 - b0));
            }
        }
        else if (b0 == b1)
        {
            script.Add((Step.Delete, a1 - a0));
        }
        else
        {
            (int x, int y) = MiddleSnake(a, a0, a1, b, b0, b1, forward, backward, maxEdits, cancellationToken);
            Recurse(a, a0, x, b, b0, y, script, forward, backward, maxEdits, cancellationToken);
            Recurse(a, x, a1, b, y, b1, script, forward, backward, maxEdits, cancellationToken);
        }

        if (tail > 0)
        {
            script.Add((Step.Equal, tail));
        }
    }

    /// <summary>
    /// A point the shortest edit path passes through, near its middle, found by running the greedy search from both ends at
    /// once until the paths overlap; after <paramref name="maxEdits"/> rounds, the point furthest along a path.
    /// </summary>
    private static (int X, int Y) MiddleSnake(int[] a, int a0, int a1, int[] b, int b0, int b1, int[] forward, int[] backward, int maxEdits, CancellationToken cancellationToken)
    {
        int n = a1 - a0, m = b1 - b0, delta = n - m, whole = (int)(((long)n + m + 1) / 2), max = Math.Min(whole, maxEdits), offset = max + 1;
        bool odd = (delta & 1) != 0;
        Array.Fill(forward, -1, 0, (2 * max) + 3);
        Array.Fill(backward, -1, 0, (2 * max) + 3);
        forward[offset + 1] = 0;
        backward[offset + 1] = 0;
        for (int d = 0; d <= max; d++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && forward[offset + k - 1] < forward[offset + k + 1]) ? forward[offset + k + 1] : forward[offset + k - 1] + 1;
                int y = x - k;
                while (x < n && y < m && a[a0 + x] == b[b0 + y])
                {
                    x++;
                    y++;
                }

                forward[offset + k] = x;
                int c = delta - k;
                if (odd && c >= -(d - 1) && c <= d - 1 && x + backward[offset + c] >= n)
                {
                    return (a0 + x, b0 + y);
                }
            }

            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && backward[offset + k - 1] < backward[offset + k + 1]) ? backward[offset + k + 1] : backward[offset + k - 1] + 1;
                int y = x - k;
                while (x < n && y < m && a[a1 - x - 1] == b[b1 - y - 1])
                {
                    x++;
                    y++;
                }

                backward[offset + k] = x;
                int c = delta - k;
                if (!odd && c >= -d && c <= d && x + forward[offset + c] >= n)
                {
                    return (a1 - x, b1 - y);
                }
            }
        }

        // The paths have not met within the rounds allowed (with all of them they always do): split where one got furthest,
        // at a point that leaves both parts smaller than the whole.
        (int X, int Y) split = (n / 2, m / 2);
        int furthest = 0;
        if (max < whole)
        {
            for (int k = -max; k <= max; k += 2)
            {
                int x = forward[offset + k], y = x - k;
                if (x >= 0 && x <= n && y >= 0 && y <= m && x + y > furthest && (long)x + y < (long)n + m)
                {
                    (furthest, split) = (x + y, (x, y));
                }

                x = backward[offset + k];
                y = x - k;
                if (x >= 0 && x <= n && y >= 0 && y <= m && x + y > furthest && (long)x + y < (long)n + m)
                {
                    (furthest, split) = (x + y, (n - x, m - y));
                }
            }
        }

        return (a0 + split.X, b0 + split.Y);
    }

    private static List<(Step, int)> Merge(List<(Step Step, int Count)> script)
    {
        List<(Step, int)> merged = [];
        foreach ((Step step, int count) in script)
        {
            if (count == 0)
            {
                continue;
            }

            if (merged.Count > 0 && merged[^1].Item1 == step)
            {
                merged[^1] = (step, merged[^1].Item2 + count);
            }
            else
            {
                merged.Add((step, count));
            }
        }

        return merged;
    }
}
