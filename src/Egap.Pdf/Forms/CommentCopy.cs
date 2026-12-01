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

    /// <summary>A standalone copy of an annotation dictionary, typed by its subtype; <see langword="null"/> when it is too big.</summary>
    public static PdfMarkupAnnotation? Copy(PdfDictionary annotation)
    {
        // The dropped entries are left out before copying, as /P and /Parent lead into the whole page tree.
        int budget = MaxObjects;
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
