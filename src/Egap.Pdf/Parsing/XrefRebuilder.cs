using Egap.Pdf.IO;

namespace Egap.Pdf.Parsing;

/// <summary>
/// Rebuilds the cross-reference of a file whose own cannot be read, by scanning for object headers (hub Q8): every object
/// found, the objects inside object streams, and a trailer from the file's trailers and cross-reference streams, with the
/// catalog found by its <c>/Type</c> when no trailer names one.
/// </summary>
internal static class XrefRebuilder
{
    private static readonly HashSet<string> TrailerKeys = ["Root", "Info", "ID", "Encrypt"];

    public static XrefTable Rebuild(PdfSource source, PdfReadOptions options, WarningLog log, IObjectResolver references)
    {
        ObjectScanner scanner = ObjectScanner.Scan(source, options);
        XrefTable table = InFile(scanner);

        // Warnings from this look are dropped; loading the objects reports them again.
        WarningLog quiet = new(strict: false);
        Look look = new(source, options, quiet, references);
        Contents contents = Examine(scanner, look, source);

        // The newest trailer wins key by key: classic trailers, then cross-reference streams, newest first.
        for (int i = scanner.Trailers.Count - 1; i >= 0; i--)
        {
            long start = scanner.Trailers[i] + "trailer"u8.Length;
            long next = i + 1 < scanner.Trailers.Count ? scanner.Trailers[i + 1] : source.Length;
            PdfObject value = look.Trailer(start, next);
            if (value is PdfDictionary trailer)
            {
                Merge(trailer, table.Trailer);
            }
        }

        foreach (PdfDictionary dictionary in Enumerable.Reverse(contents.XrefStreams))
        {
            Merge(dictionary, table.Trailer);
        }

        // Object streams are read once the trailer says whether, and how, they are encrypted.
        PdfReference? root = table.Trailer["Root"] as PdfReference;
        PdfObject? storedRoot = AddStoredObjects(contents.ObjectStreams, table, table.Trailer, look, options, quiet, root?.ObjectNumber);

        if (contents.Catalog is int found && !RootIsCatalog(table, storedRoot, source, options, references))
        {
            table.Trailer.SetParsed("Root", new PdfReference(found, scanner.Objects[found].Generation, references));
        }

        log.Add(PdfWarningCode.XrefRebuilt, $"The cross-reference could not be used; it was rebuilt from the {table.Count} objects found by scanning the file.");
        return table;
    }

    /// <summary>
    /// For a cross-reference that read with damage: adds the objects a scan finds that it does not list at all, those in
    /// object streams included, keeping every entry it does have.
    /// </summary>
    public static void FillGaps(PdfSource source, XrefTable table, PdfReadOptions options, WarningLog log, IObjectResolver references)
    {
        ObjectScanner scanner = ObjectScanner.Scan(source, options);
        XrefTable scanned = InFile(scanner);
        WarningLog quiet = new(strict: false);
        Look look = new(source, options, quiet, references);
        Contents contents = Examine(scanner, look, source);
        AddStoredObjects(contents.ObjectStreams, scanned, table.Trailer, look, options, quiet, null);

        int added = 0;
        foreach ((int number, XrefEntry entry) in scanned.Entries.Where(e => e.Value.Kind == XrefEntryKind.InFile).OrderBy(e => e.Key))
        {
            if (table.AddIfAbsent(number, entry))
            {
                added++;
            }
        }

        foreach ((int number, XrefEntry entry) in scanned.Entries.Where(e => e.Value.Kind == XrefEntryKind.InObjectStream).OrderBy(e => e.Key))
        {
            // Only from the version of the object stream that the table reads.
            int stream = (int)entry.Offset;
            if (table.TryGet(stream, out XrefEntry holder) && holder.Kind == XrefEntryKind.InFile && holder.Offset == scanner.Objects[stream].Offset && table.AddIfAbsent(number, entry))
            {
                added++;
            }
        }

        if (added > 0)
        {
            log.Add(PdfWarningCode.XrefRebuilt, $"The damaged cross-reference left out {added} objects found by scanning the file; they were added.");
        }
    }

    private static XrefTable InFile(ObjectScanner scanner)
    {
        XrefTable table = new();
        foreach ((int number, (long offset, int generation)) in scanner.Objects)
        {
            table.Set(number, new XrefEntry(XrefEntryKind.InFile, offset, generation));
        }

        return table;
    }

    /// <summary>
    /// What a look inside each object finds: the object streams, the cross-reference streams' dictionaries and the newest
    /// catalog.
    /// </summary>
    private static Contents Examine(ObjectScanner scanner, Look look, PdfSource source)
    {
        Contents contents = new([], [], null);
        int? catalog = null;
        using IEnumerator<KeyValuePair<int, (long Offset, int Generation)>> found = scanner.Objects.OrderBy(o => o.Value.Offset).GetEnumerator();
        bool more = found.MoveNext();
        while (more)
        {
            (int number, (long offset, int generation)) = found.Current;
            more = found.MoveNext();
            long next = more ? found.Current.Value.Offset : source.Length;
            PdfObject value;
            try
            {
                value = look.Object(offset, next);
            }
            catch (PdfException e) when (e is not PdfLimitException)
            {
                continue;
            }

            PdfDictionary? dictionary = value as PdfDictionary ?? (value as PdfStream)?.Dictionary;
            switch (dictionary?.GetName("Type")?.Value)
            {
                case "Catalog":
                    catalog = number;
                    break;
                case "XRef":
                    contents.XrefStreams.Add(dictionary);
                    break;
                case "ObjStm" when value is PdfStream stream:
                    contents.ObjectStreams.Add((number, generation, offset, stream));
                    break;
            }
        }

        return contents with { Catalog = catalog };
    }

    /// <summary>
    /// Adds the objects of the object streams, given in file order. Of an object written both directly and in an object
    /// stream, the later in the file wins.
    /// </summary>
    /// <returns>The object <paramref name="wanted"/> when it was found in one.</returns>
    private static PdfObject? AddStoredObjects(List<(int Number, int Generation, long Offset, PdfStream Stream)> streams, XrefTable table, PdfDictionary trailer,
        Look look, PdfReadOptions options, WarningLog quiet, int? wanted)
    {
        if (streams.Count == 0)
        {
            return null;
        }

        Security.StandardSecurityHandler? security = OpenEncryption(table, trailer, look, options, quiet);
        PdfObject? found = null;

        // Each stream is within its own limit; all of them together are held to it too, or to what a large file may hold.
        long limit = Math.Max(options.MaxDecodedStreamBytes, 64 * look.Length);
        long total = 0;
        foreach ((int streamNumber, int generation, long streamOffset, PdfStream stream) in streams)
        {
            StoredObject?[] stored;
            try
            {
                if (security is not null)
                {
                    Security.ObjectDecryption.Decrypt(stream, streamNumber, generation, security);
                }

                stored = ObjectStreamReader.Read(stream, streamNumber, options, quiet, new ForwardingResolver(), ref total);
            }
            catch (PdfException e) when (e is not PdfLimitException)
            {
                // What it decoded to before it failed counts too.
                stored = [];
            }

            if (total > limit)
            {
                throw new PdfLimitException(nameof(PdfReadOptions.MaxDecodedStreamBytes), $"The object streams decode to more than {limit} bytes together.");
            }

            for (int index = 0; index < stored.Length; index++)
            {
                if (stored[index] is StoredObject item && (!table.TryGet(item.ObjectNumber, out XrefEntry existing) || existing.Kind != XrefEntryKind.InFile || existing.Offset < streamOffset))
                {
                    table.Set(item.ObjectNumber, new XrefEntry(XrefEntryKind.InObjectStream, streamNumber, index));
                    if (item.ObjectNumber == wanted)
                    {
                        found = item.Value;
                    }
                }
            }

            if (table.Count > options.MaxObjects)
            {
                throw new PdfLimitException(nameof(PdfReadOptions.MaxObjects), $"The file holds more than {options.MaxObjects} objects.");
            }
        }

        return found;
    }

    /// <summary>
    /// The security handler of an encrypted file, or null when there is none or it cannot be opened; opening the objects then
    /// reports why.
    /// </summary>
    private static Security.StandardSecurityHandler? OpenEncryption(XrefTable table, PdfDictionary trailer, Look look, PdfReadOptions options, WarningLog quiet)
    {
        try
        {
            PdfDictionary? encrypt = trailer["Encrypt"] as PdfDictionary;
            if (trailer["Encrypt"] is PdfReference reference && table.TryGet(reference.ObjectNumber, out XrefEntry entry) && entry.Kind == XrefEntryKind.InFile)
            {
                encrypt = look.Object(entry.Offset, entry.Offset) as PdfDictionary;
            }

            if (encrypt is null)
            {
                return null;
            }

            byte[] firstId = (trailer.Get<PdfArray>("ID") is { Count: > 0 } ids ? ids.Get<PdfString>(0)?.Bytes.ToArray() : null) ?? [];
            return Security.StandardSecurityHandler.Open(encrypt, firstId, options.Password, quiet);
        }
        catch (PdfException e) when (e is not PdfLimitException)
        {
            return null;
        }
    }

    private sealed record Contents(List<PdfDictionary> XrefStreams, List<(int Number, int Generation, long Offset, PdfStream Stream)> ObjectStreams, int? Catalog);

    /// <summary>
    /// Parses what the scan found. Each parse may run past the next header or trailer, as a string or stream that holds
    /// such text does, but once the parses together have read several times the file, the later ones stop there: many
    /// objects left open would otherwise each be read to the end of the file.
    /// </summary>
    private sealed class Look(PdfSource source, PdfReadOptions options, WarningLog quiet, IObjectResolver references)
    {
        private long budget = (4 * source.Length) + (1024 * 1024);

        /// <summary>The length of the file.</summary>
        public long Length => source.Length;

        /// <summary>The indirect object at <paramref name="start"/>.</summary>
        public PdfObject Object(long start, long next)
        {
            SourceReader reader = Reader(start, next);
            try
            {
                return Parser(reader).ParseIndirectObject(start).Value;
            }
            finally
            {
                budget -= reader.Furthest - start;
            }
        }

        /// <summary>The object after the <c>trailer</c> keyword, at <paramref name="start"/>.</summary>
        public PdfObject Trailer(long start, long next)
        {
            SourceReader reader = Reader(start, next);
            try
            {
                return Parser(reader).ParseObject();
            }
            finally
            {
                budget -= reader.Furthest - start;
            }
        }

        private SourceReader Reader(long start, long next)
        {
            return new SourceReader(budget > 0 ? source : new PrefixSource(source, next), start);
        }

        private ObjectParser Parser(SourceReader reader)
        {
            return new ObjectParser(new Lexer(reader, quiet), options, references);
        }
    }

    private static void Merge(PdfDictionary from, PdfDictionary into)
    {
        foreach ((PdfName key, PdfObject value) in from.Entries)
        {
            if (TrailerKeys.Contains(key.Value) && !into.ContainsKey(key))
            {
                into.SetParsed(key, value is PdfArray array ? array.Clone() : value is PdfDictionary dictionary ? dictionary.Clone() : value);
            }
        }
    }

    /// <summary>Whether the trailer's /Root points at an object found by the scan that is a catalog.</summary>
    private static bool RootIsCatalog(XrefTable table, PdfObject? stored, PdfSource source, PdfReadOptions options, IObjectResolver references)
    {
        if (table.Trailer["Root"] is not PdfReference root || !table.TryGet(root.ObjectNumber, out XrefEntry entry))
        {
            return false;
        }

        if (entry.Kind == XrefEntryKind.InObjectStream)
        {
            return IsCatalog(stored);
        }

        if (entry.Kind != XrefEntryKind.InFile)
        {
            return false;
        }

        try
        {
            return IsCatalog(new ObjectParser(new Lexer(new SourceReader(source), new WarningLog(strict: false)), options, references).ParseIndirectObject(entry.Offset).Value);
        }
        catch (PdfException e) when (e is not PdfLimitException)
        {
            return false;
        }

        static bool IsCatalog(PdfObject? value) => value is PdfDictionary dictionary && (dictionary.GetName("Type")?.Value == "Catalog" || dictionary.ContainsKey("Pages"));
    }
}
