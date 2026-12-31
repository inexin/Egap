using Egap.Pdf.Objects;
using Egap.Pdf.Redaction;

namespace Egap.Pdf.Layers;

/// <summary>
/// Removes the content an optional content group hides (8.11.3), on every page and in every content stream they hold: what
/// lies between <c>/OC … BDC</c> and its <c>EMC</c>, and XObjects and annotations whose own <c>/OC</c> names the group. Content counts as the
/// group's when it is shown with the group on and hidden with it off, other groups as the default configuration sets them, so
/// membership dictionaries (<c>/OCMD</c>) are followed too.
/// </summary>
/// <remarks>
/// Hidden content still sets the graphics state (8.11.3.2), so a marked sequence is dropped whole only when nothing in it
/// outlives it: every state change sits inside its own <c>q</c> and <c>Q</c>, and it shows no text in an open text object.
/// Otherwise its painting is taken out and its state changes are kept: paths end with <c>n</c>, images, shadings and
/// XObjects go, and text gives way to displacements of the same size, so the page renders as with the layer hidden.
/// </remarks>
internal static class LayerContentRemover
{
    private static readonly HashSet<string> PathConstruction = ["m", "l", "c", "v", "y", "h", "re"];
    private static readonly HashSet<string> PathPainting = ["S", "s", "f", "F", "f*", "B", "B*", "b", "b*"];
    private static readonly HashSet<string> TextShowing = ["Tj", "TJ", "'", "\""];
    private static readonly HashSet<string> Marking = ["BDC", "BMC", "EMC", "MP", "DP"];

    /// <summary>
    /// Removes the group's content; returns how many marked sequences and XObject draws were taken out. When the group is
    /// about to be dropped from the configurations too, membership dictionaries that name it are rewritten to show what
    /// they show with it off.
    /// </summary>
    public static int Remove(PdfDocument document, PdfDictionary group, bool dropping = false)
    {
        Visibility visibility = new(document, group, dropping);
        RedactionCounters counters = new();
        counters.Candidates.UnionWith(ContentGraph.Used(document));
        int removed = 0;

        // Appearances are read from the annotations, so those of the group go before the streams are listed.
        foreach (PdfPage page in document.Pages)
        {
            foreach (PdfAnnotation annotation in page.Annotations.ToList())
            {
                if (annotation.Dictionary.Get<PdfDictionary>("OC") is PdfDictionary marked && visibility.Affected(marked))
                {
                    AnnotationRemoval.Remove(page, annotation, counters);
                }
            }
        }

        foreach (PdfPage page in document.Pages)
        {
            PdfContent content = page.GetContent();
            int count = Edit(document, content, page.Resources, visibility, page.Dictionary, counters.Tags);
            if (count > 0)
            {
                page.SetContent(content);
                removed += count;
                ContentGraph.Prune(Pages.PageDrawing.OwnResources(page), content, counters.Candidates, []);
            }
        }

        // The streams that lost something themselves; what draws them loses it too.
        HashSet<PdfStream> lost = new(ReferenceEqualityComparer.Instance);
        List<ContentGraph.Nested> streams = ContentGraph.All(document).Streams;
        foreach ((PdfStream stream, PdfDictionary? resources) in streams)
        {
            PdfContent content;
            try
            {
                content = PdfContent.Read(stream);
            }
            catch (PdfException e) when (e is not PdfLimitException)
            {
                continue;
            }

            int count = Edit(document, content, resources, visibility, stream.Dictionary, counters.Tags);
            if (count > 0)
            {
                stream.SetDecodedBytes(content.ToBytes(), compress: stream.Filters.Count > 0 || stream.EncodedLength == 0);
                removed += count;
                lost.Add(stream);
            }
        }

        if (lost.Count > 0)
        {
            UntagUses(document, streams, lost, counters.Tags);
        }

        visibility.DropFromMemberships();
        StructureCleanup.Apply(document, counters);
        AnnotationRemoval.Empty(document, counters);
        if (removed > 0 || counters.Removed.Count > 0)
        {
            ContentGraph.Sweep(document, counters.Candidates);
        }

        return removed;
    }

    /// <summary>
    /// The marked content around a use of a form, pattern or soft mask that lost something no longer repeats it, on every page
    /// and in every content stream. Only content whose resources lead to such a stream is read.
    /// </summary>
    private static void UntagUses(PdfDocument document, List<ContentGraph.Nested> streams, HashSet<PdfStream> lost, HashSet<(PdfDictionary, int)> tags)
    {
        // By stream: those whose resources name it, so each is read only when one it names may have lost something.
        Dictionary<PdfStream, List<ContentGraph.Nested>> users = new(ReferenceEqualityComparer.Instance);
        foreach (ContentGraph.Nested nested in streams)
        {
            foreach (PdfStream named in Drawable(nested.Resources))
            {
                if (!users.TryGetValue(named, out List<ContentGraph.Nested>? list))
                {
                    users[named] = list = [];
                }

                list.Add(nested);
            }
        }

        // What each stream that may draw a changed one actually uses, read once.
        Dictionary<PdfStream, (PdfContent Content, List<(int Index, PdfStream Used)> Uses)?> read = new(ReferenceEqualityComparer.Instance);
        Dictionary<PdfStream, List<PdfStream>> drawnBy = new(ReferenceEqualityComparer.Instance);
        Queue<PdfStream> pending = new(lost);
        HashSet<PdfStream> met = new(lost, ReferenceEqualityComparer.Instance);
        while (pending.TryDequeue(out PdfStream? next))
        {
            foreach ((PdfStream stream, PdfDictionary? resources) in users.GetValueOrDefault(next) ?? [])
            {
                if (read.ContainsKey(stream))
                {
                    continue;
                }

                try
                {
                    PdfContent content = PdfContent.Read(stream);
                    read[stream] = (content, Uses(content, resources));
                }
                catch (PdfException)
                {
                    read[stream] = null;
                    continue;
                }

                foreach ((int _, PdfStream used) in read[stream]!.Value.Uses)
                {
                    if (!drawnBy.TryGetValue(used, out List<PdfStream>? list))
                    {
                        drawnBy[used] = list = [];
                    }

                    list.Add(stream);
                }

                // It may lose something through what it draws, so what names it is looked at as well.
                if (met.Add(stream))
                {
                    pending.Enqueue(stream);
                }
            }
        }

        Queue<PdfStream> changed = new(lost);
        while (changed.TryDequeue(out PdfStream? next))
        {
            foreach (PdfStream user in drawnBy.GetValueOrDefault(next) ?? [])
            {
                if (lost.Add(user))
                {
                    changed.Enqueue(user);
                }
            }
        }

        foreach ((PdfStream stream, (PdfContent Content, List<(int Index, PdfStream Used)> Uses)? found) in read)
        {
            if (found is { } one && Untag(one.Content, stream.Dictionary.Get<PdfDictionary>("Resources") ?? ResourcesOf(stream), one.Uses, stream.Dictionary))
            {
                stream.SetDecodedBytes(one.Content.ToBytes(), compress: stream.Filters.Count > 0 || stream.EncodedLength == 0);
            }
        }

        foreach (PdfPage page in document.Pages)
        {
            PdfDictionary? resources = page.Resources;
            if (Drawable(resources).Any(lost.Contains))
            {
                PdfContent content = page.GetContent();
                if (Untag(content, resources, Uses(content, resources), page.Dictionary))
                {
                    page.SetContent(content);
                }
            }
        }

        PdfDictionary? ResourcesOf(PdfStream stream)
        {
            return streams.Find(n => ReferenceEquals(n.Stream, stream)).Resources;
        }

        // Notes and strips the sequences around the uses of what lost something; true when the content changed.
        bool Untag(PdfContent content, PdfDictionary? resources, List<(int Index, PdfStream Used)> uses, PdfDictionary owner)
        {
            List<(int Start, int End, bool Closed)> at = [.. uses.Where(u => lost.Contains(u.Used)).Select(u => (u.Index, u.Index, false))];
            return at.Count > 0 && NoteTags(content, resources, at, owner, tags);
        }
    }

    /// <summary>The forms, patterns and soft mask groups content with these resources can use.</summary>
    private static IEnumerable<PdfStream> Drawable(PdfDictionary? resources)
    {
        foreach (string category in (string[])["XObject", "Pattern", "ExtGState"])
        {
            foreach ((PdfName name, PdfObject _) in resources?.Get<PdfDictionary>(category)?.Entries ?? [])
            {
                if (Target(resources!, category, name) is PdfStream stream)
                {
                    yield return stream;
                }
            }
        }
    }

    private static PdfStream? Target(PdfDictionary resources, string category, PdfName name)
    {
        PdfDictionary? entries = resources.Get<PdfDictionary>(category);
        return category == "ExtGState" ? entries?.Get<PdfDictionary>(name)?.Get<PdfDictionary>("SMask")?.Get<PdfStream>("G") : entries?.Get<PdfStream>(name);
    }

    /// <summary>The operations that draw a form, set a pattern or set a soft mask, with what each uses.</summary>
    private static List<(int Index, PdfStream Used)> Uses(PdfContent content, PdfDictionary? resources)
    {
        List<(int, PdfStream)> uses = [];
        for (int i = 0; resources is not null && i < content.Count; i++)
        {
            PdfOperation op = content[i];
            (string? category, PdfName? name) = op.Operator switch
            {
                "Do" => ("XObject", op.GetName(0)),
                "SCN" or "scn" => ("Pattern", op.Operands.Count > 0 ? op.Operands[^1] as PdfName : null),
                "gs" => ("ExtGState", op.GetName(0)),
                _ => (null, null),
            };
            if (category is not null && name is not null && Target(resources, category, name) is PdfStream used)
            {
                uses.Add((i, used));
            }
        }

        return uses;
    }

    /// <summary>Takes the group's content out of one content stream; returns how many sequences and draws went.</summary>
    private static int Edit(
        PdfDocument document, PdfContent content, PdfDictionary? resources, Visibility visibility, PdfDictionary owner, HashSet<(PdfDictionary, int)> tags)
    {
        List<(int Start, int End, bool Closed)> regions = [];
        Stack<(int Start, bool Ours)> open = new();
        int outer = -1;
        for (int i = 0; i < content.Count; i++)
        {
            PdfOperation op = content[i];
            switch (op.Operator)
            {
                case "BDC" or "BMC":
                    bool ours = op.Operator == "BDC" && op.GetName(0)?.Value == "OC" && Properties(op, resources) is PdfDictionary oc && visibility.Affected(oc);
                    open.Push((i, ours));
                    if (ours && outer < 0)
                    {
                        outer = i;
                    }

                    break;
                case "EMC" when open.Count > 0:
                    (int start, bool closesOurs) = open.Pop();
                    if (closesOurs && start == outer)
                    {
                        regions.Add((outer, i, true));
                        outer = -1;
                    }

                    break;
                case "Do" when outer < 0 && op.GetName(0) is PdfName name
                    && resources?.Get<PdfDictionary>("XObject")?.Get<PdfStream>(name)?.Dictionary.Get<PdfDictionary>("OC") is PdfDictionary drawn
                    && visibility.Affected(drawn):
                    regions.Add((i, i, false));
                    break;
            }
        }

        if (outer >= 0)
        {
            // Marked content left open runs to the end, as viewers hide it.
            regions.Add((outer, content.Count - 1, false));
        }

        if (regions.Count == 0)
        {
            return 0;
        }

        NoteTags(content, resources, regions, owner, tags);
        Dictionary<int, List<PdfOperation>>? withoutText = null;
        for (int r = regions.Count - 1; r >= 0; r--)
        {
            (int start, int end, bool closed) = regions[r];
            if (start == end || Clean(content, start + 1, closed ? end - 1 : end))
            {
                content.RemoveRange(start, end - start + 1);
                continue;
            }

            // Read once, before any text is rewritten; the operations before a region keep their places.
            withoutText ??= ContentRedactor.WithoutText(document, content, resources);
            Hide(content, start, end, closed, withoutText, resources, op => Properties(op, resources) is PdfDictionary oc && visibility.Affected(oc));
        }

        return regions.Count;
    }

    /// <summary>
    /// Notes, for the structure tree, the marked content that loses something: every sequence in a region or around one. A
    /// sequence around a region also stops repeating it in words; true when one was rewritten for that. The regions are in the
    /// order of the content and do not overlap.
    /// </summary>
    private static bool NoteTags(
        PdfContent content, PdfDictionary? resources, List<(int Start, int End, bool Closed)> regions, PdfDictionary owner, HashSet<(PdfDictionary, int)> tags)
    {
        List<int> open = [];
        bool rewritten = false;

        // How many of the open sequences, from the outermost, are noted: regions inside deep nesting note each once.
        int noted = 0;
        int next = 0;
        for (int i = 0; i < content.Count && next < regions.Count; i++)
        {
            PdfOperation op = content[i];
            (int start, int end, _) = regions[next];
            if (i == start)
            {
                for (; noted < open.Count; noted++)
                {
                    Note(content[open[noted]]);
                    Untag(open[noted]);
                }
            }

            switch (op.Operator)
            {
                case "BDC" or "BMC":
                    if (i >= start)
                    {
                        Note(op);
                        noted += noted == open.Count ? 1 : 0;
                    }

                    open.Add(i);
                    break;
                case "EMC" when open.Count > 0:
                    open.RemoveAt(open.Count - 1);
                    noted = Math.Min(noted, open.Count);
                    break;
            }

            if (i == end)
            {
                next++;
            }
        }

        return rewritten;

        void Note(PdfOperation begin)
        {
            if (begin.Operator == "BDC" && Properties(begin, resources)?.GetInt("MCID") is long mcid and >= 0 and <= int.MaxValue)
            {
                tags.Add((owner, (int)mcid));
            }
        }

        // As redaction does for a sequence that lost something.
        void Untag(int index)
        {
            PdfOperation begin = content[index];
            if (begin.Operator != "BDC" || begin.Operands.Count < 2 || begin.GetName(0)?.Value == "OC")
            {
                return;
            }

            PdfDictionary? properties = Properties(begin, resources);
            if (begin.GetName(0)?.Value == "AF" && properties?.ContainsKey("MCID") != true)
            {
                content[index] = new PdfOperation("BMC", begin.Operands[0]);
                rewritten = true;
            }
            else if (properties is not null && StructureCleanup.HoldsContent(properties))
            {
                PdfDictionary stripped = properties.Clone();
                StructureCleanup.StripAll(stripped);
                content[index] = new PdfOperation("BDC", begin.Operands[0], stripped);
                rewritten = true;
            }
        }
    }

    /// <summary>
    /// Whether dropping the operations from <paramref name="first"/> to <paramref name="last"/> leaves what follows as it
    /// was: outside <c>q</c> and <c>Q</c> they only build and paint paths, draw, or mark content.
    /// </summary>
    private static bool Clean(PdfContent content, int first, int last)
    {
        int depth = 0;
        for (int i = first; i <= last; i++)
        {
            string op = content[i].Operator;
            switch (op)
            {
                case "q":
                    depth++;
                    continue;
                case "Q":
                    if (--depth < 0)
                    {
                        return false;
                    }

                    continue;
            }

            if (depth == 0 && !(PathConstruction.Contains(op) || PathPainting.Contains(op) || Marking.Contains(op) || op is "Do" or "sh" or "BI" or "n"))
            {
                return false;
            }
        }

        return depth == 0;
    }

    /// <summary>
    /// Keeps the region's state changes and takes out its painting: its own <c>BDC</c> and <c>EMC</c> go, painted paths end
    /// with <c>n</c>, images, shadings and XObjects go, text becomes displacements, and marked content inside no longer
    /// repeats in words what it held.
    /// </summary>
    private static void Hide(
        PdfContent content, int start, int end, bool closed, Dictionary<int, List<PdfOperation>> withoutText, PdfDictionary? resources, Func<PdfOperation, bool> ours)
    {
        // Marked content of the group nested inside goes too, so nothing of the group is left to remove another time.
        HashSet<int> markers = [];
        Stack<(int Index, bool Ours)> open = new();
        int inner = closed ? end - 1 : end;
        for (int i = start + 1; i <= inner; i++)
        {
            switch (content[i].Operator)
            {
                case "BDC" or "BMC":
                    open.Push((i, content[i].Operator == "BDC" && content[i].GetName(0)?.Value == "OC" && ours(content[i])));
                    break;
                case "EMC" when open.Count > 0:
                    (int begin, bool nested) = open.Pop();
                    if (nested)
                    {
                        markers.Add(begin);
                        markers.Add(i);
                    }

                    break;
            }
        }

        foreach ((int begin, bool nested) in open)
        {
            if (nested)
            {
                markers.Add(begin);
            }
        }

        if (closed)
        {
            content.RemoveAt(end);
        }

        int last = closed ? end - 1 : end;
        for (int i = last; i > start; i--)
        {
            PdfOperation op = content[i];
            if (markers.Contains(i) || op.Operator is "Do" or "sh" or "BI")
            {
                content.RemoveAt(i);
            }
            else if (PathPainting.Contains(op.Operator))
            {
                content[i] = new PdfOperation("n");
            }
            else if (TextShowing.Contains(op.Operator))
            {
                content.RemoveAt(i);
                content.InsertRange(i, withoutText.TryGetValue(i, out List<PdfOperation>? moved) ? moved : LineMove(op));
            }
            else if (op.Operator == "BDC" && op.GetName(0)?.Value != "OC" && Properties(op, resources) is PdfDictionary properties && StructureCleanup.HoldsContent(properties))
            {
                PdfDictionary stripped = properties.Clone();
                StructureCleanup.StripAll(stripped);
                content[i] = new PdfOperation("BDC", op.Operands[0], stripped);
            }
        }

        content.RemoveAt(start);
    }

    /// <summary>
    /// What a text operator that showed no glyph does besides: <c>TJ</c> displaces by its numbers, <c>'</c> and <c>"</c> move
    /// to the next line.
    /// </summary>
    private static List<PdfOperation> LineMove(PdfOperation operation)
    {
        return operation.Operator switch
        {
            "TJ" when operation.Operands is [PdfArray items] && items.Any(i => i is PdfInteger or PdfReal)
                => [new PdfOperation("TJ", (PdfObject)new PdfArray(items.Where(i => i is PdfInteger or PdfReal)))],
            "'" => [new PdfOperation("T*")],
            "\"" when operation.Operands is [var wordSpacing, var characterSpacing, _] => [new PdfOperation("Tw", wordSpacing), new PdfOperation("Tc", characterSpacing), new PdfOperation("T*")],
            _ => [],
        };
    }

    private static PdfDictionary? Properties(PdfOperation op, PdfDictionary? resources)
    {
        return op.Operands.Count > 1 ? op.Operands[1] switch
        {
            PdfDictionary inline => inline,
            PdfName name => resources?.Get<PdfDictionary>("Properties")?.Get<PdfDictionary>(name),
            _ => null,
        } : null;
    }

    /// <summary>
    /// Whether optional content is the group's (8.11.2): groups as the default configuration sets them, one group forced on
    /// or off.
    /// </summary>
    private sealed class Visibility
    {
        private readonly PdfDictionary group;
        private readonly bool dropping;
        private readonly HashSet<PdfDictionary> off = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<PdfDictionary> on = new(ReferenceEqualityComparer.Instance);
        private readonly bool baseOn;
        private readonly Dictionary<PdfDictionary, bool> affected = new(ReferenceEqualityComparer.Instance);

        public Visibility(PdfDocument document, PdfDictionary group, bool dropping)
        {
            this.group = group;
            this.dropping = dropping;
            PdfDictionary? configuration = document.Catalog.Get<PdfDictionary>("OCProperties")?.Get<PdfDictionary>("D");
            Fill(on, configuration?.Get<PdfArray>("ON"));
            Fill(off, configuration?.Get<PdfArray>("OFF"));
            baseOn = configuration?.GetName("BaseState")?.Value != "OFF";
        }

        /// <summary>
        /// Whether the content is the group's: shown with the group on, hidden with it off; or, with the group being dropped,
        /// content that could not show at all without it.
        /// </summary>
        public bool Affected(PdfDictionary oc)
        {
            if (!affected.TryGetValue(oc, out bool result))
            {
                result = OptionalContentExpression.IsVisible(oc, g => ReferenceEquals(g, group) || Configured(g))
                    && !OptionalContentExpression.IsVisible(oc, g => !ReferenceEquals(g, group) && Configured(g));
                if (!result && dropping && oc.GetName("Type")?.Value == "OCMD" && OptionalContentExpression.Names(oc, group))
                {
                    result = !OptionalContentExpression.Drop(oc, group, apply: false);
                }

                affected[oc] = result;
            }

            return result;
        }

        /// <summary>Rewrites the membership dictionaries met that stay and name the group.</summary>
        public void DropFromMemberships()
        {
            if (!dropping)
            {
                return;
            }

            // Membership dictionaries that share an expression by reference go on sharing what it becomes.
            OptionalContentExpression.Rewritten rewritten = new();
            foreach ((PdfDictionary oc, bool gone) in affected)
            {
                if (!gone && oc.GetName("Type")?.Value == "OCMD" && OptionalContentExpression.Names(oc, group))
                {
                    OptionalContentExpression.Drop(oc, group, apply: true, rewritten);
                }
            }
        }

        private bool Configured(PdfDictionary g)
        {
            return !off.Contains(g) && (on.Contains(g) || baseOn);
        }

        private static void Fill(HashSet<PdfDictionary> set, PdfArray? array)
        {
            for (int i = 0; i < (array?.Count ?? 0); i++)
            {
                if (array!.Get(i) is PdfDictionary member)
                {
                    set.Add(member);
                }
            }
        }
    }
}
