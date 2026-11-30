namespace Egap.Documents;

/// <summary>
/// Which tracked changes <see cref="RevisionView.Markup"/> shows in balloons in the margin instead of in the text, as Word's
/// Balloons choices do.
/// </summary>
public enum RevisionBalloons
{
    /// <summary>
    /// Every change shows in the text: inserted text underlined, deleted text struck through, formatting changes with a dotted
    /// underline. The default.
    /// </summary>
    Inline,

    /// <summary>
    /// Formatting changes go to balloons (Word's Show Only Formatting in Balloons): they show in their new look with no
    /// mark, and a small triangle marks where each one starts; insertions and deletions show in the text.
    /// </summary>
    Formatting,

    /// <summary>
    /// Deletions and formatting changes go to balloons (Word's Show Revisions in Balloons): deleted and moved-away text is
    /// left out of the lines, which break as if it were not there, and a small triangle marks its place; inserted text is
    /// underlined, moved text has a green double underline.
    /// </summary>
    Revisions,
}
