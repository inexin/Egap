using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// Reading order by recursive XY cut (design Q3, Build Plan task 4): a region is cut across where a band of whitespace runs
/// the whole width and read top to bottom, or cut down a column gutter running its whole height and read left to right,
/// recursively. When both cuts exist the gutter wins unless the band is wider than one and a half lines, so paragraph
/// breaks that happen to line up across columns do not slice the columns. An item that alone keeps a gutter from running
/// through (a pull quote between columns) is set aside and placed by its content order. The result is then checked against
/// the content order, which most generators already write in reading order: when the two disagree badly and the content
/// order reads down the page and across columns, the content order wins.
/// </summary>
internal static class ReadingOrder
{
    /// <summary>
    /// How deep the cuts nest before what is left of a region is read top to bottom and left to right: pages nest a few
    /// levels, and each level is a call deeper.
    /// </summary>
    private const int MaxDepth = 100;

    /// <summary>Above this many items, the pair count and the gutter search use sorted structures instead of every pair.</summary>
    private const int Many = 128;

    /// <summary>The indices of <paramref name="boxes"/> in reading order; <paramref name="content"/> is each item's place in the content stream.</summary>
    public static List<int> Order(IReadOnlyList<PageBox> boxes, IReadOnlyList<int> content, double size, LayoutThresholds thresholds,
        CancellationToken cancellationToken = default)
    {
        List<int> geometric = [];
        List<int> floating = [];
        Cut([.. Enumerable.Range(0, boxes.Count)], boxes, size, thresholds, geometric, floating, cancellationToken: cancellationToken);
        geometric = WithFloating(geometric, floating, content);

        List<int> byContent = [.. Enumerable.Range(0, boxes.Count).OrderBy(i => content[i])];
        if (boxes.Count > 2 && Agreement(geometric, content) < thresholds.OrderAgreement && Plausible(byContent, boxes, size))
        {
            return byContent;
        }

        return geometric;
    }

    /// <summary>The share of item pairs the order puts in the same order as the content does.</summary>
    internal static double Agreement(List<int> order, IReadOnlyList<int> content)
    {
        long pairs = order.Count * (order.Count - 1L) / 2;
        if (pairs <= 0)
        {
            return 1;
        }

        long same = 0;
        if (order.Count <= Many)
        {
            for (int i = 0; i < order.Count; i++)
            {
                for (int j = i + 1; j < order.Count; j++)
                {
                    same += content[order[i]] < content[order[j]] ? 1 : 0;
                }
            }
        }
        else
        {
            same = Rising([.. order.Select(i => content[i])]);
        }

        return same / (double)pairs;
    }

    /// <summary>How many pairs of values stand with the smaller one first, counted as a merge sort goes.</summary>
    private static long Rising(int[] values)
    {
        int[] merged = new int[values.Length];
        long rising = 0;
        for (int width = 1; width < values.Length; width *= 2)
        {
            for (int low = 0; low < values.Length; low += 2 * width)
            {
                int middle = Math.Min(low + width, values.Length), high = Math.Min(low + (2 * width), values.Length);
                for (int left = low, right = middle, to = low; to < high; to++)
                {
                    if (right >= high || (left < middle && values[left] >= values[right]))
                    {
                        merged[to] = values[left++];
                    }
                    else
                    {
                        // Both halves run from large to small: what is left of the first half is smaller than this value.
                        rising += middle - left;
                        merged[to] = values[right++];
                    }
                }
            }

            (values, merged) = (merged, values);
        }

        return rising;
    }

    /// <summary>Puts each set-aside item before the first item of <paramref name="order"/> that comes after it in the content.</summary>
    private static List<int> WithFloating(List<int> order, List<int> floating, IReadOnlyList<int> content)
    {
        if (floating.Count == 0)
        {
            return order;
        }

        // Taken in content order, each goes at or after the one before, so one pass places them all.
        List<int> all = new(order.Count + floating.Count);
        int next = 0;
        foreach (int item in floating.OrderBy(i => content[i]))
        {
            while (next < order.Count && content[order[next]] <= content[item])
            {
                all.Add(order[next++]);
            }

            all.Add(item);
        }

        all.AddRange(order.Skip(next));
        return all;
    }

    /// <summary>Whether an order reads down the page and across columns: at most one step in five goes back up within a column.</summary>
    internal static bool Plausible(List<int> order, IReadOnlyList<PageBox> boxes, double size)
    {
        int back = 0;
        for (int k = 1; k < order.Count; k++)
        {
            PageBox a = boxes[order[k - 1]], b = boxes[order[k]];
            bool sameColumn = Math.Min(a.Right, b.Right) > Math.Max(a.Left, b.Left);
            back += sameColumn && b.Top < a.Top - size ? 1 : 0;
        }

        return back * 5 <= order.Count - 1;
    }

    private static void Cut(List<int> items, IReadOnlyList<PageBox> boxes, double size, LayoutThresholds thresholds, List<int> output, List<int> floating,
        bool columnsFirst = false, int depth = 0, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (items.Count <= 1)
        {
            output.AddRange(items);
            return;
        }

        if (depth >= MaxDepth)
        {
            output.AddRange(items.OrderBy(i => boxes[i].Top).ThenBy(i => boxes[i].Left));
            return;
        }

        List<(List<int> Group, double Gap)> columns = Split(items, boxes, horizontal: false, thresholds.ColumnGap);
        if (columnsFirst && columns.Count > 1)
        {
            foreach ((List<int> group, _) in columns)
            {
                Cut(group, boxes, size, thresholds, output, floating, false, depth + 1, cancellationToken);
            }

            return;
        }

        HashSet<List<int>> around = new(ReferenceEqualityComparer.Instance);
        List<(List<int> Group, double Gap)> bands = Merge(Split(items, boxes, horizontal: true, thresholds.BandGap), boxes, size, thresholds, floating, around,
            cancellationToken);
        if (bands.Count == 1 && around.Contains(bands[0].Group))
        {
            Cut(bands[0].Group, boxes, size, thresholds, output, floating, true, depth + 1, cancellationToken);
            return;
        }

        bool useBands = bands.Count > 1 && (columns.Count <= 1 || bands.Skip(1).Max(b => b.Gap) > size * 1.5);
        if (useBands || columns.Count > 1)
        {
            foreach ((List<int> group, _) in useBands ? bands : columns)
            {
                Cut(group, boxes, size, thresholds, output, floating, around.Contains(group), depth + 1, cancellationToken);
            }

            return;
        }

        if (SetAside(items, boxes, thresholds) is (List<int> rest, List<int> aside))
        {
            floating.AddRange(aside);
            Cut(rest, boxes, size, thresholds, output, floating, false, depth + 1, cancellationToken);
            return;
        }

        output.AddRange(items.OrderBy(i => boxes[i].Top).ThenBy(i => boxes[i].Left));
    }

    /// <summary>
    /// Bands put back together where a gap does not really cross the columns: two neighbouring bands joined when the gap
    /// between them is under one and a half lines and the two together still split into columns (one column ended before
    /// the other); and a band of one or two narrow items between two such bands (a pull quote the columns flow around) set
    /// aside, so the bands around it join. Each band's columns are kept, so trying a join does not go through its items
    /// again, and after a join the search steps back only to the first pair the join could change.
    /// </summary>
    private static List<(List<int> Group, double Gap)> Merge(List<(List<int> Group, double Gap)> bands, IReadOnlyList<PageBox> boxes, double size,
        LayoutThresholds thresholds, List<int> floating, HashSet<List<int>> around, CancellationToken cancellationToken)
    {
        Columns columns = new(boxes, thresholds.ColumnGap);
        Extent? extent = null;
        for (int i = 1; i < bands.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (bands[i].Gap <= size * 1.5 && columns.Several(bands[i - 1].Group, bands[i].Group))
            {
                around.Remove(bands[i - 1].Group);
                columns.Join(bands[i - 1].Group, bands[i].Group);
                bands.RemoveAt(i);
                i = Math.Max(0, i - 3);
                continue;
            }

            if (i + 1 < bands.Count && bands[i].Group.Count <= 2 && bands[i].Gap <= size * 3 && bands[i + 1].Gap <= size * 3)
            {
                extent ??= new Extent(bands, boxes);
                double width = extent.Width;
                if (bands[i].Group.All(k => boxes[k].Width <= width * 2 / 3) && columns.Several(bands[i - 1].Group)
                    && columns.Several(bands[i - 1].Group, bands[i + 1].Group))
                {
                    // The bands around the set-aside items are read column by column.
                    floating.AddRange(bands[i].Group);
                    extent.Remove(bands[i].Group);
                    columns.Join(bands[i - 1].Group, bands[i + 1].Group);
                    around.Add(bands[i - 1].Group);
                    bands.RemoveRange(i, 2);
                    i = Math.Max(0, i - 3);
                }
            }
        }

        return bands;
    }

    /// <summary>The stretches of x each band's items cover, apart by at least the column gap; worked out when first asked for.</summary>
    private sealed class Columns(IReadOnlyList<PageBox> boxes, double least)
    {
        private readonly Dictionary<List<int>, List<(double Left, double Right)>> known = new(ReferenceEqualityComparer.Instance);

        private List<(double Left, double Right)> Of(List<int> group)
        {
            if (!known.TryGetValue(group, out List<(double Left, double Right)>? columns))
            {
                columns = [];
                foreach (int i in group.OrderBy(i => boxes[i].Left))
                {
                    if (columns.Count > 0 && !(boxes[i].Left - columns[^1].Right >= least))
                    {
                        columns[^1] = (columns[^1].Left, Math.Max(columns[^1].Right, boxes[i].Right));
                    }
                    else
                    {
                        columns.Add((boxes[i].Left, boxes[i].Right));
                    }
                }

                known[group] = columns;
            }

            return columns;
        }

        /// <summary>Whether a band splits into two columns or more.</summary>
        public bool Several(List<int> group)
        {
            return Of(group).Count > 1;
        }

        /// <summary>Whether two bands taken together would split into two columns or more.</summary>
        public bool Several(List<int> first, List<int> second)
        {
            // A gap of no width splits items that only touch or overlap, which columns do not keep apart.
            if (!(least > 0))
            {
                return Split([.. first, .. second], boxes, horizontal: false, least).Count > 1;
            }

            List<(double Left, double Right)> a = Of(first), b = Of(second);
            int i = 0, j = 0;
            double end = double.NaN;
            while (i < a.Count || j < b.Count)
            {
                (double left, double right) = j >= b.Count || (i < a.Count && a[i].Left <= b[j].Left) ? a[i++] : b[j++];
                if (left - end >= least)
                {
                    return true;
                }

                end = double.IsNaN(end) ? right : Math.Max(end, right);
            }

            return false;
        }

        /// <summary>Adds the second band's items to the first, which keeps the columns of both.</summary>
        public void Join(List<int> into, List<int> from)
        {
            List<(double Left, double Right)> a = Of(into), b = Of(from);
            if (b.Count > a.Count)
            {
                (a, b) = (b, a);
            }

            // The fewer columns are put in among the more.
            foreach ((double left, double right) in b)
            {
                int at = 0, end = a.Count;
                while (at < end)
                {
                    int middle = (at + end) / 2;
                    if (left - a[middle].Right >= least)
                    {
                        at = middle + 1;
                    }
                    else
                    {
                        end = middle;
                    }
                }

                (double Left, double Right) joined = (left, right);
                int past = at;
                while (past < a.Count && !(a[past].Left - joined.Right >= least))
                {
                    joined = (Math.Min(joined.Left, a[past].Left), Math.Max(joined.Right, a[past].Right));
                    past++;
                }

                a.RemoveRange(at, past - at);
                a.Insert(at, joined);
            }

            into.AddRange(from);
            known[into] = a;
            known.Remove(from);
        }
    }

    /// <summary>The width from the leftmost to the rightmost item still in the bands.</summary>
    private sealed class Extent
    {
        private readonly IReadOnlyList<PageBox> boxes;
        private readonly List<int> byLeft, byRight;
        private readonly HashSet<int> removed = [];
        private int left, right;

        public Extent(List<(List<int> Group, double Gap)> bands, IReadOnlyList<PageBox> boxes)
        {
            this.boxes = boxes;
            byLeft = [.. bands.SelectMany(b => b.Group).OrderBy(i => boxes[i].Left)];
            byRight = [.. byLeft.OrderByDescending(i => boxes[i].Right)];
        }

        public double Width
        {
            get
            {
                while (removed.Contains(byLeft[left]))
                {
                    left++;
                }

                while (removed.Contains(byRight[right]))
                {
                    right++;
                }

                return boxes[byRight[right]].Right - boxes[byLeft[left]].Left;
            }
        }

        public void Remove(List<int> items)
        {
            removed.UnionWith(items);
        }
    }

    /// <summary>
    /// Items grouped by the gaps between them along one axis (top to bottom when <paramref name="horizontal"/>, else left to
    /// right), each group with the gap before it; one group when no gap is at least <paramref name="least"/> wide.
    /// </summary>
    private static List<(List<int> Group, double Gap)> Split(List<int> items, IReadOnlyList<PageBox> boxes, bool horizontal, double least)
    {
        List<int> sorted = [.. items.OrderBy(i => horizontal ? boxes[i].Top : boxes[i].Left)];
        List<(List<int>, double)> groups = [([sorted[0]], 0)];
        double end = horizontal ? boxes[sorted[0]].Bottom : boxes[sorted[0]].Right;
        foreach (int i in sorted.Skip(1))
        {
            double start = horizontal ? boxes[i].Top : boxes[i].Left;
            if (start - end >= least)
            {
                groups.Add(([i], start - end));
            }
            else
            {
                groups[^1].Item1.Add(i);
            }

            end = Math.Max(end, horizontal ? boxes[i].Bottom : boxes[i].Right);
        }

        return groups;
    }

    /// <summary>
    /// A column gutter that runs through the region once a few narrow items crossing it are set aside: at most two items, or
    /// one in ten, none wider than two thirds of the region, with content on both sides. Null when there is no such gutter.
    /// </summary>
    private static (List<int> Remaining, List<int> Aside)? SetAside(List<int> items, IReadOnlyList<PageBox> boxes, LayoutThresholds thresholds)
    {
        double left = items.Min(i => boxes[i].Left), right = items.Max(i => boxes[i].Right);
        int allowed = Math.Max(2, items.Count / 10);
        double half = thresholds.ColumnGap / 2;
        IEnumerable<double> places = items.SelectMany(i => new[] { boxes[i].Left - half, boxes[i].Right + half }).Distinct();

        // With many items, each place is judged from sorted edges instead of by going through them all.
        if (items.Count > Many && half > 0 && items.All(i => boxes[i].Right >= boxes[i].Left))
        {
            return SetAsideSorted(items, boxes, places, left, right, allowed, half);
        }

        (List<int> Remaining, List<int> Aside)? best = null;
        foreach (double x in places)
        {
            if (x <= left || x >= right)
            {
                continue;
            }

            List<int> crossing = [.. items.Where(i => boxes[i].Left < x + half && boxes[i].Right > x - half)];
            if (crossing.Count == 0 || crossing.Count > allowed || crossing.Any(i => boxes[i].Width > (right - left) * 2 / 3))
            {
                continue;
            }

            List<int> rest = [.. items.Except(crossing)];
            if (!rest.Any(i => boxes[i].Right <= x) || !rest.Any(i => boxes[i].Left >= x))
            {
                continue;
            }

            if (best is null || crossing.Count < best.Value.Aside.Count)
            {
                best = (rest, crossing);
            }
        }

        return best;
    }

    private static (List<int> Remaining, List<int> Aside)? SetAsideSorted(List<int> items, IReadOnlyList<PageBox> boxes, IEnumerable<double> places,
        double left, double right, int allowed, double half)
    {
        double[] lefts = [.. items.Select(i => boxes[i].Left).Order()], rights = [.. items.Select(i => boxes[i].Right).Order()];
        List<int> wide = [.. items.Where(i => boxes[i].Width > (right - left) * 2 / 3)];
        double[] wideLefts = [.. wide.Select(i => boxes[i].Left).Order()], wideRights = [.. wide.Select(i => boxes[i].Right).Order()];
        double? best = null;
        int fewest = allowed + 1;
        foreach (double x in places)
        {
            if (x <= left || x >= right)
            {
                continue;
            }

            // An item crosses when it starts before the gutter's right side and does not end by its left side.
            int crossing = Below(lefts, x + half, orAt: false) - Below(rights, x - half, orAt: true);
            if (crossing <= 0 || crossing >= fewest || Below(wideLefts, x + half, orAt: false) > Below(wideRights, x - half, orAt: true))
            {
                continue;
            }

            // Content on both sides: an item ending by the gutter's left side and one starting at its right side.
            if (rights[0] <= x - half && lefts[^1] >= x + half)
            {
                (best, fewest) = (x, crossing);
            }
        }

        if (best is not double at)
        {
            return null;
        }

        List<int> aside = [.. items.Where(i => boxes[i].Left < at + half && boxes[i].Right > at - half)];
        return ([.. items.Except(aside)], aside);
    }

    /// <summary>How many of the sorted values are below <paramref name="x"/>, or at it too with <paramref name="orAt"/>.</summary>
    private static int Below(double[] sorted, double x, bool orAt)
    {
        int low = 0, high = sorted.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (sorted[middle] < x || (orAt && sorted[middle] == x))
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
