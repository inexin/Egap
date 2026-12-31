using Egap.Pdf.Objects;

namespace Egap.Pdf.Redaction;

/// <summary>
/// Removes annotations so that what they held leaves the file too: a widget's field with its value when no other widget
/// shows it, and the content of any annotation that something else may still lead to.
/// </summary>
internal static class AnnotationRemoval
{
    private static readonly string[] Content = ["AP", "AS", "Contents", "RC", "DS", "Subj", "A", "AA", "MK", "FS", "V", "DV", "RV"];

    /// <summary>Takes the annotation off the page, with its popup and replies; returns false when it was not on it.</summary>
    public static bool Remove(PdfPage page, PdfAnnotation annotation, RedactionCounters counters)
    {
        List<PdfAnnotation> before = [.. page.Annotations];
        if (!page.Annotations.Remove(annotation))
        {
            return false;
        }

        HashSet<PdfDictionary> left = new(page.Annotations.Select(a => a.Dictionary), ReferenceEqualityComparer.Instance);
        foreach (PdfAnnotation gone in before.Where(a => !left.Contains(a.Dictionary)))
        {
            counters.Removed.Add(gone.Dictionary);

            // The structure tree can name an appearance stream, or what one draws; they go with the annotation unless
            // something else draws them.
            if (page.Document.Structure.Exists)
            {
                HashSet<PdfObject> appearances = new(ReferenceEqualityComparer.Instance);
                AddAppearances(gone.Dictionary, appearances);
                counters.Candidates.UnionWith(appearances);
                foreach (PdfStream appearance in appearances.OfType<PdfStream>())
                {
                    ContentGraph.Use(appearance, page.Resources, counters.Candidates, counters.Names);
                }
            }

            if (gone is PdfWidgetAnnotation)
            {
                Detach(page.Document, gone.Dictionary, gone.Reference, counters.Fields ??= new Forms.WidgetFields(page.Document));
            }
        }

        return true;
    }

    /// <summary>Empties every removed annotation no page lists any more.</summary>
    public static void Empty(PdfDocument document, RedactionCounters counters)
    {
        if (counters.Removed.Count == 0)
        {
            return;
        }

        HashSet<PdfDictionary> listed = new(document.Pages.SelectMany(p => p.Annotations).Select(a => a.Dictionary), ReferenceEqualityComparer.Instance);
        foreach (PdfDictionary annotation in counters.Removed.Where(a => !listed.Contains(a) && a.GetName("Subtype")?.Value != "Redact"))
        {
            foreach (string key in Content)
            {
                // A widget kept as its field (other widgets show the value) keeps the field's entries.
                if (key is not ("V" or "DV" or "RV" or "AA") || annotation.Get("Kids") is null)
                {
                    annotation.Remove(key);
                }
            }
        }
    }

    /// <summary>Takes a removed widget out of its field, and the field out of the form when no other widget shows it.</summary>
    private static void Detach(PdfDocument document, PdfDictionary widget, PdfReference? reference, Forms.WidgetFields fields)
    {
        if (PdfField.ForWidget(widget, reference, document, fields) is not PdfField field)
        {
            Clear(widget);
            return;
        }

        if (field.Widgets.Any(w => !ReferenceEquals(w.Dictionary, widget)))
        {
            if (!ReferenceEquals(field.Dictionary, widget))
            {
                RemoveFrom(field.Dictionary.Get<PdfArray>("Kids"), widget);
            }

            return;
        }

        PdfXfa? xfa = document.Form.Xfa;
        if (xfa?.GetDataValue(field.FullName) is not null)
        {
            xfa.SetDataValue(field.FullName, null);
        }

        RemoveFrom(field.Dictionary.Get<PdfArray>("Kids"), widget);
        Clear(field.Dictionary);
        Clear(widget);

        // Out of the tree, and with it every parent left without kids; a value no remaining field inherits goes too.
        PdfDictionary node = field.Dictionary;
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        while (seen.Add(node))
        {
            RemoveFrom(document.Form.Dictionary?.Get<PdfArray>("CO"), node);
            if (node.Get<PdfDictionary>("Parent") is not PdfDictionary parent)
            {
                RemoveFrom(document.Form.Dictionary?.Get<PdfArray>("Fields"), node);
                return;
            }

            RemoveFrom(parent.Get<PdfArray>("Kids"), node);
            if (parent.Get<PdfArray>("Kids") is { Count: > 0 })
            {
                ClearUninherited(parent);
                return;
            }

            Clear(parent);
            node = parent;
        }
    }

    /// <summary>Removes a parent's value when every field below it has its own.</summary>
    private static void ClearUninherited(PdfDictionary parent)
    {
        HashSet<PdfDictionary> above = new(ReferenceEqualityComparer.Instance);
        for (PdfDictionary? node = parent; node is not null && above.Add(node); node = node.Get<PdfDictionary>("Parent"))
        {
            foreach (string key in (string[])["V", "DV", "RV"])
            {
                if (node.ContainsKey(key) && !Inherits(node, key))
                {
                    node.Remove(key);
                }
            }

            // Parents further up matter only while this one has nothing of its own.
            if (node.ContainsKey("V"))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Whether some kid of the node shows the node's value, having none of its own; past 10,000 kids the answer is that one
    /// may.
    /// </summary>
    private static bool Inherits(PdfDictionary node, string key)
    {
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        Stack<PdfDictionary> pending = new([node]);
        while (pending.TryPop(out PdfDictionary? next))
        {
            if (next.Get<PdfArray>("Kids") is not PdfArray kids)
            {
                return true;
            }

            for (int i = 0; i < kids.Count; i++)
            {
                if (kids.Get(i) is PdfDictionary kid && seen.Add(kid) && !kid.ContainsKey(key))
                {
                    if (seen.Count > 10_000)
                    {
                        return true;
                    }

                    pending.Push(kid);
                }
            }
        }

        return false;
    }

    private static void Clear(PdfDictionary field)
    {
        foreach (string key in (string[])["V", "DV", "RV", "I", "AP"])
        {
            field.Remove(key);
        }
    }

    private static void RemoveFrom(PdfArray? array, PdfDictionary item)
    {
        for (int i = (array?.Count ?? 0) - 1; i >= 0; i--)
        {
            if (ReferenceEquals(array!.Get(i), item))
            {
                array.RemoveAt(i);
            }
        }
    }

    /// <summary>Adds the annotation's appearance streams: normal, rollover and down, every state.</summary>
    public static void AddAppearances(PdfDictionary annotation, HashSet<PdfObject> streams)
    {
        foreach ((PdfName _, PdfObject value) in annotation.Get<PdfDictionary>("AP")?.Entries ?? [])
        {
            IEnumerable<PdfObject> states = value.Resolve() is PdfDictionary several ? several.Entries.Select(e => e.Value) : [value];
            streams.UnionWith(states.Select(s => s.Resolve()).OfType<PdfStream>());
        }
    }
}
