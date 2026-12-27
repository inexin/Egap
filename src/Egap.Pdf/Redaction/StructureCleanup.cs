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

    /// <summary>Cleans the elements that the removals named by <paramref name="counters"/> reach.</summary>
    public static void Apply(PdfDocument document, RedactionCounters counters)
    {
        PdfStructureTree tree = document.Structure;
        if (!tree.Exists || (counters.Tags.Count == 0 && counters.Removed.Count == 0 && counters.Candidates.Count == 0))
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

                        if (marked.Stream is PdfStream form && counters.Candidates.Contains(form) && marked.Raw?.Resolve() is PdfDictionary content
                            && Lead(content, "Stm", form, marked.PageDictionary, element.Dictionary, marked))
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
                        else if (reference.Target is PdfStream drawn && counters.Candidates.Contains(drawn) && reference.Raw?.Resolve() is PdfDictionary objr
                            && Lead(objr, "Obj", drawn, reference.PageDictionary, element.Dictionary, reference))
                        {
                            affected.Add(element.Dictionary);
                        }

                        break;
                }
            }
        }

        // Leads the reference under a key from an XObject to the copy its page draws, or, when nothing draws the XObject
        // any more, to a copy drawn elsewhere or nowhere at all.
        bool Lead(PdfDictionary reference, string key, PdfStream original, PdfDictionary? page, PdfDictionary owner, PdfStructureNode node)
        {
            PdfReference? copy = counters.CopyOn(original, page);
            if (copy is null)
            {
                used ??= ContentGraph.Used(document);
                if (used.Contains(original))
                {
                    return false;
                }

                copy = counters.CopyOf(original);
            }

            if (copy is null)
            {
                return tree.RemoveKid(owner, node);
            }

            reference[key] = copy;
            tree.MarkChanged();
            return true;
        }

        HashSet<PdfDictionary> cleaned = new(ReferenceEqualityComparer.Instance);
        foreach (PdfDictionary start in affected)
        {
            for (PdfDictionary? element = start; element is not null && cleaned.Add(element); element = parents.GetValueOrDefault(element))
            {
                // An element's title can say what its content said; a property list has none.
                Strip(element);
                element.Remove("T");
            }
        }
    }
}
