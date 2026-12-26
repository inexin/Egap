using System.Collections;

namespace Egap.Spreadsheets;

/// <summary>
/// A sheet's merged cells: ranges shown as one cell, with the value and style of their top-left cell. Merged ranges do not
/// overlap.
/// </summary>
public sealed class MergedCellCollection : IReadOnlyCollection<RangeAddress>
{
    /// <summary>Up to this many ranges a lookup goes through them all; past it, through an index.</summary>
    private const int Unindexed = 128;

    private readonly List<RangeAddress> ranges = [];
    private MergeIndex? index;

    internal MergedCellCollection()
    {
    }

    /// <summary>How many merged ranges there are.</summary>
    public int Count => ranges.Count;

    /// <summary>Merges a range of more than one cell; the other cells keep their values, which Excel hides.</summary>
    /// <exception cref="ArgumentException">The range is one cell, or it overlaps a range already merged.</exception>
    /// <returns>The range merged.</returns>
    public RangeAddress Add(RangeAddress range)
    {
        if (range.First == range.Last)
        {
            throw new ArgumentException("A merged range has more than one cell.", nameof(range));
        }

        if (Overlaps(range))
        {
            throw new ArgumentException($"{range} overlaps {ranges.Find(range.Intersects)}, which is merged already.", nameof(range));
        }

        Insert(range);
        return range;
    }

    /// <summary>Unmerges a range that was merged as it is.</summary>
    /// <returns>Whether the range was merged.</returns>
    public bool Remove(RangeAddress range)
    {
        bool removed = ranges.Remove(range);
        if (removed)
        {
            index = null;
        }

        return removed;
    }

    /// <summary>Unmerges every range.</summary>
    public void Clear()
    {
        ranges.Clear();
        index = null;
    }

    /// <summary>The merged range that holds a cell, or null when the cell is not merged.</summary>
    public RangeAddress? Find(CellAddress cell)
    {
        if (ranges.Count > Unindexed)
        {
            return Index().Find(cell);
        }

        foreach (RangeAddress merged in ranges)
        {
            if (merged.Contains(cell))
            {
                return merged;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public IEnumerator<RangeAddress> GetEnumerator() => ranges.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// Adds a range read from a file or taken from a table, skipping one that is a single cell or overlaps one added before,
    /// as Excel would repair it.
    /// </summary>
    internal void AddRead(RangeAddress range)
    {
        if (range.First != range.Last && !Overlaps(range))
        {
            Insert(range);
        }
    }

    private bool Overlaps(RangeAddress range) => ranges.Count > Unindexed ? Index().Overlaps(range) : ranges.Exists(range.Intersects);

    private void Insert(RangeAddress range)
    {
        ranges.Add(range);
        index?.Add(range);
    }

    private MergeIndex Index()
    {
        if (index is null)
        {
            index = new MergeIndex();
            foreach (RangeAddress range in ranges)
            {
                index.Add(range);
            }
        }

        return index;
    }
}
