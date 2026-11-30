namespace Egap.Documents;

/// <summary>
/// Which kinds of markup a document asks to show when its tracked changes and comments are shown (Word's Show Markup
/// choices, saved in DOCX as <c>w:revisionView</c>, ECMA-376 Part 1, 17.15.1.69). Everything shows by default.
/// </summary>
public sealed record MarkupVisibility
{
    /// <summary>Everything shows: Word's default.</summary>
    public static MarkupVisibility All { get; } = new();

    /// <summary>
    /// Whether markup shows at all. Kept for writing back; layout does not read it: in <see cref="RevisionView.Markup"/>,
    /// the other flags say what shows.
    /// </summary>
    public bool Markup { get; init; } = true;

    /// <summary>Whether comments show. Kept for writing back; how comments go into a PDF is the export's choice.</summary>
    public bool Comments { get; init; } = true;

    /// <summary>
    /// Whether inserted and deleted text is marked. When off, <see cref="RevisionView.Markup"/> shows inserted text plain and
    /// leaves deleted text out, as Word prints it; change bars still show.
    /// </summary>
    public bool InsertionsAndDeletions { get; init; } = true;

    /// <summary>Whether formatting changes are marked. When off, <see cref="RevisionView.Markup"/> shows them in their new look only.</summary>
    public bool Formatting { get; init; } = true;

    /// <summary>Whether ink annotations show. Kept for writing back.</summary>
    public bool InkAnnotations { get; init; } = true;
}
