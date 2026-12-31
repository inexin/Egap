using Egap.Pdf.Objects;

namespace Egap.Pdf.Security;

/// <summary>
/// The streams a document's file specifications list as embedded or related files (7.11.4). An embedded file stream need not
/// have a <c>/Type</c>, and takes the encryption's <c>/EFF</c> filter all the same, so the specifications say which streams
/// those are. Every object is loaded to find them, only for a file whose attachments are encrypted unlike its other streams.
/// </summary>
internal sealed class ListedFiles(PdfObjectTable objects)
{
    private volatile HashSet<PdfStream>? files;
    private volatile bool stale;
    private int walking;

    /// <summary>Looks again at the next question, for a writer of a document that may have gained attachments.</summary>
    public void Refresh() => stale = true;

    public bool Contains(PdfStream stream)
    {
        HashSet<PdfStream>? known = files;
        if (known is null || stale)
        {
            // A stream read while the objects load for this same walk is not asked about again.
            if (walking == Environment.CurrentManagedThreadId)
            {
                return known?.Contains(stream) == true;
            }

            walking = Environment.CurrentManagedThreadId;
            try
            {
                // What was listed before stays listed: its bytes in the file were read by that.
                HashSet<PdfStream> found = known is null ? [] : [.. known];
                Walk(found);
                files = known = found;
                stale = false;
            }
            finally
            {
                walking = 0;
            }
        }

        return known.Contains(stream);
    }

    private void Walk(HashSet<PdfStream> found)
    {
        Stack<PdfObject> pending = [];
        foreach (PdfReference reference in objects.ToArray())
        {
            try
            {
                pending.Push(objects[reference]);
            }
            catch (PdfException)
            {
                // An object that cannot be read, past a limit too, lists nothing for any other stream.
                continue;
            }

            while (pending.TryPop(out PdfObject? value))
            {
                switch (value)
                {
                    case PdfArray array:
                        for (int i = 0; i < array.Count; i++)
                        {
                            if (array[i] is PdfArray or PdfDictionary)
                            {
                                pending.Push(array[i]);
                            }
                        }

                        break;
                    case PdfStream stream:
                        pending.Push(stream.Dictionary);
                        break;
                    case PdfDictionary dictionary:
                        Add(dictionary, found);
                        foreach ((_, PdfObject item) in dictionary.Entries)
                        {
                            if (item is PdfArray or PdfDictionary)
                            {
                                pending.Push(item);
                            }
                        }

                        break;
                }
            }
        }
    }

    private static PdfObject? Entry(PdfDictionary dictionary, string key)
    {
        try
        {
            return dictionary.Get(key);
        }
        catch (PdfException)
        {
            return null;
        }
    }

    private static PdfObject? Target(PdfObject value)
    {
        try
        {
            return value.Resolve();
        }
        catch (PdfException)
        {
            return null;
        }
    }

    private static void Add(PdfDictionary specification, HashSet<PdfStream> found)
    {
        // Each entry is read on its own, so one that cannot be read does not stop the rest.
        if (Entry(specification, "EF") is PdfDictionary embedded)
        {
            foreach ((_, PdfObject file) in embedded.Entries)
            {
                if (Target(file) is PdfStream stream)
                {
                    found.Add(stream);
                }
            }
        }

        // Related files (7.11.4.2): for each key of /EF, pairs of a name and its stream.
        if (Entry(specification, "RF") is PdfDictionary related)
        {
            foreach ((_, PdfObject list) in related.Entries)
            {
                if (Target(list) is PdfArray pairs)
                {
                    for (int i = 1; i < pairs.Count; i += 2)
                    {
                        if (Target(pairs[i]) is PdfStream stream)
                        {
                            found.Add(stream);
                        }
                    }
                }
            }
        }
    }
}
