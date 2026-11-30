using System.Buffers;

namespace Egap.Documents.Comparing;

/// <summary>What one step of an edit script does.</summary>
internal enum DiffOperation
{
    /// <summary>The items are in both sequences.</summary>
    Equal,

    /// <summary>The items are only in the first sequence.</summary>
    Delete,

    /// <summary>The items are only in the second sequence.</summary>
    Insert,
}

/// <summary>One step of an edit script: what it does and how many items it covers.</summary>
internal readonly record struct DiffStep(DiffOperation Operation, int Count);

/// <summary>
/// A shortest edit script between two sequences, after E. W. Myers, "An O(ND) Difference Algorithm and Its Variations"
/// (Algorithmica 1, 1986): the linear-space variant, which finds the middle snake of a region by searching from both ends at
/// once and then solves the two halves, with the common head and tail of each region cut off first. The work is
/// O((N + M) D) for D edits. A work limit keeps unrelated inputs fast: a region the search cannot finish within it becomes
/// one deletion and one insertion.
/// </summary>
internal static class SequenceDiff
{
    /// <summary>The default work limit, in diagonal steps of the search (about a tenth of a second).</summary>
    public const long DefaultWorkLimit = 1L << 26;

    /// <summary>The edit script that turns <paramref name="a"/> into <paramref name="b"/>.</summary>
    /// <param name="a">The first sequence.</param>
    /// <param name="b">The second sequence.</param>
    /// <param name="limitReached">Whether some region was given up as one deletion and one insertion.</param>
    /// <param name="workLimit">How many diagonal steps the search may take in all.</param>
    public static List<DiffStep> Diff<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, out bool limitReached, long workLimit = DefaultWorkLimit)
        where T : IEquatable<T>
    {
        List<DiffStep> script = [];
        Diff(a, b, script, out limitReached, workLimit);
        return script;
    }

    /// <summary>
    /// Adds the edit script that turns <paramref name="a"/> into <paramref name="b"/> to <paramref name="script"/>, which
    /// should be empty, as <see cref="Diff{T}(ReadOnlySpan{T}, ReadOnlySpan{T}, out bool, long)"/> gives it.
    /// </summary>
    public static void Diff<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, List<DiffStep> script, out bool limitReached, long workLimit = DefaultWorkLimit)
        where T : IEquatable<T>
    {
        // The common head and tail are cut off first, so equal sequences need no search, and the search's buffers are sized
        // for what is left.
        int head = 0;
        while (head < a.Length && head < b.Length && a[head].Equals(b[head]))
        {
            head++;
        }

        int tail = 0;
        while (tail < a.Length - head && tail < b.Length - head && a[a.Length - tail - 1].Equals(b[b.Length - tail - 1]))
        {
            tail++;
        }

        Search<T> search = new(a, b, script, workLimit);
        search.Add(DiffOperation.Equal, head);
        if (head + tail == a.Length || head + tail == b.Length)
        {
            search.Add(DiffOperation.Delete, a.Length - head - tail);
            search.Add(DiffOperation.Insert, b.Length - head - tail);
        }
        else
        {
            search.Run(head, a.Length - tail, head, b.Length - tail);
        }

        search.Add(DiffOperation.Equal, tail);
        limitReached = search.LimitReached;
    }

    /// <summary>The edit script that turns <paramref name="a"/> into <paramref name="b"/>, with no work limit.</summary>
    public static List<DiffStep> Diff<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b)
        where T : IEquatable<T>
    {
        return Diff(a, b, out _, long.MaxValue);
    }

    // Regions still to solve, kept for the next search on this thread.
    [ThreadStatic]
    private static Stack<(int A0, int A1, int B0, int B1, DiffOperation Known, int Count)>? pendingCache;

    private ref struct Search<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, List<DiffStep> script, long workLimit)
        where T : IEquatable<T>
    {
        private readonly ReadOnlySpan<T> a = a;
        private readonly ReadOnlySpan<T> b = b;
        private int[] forward = [];
        private int[] backward = [];
        private long work;

        public List<DiffStep> Script { get; } = script;

        public bool LimitReached { get; private set; }

        /// <summary>Solves the region a[a0..a1] against b[b0..b1], which differ at both ends, adding its steps.</summary>
        public void Run(int a0, int a1, int b0, int b1)
        {
            // The search's two rows of furthest points, from the shared pool: the region's length bounds every region in it.
            int size = (a1 - a0) + (b1 - b0) + 5;
            forward = ArrayPool<int>.Shared.Rent(size);
            backward = ArrayPool<int>.Shared.Rent(size);

            // Regions still to solve, as an explicit stack so deep inputs cannot overflow the call stack. Each entry is a region
            // or a step already known; the halves of a split region are pushed in reverse so they come out in order.
            Stack<(int A0, int A1, int B0, int B1, DiffOperation Known, int Count)> pending = pendingCache ?? [];
            pendingCache = null;
            pending.Push((a0, a1, b0, b1, default, -1));
            while (pending.Count > 0)
            {
                (a0, a1, b0, b1, DiffOperation known, int count) = pending.Pop();
                if (count >= 0)
                {
                    Add(known, count);
                    continue;
                }

                int head = 0;
                while (a0 + head < a1 && b0 + head < b1 && a[a0 + head].Equals(b[b0 + head]))
                {
                    head++;
                }

                int tail = 0;
                while (a1 - tail > a0 + head && b1 - tail > b0 + head && a[a1 - tail - 1].Equals(b[b1 - tail - 1]))
                {
                    tail++;
                }

                Add(DiffOperation.Equal, head);
                a0 += head;
                b0 += head;
                a1 -= tail;
                b1 -= tail;
                if (tail > 0)
                {
                    pending.Push((0, 0, 0, 0, DiffOperation.Equal, tail));
                }

                if (a0 == a1 || b0 == b1)
                {
                    Add(DiffOperation.Delete, a1 - a0);
                    Add(DiffOperation.Insert, b1 - b0);
                    continue;
                }

                if (MiddleSnake(a0, a1, b0, b1) is not (int x, int y) || (x == a0 && y == b0) || (x == a1 && y == b1))
                {
                    // Over the work limit (or a split that would not shrink the region): give the region up whole.
                    LimitReached |= work > workLimit;
                    Add(DiffOperation.Delete, a1 - a0);
                    Add(DiffOperation.Insert, b1 - b0);
                    continue;
                }

                pending.Push((x, a1, y, b1, default, -1));
                pending.Push((a0, x, b0, y, default, -1));
            }

            pendingCache = pending;
            ArrayPool<int>.Shared.Return(forward);
            ArrayPool<int>.Shared.Return(backward);
            forward = backward = [];
        }

        public readonly void Add(DiffOperation operation, int count)
        {
            if (count == 0)
            {
                return;
            }

            if (Script.Count > 0 && Script[^1].Operation == operation)
            {
                Script[^1] = new DiffStep(operation, Script[^1].Count + count);
            }
            else if (operation == DiffOperation.Delete && Script.Count > 0 && Script[^1].Operation == DiffOperation.Insert)
            {
                // Deletions go before insertions in a replaced stretch, so the script reads the same however it was split.
                if (Script.Count > 1 && Script[^2].Operation == DiffOperation.Delete)
                {
                    Script[^2] = new DiffStep(DiffOperation.Delete, Script[^2].Count + count);
                }
                else
                {
                    Script.Insert(Script.Count - 1, new DiffStep(DiffOperation.Delete, count));
                }
            }
            else
            {
                Script.Add(new DiffStep(operation, count));
            }
        }

        /// <summary>
        /// A point the shortest edit path of the region goes through, near its middle, or null when the work limit runs out.
        /// The two searches walk diagonals k = x - y; forward[k] is the furthest x reached from the start on diagonal k, and
        /// backward[k] the furthest distance walked back from the end on diagonal k of the reversed region.
        /// </summary>
        private (int X, int Y)? MiddleSnake(int a0, int a1, int b0, int b1)
        {
            int n = a1 - a0, m = b1 - b0, delta = n - m, max = (n + m + 1) / 2, offset = max + 1;
            bool odd = (delta & 1) != 0;
            Array.Fill(forward, -1, 0, (2 * max) + 3);
            Array.Fill(backward, -1, 0, (2 * max) + 3);
            forward[offset + 1] = 0;
            backward[offset + 1] = 0;
            for (int d = 0; d <= max; d++)
            {
                work += (2 * d) + 2;
                if (work > workLimit)
                {
                    return null;
                }

                for (int k = -d; k <= d; k += 2)
                {
                    int x = k == -d || (k != d && forward[offset + k - 1] < forward[offset + k + 1]) ? forward[offset + k + 1] : forward[offset + k - 1] + 1;
                    int y = x - k;
                    while (x < n && y < m && a[a0 + x].Equals(b[b0 + y]))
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
                    while (x < n && y < m && a[a1 - x - 1].Equals(b[b1 - y - 1]))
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

            return null;
        }
    }
}
