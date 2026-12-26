namespace Egap.Spreadsheets;

/// <summary>
/// Ranges that do not overlap, found by cell or by overlap without visiting them all: a segment tree over the columns. A
/// range is held by the few nodes that together cover its columns, so the ranges one node holds share their columns and
/// never each other's rows, and are kept in row order. Each node also holds the rows taken anywhere below it.
/// </summary>
internal sealed class MergeIndex
{
    private const int Leaves = CellAddress.MaxColumns;

    private readonly Dictionary<int, TreeNode> nodes = [];

    public void Add(RangeAddress range)
    {
        RangeAddress rows = new(range.First.Row, 0, range.Last.Row, 0);
        for (int left = range.First.Column + Leaves, right = range.Last.Column + Leaves + 1; left < right; left >>= 1, right >>= 1)
        {
            if ((left & 1) != 0)
            {
                Hold(left++, range, rows);
            }

            if ((right & 1) != 0)
            {
                Hold(--right, range, rows);
            }
        }
    }

    public RangeAddress? Find(CellAddress cell)
    {
        for (int at = cell.Column + Leaves; at > 0; at >>= 1)
        {
            if (nodes.TryGetValue(at, out TreeNode? node) && node.Held.Overlapping(cell.Row, cell.Row) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    public bool Overlaps(RangeAddress range)
    {
        int top = range.First.Row, bottom = range.Last.Row;

        // A range that holds the first or the last column is held on the way from that column to the root.
        if (Path(range.First.Column + Leaves, top, bottom) || Path(range.Last.Column + Leaves, top, bottom))
        {
            return true;
        }

        for (int left = range.First.Column + Leaves, right = range.Last.Column + Leaves + 1; left < right; left >>= 1, right >>= 1)
        {
            if ((left & 1) != 0 && Below(left++, top, bottom))
            {
                return true;
            }

            if ((right & 1) != 0 && Below(--right, top, bottom))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Adds the ranges that hold a cell of <paramref name="range"/> to <paramref name="found"/>.</summary>
    public void Collect(RangeAddress range, HashSet<RangeAddress> found) => Collect(1, 0, Leaves, range, found);

    // Node at covers count columns from first.
    private void Collect(int at, int first, int count, RangeAddress range, HashSet<RangeAddress> found)
    {
        if (first > range.Last.Column || first + count <= range.First.Column
            || !nodes.TryGetValue(at, out TreeNode? node) || node.Taken.Overlapping(range.First.Row, range.Last.Row) is null)
        {
            return;
        }

        node.Held.Collect(range.First.Row, range.Last.Row, found);
        if (count > 1)
        {
            Collect(at * 2, first, count / 2, range, found);
            Collect((at * 2) + 1, first + (count / 2), count / 2, range, found);
        }
    }

    private bool Path(int at, int top, int bottom)
    {
        for (; at > 0; at >>= 1)
        {
            if (nodes.TryGetValue(at, out TreeNode? node) && node.Held.Overlapping(top, bottom) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private bool Below(int at, int top, int bottom) => nodes.TryGetValue(at, out TreeNode? node) && node.Taken.Overlapping(top, bottom) is not null;

    private void Hold(int at, RangeAddress range, RangeAddress rows)
    {
        At(at).Held.Add(range);
        for (; at > 0; at >>= 1)
        {
            At(at).Taken.Cover(rows);
        }
    }

    private TreeNode At(int at)
    {
        if (!nodes.TryGetValue(at, out TreeNode? node))
        {
            nodes[at] = node = new TreeNode();
        }

        return node;
    }

    private sealed class TreeNode
    {
        public readonly RowOrder Held = new();
        public readonly RowOrder Taken = new();
    }

    /// <summary>Ranges whose rows do not overlap, in row order, in blocks so that adding one moves few others.</summary>
    private sealed class RowOrder
    {
        private const int BlockSize = 256;

        private readonly List<List<RangeAddress>> blocks = [];

        /// <summary>A range with a row from <paramref name="top"/> to <paramref name="bottom"/>, or null.</summary>
        public RangeAddress? Overlapping(int top, int bottom)
        {
            // As the rows do not overlap, the last range that starts by the bottom row also reaches furthest down.
            (int block, int item) = LastFrom(bottom);
            return block >= 0 && blocks[block][item].Last.Row >= top ? blocks[block][item] : null;
        }

        /// <summary>Adds every range with a row from <paramref name="top"/> to <paramref name="bottom"/>.</summary>
        public void Collect(int top, int bottom, HashSet<RangeAddress> found)
        {
            (int block, int item) = LastFrom(bottom);
            while (block >= 0 && blocks[block][item].Last.Row >= top)
            {
                found.Add(blocks[block][item]);
                if (--item < 0 && --block >= 0)
                {
                    item = blocks[block].Count - 1;
                }
            }
        }

        public void Add(RangeAddress range)
        {
            (int block, int item) = LastFrom(range.First.Row);
            if (block < 0)
            {
                if (blocks.Count == 0)
                {
                    blocks.Add([range]);
                    return;
                }

                block = 0;
            }

            List<RangeAddress> list = blocks[block];
            list.Insert(item + 1, range);
            if (list.Count > BlockSize)
            {
                blocks.Insert(block + 1, list.GetRange(BlockSize / 2, list.Count - (BlockSize / 2)));
                list.RemoveRange(BlockSize / 2, list.Count - (BlockSize / 2));
            }
        }

        /// <summary>Adds the rows of <paramref name="rows"/>, joined with those it overlaps or touches.</summary>
        public void Cover(RangeAddress rows)
        {
            int top = rows.First.Row, bottom = rows.Last.Row;
            while (true)
            {
                (int block, int item) = LastFrom(bottom + 1);
                if (block < 0 || blocks[block][item].Last.Row + 1 < top)
                {
                    break;
                }

                RangeAddress joined = blocks[block][item];
                if (joined.First.Row <= top && joined.Last.Row >= bottom)
                {
                    return;
                }

                top = Math.Min(top, joined.First.Row);
                bottom = Math.Max(bottom, joined.Last.Row);
                blocks[block].RemoveAt(item);
                if (blocks[block].Count == 0)
                {
                    blocks.RemoveAt(block);
                }
            }

            Add(new RangeAddress(top, 0, bottom, 0));
        }

        /// <summary>Where the last range that starts at or above <paramref name="row"/> is; (-1, -1) for none.</summary>
        private (int Block, int Item) LastFrom(int row)
        {
            int low = 0, high = blocks.Count - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                if (blocks[middle][0].First.Row <= row)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            int block = high;
            if (block < 0)
            {
                return (-1, -1);
            }

            List<RangeAddress> list = blocks[block];
            low = 0;
            high = list.Count - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                if (list[middle].First.Row <= row)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return (block, high);
        }
    }
}
