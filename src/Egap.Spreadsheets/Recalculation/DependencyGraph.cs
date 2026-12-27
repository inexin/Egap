using System.Numerics;
using System.Runtime.InteropServices;

namespace Egap.Spreadsheets.Recalculation;

/// <summary>A cell of the workbook: a sheet's number in the graph, and its zero-based row and column.</summary>
internal readonly record struct CellKey(int Sheet, int Row, int Column)
{
    /// <summary>The key in one number: 16 bits of sheet, 20 of row and 14 of column.</summary>
    public long Packed => ((long)Sheet << 34) | ((long)Row << 14) | (uint)Column;

    public static CellKey Unpack(long packed) => new((int)(packed >> 34), (int)((packed >> 14) & 0xFFFFF), (int)(packed & 0x3FFF));

    public override string ToString() => $"{Sheet}!{new CellAddress(Row, Column)}";
}

/// <summary>A range a formula reads: a sheet's number in the graph and the range on it.</summary>
internal readonly record struct Precedent
{
    // The sheet's number, with the highest bit for ButOwn, so that the many single reads of a graph take no more room.
    private readonly int sheet;

    public Precedent(int sheet, RangeAddress range, bool butOwn = false)
    {
        this.sheet = butOwn ? sheet | int.MinValue : sheet;
        Range = range;
    }

    public Precedent(CellKey cell)
        : this(cell.Sheet, new RangeAddress(cell.Row, cell.Column, cell.Row, cell.Column))
    {
    }

    public int Sheet => sheet & int.MaxValue;

    public RangeAddress Range { get; }

    /// <summary>
    /// Whether the formula's own cell lies in the range and is not read, as INDEX's reference may hold it: the range stays
    /// whole, so formulas that name the same range share it. The graph notes this on the formula and keeps the range without
    /// the mark.
    /// </summary>
    public bool ButOwn => sheet < 0;

    /// <summary>Whether this range, as the graph keeps it, is on the sheet: a look without taking the mark off.</summary>
    public bool IsOn(int number) => sheet == number;
}

/// <summary>
/// Which formula cells read which cells, kept so a change can find the formulas it makes stale. A formula cell is a node with
/// the ranges it reads; single cells are found through a hash table and small ranges through the 64-by-64 tiles they cover.
/// A larger range is a node of its own, whose readers are the formulas, so it is read once however many formulas read it.
/// It is found through blocks of its columns (or rows), of 1, 2, 4, 8... cells, which are nodes too: a cell then leads to at
/// most some twenty blocks, so the edges of a plan grow with the cells and formulas, not with their product. Changes are only
/// noted when they happen; the formulas they make stale are worked out once, by <see cref="Plan"/>, so a thousand edits
/// cost one walk of the graph. Not safe for use from more than one thread at a time.
/// </summary>
internal sealed class DependencyGraph
{
    private const int TileShift = 6;
    /// <summary>The most cells a range may have to be found through tiles; each cell of a larger one leads to a node for the range.</summary>
    private const int MaxTiledCells = 64;

    /// <summary>The most columns (or rows) a range may have to be found through blocks of them; one that has more of both is tested against each cell of its sheet.</summary>
    private const int MaxBlockedLines = 32;

    private readonly Dictionary<long, Node> nodes = [];

    // A cell or tile read by one formula holds the node itself; read by more, a List<Node>.
    private readonly Dictionary<long, object> cellReaders = [];
    private readonly Dictionary<long, object> tileReaders = [];
    private readonly Dictionary<(int Sheet, RangeAddress Range), Node> ranges = [];
    private readonly Dictionary<long, Node> blocks = [];

    // For each column and row that has blocks, a bit for each size of block it has.
    private readonly Dictionary<long, int> levels = [];
    private readonly Dictionary<int, HashSet<Node>> broad = [];
    private readonly HashSet<long> changed = [];
    private readonly HashSet<Node> volatiles = [];
    private bool all;
    private bool anyRuntime;
    private int stamp;

    // The formulas marked by what they were seen to do as they ran, which holds for one calculation.
    private readonly List<Node> marked = [];

    /// <summary>The most formulas an index entry may list and still be searched when one is taken out.</summary>
    private const int MaxListedReaders = 32;

    /// <summary>How many formula cells the graph holds.</summary>
    public int Count => nodes.Count;

    /// <summary>Whether <paramref name="cell"/> holds a formula the graph knows.</summary>
    public bool Contains(CellKey cell) => nodes.ContainsKey(cell.Packed);

    /// <summary>The ranges the formula at <paramref name="cell"/> reads, or an empty span for a cell that has none.</summary>
    public ReadOnlySpan<Precedent> PrecedentsOf(CellKey cell) => nodes.TryGetValue(cell.Packed, out Node? node) ? node.Precedents : [];

    /// <summary>
    /// Records the formula at <paramref name="cell"/>, replacing what it read before, and notes it as changed. A volatile
    /// formula (one calling NOW, RAND or INDIRECT, say) is calculated in every plan. An array formula gives values to the
    /// cells of <paramref name="output"/> as well as its own, so the formulas reading those cells come after it.
    /// </summary>
    public void Set(CellKey cell, ReadOnlySpan<Precedent> precedents, bool isVolatile, RangeAddress? output = null)
    {
        Remove(cell);
        Precedent[] read = precedents.ToArray();
        Node node = new(cell, read, output) { SkipsOwnCell = TakeMarks(cell, read) };
        nodes.Add(cell.Packed, node);
        IndexAll(node, add: true);
        if (isVolatile)
        {
            volatiles.Add(node);
        }
    }

    /// <summary>
    /// Takes the ButOwn marks off what the formula at <paramref name="cell"/> reads; true when its own cell lies in ranges it
    /// reads but for it only.
    /// </summary>
    private static bool TakeMarks(CellKey cell, Precedent[] read)
    {
        bool marked = false;
        foreach (Precedent precedent in read)
        {
            marked |= precedent.ButOwn;
        }

        if (!marked)
        {
            return false;
        }

        CellAddress own = new(cell.Row, cell.Column);
        bool skips = true;
        for (int i = 0; i < read.Length; i++)
        {
            if (read[i].ButOwn)
            {
                read[i] = new Precedent(read[i].Sheet, read[i].Range);
            }
            else if (read[i].Sheet == cell.Sheet && read[i].Range.Contains(own))
            {
                skips = false;
            }
        }

        return skips;
    }

    /// <summary>Forgets the formula at <paramref name="cell"/>, if there is one, and notes the cell as changed.</summary>
    public bool Remove(CellKey cell)
    {
        changed.Add(cell.Packed);
        if (!nodes.Remove(cell.Packed, out Node? node))
        {
            return false;
        }

        IndexAll(node, add: false);
        volatiles.Remove(node);
        return true;
    }

    /// <summary>Forgets every formula and every change.</summary>
    public void Clear()
    {
        nodes.Clear();
        cellReaders.Clear();
        tileReaders.Clear();
        ranges.Clear();
        blocks.Clear();
        levels.Clear();
        broad.Clear();
        volatiles.Clear();
        anyRuntime = false;
        ForgetChanges();
    }

    /// <summary>
    /// Starts a calculation: a formula seen to read its own cell, or one whose reads made a cycle, is tried again, as the
    /// cells that decide what it reads may have changed.
    /// </summary>
    public void Begin()
    {
        foreach (Node node in marked)
        {
            (node.RuntimeIgnored, node.RuntimeSeen, node.ReadItself) = (false, false, false);
        }

        marked.Clear();
    }

    /// <summary>
    /// Records what the formula at <paramref name="cell"/> was seen to read as it ran, beyond what its text names, so it is
    /// calculated after those cells; false when that is what was recorded before, or recording was given up for it.
    /// </summary>
    public bool SetRuntime(CellKey cell, Precedent[] runtime)
    {
        if (!nodes.TryGetValue(cell.Packed, out Node? node) || node.RuntimeIgnored)
        {
            return false;
        }

        if (!node.RuntimeSeen)
        {
            node.RuntimeSeen = true;
            marked.Add(node);
        }

        if (node.Runtime.AsSpan().SequenceEqual(runtime))
        {
            return false;
        }

        IndexRuntime(node, add: false);
        node.Runtime = runtime;
        anyRuntime = true;
        IndexRuntime(node, add: true);
        return true;
    }

    /// <summary>
    /// Records that the formula at <paramref name="cell"/> was seen to read its own cell, a circular reference; false when
    /// that is recorded already.
    /// </summary>
    public bool SetReadsItself(CellKey cell)
    {
        if (!nodes.TryGetValue(cell.Packed, out Node? node) || node.ReadItself || node.Precedents.Contains(new Precedent(cell)))
        {
            return false;
        }

        node.ReadItself = true;
        marked.Add(node);
        Changed(cell);
        return true;
    }

    /// <summary>
    /// For the formulas of a cycle of the plan that are there for what they were seen to read, gives that up: the order it
    /// sets is for calculating them well, and must not make a cycle where their text names none. True when it gave up some,
    /// and the plan's formulas are noted as changed, to be planned again.
    /// </summary>
    public bool GiveUpRuntimeCycles(CalculationPlan plan)
    {
        if (!anyRuntime)
        {
            return false;
        }

        bool gaveUp = false;
        foreach (CalculationStep step in plan.Steps)
        {
            if (!step.Cycle)
            {
                continue;
            }

            foreach (CellKey cell in step.Cells)
            {
                if (nodes.TryGetValue(cell.Packed, out Node? node) && node.Runtime.Length > 0)
                {
                    IndexRuntime(node, add: false);
                    node.Runtime = [];

                    // Reads recorded by an earlier calculation are only forgotten: what the formula reads now is seen as it runs.
                    if (node.RuntimeSeen)
                    {
                        node.RuntimeIgnored = true;
                    }
                    gaveUp = true;
                }
            }
        }

        if (gaveUp)
        {
            foreach (CalculationStep step in plan.Steps)
            {
                foreach (CellKey cell in step.Cells)
                {
                    Changed(cell);
                }
            }
        }

        return gaveUp;
    }

    /// <summary>The cells of the formulas the last plan calculates, by sheet and column, rows in order.</summary>
    public static Dictionary<(int Sheet, int Column), List<int>> Planned(CalculationPlan plan)
    {
        Dictionary<(int, int), List<int>> planned = [];
        foreach (CalculationStep step in plan.Steps)
        {
            foreach (CellKey cell in step.Cells)
            {
                ref List<int>? rows = ref CollectionsMarshal.GetValueRefOrAddDefault(planned, (cell.Sheet, cell.Column), out _);
                (rows ??= []).Add(cell.Row);
            }
        }

        foreach (List<int> rows in planned.Values)
        {
            rows.Sort();
        }

        return planned;
    }

    /// <summary>Notes that the value at <paramref name="cell"/> changed, so the formulas reading it are stale.</summary>
    public void Changed(CellKey cell) => changed.Add(cell.Packed);

    /// <summary>Notes that every formula is stale, as for a full calculation.</summary>
    public void ChangedAll() => all = true;

    /// <summary>Forgets the changes noted so far: the formulas' results are up to date. Volatile formulas stay stale.</summary>
    public void ForgetChanges()
    {
        changed.Clear();
        all = false;
    }

    /// <summary>Whether anything was noted since the last plan.</summary>
    public bool HasChanges => all || changed.Count > 0 || volatiles.Count > 0;

    /// <summary>Tells the graph of the range a dynamic array formula now fills.</summary>
    public void SetOutput(CellKey cell, RangeAddress output)
    {
        if (nodes.TryGetValue(cell.Packed, out Node? node))
        {
            node.Output = output;
        }
    }

    /// <summary>The formula cells that read <paramref name="cell"/>, or the range of the array formula it holds.</summary>
    public IEnumerable<CellKey> Dependents(CellKey cell)
    {
        List<Node> found = [];
        Readers(cell, found);
        if (nodes.TryGetValue(cell.Packed, out Node? node) && node.Output is { } output)
        {
            OutputReaders(cell, output, found);
        }

        HashSet<Node> once = [];
        List<CellKey> dependents = [];
        for (int i = 0; i < found.Count; i++)
        {
            if (!once.Add(found[i]))
            {
                continue;
            }

            if (found[i].Targets is { } targets)
            {
                found.AddRange(targets);
            }
            else
            {
                dependents.Add(found[i].Key);
            }
        }

        return dependents;
    }

    /// <summary>
    /// The order to calculate in: every formula made stale by the changes noted since the last plan, every volatile formula,
    /// and every formula that reads one of those, in steps. A step's formulas read nothing calculated in the same or a later
    /// step, so a step that is not a cycle can be calculated in parallel. Formulas that read each other, directly or in a
    /// ring, form a cycle step of their own. The noted changes are cleared.
    /// </summary>
    public CalculationPlan Plan()
    {
        Walk walk = Stale();
        changed.Clear();
        all = false;
        return Order(walk);
    }

    /// <summary>
    /// The stale formulas, numbered in the order found, and for each the stale formulas that read it: breadth first from the
    /// changed cells and the volatile formulas, where each stale formula's own cell counts as changed.
    /// </summary>
    private Walk Stale()
    {
        int current = ++stamp;
        Walk walk = new();
        List<Node> found = [];

        // Formulas reached from a changed cell that holds no formula: stale, with no edge to record.
        void Seed(long packed)
        {
            if (nodes.TryGetValue(packed, out Node? node))
            {
                walk.Add(node, current);
                return;
            }

            found.Clear();
            Readers(CellKey.Unpack(packed), found);
            foreach (Node reader in found)
            {
                walk.Add(reader, current);
            }
        }

        if (all)
        {
            foreach (Node node in nodes.Values)
            {
                walk.Add(node, current);
            }
        }
        else
        {
            foreach (long packed in changed)
            {
                Seed(packed);
            }

            foreach (Node node in volatiles)
            {
                walk.Add(node, current);
            }
        }

        // Each stale node once, in the order numbered: its readers become stale and are its edges.
        for (int i = 0; i < walk.Nodes.Count; i++)
        {
            found.Clear();
            Node source = walk.Nodes[i];
            if (source.Targets is { } targets)
            {
                found.AddRange(targets);
            }
            else
            {
                Readers(source.Key, found);
                if (source.Output is { } output)
                {
                    OutputReaders(source.Key, output, found);
                }
            }

            walk.EdgeStart.Add(walk.Edges.Count);
            foreach (Node reader in found)
            {
                walk.Edges.Add(walk.Add(reader, current));
            }

            walk.EdgeEnd.Add(walk.Edges.Count);
        }

        return walk;
    }

    /// <summary>
    /// Orders the stale formulas: Tarjan's strongly connected components over the formulas that read each other (iterative,
    /// so a chain of a million cells does not overflow the stack), then each component's step is one more than the latest
    /// step of a component it reads.
    /// </summary>
    private static CalculationPlan Order(Walk walk)
    {
        int count = walk.Nodes.Count;
        if (count == 0)
        {
            return new CalculationPlan([]);
        }

        ReadOnlySpan<int> edges = CollectionsMarshal.AsSpan(walk.Edges);
        ReadOnlySpan<int> edgeStart = CollectionsMarshal.AsSpan(walk.EdgeStart);
        ReadOnlySpan<int> edgeEnd = CollectionsMarshal.AsSpan(walk.EdgeEnd);
        int[] component = Components(count, edgeStart, edgeEnd, edges, out int components);

        // The nodes grouped by component, by counting.
        int[] first = new int[components + 1];
        foreach (int c in component)
        {
            first[c + 1]++;
        }

        for (int c = 0; c < components; c++)
        {
            first[c + 1] += first[c];
        }

        int[] members = new int[count];
        int[] fill = first[..components];
        for (int i = 0; i < count; i++)
        {
            members[fill[component[i]]++] = i;
        }

        // How many of a component's members are formulas; the rest are ranges and blocks, which take no step.
        int Formulas(int c)
        {
            int formulas = 0;
            for (int m = first[c]; m < first[c + 1]; m++)
            {
                if (walk.Nodes[members[m]].Targets is null)
                {
                    formulas++;
                }
            }

            return formulas;
        }

        // Tarjan numbers components in reverse topological order: a component is numbered after every component it
        // reaches, so readers come first. Steps go from the highest number down.
        int[] level = new int[components];
        int maxLevel = 0;
        for (int c = components - 1; c >= 0; c--)
        {
            int after = level[c] + (Formulas(c) == 0 ? 0 : 1);
            for (int m = first[c]; m < first[c + 1]; m++)
            {
                int i = members[m];
                for (int e = edgeStart[i]; e < edgeEnd[i]; e++)
                {
                    int target = component[edges[e]];
                    if (target != c && level[target] < after)
                    {
                        level[target] = after;
                    }
                }
            }

            maxLevel = Math.Max(maxLevel, level[c]);
        }

        // Within a level, plain formulas form one parallel step; each cycle is a step of its own after them.
        int[] plainCount = new int[maxLevel + 1];
        bool[] cycle = new bool[components];
        for (int c = 0; c < components; c++)
        {
            int size = first[c + 1] - first[c];
            int formulas = Formulas(c);
            if (formulas == 1)
            {
                int i = members[first[c]];
                for (int m = first[c]; walk.Nodes[i].Targets is not null; i = members[++m])
                {
                }

                Node node = walk.Nodes[i];
                cycle[c] = node.ReadItself || edges[edgeStart[i]..edgeEnd[i]].Contains(i) || (size > 1 && !node.ReadsRoundItself);
            }
            else
            {
                cycle[c] = formulas > 1;
            }
            if (!cycle[c] && Formulas(c) > 0)
            {
                plainCount[level[c]]++;
            }
        }

        CellKey[][] plain = new CellKey[maxLevel + 1][];
        int[] plainFill = new int[maxLevel + 1];
        List<(int Level, CellKey[] Cells)> rings = [];
        for (int c = components - 1; c >= 0; c--)
        {
            int l = level[c];
            if (cycle[c])
            {
                CellKey[] ring = new CellKey[Formulas(c)];
                for (int m = first[c], n = 0; m < first[c + 1]; m++)
                {
                    if (walk.Nodes[members[m]].Targets is null)
                    {
                        ring[n++] = walk.Nodes[members[m]].Key;
                    }
                }

                rings.Add((l, ring));
            }
            else if (Formulas(c) > 0)
            {
                plain[l] ??= new CellKey[plainCount[l]];
                // The formula need not be the component's first member: a range or a block it reads round to may be.
                int m = first[c];
                Node node = walk.Nodes[members[m]];
                while (node.Targets is not null)
                {
                    node = walk.Nodes[members[++m]];
                }

                plain[l][plainFill[l]++] = node.Key;
            }
        }

        rings.Sort((a, b) => a.Level.CompareTo(b.Level));
        List<CalculationStep> steps = [];
        int r = 0;
        for (int l = 0; l <= maxLevel; l++)
        {
            if (plain[l] is { } cells)
            {
                steps.Add(new CalculationStep(cells, Cycle: false));
            }

            for (; r < rings.Count && rings[r].Level == l; r++)
            {
                steps.Add(new CalculationStep(rings[r].Cells, Cycle: true));
            }
        }

        return new CalculationPlan(steps);
    }

    /// <summary>Tarjan's algorithm without recursion: each node's component number, in reverse topological order.</summary>
    private static int[] Components(int count, ReadOnlySpan<int> edgeStart, ReadOnlySpan<int> edgeEnd, ReadOnlySpan<int> edges, out int components)
    {
        int[] index = new int[count];
        int[] low = new int[count];
        int[] component = new int[count];
        bool[] onStack = new bool[count];
        Array.Fill(index, -1);
        Stack<int> stack = new();
        Stack<(int Node, int Edge)> calls = new();
        int next = 0;
        components = 0;
        for (int root = 0; root < count; root++)
        {
            if (index[root] >= 0)
            {
                continue;
            }

            calls.Push((root, edgeStart[root]));
            index[root] = low[root] = next++;
            stack.Push(root);
            onStack[root] = true;
            while (calls.TryPop(out (int Node, int Edge) frame))
            {
                int v = frame.Node;
                int e = frame.Edge;
                bool descended = false;
                while (e < edgeEnd[v])
                {
                    int w = edges[e++];
                    if (index[w] < 0)
                    {
                        calls.Push((v, e));
                        calls.Push((w, edgeStart[w]));
                        index[w] = low[w] = next++;
                        stack.Push(w);
                        onStack[w] = true;
                        descended = true;
                        break;
                    }

                    if (onStack[w])
                    {
                        low[v] = Math.Min(low[v], index[w]);
                    }
                }

                if (descended)
                {
                    continue;
                }

                if (low[v] == index[v])
                {
                    int w;
                    do
                    {
                        w = stack.Pop();
                        onStack[w] = false;
                        component[w] = components;
                    }
                    while (w != v);
                    components++;
                }

                if (calls.TryPeek(out (int Node, int Edge) parent))
                {
                    low[parent.Node] = Math.Min(low[parent.Node], low[v]);
                }
            }
        }

        return component;
    }

    /// <summary>
    /// Adds to <paramref name="found"/> what reads <paramref name="cell"/>: the formulas whose cells and small ranges hold it,
    /// each once, and the nodes of the blocks and ranges it is in.
    /// </summary>
    private void Readers(CellKey cell, List<Node> found)
    {
        int start = found.Count;
        CellReaders(cell, found);

        // A formula that reads the cell through two of its ranges is listed once.
        if (found.Count - start > 1)
        {
            HashSet<Node> once = [];
            int write = start;
            for (int read = start; read < found.Count; read++)
            {
                if (once.Add(found[read]))
                {
                    found[write++] = found[read];
                }
            }

            found.RemoveRange(write, found.Count - write);
        }

        if (levels.Count > 0)
        {
            Blocks(cell.Sheet, rows: false, cell.Column, cell.Row, cell.Row, found);
            Blocks(cell.Sheet, rows: true, cell.Row, cell.Column, cell.Column, found);
        }

        if (broad.Count > 0 && broad.TryGetValue(cell.Sheet, out HashSet<Node>? wide))
        {
            CellAddress address = new(cell.Row, cell.Column);
            foreach (Node node in wide)
            {
                if (node.Precedents[0].Range.Contains(address))
                {
                    found.Add(node);
                }
            }
        }
    }

    /// <summary>The formulas that read the cell itself or a small range that holds it, some perhaps twice.</summary>
    private void CellReaders(CellKey cell, List<Node> found)
    {
        if (cellReaders.TryGetValue(cell.Packed, out object? direct))
        {
            Append(direct, found);
        }

        CellAddress address = new(cell.Row, cell.Column);
        if (tileReaders.TryGetValue(TileKey(cell.Sheet, cell.Row >> TileShift, cell.Column >> TileShift), out object? tiled))
        {
            // Each kind by its own type: enumerating either as a sequence would allocate.
            if (tiled is Node one)
            {
                if (one.Reads(cell.Sheet, address))
                {
                    found.Add(one);
                }
            }
            else if (tiled is List<Node> list)
            {
                foreach (Node node in list)
                {
                    if (node.Reads(cell.Sheet, address))
                    {
                        found.Add(node);
                    }
                }
            }
            else
            {
                foreach (Node node in (HashSet<Node>)tiled)
                {
                    if (node.Reads(cell.Sheet, address))
                    {
                        found.Add(node);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Adds the nodes of the blocks of a column (or, with <paramref name="rows"/>, of a row) that hold any of the cells from
    /// <paramref name="first"/> to <paramref name="last"/> along it.
    /// </summary>
    private void Blocks(int sheet, bool rows, int line, int first, int last, List<Node> found)
    {
        if (!levels.TryGetValue(LineKey(sheet, rows, line), out int mask))
        {
            return;
        }

        for (int level = 0; mask != 0; level++, mask >>= 1)
        {
            if ((mask & 1) == 0)
            {
                continue;
            }

            for (int index = first >> level; index <= last >> level; index++)
            {
                if (blocks.TryGetValue(BlockKey(sheet, rows, line, level, index), out Node? block))
                {
                    found.Add(block);
                }
            }
        }
    }

    /// <summary>Adds what reads any cell of an array formula's range but its own, each once.</summary>
    private void OutputReaders(CellKey anchor, RangeAddress output, List<Node> found)
    {
        HashSet<Node> once = [.. found];
        List<Node> one = [];
        void Take()
        {
            foreach (Node node in one)
            {
                if (once.Add(node))
                {
                    found.Add(node);
                }
            }

            one.Clear();
        }

        for (int row = output.First.Row; row <= output.Last.Row; row++)
        {
            for (int column = output.First.Column; column <= output.Last.Column; column++)
            {
                if (row != anchor.Row || column != anchor.Column)
                {
                    CellReaders(new CellKey(anchor.Sheet, row, column), one);
                    Take();
                }
            }
        }

        if (levels.Count > 0)
        {
            for (int column = output.First.Column; column <= output.Last.Column; column++)
            {
                Blocks(anchor.Sheet, rows: false, column, output.First.Row, output.Last.Row, one);
            }

            for (int row = output.First.Row; row <= output.Last.Row; row++)
            {
                Blocks(anchor.Sheet, rows: true, row, output.First.Column, output.Last.Column, one);
            }

            Take();
        }

        if (broad.TryGetValue(anchor.Sheet, out HashSet<Node>? wide))
        {
            foreach (Node node in wide)
            {
                if (node.Precedents[0].Range.Intersects(output))
                {
                    one.Add(node);
                }
            }

            Take();
        }
    }

    private static void Append(object readers, List<Node> found)
    {
        if (readers is Node one)
        {
            found.Add(one);
        }
        else
        {
            found.AddRange((IEnumerable<Node>)readers);
        }
    }

    private void IndexAll(Node node, bool add)
    {
        foreach (Precedent precedent in node.Precedents)
        {
            Index(node, precedent, add);
        }

        IndexRuntime(node, add);
    }

    // What the text names is indexed already: the entries of what a formula reads as it runs leave those alone, so that
    // taking them out takes no search for what to enter again.
    private void IndexRuntime(Node node, bool add)
    {
        foreach (Precedent precedent in node.Runtime)
        {
            Index(node, precedent, add, runtime: true);
        }
    }

    /// <summary>Whether a range the text names is entered under the tile.</summary>
    private static bool NamesTile(Node node, int sheet, int row, int column)
    {
        foreach (Precedent precedent in node.Precedents)
        {
            RangeAddress range = precedent.Range;
            if (precedent.Sheet == sheet && range.CellCount is > 1 and <= MaxTiledCells
                && row >= range.First.Row >> TileShift && row <= range.Last.Row >> TileShift
                && column >= range.First.Column >> TileShift && column <= range.Last.Column >> TileShift)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the text names exactly the range.</summary>
    private static bool Names(Node node, int sheet, RangeAddress range)
    {
        foreach (Precedent precedent in node.Precedents)
        {
            if (precedent.Sheet == sheet && precedent.Range == range)
            {
                return true;
            }
        }

        return false;
    }

    private void Index(Node node, Precedent precedent, bool add, bool runtime = false)
    {
        RangeAddress range = precedent.Range;
        if (runtime && (range.CellCount == 1 || range.CellCount > MaxTiledCells) && Names(node, precedent.Sheet, range))
        {
            return;
        }

        if (range.CellCount == 1)
        {
            Update(cellReaders, new CellKey(precedent.Sheet, range.First.Row, range.First.Column).Packed, node, add);
            return;
        }

        if (range.CellCount <= MaxTiledCells)
        {
            for (int row = range.First.Row >> TileShift; row <= range.Last.Row >> TileShift; row++)
            {
                for (int column = range.First.Column >> TileShift; column <= range.Last.Column >> TileShift; column++)
                {
                    if (!runtime || !NamesTile(node, precedent.Sheet, row, column))
                    {
                        Update(tileReaders, TileKey(precedent.Sheet, row, column), node, add);
                    }
                }
            }

            return;
        }

        (int, RangeAddress) key = (precedent.Sheet, range);
        if (ranges.TryGetValue(key, out Node? shared))
        {
            if (add)
            {
                shared.Targets!.Add(node);
            }
            else if (shared.Targets!.Remove(node) && shared.Targets.Count == 0)
            {
                ranges.Remove(key);
                Place(shared, precedent, add: false);
            }
        }
        else if (add)
        {
            shared = new Node(default, [precedent], null) { Targets = [node] };
            ranges.Add(key, shared);
            Place(shared, precedent, add: true);
        }
    }

    /// <summary>Enters a range's node where the cells of the range find it, or takes it out.</summary>
    private void Place(Node shared, Precedent precedent, bool add)
    {
        RangeAddress range = precedent.Range;
        bool rows = range.RowCount < range.ColumnCount;
        if ((rows ? range.RowCount : range.ColumnCount) > MaxBlockedLines)
        {
            if (!broad.TryGetValue(precedent.Sheet, out HashSet<Node>? wide))
            {
                broad[precedent.Sheet] = wide = [];
            }

            _ = add ? wide.Add(shared) : wide.Remove(shared);
            return;
        }

        (int firstLine, int lastLine) = rows ? (range.First.Row, range.Last.Row) : (range.First.Column, range.Last.Column);
        (int first, int last) = rows ? (range.First.Column, range.Last.Column) : (range.First.Row, range.Last.Row);
        for (int line = firstLine; line <= lastLine; line++)
        {
            // The fewest blocks of 1, 2, 4... cells, each starting at a multiple of its size, that make up the range.
            int at = first;
            while (at <= last)
            {
                int level = at == 0 ? 30 : BitOperations.TrailingZeroCount(at);
                while (at + (1L << level) - 1 > last)
                {
                    level--;
                }

                long key = BlockKey(precedent.Sheet, rows, line, level, at >> level);
                if (add)
                {
                    if (!blocks.TryGetValue(key, out Node? block))
                    {
                        blocks[key] = block = new Node(default, [], null) { Targets = [] };
                        CollectionsMarshal.GetValueRefOrAddDefault(levels, LineKey(precedent.Sheet, rows, line), out _) |= 1 << level;
                    }

                    block.Targets!.Add(shared);
                }
                else if (blocks.TryGetValue(key, out Node? block) && block.Targets!.Remove(shared) && block.Targets.Count == 0)
                {
                    blocks.Remove(key);
                }

                at += 1 << level;
            }
        }
    }

    private static long LineKey(int sheet, bool rows, int line) => ((long)sheet << 32) | (rows ? 1L << 31 : 0) | (uint)line;

    // 16 bits of sheet, 1 of direction, 20 of line, 5 of level and 20 of the block's number.
    private static long BlockKey(int sheet, bool rows, int line, int level, int index) =>
        ((long)sheet << 46) | (rows ? 1L << 45 : 0) | ((long)line << 25) | ((long)level << 20) | (uint)index;

    /// <summary>Adds a reader to an index entry, or removes it; the entry is the node alone until a second one comes.</summary>
    private static void Update(Dictionary<long, object> index, long key, Node node, bool add)
    {
        if (add)
        {
            ref object? entry = ref CollectionsMarshal.GetValueRefOrAddDefault(index, key, out bool exists);
            if (!exists || entry is null)
            {
                entry = node;
            }
            else if (entry is Node one)
            {
                if (one != node)
                {
                    entry = new List<Node>(2) { one, node };
                }
            }
            else if (entry is List<Node> list)
            {
                if (list[^1] != node)
                {
                    list.Add(node);
                }
            }
            else
            {
                ((HashSet<Node>)entry).Add(node);
            }

            return;
        }

        if (!index.TryGetValue(key, out object? current))
        {
            return;
        }

        if (current is Node single)
        {
            if (single == node)
            {
                index.Remove(key);
            }

            return;
        }

        // A long list becomes a set when something is first taken out of it: many may be, one after another.
        if (current is List<Node> { Count: > MaxListedReaders } listed)
        {
            index[key] = current = new HashSet<Node>(listed);
        }

        if (current is List<Node> readers)
        {
            readers.RemoveAll(n => n == node);
            if (readers.Count == 0)
            {
                index.Remove(key);
            }
            else if (readers.Count == 1)
            {
                index[key] = readers[0];
            }
        }
        else if (current is HashSet<Node> many && many.Remove(node) && many.Count == 0)
        {
            index.Remove(key);
        }
    }

    private static long TileKey(int sheet, int row, int column) => ((long)sheet << 32) | ((long)row << 16) | (uint)column;

    /// <summary>The stale formulas of a plan being made, numbered, and the edges from each to the formulas that read it.</summary>
    private sealed class Walk
    {
        public List<Node> Nodes { get; } = [];

        public List<int> Edges { get; } = [];

        public List<int> EdgeStart { get; } = [];

        public List<int> EdgeEnd { get; } = [];

        /// <summary>The node's number in this walk, numbering it if it has none yet.</summary>
        public int Add(Node node, int stamp)
        {
            if (node.Stamp != stamp)
            {
                node.Stamp = stamp;
                node.Number = Nodes.Count;
                Nodes.Add(node);
            }

            return node.Number;
        }
    }

    /// <summary>A formula cell and the ranges it reads; or, with <see cref="Targets"/>, a large range or a block that ranges are in.</summary>
    private sealed class Node(CellKey key, Precedent[] precedents, RangeAddress? output)
    {
        public CellKey Key { get; } = key;

        public Precedent[] Precedents { get; set; } = precedents;

        /// <summary>What the formula was seen to read as it ran, beyond what its text names.</summary>
        public Precedent[] Runtime { get; set; } = [];

        /// <summary>Whether what it reads as it runs is no longer recorded, as that would make a cycle of it.</summary>
        public bool RuntimeIgnored { get; set; }

        /// <summary>Whether it was seen to read something as it ran, in this calculation.</summary>
        public bool RuntimeSeen { get; set; }

        /// <summary>Whether it was seen to read its own cell, in this calculation.</summary>
        public bool ReadItself { get; set; }

        /// <summary>Whether a range that holds its own cell is read but for that cell.</summary>
        public bool SkipsOwnCell { get; init; }

        /// <summary>
        /// Whether the only way from this formula back to itself is a range that holds its cell and is read but for it.
        /// </summary>
        public bool ReadsRoundItself
        {
            get
            {
                if (!SkipsOwnCell || Output is { CellCount: > 1 })
                {
                    return false;
                }

                CellAddress own = new(Key.Row, Key.Column);
                foreach (Precedent precedent in Runtime)
                {
                    if (precedent.Sheet == Key.Sheet && precedent.Range.Contains(own))
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        /// <summary>For a range or a block, the nodes it leads to; null for a formula.</summary>
        public HashSet<Node>? Targets { get; init; }

        /// <summary>The range an array formula fills, its own cell included; null for an ordinary formula.</summary>
        public RangeAddress? Output { get; set; } = output;

        /// <summary>The plan this node was last numbered in, and its number there.</summary>
        public int Stamp { get; set; }

        public int Number { get; set; }

        public bool Reads(int sheet, CellAddress cell)
        {
            foreach (Precedent precedent in Precedents)
            {
                if (precedent.IsOn(sheet) && precedent.Range.Contains(cell))
                {
                    if (SkipsOwnCell && sheet == Key.Sheet && cell.Row == Key.Row && cell.Column == Key.Column)
                    {
                        break;
                    }

                    return true;
                }
            }

            foreach (Precedent precedent in Runtime)
            {
                if (precedent.Sheet == sheet && precedent.Range.Contains(cell))
                {
                    return true;
                }
            }

            return false;
        }
    }
}

/// <summary>A step of a <see cref="CalculationPlan"/>: formulas that read none of each other, or a cycle of formulas that do.</summary>
internal readonly record struct CalculationStep(CellKey[] Cells, bool Cycle);

/// <summary>The steps to calculate stale formulas in; a step reads only what earlier steps calculated.</summary>
internal sealed class CalculationPlan(List<CalculationStep> steps)
{
    public IReadOnlyList<CalculationStep> Steps { get; } = steps;

    /// <summary>How many formulas the plan calculates.</summary>
    public int Count => Steps.Sum(s => s.Cells.Length);
}
