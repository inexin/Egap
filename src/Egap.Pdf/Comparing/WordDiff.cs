using System.Runtime.CompilerServices;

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
    /// The most rounds of one middle snake search in long inputs, each an edit from either end: parts that differ by up to twice this many
    /// edits are diffed exactly.
    /// </summary>
    internal const int MaxEdits = 4096;

    /// <summary>The edit script from <paramref name="a"/> to <paramref name="b"/>: each step and how many items it covers.</summary>
    public static List<(Step Step, int Count)> Diff(int[] a, int[] b, int maxEdits = MaxEdits, CancellationToken cancellationToken = default)
    {
        // Shorter inputs are searched as they are: that is bounded work whatever they hold.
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
        // Short inputs get arrays for a whole search, so their script is the shortest; in longer ones the arrays cap it.
        int size = (long)a.Length + b.Length <= 8L * maxEdits ? 2 * (a.Length + b.Length + 2) : (2 * maxEdits) + 3;
        Recurse(a, 0, a.Length, b, 0, b.Length, script, new int[size], new int[size], cancellationToken);
        return Merge(script);
    }

    private static void Recurse(int[] a, int a0, int a1, int[] b, int b0, int b1, List<(Step, int)> script, int[] forward, int[] backward, CancellationToken cancellationToken)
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
            // One search is bounded by the arrays, so this is often enough to look for a cancellation.
            cancellationToken.ThrowIfCancellationRequested();
            (int x, int y) = MiddleSnake(a, a0, a1, b, b0, b1, forward, backward);
            Recurse(a, a0, x, b, b0, y, script, forward, backward, cancellationToken);
            Recurse(a, x, a1, b, y, b1, script, forward, backward, cancellationToken);
        }

        if (tail > 0)
        {
            script.Add((Step.Equal, tail));
        }
    }

    /// <summary>
    /// A point the shortest edit path passes through, near its middle, found by running the greedy search from both ends at
    /// once until the paths overlap; after as many rounds as the arrays hold, the point furthest along a path.
    /// </summary>
    private static (int X, int Y) MiddleSnake(int[] a, int a0, int a1, int[] b, int b0, int b1, int[] forward, int[] backward)
    {
        int n = a1 - a0, m = b1 - b0, delta = n - m, max = (int)Math.Min(((long)n + m + 1) / 2, (forward.Length - 3) / 2), offset = max + 1;
        bool odd = (delta & 1) != 0;
        Array.Fill(forward, -1, 0, (2 * max) + 3);
        Array.Fill(backward, -1, 0, (2 * max) + 3);
        forward[offset + 1] = 0;
        backward[offset + 1] = 0;
        for (int d = 0; d <= max; d++)
        {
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

        // The paths have not met within the rounds allowed (with all of them they always do).
        (int splitX, int splitY) = Furthest(n, m, forward, backward, max);
        return (a0 + splitX, b0 + splitY);
    }

    /// <summary>
    /// Where a path of a search that was stopped got furthest, at a point that leaves both parts smaller than the whole.
    /// Kept out of <see cref="MiddleSnake"/> so that its loops compile as tightly as without it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int X, int Y) Furthest(int n, int m, int[] forward, int[] backward, int max)
    {
        (int X, int Y) split = (n / 2, m / 2);
        int furthest = 0, offset = max + 1;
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

        return split;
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
