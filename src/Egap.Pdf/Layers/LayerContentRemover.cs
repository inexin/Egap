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
        (List<ContentGraph.Nested> streams, List<PdfDictionary> dictionaries) = ContentGraph.All(document);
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
            UntagUses(document, streams, dictionaries, lost, counters);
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
    /// The marked content around what draws or paints with something that lost content no longer repeats it, on every page
    /// and in every content stream, and the structure tree is told what else changed. What draws or selects what is noted
    /// once for each link and followed once, whatever shares it.
    /// </summary>
    private static void UntagUses(
        PdfDocument document, List<ContentGraph.Nested> streams, List<PdfDictionary> dictionaries, HashSet<PdfStream> lost, RedactionCounters counters)
    {
        // By what is used: the streams, fonts, graphics states, appearance dictionaries and annotations that use it.
        Dictionary<PdfObject, List<PdfObject>> users = new(ReferenceEqualityComparer.Instance);

        // What has been read, by what it was read as: one object can be given as more than one.
        HashSet<(PdfObject, string)> linked = [];
        LinkResources();
        LinkAppearances();

        Dictionary<PdfStream, PdfDictionary> lookedUp = new(ReferenceEqualityComparer.Instance);
        foreach ((PdfStream stream, PdfDictionary? resources) in streams)
        {
            if (resources is null || Read(stream) is not PdfContent content)
            {
                continue;
            }

            lookedUp[stream] = resources;
            HashSet<(string, PdfName)> named = [];
            foreach (PdfOperation op in content)
            {
                (string? category, PdfName? name) = Selects(op);
                if (category is not null && name is not null && named.Add((category, name)))
                {
                    Link(Target(resources, category, name), stream);
                }
            }
        }

        // Everything that lost something, itself or through what it uses.
        HashSet<PdfObject> affected = new(lost, ReferenceEqualityComparer.Instance);
        Queue<PdfObject> pending = new(lost);
        while (pending.TryDequeue(out PdfObject? next))
        {
            foreach (PdfObject user in users.GetValueOrDefault(next) ?? [])
            {
                if (affected.Add(user))
                {
                    pending.Enqueue(user);
                }
            }
        }

        // Forms drawn while something that changed is selected paint with it, though nothing of theirs names it.
        Dictionary<PdfStream, Selection> painted = new(ReferenceEqualityComparer.Instance);
        Queue<PdfStream> under = new();
        foreach (PdfPage page in document.Pages)
        {
            if (page.Resources is PdfDictionary resources)
            {
                PdfContent content = page.GetContent();
                if (Untag(content, resources, page.Dictionary, default).Rewritten)
                {
                    page.SetContent(content);
                }
            }
        }

        foreach (PdfStream stream in affected.OfType<PdfStream>())
        {
            Rewrite(stream, default);
        }

        while (under.TryDequeue(out PdfStream? form))
        {
            Rewrite(form, painted[form]);
        }

        counters.Changed.UnionWith(lost.Select(s => s.Dictionary));
        counters.Changed.UnionWith(affected.OfType<PdfDictionary>());

        // Lists what the fonts, graphics states and lists of glyph procedures in the resources lead to, each once.
        void LinkResources()
        {
            foreach (PdfDictionary resources in dictionaries)
            {
                if (resources.Get<PdfDictionary>("Font") is PdfDictionary fonts && linked.Add((fonts, "fonts")))
                {
                    foreach ((PdfName _, PdfObject value) in fonts.Entries)
                    {
                        LinkFont(value.Resolve() as PdfDictionary);
                    }
                }

                if (resources.Get<PdfDictionary>("ExtGState") is PdfDictionary states && linked.Add((states, "graphics states")))
                {
                    foreach ((PdfName _, PdfObject value) in states.Entries)
                    {
                        if (value.Resolve() is PdfDictionary state && linked.Add((state, "graphics state")))
                        {
                            Link(SoftMask(state), state);
                            PdfDictionary? font = ChosenFont(state);
                            Link(font, state);
                            LinkFont(font);
                        }
                    }
                }
            }
        }

        void LinkFont(PdfDictionary? font)
        {
            if (font?.GetName("Subtype")?.Value != "Type3" || !linked.Add((font, "font")) || font.Get<PdfDictionary>("CharProcs") is not PdfDictionary procedures)
            {
                return;
            }

            Link(procedures, font);
            if (linked.Add((procedures, "procedures")))
            {
                foreach ((PdfName _, PdfObject value) in procedures.Entries)
                {
                    Link(value.Resolve() as PdfStream, procedures);
                }
            }
        }

        // An element can name an annotation by what its appearance showed. An array that pages share is read once.
        void LinkAppearances()
        {
            foreach (PdfPage page in document.Pages)
            {
                if (page.Dictionary.Get<PdfArray>("Annots") is not PdfArray annotations || !linked.Add((annotations, "annotations")))
                {
                    continue;
                }

                for (int i = 0; i < annotations.Count; i++)
                {
                    if (annotations.Get(i) is PdfDictionary annotation && linked.Add((annotation, "annotation"))
                        && annotation.Get<PdfDictionary>("AP") is PdfDictionary appearance)
                    {
                        Link(appearance, annotation);
                        LinkAppearance(appearance);
                    }
                }
            }
        }

        void LinkAppearance(PdfDictionary appearance)
        {
            if (!linked.Add((appearance, "appearance")))
            {
                return;
            }

            foreach ((PdfName _, PdfObject value) in appearance.Entries)
            {
                switch (value.Resolve())
                {
                    case PdfStream stream:
                        Link(stream, appearance);
                        break;
                    case PdfDictionary states:
                        Link(states, appearance);
                        if (linked.Add((states, "states")))
                        {
                            foreach ((PdfName _, PdfObject state) in states.Entries)
                            {
                                Link(state.Resolve() as PdfStream, states);
                            }
                        }

                        break;
                }
            }
        }

        void Link(PdfObject? used, PdfObject user)
        {
            if (used is null)
            {
                return;
            }

            if (!users.TryGetValue(used, out List<PdfObject>? list))
            {
                users[used] = list = [];
            }

            list.Add(user);
        }

        void Rewrite(PdfStream stream, Selection inherited)
        {
            if (!lookedUp.TryGetValue(stream, out PdfDictionary? resources) || Read(stream) is not PdfContent content)
            {
                return;
            }

            (bool any, bool rewritten) = Untag(content, resources, stream.Dictionary, inherited);
            if (any)
            {
                counters.Changed.Add(stream.Dictionary);
            }

            if (rewritten)
            {
                stream.SetDecodedBytes(content.ToBytes(), compress: stream.Filters.Count > 0 || stream.EncodedLength == 0);
            }
        }

        // Notes and strips the sequences around the uses of what lost something.
        (bool Any, bool Rewritten) Untag(PdfContent content, PdfDictionary resources, PdfDictionary owner, Selection inherited)
        {
            List<(int Start, int End, bool Closed)> at = [.. Uses(content, resources, affected, inherited, Under).Select(i => (i, i, false))];
            return at.Count == 0 ? (false, false) : (true, NoteTags(content, resources, at, owner, counters.Tags));
        }

        // A form is read again only when it is drawn under more than before, so a few times at most.
        void Under(PdfStream form, Selection with)
        {
            Selection before = painted.GetValueOrDefault(form);
            Selection after = new(before.Fill || with.Fill, before.Stroke || with.Stroke, before.Mask || with.Mask, before.Font || with.Font);
            if (after != before)
            {
                painted[form] = after;
                under.Enqueue(form);
            }
        }

        static PdfContent? Read(PdfStream stream)
        {
            try
            {
                return PdfContent.Read(stream);
            }
            catch (PdfException)
            {
                return null;
            }
        }
    }

    /// <summary>The category and name of the resource an operation draws or selects, or neither.</summary>
    private static (string? Category, PdfName? Name) Selects(PdfOperation op)
    {
        return op.Operator switch
        {
            "Do" => ("XObject", op.GetName(0)),
            "SCN" or "scn" => ("Pattern", op.Operands.Count > 0 ? op.Operands[^1] as PdfName : null),
            "gs" => ("ExtGState", op.GetName(0)),
            "Tf" => ("Font", op.GetName(0)),
            _ => (null, null),
        };
    }

    /// <summary>The form, pattern, font or graphics state a name stands for.</summary>
    private static PdfObject? Target(PdfDictionary resources, string category, PdfName name)
    {
        PdfDictionary? entries = resources.Get<PdfDictionary>(category);
        return category is "XObject" or "Pattern" ? entries?.Get<PdfStream>(name) : entries?.Get<PdfDictionary>(name);
    }

    private static PdfStream? SoftMask(PdfDictionary state)
    {
        return state.Get<PdfDictionary>("SMask")?.Get<PdfStream>("G");
    }

    private static PdfDictionary? ChosenFont(PdfDictionary state)
    {
        return state.Get<PdfArray>("Font") is { Count: > 0 } chosen ? chosen.Get(0) as PdfDictionary : null;
    }

    /// <summary>
    /// The operations that draw or select what lost something, and those that paint while a pattern, soft mask or font that
    /// did is selected, until its <c>Q</c> or until another colour, font or soft mask takes its place. An operator that does
    /// not say what takes the place, as with operands of the wrong kind, takes none. <paramref name="inherited"/> says the content starts with such a selection; a form drawn under
    /// one is handed to <paramref name="under"/>.
    /// </summary>
    private static List<int> Uses(PdfContent content, PdfDictionary resources, HashSet<PdfObject> affected, Selection inherited, Action<PdfStream, Selection> under)
    {
        List<int> uses = [];
        Selection set = inherited;
        Stack<Selection> saved = new();
        for (int i = 0; i < content.Count; i++)
        {
            PdfOperation op = content[i];
            (string? category, PdfName? name) = Selects(op);
            PdfObject? target = category is null || name is null ? null : Target(resources, category, name);
            bool selects = target is not null && affected.Contains(target);
            switch (op.Operator)
            {
                case "q":
                    saved.Push(set);
                    break;
                case "Q" when saved.Count > 0:
                    set = saved.Pop();
                    break;
                case "scn":
                    set = set with { Fill = target is null ? set.Fill : selects };
                    break;
                case "SCN":
                    set = set with { Stroke = target is null ? set.Stroke : selects };
                    break;
                case "cs" or "g" or "rg" or "k" when SetsColour(op):
                    set = set with { Fill = false };
                    break;
                case "CS" or "G" or "RG" or "K" when SetsColour(op):
                    set = set with { Stroke = false };
                    break;
                case "gs" when target is PdfDictionary state:
                    if (state.ContainsKey("SMask"))
                    {
                        set = set with { Mask = SoftMask(state) is PdfStream mask && affected.Contains(mask) };
                    }

                    if (ChosenFont(state) is PdfDictionary font)
                    {
                        set = set with { Font = affected.Contains(font) };
                    }

                    break;
                case "Tf" when target is not null && op.GetNumber(1) is not null:
                    set = set with { Font = selects };
                    break;
            }

            bool selected = set.Fill || set.Stroke || set.Mask || set.Font;
            bool paints = op.Operator switch
            {
                "f" or "F" or "f*" or "sh" or "BI" => set.Fill || set.Mask,
                "S" or "s" => set.Stroke || set.Mask,
                "B" or "B*" or "b" or "b*" => set.Fill || set.Stroke || set.Mask,

                // A form drawn here paints with what is selected out here.
                "Tj" or "TJ" or "'" or "\"" or "Do" => selected,
                _ => false,
            };
            if (selected && op.Operator == "Do" && target is PdfStream drawn && drawn.Dictionary.GetName("Subtype")?.Value == "Form")
            {
                under(drawn, set);
            }

            if (selects || paints)
            {
                uses.Add(i);
            }
        }

        return uses;
    }

    /// <summary>Which of what is selected has lost something.</summary>
    private readonly record struct Selection(bool Fill, bool Stroke, bool Mask, bool Font);

    /// <summary>Whether a colour operator has the operands to set a colour.</summary>
    private static bool SetsColour(PdfOperation op)
    {
        int count = op.Operator switch
        {
            "g" or "G" => 1,
            "rg" or "RG" => 3,
            "k" or "K" => 4,
            _ => 0,
        };
        if (count == 0)
        {
            return op.GetName(0) is not null;
        }

        return op.Operands.Count == count && Enumerable.Range(0, count).All(i => op.GetNumber(i) is not null);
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

        void Untag(int index)
        {
            if (Unrepeated(content[index], resources) is PdfOperation without)
            {
                content[index] = without;
                rewritten = true;
            }
        }
    }

    /// <summary>
    /// A <c>BDC</c> that no longer holds its content in words or files, as redaction leaves one that lost something; null
    /// when it holds none. An optional content marker is left alone.
    /// </summary>
    private static PdfOperation? Unrepeated(PdfOperation begin, PdfDictionary? resources)
    {
        if (begin.Operator != "BDC" || begin.Operands.Count < 2 || begin.GetName(0)?.Value == "OC")
        {
            return null;
        }

        PdfDictionary? properties = Properties(begin, resources);
        if (begin.GetName(0)?.Value == "AF" && properties?.ContainsKey("MCID") != true)
        {
            // The property list is the file specification or a list of them, so it goes whole.
            return new PdfOperation("BMC", begin.Operands[0]);
        }

        if (properties is null || !StructureCleanup.HoldsContent(properties))
        {
            return null;
        }

        return new PdfOperation("BDC", begin.Operands[0], StructureCleanup.Without(properties));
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
            else if (op.Operator == "DP" && (op.GetName(0)?.Value == "AF" || Properties(op, resources) is PdfDictionary point && StructureCleanup.HoldsContent(point)))
            {
                // A marked point stands for nothing else, so it goes.
                content.RemoveAt(i);
            }
            else if (Unrepeated(op, resources) is PdfOperation without)
            {
                content[i] = without;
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
