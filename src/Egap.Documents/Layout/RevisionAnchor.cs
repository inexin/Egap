using Egami.Pixels;

namespace Egap.Documents.Layout;

/// <summary>
/// Where a tracked change that shows in a balloon sits in a paragraph's laid-out text: a zero-width place at
/// <see cref="Index"/>, the change, and the text the balloon shows (the deleted text, joined over the inlines of one change).
/// </summary>
internal sealed class RevisionAnchor(int index, Node node, Revision? revision, FormatRevision? format, string text, Rgba8 color)
{
    /// <summary>The change's colour: its author's, or green for a move.</summary>
    public Rgba8 Color { get; } = color;

    /// <summary>
    /// Whether the anchor mark points up: for a formatting change and a move's source; a deletion's and a move's destination
    /// point down.
    /// </summary>
    public bool PointsUp => Revision is null or { Kind: RevisionKind.MoveFrom };

    /// <summary>The place in the paragraph's text (its <see cref="ParagraphContent.Text"/>), before the character there.</summary>
    public int Index { get; } = index;

    /// <summary>The first node of the change: an inline, or the paragraph for a change to its mark or formatting.</summary>
    public Node Node { get; } = node;

    /// <summary>A deletion or move away, or null for a formatting change.</summary>
    public Revision? Revision { get; } = revision;

    /// <summary>A formatting change, or null.</summary>
    public FormatRevision? Format { get; } = format;

    /// <summary>The text the change took out (a pilcrow for a paragraph mark), empty for a formatting change.</summary>
    public string Text { get; internal set; } = text;

    /// <summary>For a formatting change, where the text it covers ends so far, to join the next run with the same change.</summary>
    internal int End { get; set; } = index;
}

/// <summary>A <see cref="RevisionAnchor"/> placed on a page: its line, and its x and baseline from the page's top left, in points.</summary>
internal readonly record struct PageRevisionAnchor(RevisionAnchor Anchor, LineBox Line, double X, double Baseline);
