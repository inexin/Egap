using Egap.Pdf.Objects;

namespace Egap.Pdf.Redaction;

/// <summary>
/// Removes what a document hides beyond its pages (Phase 5 design Q10; what Acrobat's Sanitize Document removes): metadata,
/// scripts and actions, attachments, hidden layers, comments, form data, thumbnails and private application data. The
/// document then saves only whole with unused objects dropped, which also removes earlier revisions.
/// </summary>
internal static class DocumentSanitizer
{
    /// <summary>The actions kept: going somewhere in the document. Every other kind reaches outside it or runs something.</summary>
    private static readonly HashSet<string> KeptActions = ["GoTo"];

    public static PdfSanitizeResult Apply(PdfDocument document, PdfSanitizeOptions options)
    {
        int metadata = 0, actions = 0, attachments = 0, layers = 0, comments = 0, fields = 0, thumbnails = 0, privateData = 0;
        PdfDictionary catalog = document.Catalog;
        RedactionCounters counters = new();

        // Before anything changes, so a document left part way through is still saved whole.
        document.MarkRedacted();

        if (options.FormData && document.Form.Exists)
        {
            List<PdfField> terminal = [.. document.Form.GetTerminalFields()];
            ClearValues(document.Form);
            document.Form.Reset();
            fields = terminal.Count;
            if (document.Form.Dictionary?.Get("XFA") is not null)
            {
                document.Form.Dictionary!.Remove("XFA");
                fields++;
            }
        }

        if (options.HiddenLayers && catalog.Get<PdfDictionary>("OCProperties") is not null)
        {
            RemoveHiddenText(document, counters);
            foreach (PdfLayer layer in document.Layers.Where(l => !l.IsVisible).ToList())
            {
                document.Layers.Remove(layer, removeContent: true);
                layers++;
            }
        }

        if (options.Attachments)
        {
            foreach (string name in document.Attachments.Select(a => a.Name).ToList())
            {
                attachments += document.Attachments.Remove(name) ? 1 : 0;
            }

            attachments += Remove(catalog, "AF") + Remove(catalog, "Collection");
            if (catalog.Get<PdfDictionary>("Names") is { } names)
            {
                attachments += Remove(names, "EmbeddedFiles");
            }
        }

        if (options.JavaScript)
        {
            actions += Remove(catalog, "AA");
            if (catalog.Get<PdfDictionary>("Names") is { } names)
            {
                actions += Remove(names, "JavaScript");
            }

            if (catalog.Get("OpenAction") is { } open && open.Resolve() is PdfDictionary openAction && !Kept(openAction))
            {
                catalog.Remove("OpenAction");
                actions++;
            }

            actions += CleanOutline(catalog.Get<PdfDictionary>("Outlines"));
            if (document.Form.Exists)
            {
                foreach (PdfField field in document.Form.GetAllFields())
                {
                    actions += Remove(field.Dictionary, "AA");
                }
            }
        }

        if (options.Metadata)
        {
            if (document.Trailer.ContainsKey("Info"))
            {
                document.Trailer.Remove("Info");
                metadata++;
            }

            metadata += Remove(catalog, "Metadata");
        }

        if (options.PrivateData)
        {
            privateData += Remove(catalog, "PieceInfo") + Remove(catalog, "SpiderInfo");
        }

        for (int i = 0; i < document.Pages.Count; i++)
        {
            PdfPage page = document.Pages[i];
            if (options.Metadata)
            {
                metadata += Remove(page.Dictionary, "Metadata");
            }

            if (options.Thumbnails)
            {
                thumbnails += Remove(page.Dictionary, "Thumb");
            }

            if (options.PrivateData)
            {
                privateData += Remove(page.Dictionary, "PieceInfo");
            }

            if (options.JavaScript)
            {
                actions += Remove(page.Dictionary, "AA");
            }

            foreach (PdfAnnotation annotation in page.Annotations.ToList())
            {
                bool comment = annotation is PdfMarkupAnnotation or PdfPopupAnnotation;
                bool attachment = annotation is PdfFileAttachmentAnnotation;
                if ((options.Comments && comment) || (options.Attachments && attachment))
                {
                    if (AnnotationRemoval.Remove(page, annotation, counters))
                    {
                        if (attachment && options.Attachments)
                        {
                            attachments++;
                        }
                        else
                        {
                            comments++;
                        }
                    }

                    continue;
                }

                if (options.JavaScript)
                {
                    actions += Remove(annotation.Dictionary, "AA");
                    if (annotation.Dictionary.Get<PdfDictionary>("A") is { } action && !Kept(action))
                    {
                        annotation.Dictionary.Remove("A");
                        actions++;
                    }
                }
            }

        }

        StructureCleanup.Apply(document, counters);
        AnnotationRemoval.Empty(document, counters);
        ContentGraph.Sweep(document, counters.Candidates);
        if (options.Metadata || options.Attachments || options.PrivateData)
        {
            (int moreMetadata, int moreAttachments, int morePrivate) = RemoveEverywhere(document, options);
            metadata += moreMetadata;
            attachments += moreAttachments;
            privateData += morePrivate;
        }

        return new PdfSanitizeResult(metadata, actions, attachments, layers, comments, fields, thumbnails, privateData);
    }

    /// <summary>Takes the values out of fields that <see cref="PdfForm.Reset"/> leaves: parents', widgets' and rich copies.</summary>
    private static void ClearValues(PdfForm form)
    {
        HashSet<PdfArray> listed = new(ReferenceEqualityComparer.Instance);
        foreach (PdfField field in form.GetAllFields())
        {
            field.Dictionary.Remove("RV");
            if (!field.IsTerminal)
            {
                field.Dictionary.Remove("V");
                field.Dictionary.Remove("I");
                continue;
            }

            foreach (PdfWidgetAnnotation widget in field.WidgetsNotListed(listed))
            {
                if (!ReferenceEquals(widget.Dictionary, field.Dictionary))
                {
                    widget.Dictionary.Remove("V");
                    widget.Dictionary.Remove("RV");
                }
            }
        }
    }

    /// <summary>
    /// Takes the glyphs of hidden optional content out of every content stream, as redaction takes them, the glyphs around
    /// them kept in place; its other content goes when the layers are removed.
    /// </summary>
    private static void RemoveHiddenText(PdfDocument document, RedactionCounters counters)
    {
        Rendering.OptionalContent visibility = new(document, PdfRenderIntent.Display, null, null);
        ContentRedactor redactor = new(document, [], [], PdfRedactionOptions.Default, counters, visibility.IsVisible);
        foreach (PdfPage page in document.Pages)
        {
            PdfContent content = page.GetContent();
            ContentGraph.Use(content, page.Resources, counters.Candidates);
            counters.Page = page.Dictionary;
            if (redactor.Redact(content, page.Resources, new PdfGraphicsState(PdfMatrix.Identity), page.Dictionary, 0) is PdfContent redacted)
            {
                page.SetContent(redacted);
            }
        }

        counters.Page = null;
        foreach ((PdfStream stream, PdfDictionary? resources) in ContentGraph.All(document).Streams)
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

            if (redactor.Redact(content, resources, new PdfGraphicsState(PdfMatrix.Identity), stream.Dictionary, 0) is PdfContent redacted)
            {
                stream.SetDecodedBytes(redacted.ToBytes());
            }
        }
    }

    /// <summary>
    /// Removes associated files, metadata streams and private application data from every object the document reaches,
    /// whatever holds them.
    /// </summary>
    private static (int Metadata, int Attachments, int PrivateData) RemoveEverywhere(PdfDocument document, PdfSanitizeOptions options)
    {
        int metadata = 0, attachments = 0, privateData = 0;
        HashSet<PdfObject> seen = new(ReferenceEqualityComparer.Instance);
        Stack<PdfObject> pending = new(document.Trailer.Entries.Select(e => e.Value));
        while (pending.TryPop(out PdfObject? raw))
        {
            PdfObject value = raw.Resolve();
            if (value is PdfArray array)
            {
                if (seen.Add(array))
                {
                    for (int i = 0; i < array.Count; i++)
                    {
                        pending.Push(array[i]);
                    }
                }

                continue;
            }

            PdfDictionary? dictionary = value is PdfStream stream ? stream.Dictionary : value as PdfDictionary;
            if (dictionary is null || !seen.Add(dictionary))
            {
                continue;
            }

            // The keys are told from resources that happen to have the same name by what they hold.
            if (options.Metadata && dictionary.Get("Metadata") is PdfStream xmp && xmp.Dictionary.GetName("Subtype")?.Value is not ("Image" or "Form")
                && xmp.Dictionary.Get("PatternType") is null)
            {
                metadata += Remove(dictionary, "Metadata");
            }

            if (options.Attachments && dictionary.Get("AF") is PdfObject files && IsFiles(files))
            {
                attachments += Remove(dictionary, "AF");
            }

            if (options.PrivateData && dictionary.Get("PieceInfo") is PdfDictionary)
            {
                privateData += Remove(dictionary, "PieceInfo");
            }

            foreach ((PdfName _, PdfObject item) in dictionary.Entries)
            {
                pending.Push(item);
            }
        }

        return (metadata, attachments, privateData);
    }

    private static bool IsFiles(PdfObject value)
    {
        return value switch
        {
            PdfArray array => Enumerable.Range(0, array.Count).All(i => array.Get(i) is PdfDictionary file && IsFile(file)),
            PdfDictionary file => IsFile(file),
            _ => false,
        };

        static bool IsFile(PdfDictionary file)
        {
            return file.GetName("Type")?.Value == "Filespec" || file.ContainsKey("EF") || file.ContainsKey("F") || file.ContainsKey("UF");
        }
    }

    /// <summary>Whether an action and every action after it (<c>/Next</c>) only go somewhere in the document.</summary>
    private static bool Kept(PdfDictionary action)
    {
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        Queue<PdfDictionary> queue = new([action]);
        while (queue.Count > 0)
        {
            PdfDictionary next = queue.Dequeue();
            if (!seen.Add(next))
            {
                continue;
            }

            // A chain too long to look through is not kept.
            if (seen.Count > 1000)
            {
                return false;
            }

            if (next.GetName("S")?.Value is not string kind || !KeptActions.Contains(kind))
            {
                return false;
            }

            switch (next.Get("Next")?.Resolve())
            {
                case PdfDictionary single:
                    queue.Enqueue(single);
                    break;
                case PdfArray many:
                    foreach (PdfObject item in many)
                    {
                        if (item.Resolve() is PdfDictionary dictionary)
                        {
                            queue.Enqueue(dictionary);
                        }
                    }

                    break;
            }
        }

        return true;
    }

    /// <summary>Removes every bookmark action that is not a go-to, keeping the bookmarks themselves.</summary>
    private static int CleanOutline(PdfDictionary? outline)
    {
        int removed = 0;
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        Stack<PdfDictionary?> stack = new([outline?.Get<PdfDictionary>("First")]);
        while (stack.TryPop(out PdfDictionary? item) && seen.Count < 1_000_000)
        {
            if (item is null || !seen.Add(item))
            {
                continue;
            }

            if (item.Get<PdfDictionary>("A") is { } action && !Kept(action))
            {
                item.Remove("A");
                removed++;
            }

            stack.Push(item.Get<PdfDictionary>("Next"));
            stack.Push(item.Get<PdfDictionary>("First"));
        }

        return removed;
    }

    private static int Remove(PdfDictionary dictionary, string key)
    {
        if (!dictionary.ContainsKey(key))
        {
            return 0;
        }

        dictionary.Remove(key);
        return 1;
    }
}
