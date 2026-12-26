using Egap.Pdf.Annotations;

namespace Egap.Pdf;

/// <summary>
/// A page of another document drawn on a page of this one, such as by a form XObject from
/// <see cref="PdfPage.ToFormXObject(PdfDocument, PdfPageBox, bool)"/>: what <see cref="PdfDocument.AddPlacedAnnotations"/> needs
/// to bring the page's form fields and links along.
/// </summary>
/// <param name="Source">The page drawn.</param>
/// <param name="Target">The page of this document it is drawn on.</param>
/// <param name="Matrix">The matrix from the source page's default user space to the target page's.</param>
public sealed record PdfPagePlacement(PdfPage Source, PdfPage Target, PdfMatrix Matrix)
{
    /// <summary>Whether the page's form fields come along, fillable; on by default. Draw the page without them then.</summary>
    public bool FormFields { get; init; } = true;

    /// <summary>Whether the page's links come along; on by default.</summary>
    public bool Links { get; init; } = true;
}

/// <summary>A form field renamed because the document had a field of its name.</summary>
/// <param name="Name">The name it had.</param>
/// <param name="NewName">The name it has now.</param>
public sealed record PdfFieldRename(string Name, string NewName);

/// <summary>What <see cref="PdfDocument.AddPlacedAnnotations"/> brought along.</summary>
/// <param name="Widgets">The form field widgets added to pages.</param>
/// <param name="Links">The links added to pages.</param>
/// <param name="RenamedFields">The top-level fields renamed because the document had a field of the name.</param>
public sealed record PdfPlacedAnnotationsResult(int Widgets, int Links, IReadOnlyList<PdfFieldRename> RenamedFields);

/// <content>Form fields and links of pages drawn on other pages.</content>
public sealed partial class PdfDocument
{
    /// <summary>
    /// Adds the form fields and links of pages drawn on this document's pages, moved to where each page is drawn, so the
    /// fields stay fillable and the links keep working. Fields join this document's form as imported pages' do: a top-level
    /// field whose name is taken is renamed with a suffix (<c>Name_2</c>), each renaming in the result. A page's fields come
    /// along once, for the first placement that asks for them; links come along for every placement. A link to another page
    /// of the same document leads to where that page is placed first, and is left out when the page is not placed; links to
    /// web addresses and other files are kept as they are.
    /// A field placed turned by quarter turns is turned with its page; placed skewed, mirrored or at another angle it keeps
    /// the appearance it had, with a warning.
    /// </summary>
    /// <example>
    /// <code>
    /// PdfFormXObject form = source.Pages[0].ToFormXObject(target, PdfPageBox.CropBox, drawFormFields: false);
    /// using (PdfCanvas canvas = new(target.Pages[0]))
    /// {
    ///     canvas.DrawForm(form, new RectF(0, 0, (float)form.Width, (float)form.Height));
    /// }
    ///
    /// target.AddPlacedAnnotations([new PdfPagePlacement(source.Pages[0], target.Pages[0], PdfMatrix.Identity)]);
    /// </code>
    /// </example>
    /// <param name="placements">Where each page is drawn; pages must come from other open documents.</param>
    /// <exception cref="ArgumentNullException"><paramref name="placements"/> is null or holds null.</exception>
    /// <exception cref="ArgumentException">A placement's target page is not this document's, or its source page is.</exception>
    public PdfPlacedAnnotationsResult AddPlacedAnnotations(IEnumerable<PdfPagePlacement> placements)
    {
        ArgumentNullException.ThrowIfNull(placements);
        List<PdfPagePlacement> all = [.. placements];
        foreach (PdfPagePlacement placement in all)
        {
            ArgumentNullException.ThrowIfNull(placement, nameof(placements));
            if (!ReferenceEquals(placement.Target.Document, this) || placement.Target.Reference is null)
            {
                throw new ArgumentException("A placement's target page must be a page of this document.", nameof(placements));
            }

            if (ReferenceEquals(placement.Source.Document, this))
            {
                throw new ArgumentException("A placement's source page must come from another document.", nameof(placements));
            }
        }

        return Egap.Pdf.Pages.PlacedAnnotations.Add(this, all);
    }
}
