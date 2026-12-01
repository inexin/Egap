namespace Egap.Pdf;

/// <summary>
/// A comment in <see cref="PdfFormData"/>, as FDF's <c>/Annots</c> (ISO 32000-2, 12.7.8.3) and XFDF's
/// <c>&lt;annots&gt;</c> (ISO 19444-1) carry them: a markup annotation not stored in any document, the index of the page it
/// belongs on, its popup, and the comment it replies to.
/// </summary>
/// <remarks>
/// Notes, free text, lines, squares, circles, polygons, polylines, text markup, carets, stamps, ink and redactions are
/// carried. Appearance streams are not: <see cref="PdfDocument.ImportComments(PdfFormData)"/> draws the appearance where Egap
/// draws the subtype (<see cref="PdfAnnotation.UpdateAppearance"/>). File attachments and other annotations are left out.
/// </remarks>
public sealed class PdfFormComment
{
    /// <summary>The subtypes carried as comments.</summary>
    internal static readonly HashSet<string> Subtypes = new(StringComparer.Ordinal)
    {
        "Text", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline", "Squiggly",
        "StrikeOut", "Caret", "Stamp", "Ink", "Redact",
    };

    /// <summary>A comment for a page: a new annotation, made with a subtype's constructor and not added to a page.</summary>
    /// <exception cref="ArgumentException">
    /// The annotation is stored in a document (export those with <see cref="PdfDocument.ExportComments(IEnumerable{int}?)"/>)
    /// or is a file attachment.
    /// </exception>
    public PdfFormComment(int pageIndex, PdfMarkupAnnotation annotation)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentNullException.ThrowIfNull(annotation);
        if (annotation.Document is not null || annotation.Reference is not null)
        {
            throw new ArgumentException("A comment holds a new annotation; one stored in a document is copied by PdfDocument.ExportComments.", nameof(annotation));
        }

        if (!Subtypes.Contains(annotation.Subtype))
        {
            throw new ArgumentException($"{annotation.Subtype} annotations are not carried as comments.", nameof(annotation));
        }

        PageIndex = pageIndex;
        Annotation = annotation;
    }

    /// <summary>The index of the page the comment belongs on, from 0.</summary>
    public int PageIndex { get; }

    /// <summary>The annotation, with its dictionary; it is copied when imported, so one set of comments can go into several documents.</summary>
    public PdfMarkupAnnotation Annotation { get; }

    /// <summary>The comment this one replies to or is grouped with (<c>/IRT</c>); <see langword="null"/> for none.</summary>
    public PdfFormComment? InReplyTo { get; set; }

    /// <summary>Where the comment's popup is (its <c>/Popup</c>'s <c>/Rect</c>); <see langword="null"/> for no popup.</summary>
    public PdfRectangle? PopupRectangle { get; set; }

    /// <summary>Whether the popup starts open.</summary>
    public bool PopupOpen { get; set; }

    /// <summary>
    /// The name (<c>/NM</c>) of the annotation replied to when it is not among the comments read, such as one already in the
    /// PDF; imports look it up on the page.
    /// </summary>
    internal string? InReplyToName { get; set; }

    /// <summary>The subtype, page and contents, for debugging.</summary>
    public override string ToString()
    {
        return $"{Annotation.Subtype} on page {PageIndex + 1}: {Annotation.Contents}";
    }
}

/// <summary>What <see cref="PdfDocument.ImportComments(PdfFormData)"/> did with each comment.</summary>
/// <param name="Added">The annotations added, in the order of the comments.</param>
/// <param name="AlreadyPresent">
/// Comments left out because an annotation with the same name (<c>/NM</c>) is on their page already, so that importing a
/// file twice adds its comments once; replies to them go to the annotation that is there.
/// </param>
/// <param name="NotOnAPage">Comments left out because the document has no page of their index.</param>
public sealed record PdfCommentImportResult(
    IReadOnlyList<PdfMarkupAnnotation> Added,
    IReadOnlyList<PdfFormComment> AlreadyPresent,
    IReadOnlyList<PdfFormComment> NotOnAPage);
