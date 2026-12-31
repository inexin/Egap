namespace Egap.Pdf.Redaction;

/// <summary>
/// What a removal means for the structure tree (14.7): elements whose marked content or object lost something, and the
/// elements above them, no longer repeat it in <c>/ActualText</c>, <c>/Alt</c>, <c>/E</c> or <c>/T</c>, references to removed
/// annotations go, and references to a form or image that was replaced lead to its copy, or go with it.
/// </summary>
internal static class StructureCleanup
{
    /// <summary>The entries that say in words what marked content shows.</summary>
    private static readonly string[] Repeats = ["ActualText", "Alt", "E"];

    /// <summary>
    /// What else holds an element's or a property list's own content: how it is pronounced, and files with it in another
    /// form, such as the MathML of a formula (PDF 2.0, 14.13).
    /// </summary>
    private static readonly string[] Holds = ["Phoneme", "AF", "MCAF"];

    /// <summary>Whether a property list holds its content in words or files.</summary>
    public static bool HoldsContent(PdfDictionary dictionary)
    {
        if (RepeatsContent(dictionary))
        {
            return true;
        }

        foreach (string key in Holds)
        {
            if (dictionary.ContainsKey(key))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Removes the words and files a property list or element holds of its own content.</summary>
    public static void StripAll(PdfDictionary dictionary)
    {
        Strip(dictionary);
        foreach (string key in Holds)
        {
            dictionary.Remove(key);
        }
    }

    /// <summary>
    /// The property list to write in content in place of one that holds its content: its marked content identifier and its
    /// short direct entries, without the words and files. Only so much is kept, as a list that many sequences name is
    /// written out at each.
    /// </summary>
    public static PdfDictionary Without(PdfDictionary properties)
    {
        PdfDictionary kept = [];
        foreach ((PdfName key, PdfObject value) in properties.Entries.Take(16))
        {
            if (key.Value.Length <= 127 && (IsShort(value) || (value is PdfArray { Count: <= 4 } items && items.All(IsShort))))
            {
                // A copy, as an array sits in one dictionary only.
                kept[key] = value is PdfArray array ? new PdfArray(array) : value;
            }
        }

        if (properties.Get("MCID")?.Resolve() is PdfInteger mcid)
        {
            kept["MCID"] = mcid;
        }

        StripAll(kept);
        return kept;

        static bool IsShort(PdfObject value) => value is PdfInteger or PdfReal or PdfBoolean or PdfName { Value.Length: <= 127 } or PdfString { Bytes.Length: <= 127 };
    }

    /// <summary>Whether a property list or element repeats its content in words.</summary>
    public static bool RepeatsContent(PdfDictionary dictionary)
    {
        return Repeats.Any(key => dictionary.ContainsKey(key));
    }

    /// <summary>Removes the words; returns whether there were any.</summary>
    public static bool Strip(PdfDictionary dictionary)
    {
        bool any = false;
        foreach (string key in Repeats)
        {
            if (dictionary.ContainsKey(key))
            {
                dictionary.Remove(key);
                any = true;
            }
        }

        return any;
    }

    /// <summary>What became of a reference to an XObject that was replaced.</summary>
    private enum Led
    {
        Nowhere,
        ToCopy,
        Removed,
    }

    /// <summary>Cleans the elements that the removals named by <paramref name="counters"/> reach.</summary>
    public static void Apply(PdfDocument document, RedactionCounters counters)
    {
        // What the removed annotations' appearances drew goes with them, unless something else draws it.
        counters.Candidates.UnionWith(counters.Appearances?.XObjects ?? []);

        PdfStructureTree tree = document.Structure;
        if (!tree.Exists || (counters.Tags.Count == 0 && counters.Removed.Count == 0 && counters.Candidates.Count == 0 && counters.Changed.Count == 0))
        {
            return;
        }

        // Read once, when the tree first names a form or image that was taken out of some content.
        HashSet<PdfObject>? used = null;

        Dictionary<PdfDictionary, PdfDictionary> parents = new(ReferenceEqualityComparer.Instance);
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        Stack<PdfStructureElement> pending = new(tree.Children);
        List<PdfDictionary> affected = [];
        while (pending.TryPop(out PdfStructureElement? element))
        {
            if (!seen.Add(element.Dictionary))
            {
                continue;
            }

            foreach (PdfStructureNode kid in tree.Kids(element.Dictionary))
            {
                switch (kid)
                {
                    case PdfStructureElement child:
                        parents.TryAdd(child.Dictionary, element.Dictionary);
                        pending.Push(child);
                        break;
                    case PdfMarkedContentReference marked:
                        PdfDictionary? owner = marked.Stream?.Dictionary ?? marked.PageDictionary;
                        if (owner is not null && counters.Tags.Contains((owner, marked.Mcid)))
                        {
                            affected.Add(element.Dictionary);
                        }

                        // Led to a copy, the element has lost only what the marked content noted above says.
                        if (marked.Stream is PdfStream form && counters.Candidates.Contains(form) && marked.Raw?.Resolve() is PdfDictionary content
                            && Lead(content, "Stm", form, marked.PageDictionary, element.Dictionary, marked) == Led.Removed)
                        {
                            affected.Add(element.Dictionary);
                        }

                        break;
                    case PdfObjectReference reference:
                        PdfDictionary? target = reference.Target is PdfStream stream ? stream.Dictionary : reference.Target as PdfDictionary;
                        if (target is not null && counters.Removed.Contains(target) && tree.RemoveKid(element.Dictionary, reference))
                        {
                            affected.Add(element.Dictionary);
                        }
                        else
                        {
                            // A form nothing draws any more goes, whether or not it also lost content of its own.
                            bool led = reference.Target is PdfStream drawn && counters.Candidates.Contains(drawn) && reference.Raw?.Resolve() is PdfDictionary objr
                                && Lead(objr, "Obj", drawn, reference.PageDictionary, element.Dictionary, reference) != Led.Nowhere;
                            if (led || (target is not null && counters.Changed.Contains(target)))
                            {
                                affected.Add(element.Dictionary);
                            }
                        }

                        break;
                }
            }
        }

        // Leads the reference under a key from an XObject to the copy its page draws, or, when nothing draws the XObject
        // any more, to a copy drawn elsewhere or nowhere at all.
        Led Lead(PdfDictionary reference, string key, PdfStream original, PdfDictionary? page, PdfDictionary owner, PdfStructureNode node)
        {
            PdfReference? copy = counters.CopyOn(original, page);
            if (copy is null)
            {
                used ??= ContentGraph.Used(document);
                if (used.Contains(original))
                {
                    return Led.Nowhere;
                }

                copy = counters.CopyOf(original);
            }

            if (copy is null)
            {
                return tree.RemoveKid(owner, node) ? Led.Removed : Led.Nowhere;
            }

            reference[key] = copy;
            tree.MarkChanged();
            return Led.ToCopy;
        }

        HashSet<PdfDictionary> cleaned = new(ReferenceEqualityComparer.Instance);
        foreach (PdfDictionary start in affected)
        {
            // An element above holds the content too: a table's file or words cover its cells.
            for (PdfDictionary? element = start; element is not null && cleaned.Add(element); element = parents.GetValueOrDefault(element))
            {
                // An element's title can say what its content said; a property list has none.
                StripAll(element);
                element.Remove("T");
            }
        }
    }
}
