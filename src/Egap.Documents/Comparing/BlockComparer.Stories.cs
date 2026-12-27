using System.Text;

namespace Egap.Documents.Comparing;

/// <summary>The stories beside the main text: headers and footers, and the comments the result keeps.</summary>
internal sealed partial class BlockComparer
{
    private const ulong HashBase = 1099511628211UL;

    // What is left of the text searched to put added comments at their ranges; past it they go at their paragraph's end.
    private long anchorWork = 1 << 26;

    // The comments of each input, read before the result is built on one of them: matched by anchor text and comment text.
    private List<CommentRead>? commentsA;
    private List<CommentRead>? commentsB;

    /// <summary>
    /// Compares the headers and footers of the sections at the same place (or whose breaks pair, when the documents have
    /// different sections), each with the one of the same kind; one only in one document is marked inserted or deleted whole.
    /// </summary>
    public void CompareHeadersFooters(Document a, Document b)
    {
        List<(Section A, Section B, Section Target)> pairs = sectionPairs
            ?? [.. Enumerable.Range(0, Math.Min(a.Sections.Count, b.Sections.Count)).Select(k => (a.Sections[k], b.Sections[k], result.Sections[k]))];
        // Every side's story in force is found before any story is added or changed: a side without a story of its own shows
        // the one it inherits, and so does the result, which then gets that content to mark its changes in.
        List<(HeaderFooter? A, HeaderFooter? B, Section Target, HeaderFooterKind Kind)> found = [];
        foreach ((Section sectionA, Section sectionB, Section sectionTarget) in pairs)
        {
            foreach (HeaderFooterKind kind in Enum.GetValues<HeaderFooterKind>())
            {
                HeaderFooter? storyA = sectionA.HeadersFooters[kind], storyB = sectionB.HeadersFooters[kind];
                if (storyA is null && storyB is null)
                {
                    continue;
                }

                found.Add((storyA ?? Inherited(a, sectionA, kind), storyB ?? Inherited(b, sectionB, kind), sectionTarget, kind));
            }
        }

        List<(IReadOnlyList<Block> A, IReadOnlyList<Block> B, HeaderFooter Target)> stories = [];
        List<(HeaderFooter Target, List<Block> Blocks)> filled = [];
        foreach ((HeaderFooter? storyA, HeaderFooter? storyB, Section sectionTarget, HeaderFooterKind kind) in found)
        {
            bool added = sectionTarget.HeadersFooters[kind] is null;
            HeaderFooter target = sectionTarget.HeadersFooters.GetOrAdd(kind);
            IReadOnlyList<Block> blocksA = storyA is null ? [] : [.. storyA.Blocks];
            IReadOnlyList<Block> blocksB = storyB is null ? [] : [.. storyB.Blocks];
            if (added && (baseIsRevised ? storyB : storyA) is { } inherited)
            {
                List<Block> copies = [.. inherited.Blocks.Select(block => (Block)block.Clone())];
                filled.Add((target, copies));
                if (baseIsRevised)
                {
                    blocksB = copies;
                }
                else
                {
                    blocksA = copies;
                }
            }

            stories.Add((blocksA, blocksB, target));
        }

        foreach ((HeaderFooter target, List<Block> copies) in filled)
        {
            Replace(target.Blocks, copies);
        }

        foreach ((IReadOnlyList<Block> blocksA, IReadOnlyList<Block> blocksB, HeaderFooter target) in stories)
        {
            CompareContainer(blocksA, blocksB, target.Blocks);
        }
    }

    /// <summary>The story of <paramref name="kind"/> a section without one shows: that of the nearest section before it.</summary>
    private HeaderFooter? Inherited(Document document, Section section, HeaderFooterKind kind)
    {
        for (int i = document.Sections.IndexOf(section) - 1; i >= 0; i--)
        {
            if (!addedSections.Contains(document.Sections[i]) && document.Sections[i].HeadersFooters[kind] is { } story)
            {
                return story;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the comments of both inputs, before the comparison changes the base: the result gets the revised document's
    /// comments, so this matters only when the original is the base.
    /// </summary>
    public void ReadComments(Document a, Document b)
    {
        if (placed is null)
        {
            return;
        }

        commentsA = ReadComments(a);
        commentsB = ReadComments(b);
    }

    /// <summary>
    /// The comments of a document with their ranges' text. The text inside ranges is kept once, whatever number of ranges
    /// hold it: each range is a stretch of it, known by its length and hash. A range with no end holds nothing.
    /// </summary>
    private static List<CommentRead> ReadComments(Document document)
    {
        Dictionary<int, OpenRange> open = [];
        Dictionary<int, ClosedRange> ranges = [];
        List<Comment> comments = [];
        Dictionary<Paragraph, Dictionary<Inline, int>> positions = [];

        // The runs' text while any range is open, its hash so far, and the same text paragraph by paragraph for the paragraphs
        // ranges start in; where the run of the last paragraph's text began.
        StringBuilder text = new();
        Dictionary<Paragraph, StringBuilder> starts = [];
        ulong hash = 0;
        Paragraph? current = null;
        int currentAt = 0;
        foreach (Inline inline in document.Descendants<Inline>())
        {
            switch (inline)
            {
                case CommentRangeStart start:
                    Paragraph? first = start.GetAncestor<Paragraph>();
                    StringBuilder? head = null;
                    if (first is not null && !starts.TryGetValue(first, out head))
                    {
                        starts[first] = head = new StringBuilder();
                    }

                    open[start.CommentId] = new OpenRange(first, head?.Length ?? 0, text.Length, hash, PlaceIn(positions, first, start));
                    break;
                case CommentRangeEnd end when open.Remove(end.CommentId, out OpenRange range):
                    Paragraph? last = end.GetAncestor<Paragraph>();
                    Paragraph? reached = text.Length > range.At ? current : range.Start;
                    int tailAt = last != range.Start && reached == last ? Math.Max(currentAt, range.At) : text.Length;
                    int headEnd = range.Start is not null ? starts[range.Start].Length : 0;
                    int length = text.Length - range.At;
                    ranges[end.CommentId] = new ClosedRange(range.Start, last, range.HeadAt, headEnd, tailAt, text.Length, length, hash - (range.Hash * Power(length)), range.Place);
                    break;
                case Run run when open.Count > 0 && run.GetAncestor<Comment>() is null:
                    Paragraph? paragraph = run.GetAncestor<Paragraph>();
                    if (paragraph != current)
                    {
                        current = paragraph;
                        currentAt = text.Length;
                    }

                    string added = run.Text;
                    text.Append(added);
                    foreach (char c in added)
                    {
                        hash = (hash * HashBase) + c;
                    }

                    if (paragraph is not null && starts.TryGetValue(paragraph, out StringBuilder? own))
                    {
                        own.Append(added);
                    }

                    break;
                case Comment comment:
                    comments.Add(comment);
                    break;
            }
        }

        string all = text.ToString();
        Dictionary<Paragraph, string> heads = [];
        List<CommentRead> list = [];
        foreach (Comment comment in comments)
        {
            string said = comment.Story.GetText();
            if (!ranges.TryGetValue(comment.Id, out ClosedRange found))
            {
                Paragraph? at = comment.GetAncestor<Paragraph>();
                list.Add(new CommentRead(comment, new CommentKey(0, 0, said), at, at, default, default, PlaceIn(positions, at, comment)));
                continue;
            }

            ReadOnlyMemory<char> head = default;
            if (found.Start is not null)
            {
                if (!heads.TryGetValue(found.Start, out string? own))
                {
                    heads[found.Start] = own = starts[found.Start].ToString();
                }

                head = own.AsMemory(found.HeadAt, found.HeadEnd - found.HeadAt);
            }

            ReadOnlyMemory<char> tail = found.Last == found.Start ? head : all.AsMemory(found.TailAt, found.TailEnd - found.TailAt);
            list.Add(new CommentRead(comment, new CommentKey(found.Length, found.Hash, said), found.Start, found.Last, head, tail, found.Place));
        }

        return list;
    }

    /// <summary>
    /// Where <paramref name="mark"/> stands in its paragraph's text, read once for each paragraph; 0 outside a paragraph.
    /// </summary>
    private static int PlaceIn(Dictionary<Paragraph, Dictionary<Inline, int>> positions, Paragraph? paragraph, Inline mark)
    {
        if (paragraph is null)
        {
            return 0;
        }

        if (!positions.TryGetValue(paragraph, out Dictionary<Inline, int>? places))
        {
            positions[paragraph] = places = [];
            (_, List<(int Index, int Start, int Length, bool Splittable)> spans) = Spans(paragraph.Inlines);
            foreach ((int index, int start, _, _) in spans)
            {
                places[paragraph.Inlines[index]] = start;
            }
        }

        // A mark inside a hyperlink or another inline stands where that does.
        Node node = mark;
        while (node.Parent is Inline outer)
        {
            node = outer;
        }

        return places.GetValueOrDefault((Inline)node);
    }

    /// <summary><see cref="HashBase"/> to the power of <paramref name="exponent"/>, modulo 2 to the 64th.</summary>
    private static ulong Power(int exponent)
    {
        ulong result = 1;
        for (ulong factor = HashBase; exponent > 0; exponent >>= 1, factor *= factor)
        {
            if ((exponent & 1) != 0)
            {
                result *= factor;
            }
        }

        return result;
    }

    /// <summary>
    /// Gives the result (built on the original) the revised document's comments: those only in the original are removed with
    /// their range, those only in the revised document are added at the same anchor text (the occurrence nearest to where it
    /// was), or at the end of the paragraph that holds it when the text is not found. Runs once the result's changes are marked.
    /// </summary>
    private void PlaceComments()
    {
        if (commentsA is null || commentsB is null || placed is null)
        {
            return;
        }

        Dictionary<CommentKey, Queue<Comment>> kept = [];
        foreach (CommentRead read in commentsA)
        {
            if (!kept.TryGetValue(read.Key, out Queue<Comment>? queue))
            {
                kept[read.Key] = queue = new Queue<Comment>();
            }

            queue.Enqueue(read.Comment);
        }

        Dictionary<int, int> ids = [];
        List<CommentRead> added = [];
        foreach (CommentRead read in commentsB)
        {
            if (kept.TryGetValue(read.Key, out Queue<Comment>? queue) && queue.TryDequeue(out Comment? match))
            {
                ids[read.Comment.Id] = match.Id;
            }
            else
            {
                added.Add(read);
            }
        }

        List<Comment> gone = [.. kept.Values.SelectMany(q => q)];
        if (gone.Count > 0)
        {
            HashSet<int> goneIds = [.. gone.Select(c => c.Id)];
            foreach (Inline mark in result.Descendants<Inline>().Where(i => i is CommentRangeStart s && goneIds.Contains(s.CommentId) || i is CommentRangeEnd e && goneIds.Contains(e.CommentId)).ToList())
            {
                mark.Remove();
            }

            foreach (Comment removed in gone)
            {
                removed.Remove();
            }
        }

        // The list of tracked nodes each run and paragraph mark is in, so a run cut in two stays in its change whole.
        Dictionary<(Node, TrackedChangeTarget), List<TrackedChange>>? trackedIn = null;
        if (added.Count > 0)
        {
            trackedIn = [];
            foreach (DocumentChange change in changes)
            {
                foreach (TrackedChange tracked in change.Tracked)
                {
                    trackedIn.TryAdd((tracked.Node, tracked.Target), change.Tracked);
                }
            }
        }

        foreach (CommentRead read in added)
        {
            Paragraph? first = Placed(read.Start), last = Placed(read.End);
            if (first is null && last is null)
            {
                notTracked++;
                continue;
            }

            Comment comment = read.Comment;
            Comment copy = result.Import(comment);
            copy.ParentId = comment.ParentId is int parent && ids.TryGetValue(parent, out int mapped) ? mapped : null;
            ids[comment.Id] = copy.Id;
            CommentRangeEnd rangeEnd = new(result, copy.Id);
            CommentRangeStart rangeStart = new(result, copy.Id);
            if (first is null || last is null || first == last)
            {
                Paragraph target = (first ?? last)!;
                (int start, int end) = Anchor(target, (first is null ? read.Tail : read.Head).Span, read.Place, trackedIn!);
                Revise(target, trackedIn!, copy, rangeEnd, rangeStart);
                target.Inlines.Insert(end, copy);
                target.Inlines.Insert(end, rangeEnd);
                target.Inlines.Insert(start, rangeStart);
            }
            else
            {
                // A range over paragraphs: it starts where the start paragraph ends with the range's text there, and ends
                // where the end paragraph starts with it.
                int end = Position(last, read.Tail.Span, atEnd: false, trackedIn!);
                Revise(last, trackedIn!, copy, rangeEnd, null);
                last.Inlines.Insert(end, copy);
                last.Inlines.Insert(end, rangeEnd);
                int start = Position(first, read.Head.Span, atEnd: true, trackedIn!);
                Revise(first, trackedIn!, rangeStart, null, null);
                first.Inlines.Insert(start, rangeStart);
            }
        }

        // A reply whose comment went is a comment of its own.
        HashSet<int> present = [.. result.Descendants<Comment>().Select(c => c.Id)];
        foreach (Comment orphan in result.Descendants<Comment>().Where(c => c.ParentId is int p && !present.Contains(p)).ToList())
        {
            orphan.ParentId = null;
        }
    }

    /// <summary>The result paragraph that holds the text of <paramref name="paragraph"/>, if it is still in the result.</summary>
    private Paragraph? Placed(Paragraph? paragraph)
    {
        return paragraph is not null && placed!.TryGetValue(paragraph, out Paragraph? target) && target.Parent is not null ? target : null;
    }

    /// <summary>In an inserted paragraph, gives comment marks its insertion, so they go with it when it is rejected.</summary>
    private static void Revise(Paragraph paragraph, Dictionary<(Node, TrackedChangeTarget), List<TrackedChange>> trackedIn, Inline first, Inline? second, Inline? third)
    {
        if (paragraph.MarkRevision is { Removes: false } inserted)
        {
            trackedIn.TryGetValue((paragraph, TrackedChangeTarget.ParagraphMark), out List<TrackedChange>? change);
            foreach (Inline? mark in (ReadOnlySpan<Inline?>)[first, second, third])
            {
                if (mark is not null)
                {
                    mark.Revision = inserted;
                    change?.Add(new TrackedChange(mark, TrackedChangeTarget.Node));
                }
            }
        }
    }

    /// <summary>
    /// Where a comment's range starts and ends among a result paragraph's inlines: around the place
    /// <paramref name="anchor"/> stands in the paragraph's revised text nearest to <paramref name="place"/>, splitting runs
    /// as needed; without an anchor text, empty at that place; else empty at the paragraph's end.
    /// </summary>
    private (int Start, int End) Anchor(Paragraph paragraph, ReadOnlySpan<char> anchor, int place, Dictionary<(Node, TrackedChangeTarget), List<TrackedChange>> trackedIn)
    {
        NodeCollection<Inline> inlines = paragraph.Inlines;
        if (anchor.Length > 0 && anchorWork > 0)
        {
            (string text, List<(int Index, int Start, int Length, bool Splittable)> spans) = Spans(inlines);

            // The text is put together and searched for each comment, a long one that repeats at a cost that grows with both.
            anchorWork -= text.Length + ((long)text.Length * Math.Clamp(text.Length - anchor.Length, 0, anchor.Length) / 256);
            int at = anchorWork > 0 ? Nearest(text, anchor, place) : -1;
            if (at >= 0 && Cut(inlines, spans, at + anchor.Length, trackedIn, out int end, out _)
                && Cut(inlines, Spans(inlines).Spans, at, trackedIn, out int start, out bool split))
            {
                // Cutting the start's run in two puts one more inline before the end.
                return (start, split && start <= end ? end + 1 : end);
            }
        }

        else if (anchor.Length == 0 && anchorWork > 0)
        {
            (string text, List<(int Index, int Start, int Length, bool Splittable)> spans) = Spans(inlines);
            anchorWork -= text.Length + inlines.Count;
            if (Cut(inlines, spans, Math.Min(place, text.Length), trackedIn, out int index, out _))
            {
                return (index, index);
            }
        }

        return (inlines.Count, inlines.Count);
    }

    /// <summary>Where <paramref name="anchor"/> stands in <paramref name="text"/> nearest to <paramref name="place"/>, or -1.</summary>
    private static int Nearest(string text, ReadOnlySpan<char> anchor, int place)
    {
        place = Math.Clamp(place, 0, text.Length);
        int after = text.AsSpan(place).IndexOf(anchor, StringComparison.Ordinal);
        after = after < 0 ? -1 : after + place;
        int before = text.AsSpan(0, (int)Math.Min((long)place + anchor.Length, text.Length)).LastIndexOf(anchor, StringComparison.Ordinal);
        return after < 0 || (before >= 0 && place - before <= after - place) ? before : after;
    }

    /// <summary>
    /// The index among a result paragraph's inlines where its revised text ends with <paramref name="text"/> (when
    /// <paramref name="atEnd"/>) or starts with it, splitting a run as needed; else the paragraph's end or start.
    /// </summary>
    private int Position(Paragraph paragraph, ReadOnlySpan<char> text, bool atEnd, Dictionary<(Node, TrackedChangeTarget), List<TrackedChange>> trackedIn)
    {
        NodeCollection<Inline> inlines = paragraph.Inlines;
        if (anchorWork <= 0)
        {
            return atEnd ? inlines.Count : 0;
        }

        anchorWork -= paragraph.Inlines.Count + text.Length;
        (string own, List<(int Index, int Start, int Length, bool Splittable)> spans) = Spans(inlines);
        int at;
        if (atEnd)
        {
            at = own.AsSpan().EndsWith(text, StringComparison.Ordinal) ? own.Length - text.Length : own.Length;
        }
        else
        {
            at = own.AsSpan().StartsWith(text, StringComparison.Ordinal) ? text.Length : 0;
        }

        if (atEnd && at == own.Length)
        {
            return inlines.Count;
        }

        return Cut(inlines, spans, at, trackedIn, out int index, out _) ? index : atEnd ? inlines.Count : 0;
    }

    /// <summary>A paragraph's revised text, and where each inline that is not deleted stands in it.</summary>
    private static (string Text, List<(int Index, int Start, int Length, bool Splittable)> Spans) Spans(NodeCollection<Inline> inlines)
    {
        StringBuilder text = new();
        List<(int Index, int Start, int Length, bool Splittable)> spans = [];
        for (int i = 0; i < inlines.Count; i++)
        {
            if (inlines[i].Revision is { Removes: true })
            {
                continue;
            }

            string own = inlines[i] is Run run ? run.Text : inlines[i] is Comment ? "" : inlines[i].GetText();
            spans.Add((i, text.Length, own.Length, inlines[i] is Run));
            text.Append(own);
        }

        return (text.ToString(), spans);
    }

    /// <summary>
    /// The index in <paramref name="inlines"/> where text position <paramref name="position"/> falls between inlines, a run
    /// cut in two there when it falls inside one, both halves in the run's tracked changes; false when it falls inside an
    /// inline that cannot be cut.
    /// </summary>
    private static bool Cut(
        NodeCollection<Inline> inlines, List<(int Index, int Start, int Length, bool Splittable)> spans, int position,
        Dictionary<(Node, TrackedChangeTarget), List<TrackedChange>> trackedIn, out int index, out bool split)
    {
        split = false;
        foreach ((int i, int start, int length, bool splittable) in spans)
        {
            if (position <= start)
            {
                index = i;
                return true;
            }

            if (position < start + length)
            {
                if (!splittable)
                {
                    index = -1;
                    return false;
                }

                Run run = (Run)inlines[i];
                Run tail = run.Clone();
                tail.Text = run.Text[(position - start)..];
                run.Text = run.Text[..(position - start)];
                inlines.Insert(i + 1, tail);
                foreach (TrackedChangeTarget target in (ReadOnlySpan<TrackedChangeTarget>)[TrackedChangeTarget.Node, TrackedChangeTarget.Format])
                {
                    if (trackedIn.TryGetValue((run, target), out List<TrackedChange>? change))
                    {
                        int at = change.FindIndex(t => t.Node == run && t.Target == target);
                        change.Insert(at + 1, new TrackedChange(tail, target));
                        trackedIn[(tail, target)] = change;
                    }
                }

                index = i + 1;
                split = true;
                return true;
            }
        }

        index = spans.Count == 0 ? inlines.Count : spans[^1].Index + 1;
        return true;
    }

    /// <summary>What a comment is matched by: its range's text, by length and hash, and its own text.</summary>
    private readonly record struct CommentKey(int Length, ulong Hash, string Text);

    /// <summary>
    /// A comment as read from an input: its key, the paragraphs its range starts and ends in, and the range's text in each:
    /// <see cref="Head"/> from the range start to the start paragraph's end (the whole anchor when the range is in one
    /// paragraph), <see cref="Tail"/> from the end paragraph's start to the range end.
    /// </summary>
    private readonly record struct CommentRead(Comment Comment, CommentKey Key, Paragraph? Start, Paragraph? End, ReadOnlyMemory<char> Head, ReadOnlyMemory<char> Tail, int Place);

    /// <summary>A comment range being read: the paragraph it starts in, and where it starts in the texts kept.</summary>
    private readonly record struct OpenRange(Paragraph? Start, int HeadAt, int At, ulong Hash, int Place);

    /// <summary>A comment range read to its end: where its text stands in the texts kept, its length and hash.</summary>
    private readonly record struct ClosedRange(Paragraph? Start, Paragraph? Last, int HeadAt, int HeadEnd, int TailAt, int TailEnd, int Length, ulong Hash, int Place);
}
