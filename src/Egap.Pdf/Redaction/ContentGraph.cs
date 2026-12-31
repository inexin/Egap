using Egap.Pdf.Objects;

namespace Egap.Pdf.Redaction;

/// <summary>
/// The content streams of a document beyond its pages' own (forms, tiling patterns, Type 3 glyph procedures, soft mask
/// groups and annotation appearances), and which resources the content uses. Redaction, sanitising and layer removal share
/// it, so what they take out of content also leaves the resources and, with them, the saved file.
/// </summary>
internal static class ContentGraph
{
    /// <summary>The most content streams walked for one question about use; beyond it everything counts as used.</summary>
    private const int MaxUses = 100_000;

    private static readonly string[] Categories = ["XObject", "Pattern", "Shading", "Properties", "Font", "ExtGState"];

    /// <summary>A stream that holds content, with the resources its names are looked up in.</summary>
    public readonly record struct Nested(PdfStream Stream, PdfDictionary? Resources);

    /// <summary>
    /// Every content stream the pages' resources and annotations hold, each once, drawn or not, and every resource
    /// dictionary met on the way.
    /// </summary>
    public static (List<Nested> Streams, List<PdfDictionary> Resources) All(PdfDocument document)
    {
        List<Nested> streams = [];
        List<PdfDictionary> resources = [];
        HashSet<PdfDictionary> seenResources = new(ReferenceEqualityComparer.Instance);
        HashSet<PdfStream> seenStreams = new(ReferenceEqualityComparer.Instance);
        Stack<PdfDictionary> pending = new();

        void Queue(PdfDictionary? dictionary)
        {
            if (dictionary is not null && seenResources.Add(dictionary))
            {
                resources.Add(dictionary);
                pending.Push(dictionary);
            }
        }

        void Add(PdfStream stream, PdfDictionary? inherited)
        {
            if (seenStreams.Add(stream))
            {
                PdfDictionary? own = stream.Dictionary.Get<PdfDictionary>("Resources");
                streams.Add(new Nested(stream, own ?? inherited));
                Queue(own);
            }
        }

        foreach (PdfPage page in document.Pages)
        {
            Queue(page.Resources);
            foreach (PdfStream appearance in Appearances(page))
            {
                Add(appearance, page.Resources);
            }

            // The page tree's inherited resources hold names too, even for pages that have their own.
            HashSet<PdfDictionary> above = new(ReferenceEqualityComparer.Instance);
            for (PdfDictionary? node = page.Dictionary.Get<PdfDictionary>("Parent"); node is not null && above.Add(node); node = node.Get<PdfDictionary>("Parent"))
            {
                Queue(node.Get<PdfDictionary>("Resources"));
            }
        }

        while (pending.TryPop(out PdfDictionary? current))
        {
            foreach (PdfObject value in Values(current, "XObject"))
            {
                if (value is PdfStream form && form.Dictionary.GetName("Subtype")?.Value == "Form")
                {
                    Add(form, current);
                }
            }

            foreach (PdfObject value in Values(current, "Pattern"))
            {
                if (value is PdfStream pattern)
                {
                    Add(pattern, current);
                }
            }

            foreach (PdfObject value in Values(current, "Font"))
            {
                if (value is PdfDictionary font && font.GetName("Subtype")?.Value == "Type3")
                {
                    PdfDictionary? own = font.Get<PdfDictionary>("Resources");
                    Queue(own);
                    foreach (PdfObject procedure in Values(font, "CharProcs"))
                    {
                        if (procedure is PdfStream glyph)
                        {
                            Add(glyph, own ?? current);
                        }
                    }
                }
            }

            foreach (PdfObject value in Values(current, "ExtGState"))
            {
                if (value is PdfDictionary state && state.Get<PdfDictionary>("SMask")?.Get<PdfStream>("G") is PdfStream mask)
                {
                    Add(mask, current);
                }
            }
        }

        return (streams, resources);
    }

    /// <summary>
    /// The resources each content stream names, kept so that a stream many questions reach is decoded and read once. It holds
    /// only while the streams do not change.
    /// </summary>
    public sealed class NameCache
    {
        /// <summary>By stream: what it names, each once; null when it cannot be read.</summary>
        public Dictionary<PdfStream, (string Category, PdfName Name)[]?> Streams { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>The names looked up so far in streams that content led to.</summary>
        public long Visited { get; set; }
    }

    /// <summary>
    /// Adds to <paramref name="used"/> every resource <paramref name="content"/> names, and those the forms, patterns,
    /// glyphs and soft masks it draws name. False when some content could not be read or there is too much of it, so what
    /// is used is not fully known.
    /// </summary>
    public static bool Use(PdfContent content, PdfDictionary? resources, HashSet<PdfObject> used, NameCache? cache = null)
    {
        return new Walk(used, cache ?? new NameCache()).Run(content, resources);
    }

    /// <summary>Adds to <paramref name="used"/> every resource a content stream and what it draws name.</summary>
    public static void Use(PdfStream stream, PdfDictionary? inherited, HashSet<PdfObject> used, NameCache cache)
    {
        new Walk(used, cache).Run(stream, inherited);
    }

    /// <summary>Every resource any page's content or annotation appearance in the document uses.</summary>
    public static HashSet<PdfObject> Used(PdfDocument document)
    {
        HashSet<PdfObject> used = new(ReferenceEqualityComparer.Instance);
        Walk walk = new(used, new NameCache());
        foreach (PdfPage page in document.Pages)
        {
            try
            {
                walk.Run(page.GetContent(), page.Resources);
            }
            catch (PdfException)
            {
                UseAll(page.Resources, used);
            }

            foreach (PdfStream appearance in Appearances(page))
            {
                walk.Run(appearance, page.Resources);
            }
        }

        return used;
    }

    /// <summary>
    /// Removes every resource entry, anywhere in the document, for those of <paramref name="candidates"/> that nothing
    /// draws or names any more, so the save that drops unused objects drops them.
    /// </summary>
    public static void Sweep(PdfDocument document, HashSet<PdfObject> candidates)
    {
        if (candidates.Count == 0)
        {
            return;
        }

        HashSet<PdfObject> used = Used(document);
        candidates.ExceptWith(used);
        if (candidates.Count == 0)
        {
            return;
        }

        foreach (PdfDictionary resources in All(document).Resources)
        {
            foreach (string category in Categories)
            {
                if (resources.Get<PdfDictionary>(category) is not PdfDictionary entries)
                {
                    continue;
                }

                foreach ((PdfName name, PdfObject value) in entries.Entries.ToList())
                {
                    PdfObject target = value.Resolve();
                    if (candidates.Contains(target) || (category == "Properties" && !used.Contains(target) && target is PdfDictionary properties && StructureCleanup.HoldsContent(properties)))
                    {
                        entries.Remove(name);
                    }
                }
            }
        }
    }

    /// <summary>
    /// For the resources of one page or form copy whose content used <paramref name="before"/>: what it no longer uses goes
    /// from them, though others may use it, and is added to <paramref name="gone"/>. A shared category dictionary is copied
    /// first.
    /// </summary>
    public static void Prune(PdfDictionary resources, PdfContent content, HashSet<PdfObject> before, HashSet<PdfObject> gone, NameCache? cache = null)
    {
        HashSet<PdfObject> used = new(ReferenceEqualityComparer.Instance);
        Use(content, resources, used, cache);
        HashSet<PdfObject> dropped = new(before.Where(o => !used.Contains(o)), ReferenceEqualityComparer.Instance);
        if (dropped.Count == 0)
        {
            return;
        }

        gone.UnionWith(dropped);
        foreach (string category in Categories)
        {
            if (resources.Get<PdfDictionary>(category) is not PdfDictionary entries)
            {
                continue;
            }

            List<PdfName> names = [.. entries.Entries.Where(e => dropped.Contains(e.Value.Resolve())).Select(e => e.Key)];
            if (names.Count == 0)
            {
                continue;
            }

            entries = OwnCategory(resources, category);
            foreach (PdfName name in names)
            {
                entries.Remove(name);
            }
        }
    }

    /// <summary>A category dictionary of <paramref name="resources"/> to change: made when missing, copied when shared.</summary>
    public static PdfDictionary OwnCategory(PdfDictionary resources, string category)
    {
        if (resources[category] is PdfDictionary own)
        {
            return own;
        }

        PdfDictionary copy = resources.Get<PdfDictionary>(category)?.Clone() ?? [];
        resources[category] = copy;
        return copy;
    }

    /// <summary>The appearance streams of the page's annotations: normal, rollover and down, every state.</summary>
    public static IEnumerable<PdfStream> Appearances(PdfPage page)
    {
        if (page.Dictionary.Get<PdfArray>("Annots") is not PdfArray annotations)
        {
            yield break;
        }

        for (int i = 0; i < annotations.Count; i++)
        {
            if ((annotations.Get(i) as PdfDictionary)?.Get<PdfDictionary>("AP") is not PdfDictionary appearance)
            {
                continue;
            }

            foreach ((PdfName _, PdfObject value) in appearance.Entries)
            {
                switch (value.Resolve())
                {
                    case PdfStream stream:
                        yield return stream;
                        break;
                    case PdfDictionary states:
                        foreach ((PdfName _, PdfObject state) in states.Entries)
                        {
                            if (state.Resolve() is PdfStream one)
                            {
                                yield return one;
                            }
                        }

                        break;
                }
            }
        }
    }

    private static IEnumerable<PdfObject> Values(PdfDictionary dictionary, string key)
    {
        return dictionary.Get<PdfDictionary>(key)?.Entries.Select(e => e.Value.Resolve()) ?? [];
    }

    private static void UseAll(PdfDictionary? resources, HashSet<PdfObject> used)
    {
        if (resources is not null)
        {
            foreach (string category in Categories)
            {
                used.UnionWith(Values(resources, category));
            }
        }
    }

    /// <summary>The walk over content by the names it uses, without recursion, each stream once per resources.</summary>
    private sealed class Walk(HashSet<PdfObject> used, NameCache cache)
    {
        private readonly HashSet<(PdfStream, PdfDictionary?)> seen = [];
        private readonly Stack<(PdfStream Stream, PdfDictionary? Resources)> pending = new();
        private bool complete = true;

        public bool Run(PdfContent content, PdfDictionary? resources)
        {
            foreach (PdfOperation op in content)
            {
                if (Named(op) is (string Category, PdfName Name) named)
                {
                    Read(named.Category, named.Name, resources);
                }
            }

            return Drain();
        }

        public void Run(PdfStream stream, PdfDictionary? inherited)
        {
            Queue(stream, inherited);
            Drain();
        }

        private bool Drain()
        {
            while (pending.TryPop(out (PdfStream Stream, PdfDictionary? Resources) next))
            {
                if (Names(next.Stream) is not { } names)
                {
                    // What cannot be read may use anything it can name.
                    UseAll(next.Resources, used);
                    complete = false;
                    continue;
                }

                cache.Visited += names.Length;
                foreach ((string category, PdfName name) in names)
                {
                    Read(category, name, next.Resources);
                }
            }

            return complete;
        }

        private (string Category, PdfName Name)[]? Names(PdfStream stream)
        {
            if (!cache.Streams.TryGetValue(stream, out (string Category, PdfName Name)[]? names))
            {
                try
                {
                    names = [.. PdfContent.Read(stream).Select(Named).OfType<(string, PdfName)>().Distinct()];
                }
                catch (PdfException)
                {
                    names = null;
                }

                cache.Streams[stream] = names;
            }

            return names;
        }

        /// <summary>The resource an operation names, by its category, or null.</summary>
        private static (string Category, PdfName Name)? Named(PdfOperation op)
        {
            (string? category, PdfName? name) = op.Operator switch
            {
                "Do" => ("XObject", op.GetName(0)),
                "sh" => ("Shading", op.GetName(0)),
                "Tf" => ("Font", op.GetName(0)),
                "gs" => ("ExtGState", op.GetName(0)),
                "SCN" or "scn" => ("Pattern", op.Operands.Count > 0 ? op.Operands[^1] as PdfName : null),
                "BDC" or "DP" => ("Properties", op.GetName(1)),
                _ => (null, null),
            };
            return category is null || name is null ? null : (category, name);
        }

        private void Queue(PdfStream stream, PdfDictionary? inherited)
        {
            PdfDictionary? resources = stream.Dictionary.Get<PdfDictionary>("Resources") ?? inherited;
            if (!seen.Add((stream, resources)))
            {
                return;
            }

            if (seen.Count > MaxUses)
            {
                UseAll(resources, used);
                complete = false;
                return;
            }

            pending.Push((stream, resources));
        }

        private void Read(string category, PdfName name, PdfDictionary? resources)
        {
            if (resources?.Get<PdfDictionary>(category)?.Get(name)?.Resolve() is not PdfObject target)
            {
                return;
            }

            used.Add(target);
            switch (target)
            {
                case PdfStream stream when category == "Pattern" || (category == "XObject" && stream.Dictionary.GetName("Subtype")?.Value == "Form"):
                    Queue(stream, resources);
                    break;
                case PdfDictionary font when category == "Font" && font.GetName("Subtype")?.Value == "Type3":
                    foreach (PdfObject procedure in Values(font, "CharProcs"))
                    {
                        if (procedure is PdfStream glyph)
                        {
                            Queue(glyph, font.Get<PdfDictionary>("Resources") ?? resources);
                        }
                    }

                    break;
                case PdfDictionary state when category == "ExtGState":
                    if (state.Get<PdfDictionary>("SMask")?.Get<PdfStream>("G") is PdfStream mask)
                    {
                        Queue(mask, resources);
                    }

                    if (state.Get<PdfArray>("Font") is { Count: > 0 } set)
                    {
                        used.Add(set.Get(0));
                    }

                    break;
            }
        }
    }
}
