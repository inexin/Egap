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

    /// <summary>The least of a footnote too long for any page that starts on its reference's page.</summary>
    private const double LeastNotePart = 30;

    /// <summary>The room a footnote going on from the page before leaves for the body's own text.</summary>
    private const double BodyRoom = 36;

    private readonly Dictionary<(Footnote Note, double Width), double> noteHeights = [];

    // The footnotes, or the rest of them, that go on on the next columns.
    private readonly List<(Footnote Note, Cursor Start)> carriedNotes = [];
    private (PageBuilder? Page, int Column) carriedInto;

    /// <summary>
    /// The footnotes of the column and those going on after it, and the page's floats, to go back to when what follows is
    /// not kept.
    /// </summary>
    private NoteMark MarkNotes()
    {
        (int count, double height) = page!.MarkNotes(column);
        return new NoteMark(count, height, carriedNotes.Count, page.Floats.Count);
    }

    /// <summary>
    /// Takes back the footnotes added since <paramref name="mark"/>, with the rest of any that was split, so that laying
    /// their lines again adds them whole, and the floats those lines placed on the page.
    /// </summary>
    private void RestoreNotes(NoteMark mark)
    {
        page!.RestoreNotes(column, (mark.Count, mark.Height));
        carriedNotes.RemoveRange(mark.Carried, carriedNotes.Count - mark.Carried);
        if (page.Floats.Count > mark.Floats)
        {
            page.Floats.RemoveRange(mark.Floats, page.Floats.Count - mark.Floats);
        }
    }

    private readonly record struct NoteMark(int Count, double Height, int Carried, int Floats);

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

    /// <summary>Whether notes <paramref name="height"/> tall fit no column with a line that tall beside them.</summary>
    private bool TooTall(double height, double lineHeight) =>
        height > 0 && height + lineHeight > page!.Geometry.BodyBottom - page.Geometry.BodyTop + 0.01;

    /// <summary>
    /// Adds the footnotes referenced in a placed line to the page, at the foot of its column. Those too long for a page with
    /// their line are split: they take the room below the line and go on on the next pages.
    /// </summary>
    private void TakeNotes(ParagraphContent content, int start, int end, bool bodyOnly = false, double? lineBottom = null, double lineHeight = 0)
    {
        if (measuring > 0 || page is null || !content.HasFootnote)
        {
            return;
        }

        bool tooTall = false;
        if (lineBottom is not null)
        {
            double all = NotesRoom(content, start, end);
            tooTall = TooTall(all > 0 ? all + SeparatorHeightOf(page.Section, NoteWidth) : 0, lineHeight);
        }

        foreach (Footnote note in NotesIn(content, start, end))
        {
            if (page.HasNote(note) || (bodyOnly && !InBody(note)) || carriedNotes.Exists(c => c.Note == note))
            {
                continue;
            }

            double separator = page.NoNotes(column) ? SeparatorHeightOf(page.Section, NoteWidth) : 0;
            double room = lineBottom is double bottom ? page.ColumnBottom(column) - bottom : 0;
            if (tooTall && NoteHeight(note) + separator > room + 0.01)
            {
                if (carriedNotes.Count > 0)
                {
                    carriedNotes.Add((note, default));
                }
                else if (AddNotePart(note, default, room - separator, separator) is { } rest)
                {
                    carriedNotes.Add((note, rest));
                }
            }
            else
            {
                page.AddNote(column, note, NoteHeight(note) + separator);
            }
        }
    }

    /// <summary>Puts as much of a note from <paramref name="start"/> as fits <paramref name="room"/> at the column's foot; where the rest starts.</summary>
    private Cursor? AddNotePart(Footnote note, Cursor start, double room, double separator)
    {
        double limit = Math.Max(1, room);
        measuring++;
        (_, double height, Cursor? stop) = LayNotePart(note, 0, 0, NoteWidth, start, limit);
        measuring--;
        page!.AddNote(column, note, height + separator, new NotePart(note, start, limit));
        return stop;
    }

    /// <summary>Puts the notes going on from before at the foot of a new column, leaving room for some of the body's text.</summary>
    private void PlaceCarriedNotes()
    {
        while (carriedNotes.Count > 0)
        {
            (Footnote note, Cursor start) = carriedNotes[0];
            double separator = page!.NoNotes(column) ? SeparatorHeightOf(page.Section, NoteWidth) : 0;
            double room = page.ColumnBottom(column) - page.ColumnTop(column) - BodyRoom - separator;
            if (room < LeastNotePart && carriedInto == (page, column))
            {
                return;
            }

            carriedInto = (page, column);
            if (start == default && NoteHeight(note) <= room + 0.01)
            {
                page.AddNote(column, note, NoteHeight(note) + separator);
                carriedNotes.RemoveAt(0);
            }
            else if (AddNotePart(note, start, room, separator) is { } rest)
            {
                carriedNotes[0] = (note, rest);
                return;
            }
            else
            {
                carriedNotes.RemoveAt(0);
            }
        }
    }

    private (List<LayoutBox> Blocks, double Height, Cursor? Stop) LayNotePart(Footnote note, double x, double top, double width, Cursor start, double limit)
    {
        notePrefix = note;
        try
        {
            return LayBlocksFrom(note.Story.Blocks, x, top, width, limit, start, splitTables: true);
        }
        finally
        {
            notePrefix = null;
        }
    }

    /// <summary>
    /// A note, or a part of one, laid out on the page being built, which its page fields show; its floating objects go to
    /// <paramref name="floating"/>.
    /// </summary>
    internal (List<LayoutBox> Blocks, double Height) LayNoteOn(PageBuilder target, int stack, NotePart part, double x, double top, double width, List<PlacedFloat> floating)
    {
        (PageBuilder? Page, int Column, int Number, Section? Section) before = (page, column, pageNumber, section);
        (page, column, pageNumber, section) = (target, Math.Min(stack, target.Columns.Count - 1), target.Number, target.Section);
        ColumnGeometry? outer = noteColumn;
        noteColumn = new ColumnGeometry(x, width);
        int mark = target.Floats.Count;
        try
        {
            if (part.Limit is not double limit)
            {
                return LayNote(part.Note, x, top, width);
            }

            (List<LayoutBox> blocks, double height, _) = LayNotePart(part.Note, x, top, width, part.Start, limit);
            return (blocks, height);
        }
        finally
        {
            floating.AddRange(target.Floats.GetRange(mark, target.Floats.Count - mark));
            target.Floats.RemoveRange(mark, target.Floats.Count - mark);
            (page, column, pageNumber, section) = before;
            noteColumn = outer;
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
