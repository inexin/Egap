namespace Egap.Pdf;

/// <summary>Comments in and out of FDF and XFDF (ISO 32000-2, 12.7.8.3; ISO 19444-1).</summary>
public sealed partial class PdfDocument
{
    /// <summary>
    /// Adds the comments of form data to their pages: each annotation is copied, gets its appearance drawn where Egap draws
    /// the subtype (<see cref="PdfAnnotation.UpdateAppearance"/>), its popup, and its <c>/IRT</c> pointing at the annotation
    /// it replies to, which is added first. A comment whose name (<c>/NM</c>) is on its page already is left out, so
    /// importing a file twice adds its comments once.
    /// </summary>
    public PdfCommentImportResult ImportComments(PdfFormData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        List<PdfMarkupAnnotation> added = [];
        List<PdfFormComment> present = [];
        List<PdfFormComment> outside = [];
        Dictionary<PdfFormComment, PdfMarkupAnnotation?> done = new(ReferenceEqualityComparer.Instance);
        HashSet<PdfFormComment> busy = new(ReferenceEqualityComparer.Instance);
        int pageCount = Pages.Count;
        Dictionary<int, Dictionary<string, PdfMarkupAnnotation>> names = [];

        PdfMarkupAnnotation? Named(int pageIndex, string name)
        {
            if (!names.TryGetValue(pageIndex, out Dictionary<string, PdfMarkupAnnotation>? onPage))
            {
                onPage = new(StringComparer.Ordinal);
                foreach (PdfMarkupAnnotation annotation in Pages[pageIndex].Annotations.OfType<PdfMarkupAnnotation>())
                {
                    if (annotation.Name is string key)
                    {
                        onPage.TryAdd(key, annotation);
                    }
                }

                names[pageIndex] = onPage;
            }

            return onPage.GetValueOrDefault(name);
        }

        // Whether a comment needs nothing added: handled already, for a page there is not, or on its page already.
        bool Settled(PdfFormComment comment, out PdfMarkupAnnotation? annotation)
        {
            if (done.TryGetValue(comment, out annotation))
            {
                return true;
            }

            if (comment.PageIndex >= pageCount)
            {
                done[comment] = null;
                outside.Add(comment);
                return true;
            }

            if (comment.Annotation.Name is string name && Named(comment.PageIndex, name) is PdfMarkupAnnotation existing)
            {
                done[comment] = annotation = existing;
                present.Add(comment);
                return true;
            }

            return false;
        }

        Stack<PdfFormComment> chain = new();

        void Import(PdfFormComment comment)
        {
            if (Settled(comment, out _))
            {
                return;
            }

            // The parents go in first so each reply can point at its own; a loop of replies is broken where it closes. A
            // chain is walked in a loop, however long it is.
            PdfMarkupAnnotation? parent;
            PdfFormComment at = comment;
            while (true)
            {
                chain.Push(at);
                busy.Add(at);
                if (at.InReplyTo is PdfFormComment reply && !busy.Contains(reply))
                {
                    if (Settled(reply, out parent))
                    {
                        break;
                    }

                    at = reply;
                }
                else
                {
                    parent = at.InReplyToName is string parentName ? Named(at.PageIndex, parentName) : null;
                    break;
                }
            }

            while (chain.TryPop(out PdfFormComment? next))
            {
                busy.Remove(next);
                parent = Add(next, parent);
            }
        }

        PdfMarkupAnnotation? Add(PdfFormComment comment, PdfMarkupAnnotation? parent)
        {
            PdfPage page = Pages[comment.PageIndex];
            if (Forms.CommentCopy.Copy(comment.Annotation.Dictionary) is not PdfMarkupAnnotation copy)
            {
                done[comment] = null;
                return null;
            }

            PdfAnnotationCollection annotations = page.Annotations;
            annotations.Add(copy);
            if (parent?.Reference is PdfReference parentReference)
            {
                copy.Dictionary["IRT"] = parentReference;
            }

            if (comment.PopupRectangle is PdfRectangle popup)
            {
                annotations.StorePopup(copy, popup, comment.PopupOpen);
            }

            if (copy.Name is string copyName && names.TryGetValue(comment.PageIndex, out Dictionary<string, PdfMarkupAnnotation>? named))
            {
                named.TryAdd(copyName, copy);
            }

            done[comment] = copy;
            added.Add(copy);
            return copy;
        }

        foreach (PdfFormComment comment in data.Comments)
        {
            Import(comment);
        }

        return new PdfCommentImportResult(added, present, outside);
    }

    /// <summary>Adds the comments of FDF or XFDF bytes; see <see cref="ImportComments(PdfFormData)"/>.</summary>
    /// <exception cref="PdfException">The data is not form data, or is damaged past reading.</exception>
    public PdfCommentImportResult ImportComments(ReadOnlyMemory<byte> bytes)
    {
        return ImportComments(PdfFormData.Read(bytes));
    }

    /// <summary>Adds the comments of FDF or XFDF read from a stream; see <see cref="ImportComments(PdfFormData)"/>.</summary>
    /// <exception cref="PdfException">The data is not form data, or is damaged past reading.</exception>
    public PdfCommentImportResult ImportComments(Stream stream)
    {
        return ImportComments(PdfFormData.Read(stream));
    }

    /// <summary>
    /// The comments on pages, as form data to write as FDF or XFDF: each markup annotation Egap carries as a comment
    /// (<see cref="PdfFormComment"/>), copied without its appearance, with its popup's rectangle and the comment it replies
    /// to. Links, widgets, file attachments and other annotations are left out.
    /// </summary>
    /// <param name="pageIndexes">The pages, from 0; every page when <see langword="null"/>.</param>
    public PdfFormData ExportComments(IEnumerable<int>? pageIndexes = null)
    {
        PdfFormData data = new();
        List<int> indexes = pageIndexes is null ? [.. Enumerable.Range(0, Pages.Count)] : [.. pageIndexes.Distinct().Order()];
        Dictionary<PdfDictionary, PdfFormComment> comments = new(ReferenceEqualityComparer.Instance);
        List<(PdfMarkupAnnotation From, PdfFormComment To)> replies = [];
        long budget = Forms.CommentCopy.MaxExportedObjects;

        // FDF and XFDF write the name of the comment replied to with every reply.
        long replyNames = 64 << 20;
        int tooLarge = 0;
        foreach (int index in indexes)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index, nameof(pageIndexes));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Pages.Count, nameof(pageIndexes));
            foreach (PdfAnnotation annotation in Pages[index].Annotations)
            {
                if (annotation is not PdfMarkupAnnotation markup || !PdfFormComment.Subtypes.Contains(markup.Subtype))
                {
                    continue;
                }

                long name = markup.Dictionary.Get<PdfDictionary>("IRT")?.Get<PdfString>("NM")?.Bytes.Length ?? 0;
                if (name > replyNames || Forms.CommentCopy.Copy(markup.Dictionary, ref budget) is not PdfMarkupAnnotation copy)
                {
                    tooLarge++;
                    continue;
                }

                replyNames -= name;
                PdfFormComment comment = new(index, copy);
                if (markup.Popup is PdfPopupAnnotation popup && !popup.Rectangle.IsEmpty)
                {
                    comment.PopupRectangle = popup.Rectangle;
                    comment.PopupOpen = popup.IsOpen;
                }

                comments[markup.Dictionary] = comment;
                data.Comments.Add(comment);
                if (markup.Dictionary.ContainsKey("IRT"))
                {
                    replies.Add((markup, comment));
                }
            }
        }

        if (tooLarge > 0)
        {
            Log.Add(PdfWarningCode.FormDataIgnored, $"{tooLarge} comments were not exported: they hold more data than is copied.", objectNumber: null);
        }

        // The name of a comment that is not exported, which many replies can point to, is turned into text once.
        Dictionary<PdfString, string> texts = new(ReferenceEqualityComparer.Instance);
        foreach ((PdfMarkupAnnotation from, PdfFormComment to) in replies)
        {
            if (from.Dictionary.Get<PdfDictionary>("IRT") is PdfDictionary target)
            {
                if (comments.TryGetValue(target, out PdfFormComment? parent))
                {
                    to.InReplyTo = parent;
                }
                else
                {
                    if (target.Get<PdfString>("NM") is PdfString name)
                    {
                        to.InReplyToName = texts.TryGetValue(name, out string? text) ? text : texts[name] = name.ToText();
                    }
                }
            }
        }

        return data;
    }

    /// <summary>
    /// Writes the comments on pages as FDF or XFDF; see <see cref="ExportComments(IEnumerable{int}?)"/>.
    /// </summary>
    /// <param name="stream">Where the data goes.</param>
    /// <param name="format"><see cref="PdfFormDataFormat.Fdf"/> or <see cref="PdfFormDataFormat.Xfdf"/>, the formats with a place for comments.</param>
    /// <param name="pageIndexes">The pages, from 0; every page when <see langword="null"/>.</param>
    /// <param name="fileName">The PDF the comments belong to, written as FDF's <c>/F</c> or XFDF's <c>&lt;f href&gt;</c>.</param>
    /// <exception cref="ArgumentException">The format is XML or text, which have no place for comments.</exception>
    public void ExportComments(Stream stream, PdfFormDataFormat format, IEnumerable<int>? pageIndexes = null, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (format is not PdfFormDataFormat.Fdf and not PdfFormDataFormat.Xfdf)
        {
            throw new ArgumentException("Only FDF and XFDF carry comments.", nameof(format));
        }

        PdfFormData data = ExportComments(pageIndexes);
        data.FileName = fileName;
        data.Write(stream, format);
    }
}
