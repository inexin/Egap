namespace Egap.Pdf.Forms;

/// <summary>
/// Copies an annotation dictionary out of a file into one that stands alone: references resolved to direct copies, streams
/// (appearances, rich text streams) left out, and the entries that tie it to a page, a popup or a structure tree dropped.
/// </summary>
internal static class CommentCopy
{
    /// <summary>Entries that point into the file the annotation came from, or that are drawn again where it goes.</summary>
    private static readonly string[] Dropped = ["P", "Page", "Popup", "IRT", "Parent", "AP", "AS", "StructParent", "OC"];

    /// <summary>How deep the copy goes, and how many objects it copies at most, against loops and blow-ups.</summary>
    private const int MaxDepth = 16;

    private const int MaxObjects = 100_000;

    /// <summary>
    /// How many objects all the comments of one FDF file may copy, over one for each of its bytes: objects many comments
    /// share are copied for each of them.
    /// </summary>
    public const long MaxSharedObjects = 2_000_000;

    /// <summary>How many objects one export of a document's comments copies at most.</summary>
    public const long MaxExportedObjects = 4_000_000;

    /// <summary>
    /// <see cref="Copy(PdfDictionary)"/> out of a budget that several copies share, taking from it what this one used.
    /// </summary>
    public static PdfMarkupAnnotation? Copy(PdfDictionary annotation, ref long total)
    {
        int start = (int)Math.Clamp(total, 0, MaxObjects);
        int budget = start;
        PdfMarkupAnnotation? copy = Copy(annotation, ref budget);
        total -= start - Math.Max(0, budget);
        return copy;
    }

    /// <summary>A standalone copy of an annotation dictionary, typed by its subtype; <see langword="null"/> when it is too big.</summary>
    public static PdfMarkupAnnotation? Copy(PdfDictionary annotation)
    {
        int budget = MaxObjects;
        return Copy(annotation, ref budget);
    }

    private static PdfMarkupAnnotation? Copy(PdfDictionary annotation, ref int budget)
    {
        // The dropped entries are left out before copying, as /P and /Parent lead into the whole page tree.
        PdfDictionary copy = [];
        foreach (KeyValuePair<PdfName, PdfObject> entry in annotation)
        {
            if (Array.IndexOf(Dropped, entry.Key.Value) < 0 && Detach(entry.Value, 1, ref budget) is PdfObject item)
            {
                copy[entry.Key] = item;
            }
        }

        if (budget < 0)
        {
            return null;
        }

        copy["Type"] = PdfName.Get("Annot");
        return PdfAnnotation.FromDictionary(copy) as PdfMarkupAnnotation;
    }

    private static PdfObject? Detach(PdfObject? value, int depth, ref int budget)
    {
        if (depth > MaxDepth || --budget < 0)
        {
            return null;
        }

        PdfObject? resolved = value is PdfReference reference ? reference.Resolve() : value;
        switch (resolved)
        {
            case PdfStream or PdfNull or null:
                return null;
            case PdfDictionary dictionary:
                PdfDictionary copy = [];
                foreach (KeyValuePair<PdfName, PdfObject> entry in dictionary)
                {
                    if (Detach(entry.Value, depth + 1, ref budget) is PdfObject item)
                    {
                        copy[entry.Key] = item;
                    }
                }

                return budget < 0 ? null : copy;
            case PdfArray array:
                if (array.Count > budget)
                {
                    budget = -1;
                    return null;
                }

                List<PdfObject> items = new(array.Count);
                foreach (PdfObject entry in array)
                {
                    items.Add(Detach(entry, depth + 1, ref budget) ?? PdfNull.Instance);
                }

                return budget < 0 ? null : new PdfArray(items);
            default:
                return resolved;
        }
    }
}
