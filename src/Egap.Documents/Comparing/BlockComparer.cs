namespace Egap.Documents.Comparing;

/// <summary>
/// The comparison itself: lines up the blocks of the two documents, pairs changed paragraphs, diffs the words of each pair
/// and builds the result on the base document's copy. "A" is always the original and "B" the revised document; the base is
/// one of them, its nodes become the result's, and content only in the other is imported.
/// </summary>
internal sealed partial class BlockComparer
{
    /// <summary>How far from the diagonal of a changed stretch paragraphs are tried as pairs, when the stretch is long.</summary>
    private const int PairBand = 64;

    /// <summary>The smallest share of common words (Dice coefficient) for two changed paragraphs to be compared word by word.</summary>
    private const double PairThreshold = 0.5;

    /// <summary>The fewest words a run of moved paragraphs has, so a short line that repeats is not taken for a move.</summary>
    private const int MoveWords = 6;

    private readonly Document result;
    private readonly bool baseIsRevised;
    private readonly List<DocumentCompareWarning> warnings;
    private readonly TokenTable table;
    private readonly Revision insertion;
    private readonly Revision deletion;
    private readonly string author;
    private readonly DateTimeOffset? date;
    private readonly Stack<List<(int Start, int End, Run? A, Run? B)>> sparePieces = [];
    private readonly Stack<List<Inline>> spareInlines = [];
    private readonly Stack<List<DiffStep>> spareScripts = [];
    private readonly Dictionary<Paragraph, ParagraphTokens> tokens = [];
    private readonly Dictionary<Node, int[]> wordSets = [];
    private readonly List<int> words = [];
    private readonly List<DocumentChange> changes = [];
    private readonly List<Action> marks = [];
    private readonly DocumentCompareOptions options;
    private readonly bool formatting;
    private readonly List<Move> moves = [];

    // One clone context for all copies of runs that bring no style or format revision into the result: such a copy leaves
    // nothing in its context, so a context of its own would be the same.
    private readonly CloneContext runCopies;

    // Each paragraph of the non-base document and the result's paragraph that holds its text, for placing comments.
    private readonly Dictionary<Paragraph, Paragraph>? placed;
    private int insertedWords;
    private int deletedWords;
    private int paragraphsTouched;
    private int movedWords;
    private int formattingChanges;
    private bool limitReached;
    private int notTracked;

    public BlockComparer(Document result, bool baseIsRevised, DocumentCompareOptions options, bool formatting, bool acrossFormats, List<DocumentCompareWarning> warnings)
    {
        this.formatting = formatting;
        this.result = result;
        this.baseIsRevised = baseIsRevised;
        this.warnings = warnings;
        table = new TokenTable(options.Granularity == CompareGranularity.Character, !options.CaseChanges, !options.Whitespace, options.Fields, acrossFormats);
        this.options = options;
        moveWork = options.MoveWorkLimit;
        placed = options.Comments && !baseIsRevised ? [] : null;
        insertion = new Revision(RevisionKind.Insertion, options.Author, options.Date);
        deletion = new Revision(RevisionKind.Deletion, options.Author, options.Date);
        author = options.Author;
        date = options.Date;
        runCopies = new CloneContext(result);
    }

    /// <summary>A copy of <paramref name="run"/> (of either document) in the result, as <see cref="Document.Import{T}(T, bool)"/> makes it.</summary>
    private Run CopyRun(Run run)
    {
        bool sameContext = (run.Style is null || run.Style.Document == result) && run.FormatRevision is null;
        return (Run)run.CloneInto(sameContext ? runCopies : new CloneContext(result), deep: true);
    }

    /// <summary>A run of moved paragraphs: its two revisions, its change once one side is placed, and its text.</summary>
    private sealed class Move(Revision from, Revision to)
    {
        public Revision From => from;

        public Revision To => to;

        public int Change { get; set; } = -1;

        public List<TrackedChange> Tracked { get; } = [];

        public System.Text.StringBuilder Text { get; } = new();
    }

    /// <summary>
    /// Compares the main text: section by section when both documents have as many sections, else every section's body as
    /// one run of blocks. Puts the result's blocks in place.
    /// </summary>
    public void CompareBodies(Document a, Document b)
    {
        if (a.Sections.Count == b.Sections.Count)
        {
            for (int k = 0; k < a.Sections.Count; k++)
            {
                CompareContainer(a.Sections[k].Body.Blocks, b.Sections[k].Body.Blocks, result.Sections[k].Body.Blocks);
            }

            return;
        }

        warnings.Add(new DocumentCompareWarning(
            DocumentCompareWarningKind.SectionsDiffer, $"The original has {a.Sections.Count} sections and the revised document {b.Sections.Count}; the result keeps the base document's, and tracks the other's breaks that end text only there."));
        CompareSectionsDiffer(a, b);
    }

    /// <summary>The comparison's result.</summary>
    public DocumentComparison Finish()
    {
        foreach (Action mark in marks)
        {
            mark();
        }

        KeepSectionBreaks();
        if (options.Moves)
        {
            FindTextMoves();
        }

        PlaceComments();

        foreach (Move move in moves.Where(m => m.Change >= 0))
        {
            string text = move.Text.ToString().TrimEnd(ControlChar.ParagraphBreak);
            (changes[move.Change].OldText, changes[move.Change].NewText) = (text, text);
        }

        if (limitReached)
        {
            warnings.Add(new DocumentCompareWarning(
                DocumentCompareWarningKind.EditLimitReached, "The documents differ so much that some text was marked as deleted and inserted whole."));
        }

        if (notTracked > 0)
        {
            warnings.Add(new DocumentCompareWarning(
                DocumentCompareWarningKind.ContentNotTracked, "Content that cannot be marked as a tracked change was kept as in the base document.", notTracked));
        }

        List<DocumentChange> list = InDocumentOrder();
        foreach (DocumentChange change in list)
        {
            Node anchor = change.Anchor;
            change.InStory(anchor as Story ?? anchor.GetAncestor<Story>() ?? result.Sections[0].Body);
        }

        DocumentCompareStatistics statistics = new()
        {
            InsertedWords = insertedWords,
            DeletedWords = deletedWords,
            MovedWords = movedWords,
            FormattingChanges = formattingChanges,
            ParagraphsTouched = paragraphsTouched,
        };
        return new DocumentComparison(result, list, statistics, warnings);
    }

    /// <summary>
    /// The changes to list: those moved text left empty go, and when moved text added changes at the end, all are put in
    /// document order by their first tracked change's paragraph. The changes are found in document order, so without moved
    /// text the list is the one they were found in.
    /// </summary>
    private List<DocumentChange> InDocumentOrder()
    {
        List<DocumentChange> kept = removedChanges.Count == 0 ? changes : [.. changes.Where((_, i) => !removedChanges.Contains(i))];
        if (!sortChanges)
        {
            return kept;
        }

        // Where each change's paragraph is among the result's paragraphs; only those paragraphs are kept.
        Paragraph?[] paragraphs = new Paragraph?[kept.Count];
        Dictionary<Paragraph, int> order = [];
        for (int c = 0; c < kept.Count; c++)
        {
            DocumentChange change = kept[c];
            Node node = change.Tracked.Count > 0 ? change.Tracked[0].Node : change.Anchor;
            paragraphs[c] = node as Paragraph ?? node.GetAncestor<Paragraph>();
            if (paragraphs[c] is { } paragraph)
            {
                order[paragraph] = -1;
            }
        }

        int index = 0;
        foreach (Paragraph paragraph in result.Descendants<Paragraph>())
        {
            if (order.ContainsKey(paragraph))
            {
                order[paragraph] = index;
            }

            index++;
        }

        List<(DocumentChange Change, int Key)> keyed = new(kept.Count);
        int last = -1;
        for (int c = 0; c < kept.Count; c++)
        {
            if (paragraphs[c] is { } paragraph && order[paragraph] is int key and >= 0)
            {
                last = key;
            }

            keyed.Add((kept[c], last));
        }

        return [.. keyed.OrderBy(x => x.Key).Select(x => x.Change)];
    }

    private static List<(Block, Body)> Flatten(Document document)
    {
        List<(Block, Body)> blocks = [];
        foreach (Section section in document.Sections)
        {
            foreach (Block block in section.Body.Blocks)
            {
                blocks.Add((block, section.Body));
            }
        }

        return blocks;
    }

    private static void Replace<T>(NodeCollection<T> collection, List<T> items)
        where T : Node
    {
        if (collection.Count == items.Count && items.Select((item, i) => ReferenceEquals(collection[i], item)).All(same => same))
        {
            return;
        }

        collection.Clear();
        collection.EnsureCapacity(items.Count);
        foreach (T item in items)
        {
            collection.Add(item);
        }
    }

    // ---- Blocks ----

    /// <summary>
    /// Lines up two runs of blocks and sends the result's blocks, in order, to <paramref name="emit"/> (with whether each is a
    /// base node).
    /// </summary>
    private void CompareBlocks(IReadOnlyList<Block> a, IReadOnlyList<Block> b, Action<Block, bool> emit)
    {
        ulong[] keysA = [.. a.Select(Key)], keysB = [.. b.Select(Key)];
        List<DiffStep> script = SequenceDiff.Diff<ulong>(keysA, keysB, out bool limit);
        limitReached |= limit;
        (int[] MovesA, int[] MovesB)? found = options.Moves ? FindMoves(a, b, keysA, keysB, script) : null;
        int i = 0, j = 0;
        for (int s = 0; s < script.Count; s++)
        {
            DiffStep step = script[s];
            if (step.Operation == DiffOperation.Equal)
            {
                for (int k = 0; k < step.Count; k++)
                {
                    if (formatting || table.AcrossFormats)
                    {
                        // Across formats too: a field on one side may equal plain text on the other, and its frame is tracked.
                        CompareFormatting(a[i + k], b[j + k]);
                    }
                    else if (options.Notes || options.TextBoxes)
                    {
                        CompareStories(a[i + k], b[j + k]);
                    }

                    Placed(baseIsRevised ? a[i + k] : b[j + k], baseIsRevised ? b[j + k] : a[i + k]);
                    emit(baseIsRevised ? b[j + k] : a[i + k], true);
                }

                i += step.Count;
                j += step.Count;
                continue;
            }

            int deleted = 0, inserted = 0;
            if (step.Operation == DiffOperation.Delete)
            {
                deleted = step.Count;
                if (s + 1 < script.Count && script[s + 1].Operation == DiffOperation.Insert)
                {
                    inserted = script[++s].Count;
                }
            }
            else
            {
                inserted = step.Count;
            }

            if (found is var (movesA, movesB))
            {
                CompareStretch(a, i, deleted, movesA, b, j, inserted, movesB, emit);
            }
            else
            {
                CompareStretch([.. a.Skip(i).Take(deleted)], [.. b.Skip(j).Take(inserted)], emit);
            }

            i += deleted;
            j += inserted;
        }
    }

    /// <summary>
    /// Finds moved paragraphs: runs of deleted paragraphs that come back, in the same order, among the inserted ones. Returns,
    /// for each block of each side, the number of its move (counting from 1) or 0; null when there is none.
    /// </summary>
    private (int[] MovesA, int[] MovesB)? FindMoves(IReadOnlyList<Block> a, IReadOnlyList<Block> b, ulong[] keysA, ulong[] keysB, List<DiffStep> script)
    {
        bool[] deleted = new bool[a.Count], inserted = new bool[b.Count];
        int i = 0, j = 0;
        foreach (DiffStep step in script)
        {
            switch (step.Operation)
            {
                case DiffOperation.Equal:
                    i += step.Count;
                    j += step.Count;
                    break;
                case DiffOperation.Delete:
                    deleted.AsSpan(i, step.Count).Fill(true);
                    i += step.Count;
                    break;
                default:
                    inserted.AsSpan(j, step.Count).Fill(true);
                    j += step.Count;
                    break;
            }
        }

        Dictionary<ulong, List<int>> where = [];
        for (int y = 0; y < b.Count; y++)
        {
            if (inserted[y] && b[y] is Paragraph)
            {
                if (!where.TryGetValue(keysB[y], out List<int>? list))
                {
                    where[keysB[y]] = list = [];
                }

                list.Add(y);
            }
        }

        if (where.Count == 0)
        {
            return null;
        }

        // The words from a deleted paragraph to the end of its run of deleted paragraphs, as far as a move needs: where there
        // are too few, no run from there is one. Counted only for paragraphs that have a candidate, each once; -1 before.
        int[]? reach = null;

        moveWork += 16L * (a.Count + b.Count);
        int[] movesA = new int[a.Count], movesB = new int[b.Count];
        bool any = false;
        for (int x = 0; x < a.Count && moveWork > 0; x++)
        {
            if (!deleted[x] || movesA[x] != 0 || a[x] is not Paragraph || !where.TryGetValue(keysA[x], out List<int>? candidates) || Reach(x) < MoveWords)
            {
                continue;
            }

            int best = 0, bestAt = -1, tried = 0;
            foreach (int y in candidates)
            {
                if (movesB[y] != 0)
                {
                    moveWork--;
                    continue;
                }

                int n = 0;
                while (x + n < a.Count && y + n < b.Count && deleted[x + n] && inserted[y + n] && movesA[x + n] == 0 && movesB[y + n] == 0
                    && a[x + n] is Paragraph && keysA[x + n] == keysB[y + n])
                {
                    n++;
                }

                moveWork -= n + 1;
                if (n > best)
                {
                    (best, bestAt) = (n, y);
                }

                if (++tried == MostMoveCandidates || moveWork <= 0)
                {
                    break;
                }
            }

            int moved = 0;
            for (int k = x; k < x + best && moved < MoveWords; k++)
            {
                moved += CountWords((Paragraph)a[k]);
            }

            if (moved < MoveWords)
            {
                continue;
            }

            string name = "move" + (moves.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            moves.Add(new Move(
                new Revision(RevisionKind.MoveFrom, author, date) { MoveName = name },
                new Revision(RevisionKind.MoveTo, author, date) { MoveName = name }));
            for (int k = 0; k < best; k++)
            {
                movesA[x + k] = movesB[bestAt + k] = moves.Count;
            }

            any = true;
            x += best - 1;
        }

        limitReached |= moveWork <= 0;
        return any ? (movesA, movesB) : null;

        int Reach(int from)
        {
            if (reach is null)
            {
                reach = new int[a.Count];
                Array.Fill(reach, -1);
            }

            int end = from;
            while (end < a.Count && reach[end] < 0 && deleted[end] && a[end] is Paragraph)
            {
                end++;
            }

            int words = end < a.Count && reach[end] > 0 ? reach[end] : 0;
            for (int k = end - 1; k >= from; k--)
            {
                reach[k] = words = Math.Min(MoveWords, words + CountWords((Paragraph)a[k]));
            }

            return reach[from];
        }
    }

    /// <summary>
    /// A changed stretch with moved paragraphs in it: the moved ones are marked as moved where they stand, and the rest of
    /// both sides is compared as one stretch, so a paragraph still pairs with its edited copy across a paragraph moved in
    /// between. Each document's blocks keep their order.
    /// </summary>
    private void CompareStretch(IReadOnlyList<Block> a, int i, int deleted, int[] movesA, IReadOnlyList<Block> b, int j, int inserted, int[] movesB, Action<Block, bool> emit)
    {
        int endA = i + deleted, endB = j + inserted;
        List<int> atA = [.. Enumerable.Range(i, deleted).Where(k => movesA[k] == 0)];
        List<int> atB = [.. Enumerable.Range(j, inserted).Where(k => movesB[k] == 0)];
        List<Block> restA = [.. atA.Select(k => a[k])], restB = [.. atB.Select(k => b[k])];
        int x = i, y = j, ra = 0, rb = 0;
        foreach (Group group in Groups(restA, restB).Append(new Group(restA.Count, 0, restB.Count, 0)))
        {
            // A group whose blocks a move parts is not taken as one: its blocks go one by one.
            bool whole = group.CountA > 0 && atA[group.A + group.CountA - 1] - atA[group.A] == group.CountA - 1
                && atB[group.B + group.CountB - 1] - atB[group.B] == group.CountB - 1;
            int toA = whole ? group.A : group.A + group.CountA, toB = whole ? group.B : group.B + group.CountB;
            for (; ra < toA; ra++)
            {
                MovedA(atA[ra]);
                Whole(a[x], fromA: true, emit);
                Forget(a[x++]);
            }

            for (; rb < toB; rb++)
            {
                MovedB(atB[rb]);
                Whole(b[y], fromA: false, emit);
                Forget(b[y++]);
            }

            if (!whole)
            {
                continue;
            }

            MovedA(atA[group.A]);
            MovedB(atB[group.B]);
            if (group.CountA == 1 && group.CountB == 1)
            {
                Paired(a[x], b[y], emit);
                Forget(a[x]);
                Forget(b[y]);
            }
            else
            {
                SplitOrJoin([.. restA.GetRange(group.A, group.CountA).Cast<Paragraph>()], [.. restB.GetRange(group.B, group.CountB).Cast<Paragraph>()], emit);
            }

            (ra, rb) = (group.A + group.CountA, group.B + group.CountB);
            (x, y) = (x + group.CountA, y + group.CountB);
        }

        MovedA(endA);
        MovedB(endB);

        // The moved blocks of each side up to (not including) the given one.
        void MovedA(int until)
        {
            for (; x < until; x++)
            {
                Whole(a[x], fromA: true, emit, moves[movesA[x] - 1]);
                Forget(a[x]);
            }
        }

        void MovedB(int until)
        {
            for (; y < until; y++)
            {
                Whole(b[y], fromA: false, emit, moves[movesB[y] - 1]);
                Forget(b[y]);
            }
        }
    }

    /// <summary>
    /// A changed stretch: blocks only in A and blocks only in B, paired where they are alike, and a paragraph with the adjacent
    /// paragraphs it was split into or joined from.
    /// </summary>
    private void CompareStretch(List<Block> a, List<Block> b, Action<Block, bool> emit)
    {
        List<Group> groups = Groups(a, b);
        int i = 0, j = 0;
        foreach (Group group in groups.Append(new Group(a.Count, 0, b.Count, 0)))
        {
            for (; i < group.A; i++)
            {
                Whole(a[i], fromA: true, emit);
                Forget(a[i]);
            }

            for (; j < group.B; j++)
            {
                Whole(b[j], fromA: false, emit);
                Forget(b[j]);
            }

            if (group.A < a.Count)
            {
                if (group.CountA == 1 && group.CountB == 1)
                {
                    Paired(a[group.A], b[group.B], emit);
                    Forget(a[group.A]);
                    Forget(b[group.B]);
                }
                else
                {
                    SplitOrJoin([.. a.GetRange(group.A, group.CountA).Cast<Paragraph>()], [.. b.GetRange(group.B, group.CountB).Cast<Paragraph>()], emit);
                }

                i = group.A + group.CountA;
                j = group.B + group.CountB;
            }
        }
    }

    /// <summary>
    /// Drops what was kept of a block's paragraphs (their tokens, characters' runs and word sets) once the block is written,
    /// as nothing asks for them again.
    /// </summary>
    private void Forget(Block block)
    {
        if (block is Paragraph paragraph)
        {
            Forget(paragraph);
            return;
        }

        if (block is Table or ContentControl or FlexContainer or GridContainer)
        {
            wordSets.Remove(block);
            foreach (Paragraph inner in block.Descendants<Paragraph>())
            {
                Forget(inner);
            }
        }
    }

    private void Forget(Paragraph paragraph)
    {
        tokens.Remove(paragraph);
        wordSets.Remove(paragraph);
    }

    /// <summary>Pairs items of two changed stretches whose score reaches the threshold, best pairs first, keeping their order.</summary>
    private static List<(int A, int B)> Pair<T>(List<T> a, List<T> b, Func<T, T, double> score)
    {
        List<(double Score, int A, int B)> candidates = [];
        bool band = (long)a.Count * b.Count > (long)PairBand * PairBand * 4;
        for (int i = 0; i < a.Count; i++)
        {
            int from = 0, to = b.Count;
            if (band)
            {
                int center = (int)((long)i * b.Count / Math.Max(1, a.Count));
                from = Math.Max(0, center - PairBand);
                to = Math.Min(b.Count, center + PairBand + 1);
            }

            for (int j = from; j < to; j++)
            {
                double value = score(a[i], b[j]);
                if (value >= PairThreshold)
                {
                    candidates.Add((value, i, j));
                }
            }
        }

        candidates.Sort((x, y) => x.Score != y.Score ? y.Score.CompareTo(x.Score) : x.A != y.A ? x.A.CompareTo(y.A) : x.B.CompareTo(y.B));
        List<(int A, int B)> pairs = [];
        bool[] usedB = new bool[b.Count];
        foreach ((_, int ca, int cb) in candidates)
        {
            int at = pairs.BinarySearch((ca, -1), ByA);
            if (at >= 0 || usedB[cb])
            {
                continue;
            }

            at = ~at;
            if ((at > 0 && pairs[at - 1].B >= cb) || (at < pairs.Count && pairs[at].B <= cb))
            {
                continue;
            }

            pairs.Insert(at, (ca, cb));
            usedB[cb] = true;
        }

        return pairs;
    }

    // Orders pairs by their item of A.
    private static readonly Comparer<(int A, int B)> ByA = Comparer<(int A, int B)>.Create((x, y) => x.A.CompareTo(y.A));

    private double Score(Block a, Block b)
    {
        return (a, b) switch
        {
            (Paragraph pa, Paragraph pb) => Dice(WordSet(pa), WordSet(pb)),
            (Table ta, Table tb) => 0.5 + (0.5 * Dice(WordSet(ta), WordSet(tb))),
            (ContentControl ca, ContentControl cb) => 0.5 + (0.5 * Dice(WordSet(ca), WordSet(cb))),
            (FlexContainer fa, FlexContainer fb) when fa.Items.Count == fb.Items.Count => 0.5 + (0.5 * Dice(WordSet(fa), WordSet(fb))),
            (GridContainer ga, GridContainer gb) when ga.Items.Count == gb.Items.Count => 0.5 + (0.5 * Dice(WordSet(ga), WordSet(gb))),
            _ => 0,
        };
    }

    /// <summary>
    /// A block that is only in one document: marked deleted (from A) or inserted (from B) as a whole, or as the source or
    /// destination of <paramref name="move"/>.
    /// </summary>
    private void Whole(Block block, bool fromA, Action<Block, bool> emit, Move? move = null)
    {
        bool isBase = fromA != baseIsRevised;
        Revision revision = move is null ? (fromA ? deletion : insertion) : (fromA ? move.From : move.To);
        if (block is not (Paragraph or Table))
        {
            // A container or kept island has no tracked form of its own; the base's stays, the other's is left out.
            notTracked++;
            if (isBase)
            {
                emit(block, true);
            }

            return;
        }

        Block node = isBase ? block : Import(block);
        if (!isBase)
        {
            Placed(block, node);
        }

        wholes?.Add(node);

        List<TrackedChange> tracked = [];
        int words = 0, paragraphs = 0;
        if (node is Table tableNode)
        {
            foreach (Row row in tableNode.Rows)
            {
                tracked.Add(new TrackedChange(row, TrackedChangeTarget.Row));
            }
        }

        foreach (Paragraph paragraph in node is Paragraph p ? [p] : node.Descendants<Paragraph>())
        {
            words += CountWords(paragraph);
            paragraphs++;
            foreach (Inline inline in paragraph.Inlines)
            {
                tracked.Add(new TrackedChange(inline, TrackedChangeTarget.Node));
                if (node is Paragraph && inline is Footnote note && options.Notes)
                {
                    tracked.AddRange(NoteInlines(note).Select(x => new TrackedChange(x, TrackedChangeTarget.Node)));
                }
            }

            if (node is Paragraph)
            {
                tracked.Add(new TrackedChange(paragraph, TrackedChangeTarget.ParagraphMark));
            }
        }

        // The revisions go on once the block is in the result's tree, so the change counts as an edit of the paragraphs and
        // tables it touches (writers keep the markup they read only for nodes that were not edited).
        marks.Add(() =>
        {
            foreach (TrackedChange change in tracked)
            {
                switch (change.Node)
                {
                    case Row row:
                        row.Revision = revision;
                        break;
                    case Paragraph paragraph:
                        paragraph.MarkRevision = revision;
                        break;
                    case Inline inline:
                        inline.Revision = revision;
                        break;
                }
            }
        });

        string text = node is Paragraph para ? TextOf(para) : node.GetText().TrimEnd(ControlChar.ParagraphBreak);
        if (move is not null)
        {
            // One change for the whole move, both sides; its text is the source's.
            if (move.Change < 0)
            {
                move.Change = changes.Count;
                changes.Add(new DocumentChange(CompareChangeKind.Moved, "", "", node, move.Tracked));
            }

            move.Tracked.AddRange(tracked);
            if (fromA)
            {
                move.Text.Append(text);
                movedWords += words;
            }

            paragraphsTouched += paragraphs;
            emit(node, isBase);
            return;
        }

        changes.Add(new DocumentChange(fromA ? CompareChangeKind.Deleted : CompareChangeKind.Inserted, fromA ? text : "", fromA ? "" : text, node, tracked));
        if (fromA)
        {
            deletedWords += words;
        }
        else
        {
            insertedWords += words;
        }

        paragraphsTouched += paragraphs;
        emit(node, isBase);
    }

    /// <summary>Two blocks paired as one changed block: paragraphs diffed word by word, containers compared inside.</summary>
    private void Paired(Block a, Block b, Action<Block, bool> emit)
    {
        Block node = baseIsRevised ? b : a;
        Placed(baseIsRevised ? a : b, node);
        switch (a, b)
        {
            case (Table ta, Table tb) when !CompareTable(ta, tb, (Table)node):
                // No row in common: the original table goes and the revised one comes, whole.
                Whole(a, fromA: true, emit);
                Whole(b, fromA: false, emit);
                return;
            case (Paragraph pa, Paragraph pb):
                MergeParagraph(Tokens(pa), Tokens(pb));
                break;
            case (ContentControl ca, ContentControl cb):
                CompareContainer(ca.Blocks, cb.Blocks, ((ContentControl)node).Blocks);
                break;
            case (FlexContainer fa, FlexContainer fb):
                for (int k = 0; k < fa.Items.Count; k++)
                {
                    CompareContainer(fa.Items[k].Blocks, fb.Items[k].Blocks, ((FlexContainer)node).Items[k].Blocks);
                }

                break;
            case (GridContainer ga, GridContainer gb):
                for (int k = 0; k < ga.Items.Count; k++)
                {
                    CompareContainer(ga.Items[k].Blocks, gb.Items[k].Blocks, ((GridContainer)node).Items[k].Blocks);
                }

                break;
        }

        emit(node, true);
    }

    /// <summary>
    /// Compares two tables row by row into <paramref name="target"/> (the base's): rows with the same content stay, rows that
    /// changed are paired (same number of cells) and compared cell by cell as stories, nested tables in turn, and the rest
    /// are marked inserted or deleted. Returns false, changing nothing, when no row stays or pairs.
    /// </summary>
    private bool CompareTable(Table a, Table b, Table target)
    {
        List<Row> rowsA = [.. a.Rows], rowsB = [.. b.Rows];
        ulong[] keysA = [.. rowsA.Select(Key)], keysB = [.. rowsB.Select(Key)];
        List<DiffStep> script = SequenceDiff.Diff<ulong>(keysA, keysB, out bool limit);

        // Plan first, so a table with nothing in common is left to the caller untouched.
        List<(Row? A, Row? B)> plan = [];
        int i = 0, j = 0, kept = 0;
        for (int s = 0; s < script.Count; s++)
        {
            DiffStep step = script[s];
            if (step.Operation == DiffOperation.Equal)
            {
                for (int k = 0; k < step.Count; k++)
                {
                    plan.Add((rowsA[i + k], rowsB[j + k]));
                }

                kept += step.Count;
                i += step.Count;
                j += step.Count;
                continue;
            }

            int deleted = 0, inserted = 0;
            if (step.Operation == DiffOperation.Delete)
            {
                deleted = step.Count;
                if (s + 1 < script.Count && script[s + 1].Operation == DiffOperation.Insert)
                {
                    inserted = script[++s].Count;
                }
            }
            else
            {
                inserted = step.Count;
            }

            List<Row> stretchA = rowsA.GetRange(i, deleted), stretchB = rowsB.GetRange(j, inserted);
            List<(int A, int B)> pairs;
            if (deleted == inserted && stretchA.Zip(stretchB).All(p => p.First.Cells.Count == p.Second.Cells.Count))
            {
                // As many rows on both sides, cell for cell alike in shape: each row was edited where it stands.
                pairs = [.. Enumerable.Range(0, deleted).Select(k => (k, k))];
            }
            else
            {
                pairs = Pair(stretchA, stretchB, (x, y) => x.Cells.Count == y.Cells.Count ? Dice(WordSet(x), WordSet(y)) : 0);
                foreach (Row row in stretchA.Concat(stretchB))
                {
                    wordSets.Remove(row);
                }
            }

            int pi = 0, pj = 0;
            foreach ((int pa, int pb) in pairs.Append((deleted, inserted)))
            {
                for (; pi < pa; pi++)
                {
                    plan.Add((stretchA[pi], null));
                }

                for (; pj < pb; pj++)
                {
                    plan.Add((null, stretchB[pj]));
                }

                if (pa < deleted)
                {
                    plan.Add((stretchA[pa], stretchB[pb]));
                    kept++;
                    pi = pa + 1;
                    pj = pb + 1;
                }
            }

            i += deleted;
            j += inserted;
        }

        if (kept == 0)
        {
            return false;
        }

        limitReached |= limit;
        List<Row> output = [];
        foreach ((Row? rowA, Row? rowB) in plan)
        {
            if (rowA is not null && rowB is not null)
            {
                Row node = baseIsRevised ? rowB : rowA;
                for (int k = 0; k < node.Cells.Count; k++)
                {
                    CompareContainer(rowA.Cells[k].Blocks, rowB.Cells[k].Blocks, node.Cells[k].Blocks);
                }

                output.Add(node);
            }
            else
            {
                output.Add(WholeRow(rowA ?? rowB!, fromA: rowA is not null));
            }
        }

        Replace(target.Rows, output);
        return true;
    }

    /// <summary>A row only in one document: marked deleted (from A) or inserted (from B), with its text.</summary>
    private Row WholeRow(Row row, bool fromA)
    {
        bool isBase = fromA != baseIsRevised;
        Revision revision = fromA ? deletion : insertion;
        Row node = isBase ? row : Import(row);
        List<TrackedChange> tracked = [new TrackedChange(node, TrackedChangeTarget.Row)];
        int words = 0;
        foreach (Paragraph paragraph in node.Descendants<Paragraph>())
        {
            words += CountWords(paragraph);
            paragraphsTouched++;
            foreach (Inline inline in paragraph.Inlines)
            {
                tracked.Add(new TrackedChange(inline, TrackedChangeTarget.Node));
            }
        }

        marks.Add(() =>
        {
            foreach (TrackedChange change in tracked)
            {
                if (change.Node is Row r)
                {
                    r.Revision = revision;
                }
                else
                {
                    ((Inline)change.Node).Revision = revision;
                }
            }
        });

        string text = string.Join("\t", node.Cells.Select(c => c.GetText().TrimEnd(ControlChar.ParagraphBreak)));
        changes.Add(new DocumentChange(fromA ? CompareChangeKind.Deleted : CompareChangeKind.Inserted, fromA ? text : "", fromA ? "" : text, node, tracked));
        if (fromA)
        {
            deletedWords += words;
        }
        else
        {
            insertedWords += words;
        }

        return node;
    }

    private void CompareContainer(IEnumerable<Block> a, IEnumerable<Block> b, NodeCollection<Block> target)
    {
        List<Block> list = [];
        CompareBlocks([.. a], [.. b], (block, _) => list.Add(block));
        Replace(target, list);
    }

    /// <summary>A copy of a block of the other document for the result, without bookmarks, comments and other marks.</summary>
    private T Import<T>(T node)
        where T : Node
    {
        T copy = result.Import(node);
        foreach (Inline mark in copy.Descendants<Inline>().Where(IsMarker).ToList())
        {
            mark.Remove();
        }

        if (placed is not null)
        {
            foreach ((Paragraph from, Paragraph to) in ParagraphsOf(node).Zip(ParagraphsOf(copy)))
            {
                placed[from] = to;
            }
        }

        return copy;
    }

    private static IEnumerable<Paragraph> ParagraphsOf(Node node)
    {
        // Comments are left out of imported copies, so their paragraphs are too.
        IEnumerable<Paragraph> all = node is Paragraph paragraph ? [paragraph, .. paragraph.Descendants<Paragraph>()] : node.Descendants<Paragraph>();
        return all.Where(p => p.GetAncestor<Comment>() is null);
    }

    private static bool IsMarker(Inline inline)
    {
        return inline is BookmarkStart or BookmarkEnd or CommentRangeStart or CommentRangeEnd or EditableRangeStart or EditableRangeEnd or Comment;
    }

    // ---- Words ----

    /// <summary>
    /// Rebuilds the base paragraph of a pair from the word diff: equal tokens from the base, tokens only in the original
    /// marked deleted and tokens only in the revised document marked inserted, each taken from its own document.
    /// </summary>
    private void MergeParagraph(ParagraphTokens a, ParagraphTokens b)
    {
        // The script and output lists are taken from the spares and given back at the end; comparing atoms' stories can come
        // back here while they are in use.
        List<DiffStep> script = spareScripts.TryPop(out List<DiffStep>? spareScript) ? spareScript : [];
        SequenceDiff.Diff<int>(a.Ids, b.Ids, script, out bool limit);
        limitReached |= limit;
        ParagraphTokens baseTokens = baseIsRevised ? b : a;
        placed?.TryAdd(b.Paragraph, a.Paragraph);
        Emitter fromA = new(this, a, isBase: !baseIsRevised), fromB = new(this, b, isBase: baseIsRevised);
        List<Inline> output = spareInlines.TryPop(out List<Inline>? spareOutput) ? spareOutput : [];
        int i = 0, j = 0;
        bool touched = false;
        for (int s = 0; s < script.Count; s++)
        {
            DiffStep step = script[s];
            if (step.Operation == DiffOperation.Equal)
            {
                int run = 0;
                for (int k = 0; k <= step.Count; k++)
                {
                    bool? fieldInA = k < step.Count ? FieldAgainstText(a, i + k, b, j + k) : null;
                    if (k < step.Count && fieldInA is null)
                    {
                        continue;
                    }

                    if (k > run)
                    {
                        touched |= EmitEqual(a, b, i + run, j + run, k - run, baseIsRevised ? fromB : fromA, output);
                    }

                    if (fieldInA is bool inA)
                    {
                        EmitFieldFrame(a, i + k, b, j + k, inA, baseIsRevised ? fromB : fromA, output);
                        touched = true;
                    }

                    run = k + 1;
                }

                i += step.Count;
                j += step.Count;
                continue;
            }

            touched = true;

            int deleted = 0, inserted = 0;
            if (step.Operation == DiffOperation.Delete)
            {
                deleted = step.Count;
                if (s + 1 < script.Count && script[s + 1].Operation == DiffOperation.Insert)
                {
                    inserted = script[++s].Count;
                }
            }
            else
            {
                inserted = step.Count;
            }

            List<TrackedChange> tracked = [];
            fromA.Emit(a.Starts[i], a.Starts[i + deleted], deletion, output, tracked);
            fromB.Emit(b.Starts[j], b.Starts[j + inserted], insertion, output, tracked);
            deletedWords += CountWords(a, i, i + deleted);
            insertedWords += CountWords(b, j, j + inserted);
            CompareChangeKind kind = deleted == 0 ? CompareChangeKind.Inserted : inserted == 0 ? CompareChangeKind.Deleted : CompareChangeKind.Replaced;
            changes.Add(new DocumentChange(kind, a.TextOf(i, i + deleted), b.TextOf(j, j + inserted), baseTokens.Paragraph, tracked));
            i += deleted;
            j += inserted;
        }

        (baseIsRevised ? fromB : fromA).Emit(baseTokens.Text.Length, baseTokens.Text.Length, null, output, null);
        touched |= CompareParagraphFormat(a.Paragraph, b.Paragraph);
        if (touched)
        {
            paragraphsTouched++;
        }

        Replace(baseTokens.Paragraph.Inlines, output);
        Forget(a.Paragraph);
        Forget(b.Paragraph);
        script.Clear();
        spareScripts.Push(script);
        output.Clear();
        spareInlines.Push(output);
    }

    /// <summary>
    /// Whether token <paramref name="i"/> of <paramref name="a"/> and <paramref name="j"/> of <paramref name="b"/>, equal, are
    /// a field on one side and plain text on the other (across formats): true when the field is the original's, false when it
    /// is the revised document's, null otherwise.
    /// </summary>
    private bool? FieldAgainstText(ParagraphTokens a, int i, ParagraphTokens b, int j)
    {
        if (!table.AcrossFormats)
        {
            return null;
        }

        bool fieldA = FieldAt(a, i) is not null, fieldB = FieldAt(b, j) is not null;
        return fieldA == fieldB ? null : fieldA;
    }

    /// <summary>The whole field that token <paramref name="token"/> stands for, if it is one.</summary>
    private static ParagraphPiece? FieldAt(ParagraphTokens tokens, int token)
    {
        int at = tokens.Starts[token];
        if (tokens.Text[at] != ParagraphTokens.AtomChar)
        {
            return null;
        }

        return PieceAt(tokens, at) is { First: FieldStart } piece ? piece : null;
    }

    /// <summary>
    /// A field on one side whose shown word is plain text on the other: the shown word stays, and the field's frame (its
    /// start, code, separator and end) is tracked as deleted (the original's field) or inserted (the revised document's), so
    /// rejecting or accepting brings the field back as it was.
    /// </summary>
    private void EmitFieldFrame(ParagraphTokens a, int i, ParagraphTokens b, int j, bool fieldInA, Emitter emitter, List<Inline> output)
    {
        Revision revision = fieldInA ? deletion : insertion;
        bool fieldInBase = fieldInA != baseIsRevised;
        ParagraphTokens fieldSide = fieldInA ? a : b, baseSide = baseIsRevised ? b : a;
        int fieldToken = fieldInA ? i : j, baseToken = baseIsRevised ? j : i;
        ParagraphPiece field = FieldAt(fieldSide, fieldToken)!.Value;
        List<TrackedChange> tracked = [];
        List<Inline> inlines = [.. ParagraphTokens.InlinesOf(field)];
        int resultStart = 0;
        for (int depth = 0; resultStart < inlines.Count; resultStart++)
        {
            depth += inlines[resultStart] switch { FieldStart => 1, FieldEnd => -1, _ => 0 };
            if (inlines[resultStart] is FieldSeparator && depth == 1)
            {
                resultStart++;
                break;
            }
        }

        if (fieldInBase)
        {
            emitter.Emit(baseSide.Starts[baseToken], baseSide.Starts[baseToken + 1], null, output, null);
            for (int k = 0; k < inlines.Count; k++)
            {
                if (k < resultStart || k == inlines.Count - 1)
                {
                    inlines[k].Revision = revision;
                    tracked.Add(new TrackedChange(inlines[k], TrackedChangeTarget.Node));
                }
            }
        }
        else
        {
            AddFrame(inlines.Take(resultStart));
            emitter.Emit(baseSide.Starts[baseToken], baseSide.Starts[baseToken + 1], null, output, null);
            AddFrame([inlines[^1]]);
        }

        changes.Add(new DocumentChange(CompareChangeKind.Replaced, a.TextOf(i, i + 1), b.TextOf(j, j + 1), baseSide.Paragraph, tracked));

        void AddFrame(IEnumerable<Inline> frame)
        {
            foreach (Inline inline in frame.Where(x => !IsMarker(x)))
            {
                Inline copy = Import(inline);
                copy.Revision = revision;
                tracked.Add(new TrackedChange(copy, TrackedChangeTarget.Node));
                output.Add(copy);
            }
        }
    }

    // ---- Formatting ----

    /// <summary>
    /// Compares the formatting of blocks whose text is the same: paragraph by paragraph, in tables and containers too.
    /// </summary>
    private void CompareFormatting(Block a, Block b)
    {
        ForEachParagraphPair(a, b, static (comparer, pa, pb) => comparer.MergeEqual(pa, pb));
    }

    /// <summary>Compares only the notes and text boxes in blocks whose text is the same, when formatting is not compared.</summary>
    private void CompareStories(Block a, Block b)
    {
        ForEachParagraphPair(a, b, static (comparer, pa, pb) => comparer.CompareStories(pa, pb));
    }

    private void CompareStories(Paragraph a, Paragraph b)
    {
        int before = changes.Count;
        using IEnumerator<Inline> inB = Leaves(b.Inlines).Where(HoldsStory).GetEnumerator();
        foreach (Inline atomA in Leaves(a.Inlines).Where(HoldsStory))
        {
            if (!inB.MoveNext())
            {
                break;
            }

            CompareStory(atomA, inB.Current);
        }

        if (changes.Count > before)
        {
            paragraphsTouched++;
        }

        static bool HoldsStory(Inline inline)
        {
            return inline is Footnote or Shape { TextBox: not null };
        }
    }

    /// <summary>The paragraphs of two blocks of the same text, pair by pair.</summary>
    private void ForEachParagraphPair(Block a, Block b, Action<BlockComparer, Paragraph, Paragraph> compare)
    {
        if (a is Paragraph pa && b is Paragraph pb)
        {
            compare(this, pa, pb);
            return;
        }

        if (a is Table or ContentControl or FlexContainer or GridContainer && a.GetType() == b.GetType())
        {
            // The blocks' own paragraphs, not those of notes, comments and text boxes in them (their keys leave those out).
            Inline? ownerA = a.GetAncestor<Inline>(), ownerB = b.GetAncestor<Inline>();
            List<Paragraph> paragraphsA = [.. a.Descendants<Paragraph>().Where(p => p.GetAncestor<Inline>() == ownerA)];
            List<Paragraph> paragraphsB = [.. b.Descendants<Paragraph>().Where(p => p.GetAncestor<Inline>() == ownerB)];
            if (paragraphsA.Count == paragraphsB.Count)
            {
                for (int k = 0; k < paragraphsA.Count; k++)
                {
                    compare(this, paragraphsA[k], paragraphsB[k]);
                }
            }
        }
    }

    /// <summary>
    /// Two paragraphs whose text compares equal. When both are runs (and marks) whose texts are the same run for run, and the
    /// base has no empty run, the result is the base paragraph as it is, with each run whose formatting differs marked: the
    /// runs are walked side by side. Anything else (runs cut at other places, notes, text boxes, fields and other atoms, or
    /// documents from different formats) goes through <see cref="MergeParagraph"/>.
    /// </summary>
    private void MergeEqual(Paragraph a, Paragraph b)
    {
        if (!formatting || table.AcrossFormats || !SameRuns(a, b))
        {
            MergeParagraph(Tokens(a), Tokens(b));
            return;
        }

        placed?.TryAdd(b, a);
        Paragraph node = baseIsRevised ? b : a;
        bool touched = false;
        int i = 0, j = 0;
        while (NextRun(a.Inlines, ref i) is Run runA)
        {
            Run runB = NextRun(b.Inlines, ref j)!;
            if (!SameFormatting(runA, runB))
            {
                MarkFormat([baseIsRevised ? runB : runA], runA, runB, node);
                touched = true;
            }
        }

        touched |= CompareParagraphFormat(a, b);
        if (touched)
        {
            paragraphsTouched++;
        }
    }

    /// <summary>
    /// Whether two paragraphs hold only runs and marks, their runs with text are the same text one for one, and the base has
    /// no empty run (the word diff would leave it out).
    /// </summary>
    private bool SameRuns(Paragraph a, Paragraph b)
    {
        NodeCollection<Inline> inlinesA = a.Inlines, inlinesB = b.Inlines;
        if (!OnlyRuns(inlinesA, !baseIsRevised) || !OnlyRuns(inlinesB, baseIsRevised))
        {
            return false;
        }

        int i = 0, j = 0;
        while (true)
        {
            Run? runA = NextRun(inlinesA, ref i), runB = NextRun(inlinesB, ref j);
            if (runA is null || runB is null)
            {
                return runA is null && runB is null;
            }

            if (!string.Equals(runA.Text, runB.Text, StringComparison.Ordinal))
            {
                return false;
            }
        }

        static bool OnlyRuns(NodeCollection<Inline> inlines, bool isBase)
        {
            for (int k = 0; k < inlines.Count; k++)
            {
                if (inlines[k] is Run run ? isBase && run.Text.Length == 0 : !IsMarker(inlines[k]))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>The next run with text from <paramref name="at"/> on, with <paramref name="at"/> moved past it; null at the end.</summary>
    private static Run? NextRun(NodeCollection<Inline> inlines, ref int at)
    {
        while (at < inlines.Count)
        {
            if (inlines[at++] is Run { Text.Length: > 0 } run)
            {
                return run;
            }
        }

        return null;
    }

    /// <summary>
    /// Emits tokens that are equal in both paragraphs from the base, cut where either side's run changes, and marks the
    /// pieces whose formatting differs as format changes. Returns whether any did.
    /// </summary>
    private bool EmitEqual(ParagraphTokens a, ParagraphTokens b, int i, int j, int count, Emitter emitter, List<Inline> output)
    {
        // The tokens go forward on both sides, so the runs are found by walking the pieces once. The list is taken from the
        // spares, as comparing atoms' stories can come back here before it is used up.
        RunCursor runsA = new(a.Pieces), runsB = new(b.Pieces);
        List<(int Start, int End, Run? A, Run? B)> pieces = sparePieces.TryPop(out var spare) ? spare : [];
        for (int k = 0; k < count; k++)
        {
            int startA = a.Starts[i + k], endA = a.Starts[i + k + 1], startB = b.Starts[j + k], endB = b.Starts[j + k + 1];
            int start = baseIsRevised ? startB : startA, length = baseIsRevised ? endB - startB : endA - startA;
            if (endA - startA == endB - startB)
            {
                for (int o = 0; o < length; o++)
                {
                    Add(start + o, start + o + 1, runsA.At(startA + o), runsB.At(startB + o));
                }
            }
            else
            {
                // Folded white space or case of another length: the token goes by the runs it starts in.
                Add(start, start + length, length == 0 ? null : runsA.At(startA), length == 0 ? null : runsB.At(startB));
            }
        }

        bool changed = CompareAtoms(a, b, i, j, count);
        foreach ((int start, int end, Run? runA, Run? runB) in pieces)
        {
            int before = output.Count;
            emitter.Emit(start, end, null, output, null);
            if (formatting && runA is not null && runB is not null && !SameFormatting(runA, runB))
            {
                MarkFormat(output.GetRange(before, output.Count - before).OfType<Run>().ToList(), runA, runB, (baseIsRevised ? b : a).Paragraph);
                changed = true;
            }
        }

        pieces.Clear();
        sparePieces.Push(pieces);
        return changed;

        void Add(int start, int end, Run? runA, Run? runB)
        {
            if (pieces.Count > 0 && pieces[^1] is var last && last.End == start && last.A == runA && last.B == runB)
            {
                pieces[^1] = last with { End = end };
            }
            else
            {
                pieces.Add((start, end, runA, runB));
            }
        }
    }

    /// <summary>
    /// Compares the stories of equal atoms: a note's text, a text box's text, each as a story of its own. Returns whether any
    /// differed.
    /// </summary>
    private bool CompareAtoms(ParagraphTokens a, ParagraphTokens b, int i, int j, int count)
    {
        if (!options.Notes && !options.TextBoxes && !formatting)
        {
            return false;
        }

        int before = changes.Count;
        for (int k = 0; k < count; k++)
        {
            int startA = a.Starts[i + k], startB = b.Starts[j + k];
            if (a.Text[startA] != ParagraphTokens.AtomChar || AtomAt(a, startA) is not Inline atomA || AtomAt(b, startB) is not Inline atomB)
            {
                continue;
            }

            if (atomA is CompositeInline compositeA && atomB is CompositeInline compositeB)
            {
                CompareInside(compositeA, compositeB, (baseIsRevised ? b : a).Paragraph);
            }
            else
            {
                CompareStory(atomA, atomB);
            }
        }

        return changes.Count > before;
    }

    /// <summary>A note's or text box's text, compared as a story of its own into the base's.</summary>
    private void CompareStory(Inline a, Inline b)
    {
        Inline target = baseIsRevised ? b : a;
        switch (a, b)
        {
            case (Footnote noteA, Footnote noteB) when options.Notes:
                CompareContainer(noteA.Story.Blocks, noteB.Story.Blocks, ((Footnote)target).Story.Blocks);
                break;
            case (Shape { TextBox: { } boxA }, Shape { TextBox: { } boxB }) when options.TextBoxes:
                CompareContainer(boxA.Blocks, boxB.Blocks, ((Shape)target).TextBox!.Blocks);
                break;
        }
    }

    /// <summary>The inlines of a paragraph or composite that hold no others, in order, those in composites in their place.</summary>
    private static IEnumerable<Inline> Leaves(NodeCollection<Inline> inlines)
    {
        Stack<(NodeCollection<Inline> Inlines, int Next)> outer = [];
        for (int i = 0; ; i++)
        {
            while (i == inlines.Count)
            {
                if (!outer.TryPop(out var up))
                {
                    yield break;
                }

                (inlines, i) = up;
            }

            if (inlines[i] is CompositeInline composite)
            {
                outer.Push((inlines, i + 1));
                (inlines, i) = (composite.Inlines, -1);
            }
            else
            {
                yield return inlines[i];
            }
        }
    }

    /// <summary>
    /// What two composites that compare equal (a link, a content control, a ruby) hold: their notes and text boxes, and the
    /// formatting of their text, which is marked on the base's runs, cut where the other's runs change.
    /// </summary>
    private void CompareInside(CompositeInline a, CompositeInline b, Paragraph paragraph)
    {
        List<Inline> own = [.. Leaves((baseIsRevised ? b : a).Inlines).Where(i => !IsMarker(i))];
        List<Inline> others = [.. Leaves((baseIsRevised ? a : b).Inlines).Where(i => !IsMarker(i))];

        // Across formats equal links may differ in their white space, and then their runs do not line up.
        bool looks = formatting && string.Equals(TextOfRuns(own), TextOfRuns(others), StringComparison.Ordinal);
        int j = 0, at = 0;
        foreach (Inline inline in own)
        {
            if (inline is not Run run)
            {
                while (j < others.Count && others[j] is Run)
                {
                    (j, at) = (j + 1, 0);
                }

                if (j < others.Count)
                {
                    CompareStory(baseIsRevised ? others[j] : inline, baseIsRevised ? inline : others[j]);
                    (j, at) = (j + 1, 0);
                }

                continue;
            }

            if (!looks)
            {
                continue;
            }

            while (run.Text.Length > 0 && j < others.Count && others[j] is Run other)
            {
                int left = other.Text.Length - at;
                if (left == 0)
                {
                    (j, at) = (j + 1, 0);
                    continue;
                }

                Run? rest = null;
                if (run.Text.Length > left)
                {
                    rest = CopyRun(run);
                    rest.Text = run.Text[left..];
                }

                Run runA = baseIsRevised ? other : run, runB = baseIsRevised ? run : other;
                bool differs = !SameFormatting(runA, runB);
                if (rest is not null)
                {
                    run.Text = run.Text[..left];
                    NodeCollection<Inline> siblings = ((CompositeInline)run.Parent!).Inlines;
                    siblings.Insert(siblings.IndexOf(run) + 1, rest);
                }

                at += run.Text.Length;
                if (differs)
                {
                    MarkFormat([run], runA, runB, paragraph);
                }

                if (rest is null)
                {
                    break;
                }

                run = rest;
            }
        }

        static string TextOfRuns(List<Inline> inlines)
        {
            return string.Concat(inlines.OfType<Run>().Select(r => r.Text));
        }
    }

    /// <summary>
    /// The text of a note inserted or deleted with its reference: the inlines of its paragraphs, tracked with the reference
    /// as Word tracks them, so the note's words count as changed and rejecting or accepting the reference settles them too.
    /// </summary>
    private static List<Inline> NoteInlines(Footnote note)
    {
        return [.. note.Story.Descendants<Paragraph>().SelectMany(p => p.Inlines).Where(i => i.Revision is null && !IsMarker(i))];
    }

    /// <summary>The single inline of the atom at <paramref name="start"/> in a paragraph's text, if it is one inline.</summary>
    private static Inline? AtomAt(ParagraphTokens paragraph, int start)
    {
        return PieceAt(paragraph, start) is { Count: 1 } piece ? piece.First : null;
    }

    /// <summary>The atom at <paramref name="start"/> in a paragraph's text.</summary>
    private static ParagraphPiece? PieceAt(ParagraphTokens paragraph, int start)
    {
        ParagraphPiece[] pieces = paragraph.Pieces;
        int low = 0, high = pieces.Length - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            ParagraphPiece piece = pieces[middle];
            if (piece.Start < start || (piece.Start == start && piece.Length == 0))
            {
                low = middle + 1;
            }
            else if (piece.Start > start)
            {
                high = middle - 1;
            }
            else
            {
                return piece.Kind == PieceKind.Atom ? piece : null;
            }
        }

        return null;
    }

    /// <summary>Finds the run characters of a paragraph's compared text are in, for positions that only go forward.</summary>
    private struct RunCursor(ParagraphPiece[] pieces)
    {
        private int index;

        /// <summary>The run the character at <paramref name="position"/> is in; null for atoms.</summary>
        public Run? At(int position)
        {
            while (index < pieces.Length && pieces[index].Start + pieces[index].Length <= position)
            {
                index++;
            }

            return index < pieces.Length && pieces[index] is { Kind: PieceKind.Text } piece && piece.Start <= position ? (Run)piece.First : null;
        }
    }

    /// <summary>
    /// Whether two runs are formatted alike: they look alike, or they set the same direct formatting and character style
    /// (so a look that differs only through the paragraph's style is the paragraph's change).
    /// </summary>
    private static bool SameFormatting(Run a, Run b)
    {
        return a.Style?.Id == b.Style?.Id && SameDirect(a.Format, b.Format) || SameLook(a.GetEffectiveFormat(), b.GetEffectiveFormat());
    }

    /// <summary>Whether two runs' formatting resolves to the same look (language and proofing left out).</summary>
    private static bool SameLook(ResolvedRunFormat a, ResolvedRunFormat b)
    {
        return (a.Bold, a.Italic, a.Underline, a.UnderlineColor, a.Strikethrough, a.DoubleStrikethrough, a.AllCaps, a.SmallCaps, a.Hidden, a.Overline)
                == (b.Bold, b.Italic, b.Underline, b.UnderlineColor, b.Strikethrough, b.DoubleStrikethrough, b.AllCaps, b.SmallCaps, b.Hidden, b.Overline)
            && (a.Size, a.Color, a.Highlight, a.VerticalPosition, a.Position, a.Spacing, a.Scale, a.FontAscii, a.FontEastAsia, a.FontComplexScript)
                == (b.Size, b.Color, b.Highlight, b.VerticalPosition, b.Position, b.Spacing, b.Scale, b.FontAscii, b.FontEastAsia, b.FontComplexScript)
            && (a.BoldComplexScript, a.ItalicComplexScript, a.SizeComplexScript, a.FontHighAnsi, a.Kerning, a.WordSpacing)
                == (b.BoldComplexScript, b.ItalicComplexScript, b.SizeComplexScript, b.FontHighAnsi, b.Kerning, b.WordSpacing)
            && (a.RightToLeft, a.ComplexScript, a.SpecialHidden, a.Emphasis, a.CombineUpright)
                == (b.RightToLeft, b.ComplexScript, b.SpecialHidden, b.Emphasis, b.CombineUpright)
            && Equals(a.Features, b.Features) && Equals(a.Shading, b.Shading) && Equals(a.Border, b.Border) && Equals(a.Emboss, b.Emboss)
            && Equals(a.Imprint, b.Imprint) && Equals(a.Outline, b.Outline) && Equals(a.Shadow, b.Shadow);
    }

    /// <summary>Whether two formats set the same properties to the same values (lists only as being set or not).</summary>
    private static bool SameDirect(FormatBase a, FormatBase b)
    {
        for (int id = 0; id < a.PropertyCount; id++)
        {
            object? x = a.GetRaw(id), y = b.GetRaw(id);
            bool same = (x, y) switch
            {
                (null, null) => true,
                (null, _) or (_, null) => false,
                (List, List) => true,
                (Array ax, Array ay) => System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(ax, ay),
                _ => x.Equals(y),
            };
            if (!same)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether two paragraphs' formatting resolves to the same look, their lists only as being in one or not.</summary>
    private static bool SameLook(ResolvedParagraphFormat a, ResolvedParagraphFormat b)
    {
        return (a.Alignment, a.LeftIndent, a.RightIndent, a.FirstLineIndent, a.SpaceBefore, a.SpaceAfter, a.LineSpacing, a.LineSpacingRule, a.OutlineLevel)
                == (b.Alignment, b.LeftIndent, b.RightIndent, b.FirstLineIndent, b.SpaceBefore, b.SpaceAfter, b.LineSpacing, b.LineSpacingRule, b.OutlineLevel)
            && (a.KeepWithNext, a.KeepTogether, a.PageBreakBefore, a.ContextualSpacing, a.Bidi, a.List is null, a.ListLevel)
                == (b.KeepWithNext, b.KeepTogether, b.PageBreakBefore, b.ContextualSpacing, b.Bidi, b.List is null, b.ListLevel)
            && (a.SpaceBeforeAuto, a.SpaceAfterAuto, a.WidowControl, a.SuppressLineNumbers, a.SuppressAutoHyphens, a.SnapToGrid, a.MirrorIndents)
                == (b.SpaceBeforeAuto, b.SpaceAfterAuto, b.WidowControl, b.SuppressLineNumbers, b.SuppressAutoHyphens, b.SnapToGrid, b.MirrorIndents)
            && (a.Kinsoku, a.OverflowPunctuation, a.TopLinePunctuation, a.AutoSpaceEastAsianText, a.AutoSpaceEastAsianDigits, a.WordBreak, a.MaxLines)
                == (b.Kinsoku, b.OverflowPunctuation, b.TopLinePunctuation, b.AutoSpaceEastAsianText, b.AutoSpaceEastAsianDigits, b.WordBreak, b.MaxLines)
            && (a.Kashida, a.HyphenCharacter, a.HyphenationMinWordLength, a.HyphenationMinBefore, a.HyphenationMinAfter, a.LineFill)
                == (b.Kashida, b.HyphenCharacter, b.HyphenationMinWordLength, b.HyphenationMinBefore, b.HyphenationMinAfter, b.LineFill)
            && a.TabStops.SequenceEqual(b.TabStops) && Equals(a.Shading, b.Shading) && Equals(a.Frame, b.Frame) && Equals(a.BorderTop, b.BorderTop)
            && Equals(a.BorderBottom, b.BorderBottom) && Equals(a.BorderLeft, b.BorderLeft) && Equals(a.BorderRight, b.BorderRight)
            && Equals(a.BorderBetween, b.BorderBetween) && Equals(a.BorderBar, b.BorderBar);
    }

    /// <summary>
    /// Marks base runs whose text is equal but whose formatting differs: the result's run takes the revised document's
    /// formatting and style, and its format revision holds the original's.
    /// </summary>
    private void MarkFormat(List<Run> runs, Run runA, Run runB, Paragraph paragraph)
    {
        if (runs.Count == 0)
        {
            return;
        }

        // The other document's run, copied into the result so its style is the result's.
        Run other = result.Import(baseIsRevised ? runA : runB, deep: false);
        List<TrackedChange> tracked = [.. runs.Select(r => new TrackedChange(r, TrackedChangeTarget.Format))];
        marks.Add(() =>
        {
            foreach (Run run in runs)
            {
                RunFormat old = new();
                CharacterStyle? oldStyle;
                if (baseIsRevised)
                {
                    old.Apply(other.Format);
                    oldStyle = other.Style;
                }
                else
                {
                    old.Apply(run.Format);
                    oldStyle = run.Style;
                    run.Format.ClearFormatting();
                    run.Format.Apply(other.Format);
                    run.Style = other.Style;
                }

                bool styleChanged = oldStyle != run.Style;
                run.FormatRevision = new FormatRevision(author, date, old) { StyleChanged = styleChanged, OldStyle = styleChanged ? oldStyle : null };
            }
        });

        string text = string.Concat(runs.Select(r => r.Text));
        changes.Add(new DocumentChange(CompareChangeKind.Formatted, text, text, paragraph, tracked));
        formattingChanges++;
    }

    /// <summary>
    /// Compares a pair's paragraph formatting and style; where they differ the result's paragraph takes the revised
    /// document's and its format revision holds the original's. Returns whether they differ.
    /// </summary>
    private bool CompareParagraphFormat(Paragraph a, Paragraph b)
    {
        if (!formatting || a.Style?.Id == b.Style?.Id && (SameDirect(a.Format, b.Format) || SameLook(a.GetEffectiveFormat(), b.GetEffectiveFormat())))
        {
            return false;
        }

        Paragraph node = baseIsRevised ? b : a;
        Paragraph other = result.Import(baseIsRevised ? a : b, deep: false);
        marks.Add(() =>
        {
            ParagraphFormat old = new();
            ParagraphStyle? oldStyle;
            if (baseIsRevised)
            {
                old.Apply(other.Format);
                oldStyle = other.Style;
            }
            else
            {
                old.Apply(node.Format);
                oldStyle = node.Style;
                node.Format.ClearFormatting();
                node.Format.Apply(other.Format);
                node.Style = other.Style;
            }

            bool styleChanged = oldStyle != node.Style;
            node.FormatRevision = new FormatRevision(author, date, old) { StyleChanged = styleChanged, OldStyle = styleChanged ? oldStyle : null };
        });

        string text = node.GetText().TrimEnd(ControlChar.ParagraphBreak);
        changes.Add(new DocumentChange(CompareChangeKind.Formatted, text, text, node, [new TrackedChange(node, TrackedChangeTarget.Format)]));
        formattingChanges++;
        return true;
    }

    /// <summary>A paragraph's text, as <see cref="Node.GetText"/> gives it, without a builder when it holds only runs.</summary>
    private static string TextOf(Paragraph paragraph)
    {
        int length = 0, runs = 0;
        Run? only = null;
        NodeCollection<Inline> inlines = paragraph.Inlines;
        for (int i = 0; i < inlines.Count; i++)
        {
            if (inlines[i] is not Run run)
            {
                return paragraph.GetText();
            }

            length += run.Text.Length;
            only = run;
            runs++;
        }

        if (runs <= 1)
        {
            return only?.Text ?? "";
        }

        return string.Create(length, paragraph, static (span, paragraph) =>
        {
            int at = 0;
            NodeCollection<Inline> inlines = paragraph.Inlines;
            for (int i = 0; i < inlines.Count; i++)
            {
                string text = ((Run)inlines[i]).Text;
                text.CopyTo(span[at..]);
                at += text.Length;
            }
        });
    }

    private static int CountWords(ParagraphTokens paragraph, int start, int end)
    {
        int words = 0;
        for (int t = start; t < end; t++)
        {
            if (paragraph.Words[t])
            {
                words++;
            }
        }

        return words;
    }

    private int CountWords(Paragraph paragraph)
    {
        if (tokens.TryGetValue(paragraph, out ParagraphTokens? t))
        {
            return CountWords(t, 0, t.Count);
        }

        // Counted as the tokens are cut, without keeping them.
        ParagraphTokens.CountSink sink = new();
        ParagraphTokens.Walk(paragraph, table, ref sink, null);
        return sink.Words;
    }

    private ParagraphTokens Tokens(Paragraph paragraph)
    {
        if (!tokens.TryGetValue(paragraph, out ParagraphTokens? t))
        {
            t = ParagraphTokens.Create(paragraph, table);
            tokens[paragraph] = t;
        }

        return t;
    }

    /// <summary>
    /// The sorted ids of a block's words (a paragraph's, or all the paragraphs' in a table, row or container), for the Dice
    /// coefficient. Kept until the block is written; a paragraph's words are taken as its tokens are cut, without keeping them.
    /// </summary>
    private int[] WordSet(Node block)
    {
        if (wordSets.TryGetValue(block, out int[]? set))
        {
            return set;
        }

        words.Clear();
        if (block is Paragraph paragraph)
        {
            AddWords(paragraph);
        }
        else
        {
            foreach (Paragraph inner in block.Descendants<Paragraph>())
            {
                AddWords(inner);
            }
        }

        set = [.. words];
        Array.Sort(set);
        wordSets[block] = set;
        return set;
    }

    private void AddWords(Paragraph paragraph)
    {
        if (tokens.TryGetValue(paragraph, out ParagraphTokens? t))
        {
            for (int k = 0; k < t.Count; k++)
            {
                if (t.Words[k])
                {
                    words.Add(t.Ids[k]);
                }
            }

            return;
        }

        ParagraphTokens.WordSink sink = new(words);
        ParagraphTokens.Walk(paragraph, table, ref sink, null);
    }

    /// <summary>Twice the common words over all words of both, counting repeats: 1 for the same words, 0 for none in common.</summary>
    private static double Dice(int[] a, int[] b)
    {
        if (a.Length + b.Length == 0)
        {
            return 1;
        }

        int common = 0, i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j])
            {
                common++;
                i++;
                j++;
            }
            else if (a[i] < b[j])
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return 2.0 * common / (a.Length + b.Length);
    }

    /// <summary>A block's fingerprint: equal for blocks that compare equal.</summary>
    private ulong Key(Block block)
    {
        switch (block)
        {
            case Paragraph paragraph:
                // Hashed as the tokens are cut: only paragraphs in a changed stretch keep their tokens.
                return Mix(1, tokens.TryGetValue(paragraph, out ParagraphTokens? cut) ? cut.Key : ParagraphTokens.KeyOf(paragraph, table));
            case Table t:
                return t.Rows.Aggregate(Mix(2, (ulong)t.Rows.Count), (k, row) => Mix(k, Key(row)));
            case ContentControl control:
                return Mix(3, Key(control.Blocks));
            case FlexContainer flex:
                return flex.Items.Aggregate(Mix(4, (ulong)flex.Items.Count), (k, item) => Mix(k, Key(item.Blocks)));
            case GridContainer grid:
                return grid.Items.Aggregate(Mix(5, (ulong)grid.Items.Count), (k, item) => Mix(k, Key(item.Blocks)));
            case BlockIsland island:
                return Mix(6, (ulong)StringComparer.Ordinal.GetHashCode(island.Markup) ^ ((ulong)island.Markup.Length << 32));
            default:
                return Mix(7, (ulong)StringComparer.Ordinal.GetHashCode(block.GetText()));
        }
    }

    /// <summary>A row's fingerprint: its cells' contents in order.</summary>
    private ulong Key(Row row)
    {
        ulong key = Mix(9, (ulong)row.Cells.Count);
        foreach (Cell cell in row.Cells)
        {
            key = Mix(key, Key(cell.Blocks));
        }

        return key;
    }

    private ulong Key(NodeCollection<Block> blocks)
    {
        ulong key = Mix(8, (ulong)blocks.Count);
        foreach (Block block in blocks)
        {
            key = Mix(key, Key(block));
        }

        return key;
    }

    private static ulong Mix(ulong a, ulong b)
    {
        ulong hash = (a ^ b) * 0x9E3779B97F4A7C15UL;
        return hash ^ (hash >> 29);
    }

    /// <summary>
    /// Walks one paragraph's inlines in order and hands out the stretches the word diff asks for: the base's own nodes where
    /// a run is taken whole, cut copies where a run is split, and imported copies from the other document.
    /// </summary>
    private sealed class Emitter(BlockComparer owner, ParagraphTokens paragraph, bool isBase)
    {
        private int piece;

        /// <summary>
        /// Adds the inlines of text <paramref name="from"/> to <paramref name="to"/> to <paramref name="output"/>, marked with
        /// <paramref name="revision"/> when one is given; the base's marks before <paramref name="to"/> come along unmarked.
        /// </summary>
        public void Emit(int from, int to, Revision? revision, List<Inline> output, List<TrackedChange>? tracked)
        {
            ParagraphPiece[] pieces = paragraph.Pieces;
            int last = paragraph.Text.Length;
            while (piece < pieces.Length)
            {
                ParagraphPiece p = pieces[piece];
                int end = p.Start + p.Length;
                if (p.Kind == PieceKind.Marker || p.Length == 0)
                {
                    // Marks (and empty runs) go with the stretch they are in; the base's marks at the very end with the last.
                    if (p.Start < to || (to == last && from == last))
                    {
                        if (isBase && p.Kind == PieceKind.Marker)
                        {
                            output.Add(p.First);
                        }

                        piece++;
                        continue;
                    }

                    break;
                }

                if (end <= from)
                {
                    piece++;
                    continue;
                }

                if (p.Start >= to)
                {
                    break;
                }

                int s = Math.Max(from, p.Start), e = Math.Min(to, end);
                if (p.Kind == PieceKind.Text)
                {
                    Run run = (Run)p.First;
                    Run part;
                    if (isBase && s == p.Start && e == end)
                    {
                        part = run;
                    }
                    else
                    {
                        part = owner.CopyRun(run);
                        part.Text = run.Text.Substring(s - p.Start, e - s);
                    }

                    Add(part, revision, output, tracked);
                }
                else
                {
                    foreach (Inline inline in ParagraphTokens.InlinesOf(p).ToList())
                    {
                        // Marks inside a field from the other document stay behind, as marks elsewhere do.
                        if (isBase || !IsMarker(inline))
                        {
                            Add(isBase ? inline : owner.Import(inline), revision, output, tracked);
                        }
                    }
                }

                if (e < end)
                {
                    break;
                }

                piece++;
            }
        }

        private void Add(Inline inline, Revision? revision, List<Inline> output, List<TrackedChange>? tracked)
        {
            if (revision is not null)
            {
                inline.Revision = revision;
                tracked?.Add(new TrackedChange(inline, TrackedChangeTarget.Node));
                if (inline is Footnote note && owner.options.Notes)
                {
                    foreach (Inline inner in NoteInlines(note))
                    {
                        inner.Revision = revision;
                        tracked?.Add(new TrackedChange(inner, TrackedChangeTarget.Node));
                    }
                }
            }

            output.Add(inline);
        }
    }
}
