namespace Egap.Documents.Layout;

/// <summary>
/// Footnotes and endnotes (Phase 6 Build Plan task 20): a footnote goes at the foot of the page its reference is on, under
/// a short separator line, the body giving up the room it needs; endnotes follow the document's last text. Each note's text
/// starts with its mark.
/// </summary>
internal sealed partial class Paginator
{
    /// <summary>Space Word leaves for the separator line above a page's footnotes.</summary>
    private const double SeparatorHeight = 12;

    private readonly Dictionary<(Footnote Note, double Width), double> noteHeights = [];

    /// <summary>The footnotes referenced in the text between <paramref name="start"/> and <paramref name="end"/>.</summary>
    private static IEnumerable<Footnote> NotesIn(ParagraphContent content, int start, int end)
    {
        foreach (InlineSpan span in content.Spans)
        {
            if (span.Node is Footnote { Kind: NoteKind.Footnote } note && span.Start >= start && span.Start < end)
            {
                yield return note;
            }
        }

        if (content.UnmarkedNotes is { } unmarked)
        {
            // One at the end of the text goes with the last line.
            int length = content.Text.Text.Length;
            foreach ((int index, Footnote note) in unmarked)
            {
                if (note.Kind == NoteKind.Footnote && ((index >= start && index < end) || (index >= length && end >= length)))
                {
                    yield return note;
                }
            }
        }
    }

    /// <summary>A footnote's height at the note area's width.</summary>
    private double NoteHeight(Footnote note)
    {
        double width = NoteWidth;
        if (!noteHeights.TryGetValue((note, width), out double height))
        {
            measuring++;
            (_, height) = LayNote(note, 0, 0, width);
            measuring--;
            noteHeights[(note, width)] = height;
        }

        return height;
    }

    private double NoteWidth => page!.NotesWidth(column);

    // Whether a paragraph laid out so far holds a footnote: without one, no room is looked for. Rows, flex lines and grid
    // rows are measured before they are placed, so theirs are known by then.
    private bool hasFootnotes;

    /// <summary>Whether a footnote's reference is in the body's own text, not in a header, a text box or a note.</summary>
    private static bool InBody(Footnote note)
    {
        for (Node? node = note.Parent; node is not null; node = node.Parent)
        {
            if (node is Story)
            {
                return node is Body;
            }
        }

        return false;
    }

    /// <summary>
    /// The room at the column's foot the footnotes of <paramref name="blocks"/> that are not there yet take, the separator
    /// they would bring included.
    /// </summary>
    private double NotesRoomOf(IEnumerable<Block> blocks)
    {
        if (!hasFootnotes || page is null || measuring > 0)
        {
            return 0;
        }

        double room = 0;
        foreach (Block block in blocks)
        {
            foreach (Footnote note in block.Descendants<Footnote>())
            {
                if (note.Kind == NoteKind.Footnote && note.Revision?.Removes != true && !page.HasNote(note) && InBody(note))
                {
                    room += NoteHeight(note);
                }
            }
        }

        return room > 0 && page.NoNotes(column) ? room + SeparatorHeightOf(page.Section, NoteWidth) : room;
    }

    /// <summary>The room the notes of the text from <paramref name="start"/> to <paramref name="end"/> would add on this page, the separator aside.</summary>
    private double NotesRoom(ParagraphContent content, int start, int end)
    {
        double room = 0;
        if (!content.HasFootnote)
        {
            return room;
        }

        foreach (Footnote note in NotesIn(content, start, end))
        {
            if (!page!.HasNote(note))
            {
                room += NoteHeight(note);
            }
        }

        return room;
    }

    /// <summary>Adds the footnotes referenced in a placed line to the page, at the foot of its column.</summary>
    private void TakeNotes(ParagraphContent content, int start, int end, bool bodyOnly = false)
    {
        if (measuring > 0 || page is null || !content.HasFootnote)
        {
            return;
        }

        foreach (Footnote note in NotesIn(content, start, end))
        {
            if (!page.HasNote(note) && (!bodyOnly || InBody(note)))
            {
                double separator = page.NoNotes(column) ? SeparatorHeightOf(page.Section, NoteWidth) : 0;
                page.AddNote(column, note, NoteHeight(note) + separator);
            }
        }
    }

    /// <summary>The height of the separator above a section's footnotes: Word's, or that of the section's own separator.</summary>
    internal double SeparatorHeightOf(Section current, double width)
    {
        if (current.NoteSeparator is not { } separator)
        {
            return SeparatorHeight;
        }

        if (separator.Blocks.Count == 0)
        {
            return 0;
        }

        measuring++;
        try
        {
            return LayStory(separator, 0, 0, width).Height;
        }
        finally
        {
            measuring--;
        }
    }

    /// <summary>A section's own footnote separator, laid out at <paramref name="top"/>.</summary>
    internal List<LayoutBox> LaySeparator(NoteStory separator, double x, double top, double width) => LayStory(separator, x, top, width).Blocks;

    /// <summary>A note's text with its mark in front, laid out at <paramref name="top"/>.</summary>
    internal (List<LayoutBox> Blocks, double Height) LayNote(Footnote note, double x, double top, double width)
    {
        notePrefix = note;
        try
        {
            return LayStory(note.Story, x, top, width);
        }
        finally
        {
            notePrefix = null;
        }
    }

    /// <summary>Endnotes after the last text of the document, each with its mark, under a separator.</summary>
    private void FlowEndnotes()
    {
        List<Footnote> endnotes = [.. document.Descendants<Footnote>().Where(n => n.Kind == NoteKind.Endnote && n.Revision?.Removes != true)];
        if (endnotes.Count == 0 || page is null)
        {
            return;
        }

        y += SeparatorHeight;
        foreach (Footnote note in endnotes)
        {
            notePrefix = note;
            try
            {
                FlowBlocks(note.Story.Blocks);
            }
            finally
            {
                notePrefix = null;
            }
        }
    }

    // The note whose first paragraph is being laid out, to put its mark in front.
    private Footnote? notePrefix;
}
