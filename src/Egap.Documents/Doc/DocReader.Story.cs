using System.Text;

using Egap.Documents.Word;

namespace Egap.Documents.Doc;

/// <summary>
/// The text of a part, paragraph by paragraph: a paragraph runs to its mark, its properties from the PAPX at the mark; its
/// characters split into runs where the character properties, the piece or a mark (a bookmark or comment range) change.
/// Tables are paragraphs in table: a cell ends at a cell mark, a row at a paragraph that ends the row (the TTP), which holds
/// the row's properties.
/// </summary>
internal sealed partial class DocReader
{
    private enum StoryKind
    {
        Main,
        Note,
        Header,
        Comment,
        TextBox,
    }

    private const int MaxGridColumns = 1024;

    /// <summary>A built cell with its left and right edges in twips, for the grid.</summary>
    private readonly record struct PlacedCell(Cell Cell, int Left, int Right);

    /// <summary>The table being built at one nesting level of a story.</summary>
    private sealed class TableLevel
    {
        public WordRowDefinition Definition { get; set; } = new();

        public Table? Table { get; set; }

        public Cell? Current { get; set; }

        public List<Cell> Cells { get; } = [];

        public List<List<PlacedCell>> Rows { get; } = [];

        /// <summary>The first row's left edge in twips, when the table's indent was taken from it.</summary>
        public int? IndentLeft { get; set; }
    }

    /// <summary>A mark between characters: a bookmark or comment range start or end, in the order it goes at its CP.</summary>
    private readonly record struct Marker(int Cp, int Order, Func<Inline> Make);

    private readonly List<Marker> markers = [];
    private int[] markerCps = [];
    private readonly Dictionary<int, (bool Locked, bool Dirty)> fieldEnds = [];
    private readonly Dictionary<int, (NoteKind Kind, int Start, int End)> notes = [];
    private readonly Dictionary<int, Comment> comments = [];
    private readonly HashSet<int> notesRead = [];
    private readonly HashSet<int> commentsPlaced = [];

    private sealed class StoryBuilder(DocReader reader, NodeCollection<Block> blocks, StoryKind kind)
    {
        private readonly Document document = reader.document;
        private readonly List<TableLevel> tables = [];
        private readonly Stack<FieldStart> fields = new();
        private readonly StringBuilder pending = new();
        private readonly List<Inline> carriedMarks = [];
        private Paragraph? paragraph;
        private DocChp? pendingChp;

        public void Read(int start, int end)
        {
            end = Math.Min(end, reader.text.Length);
            int cp = start;
            if (kind is StoryKind.Note or StoryKind.Comment && cp < end && reader.text.Chars[cp] is '\u0002' or '\u0005')
            {
                // The note's or comment's own reference mark, which the model leaves out of its story.
                cp++;
            }

            // Each turn moves past the paragraph's mark, so the text's length, which is limited, bounds the loop.
            while (cp < end)
            {
                reader.limits.Cancellation.ThrowIfCancellationRequested();
                int mark = reader.ParagraphEnd(cp, end);
                ReadParagraph(cp, mark);
                cp = mark + 1;
            }
        }

        private void ReadParagraph(int start, int mark)
        {
            (DocPap pap, DocRow row) = reader.ParagraphProperties(mark);
            int level = pap.Itap > 0 ? pap.Itap : pap.InTable ? 1 : 0;

            // Deeper nesting than the model keeps goes into the deepest table kept, as Container does.
            level = Math.Min(level, MaxLevel);
            char last = reader.text.Chars[mark];
            bool rowEnd = level == 1 ? pap.Ttp : level > 1 && pap.InnerTtp;
            if (rowEnd)
            {
                // The paragraph ending a row holds nothing but its mark, and the row's properties.
                TableLevel table = LevelAt(level);
                table.Definition = row.Build();
                RowEndMarks(table, start, mark);
                EndRow(level);
                return;
            }

            NodeCollection<Block> container = Container(level);
            paragraph = new Paragraph(document);
            ApplyParagraph(paragraph, pap, mark);
            foreach (Inline carried in carriedMarks)
            {
                Add(carried);
            }

            carriedMarks.Clear();
            ReadRuns(start, mark, pap.Style);
            if (last == '\f' && reader.mac is not null && !reader.macSectionMarks.Contains(mark))
            {
                // A page break of a Word 4 or 5 document ends its paragraph; only a section's last mark is a section mark.
                Flush();
                Add(new Break(document, BreakKind.Page));
            }

            container.AddTrusted(paragraph);
            paragraph = null;
            if (level > 0 && last == '\a' && (level == 1 || pap.InnerCell))
            {
                EndCell(level);
            }
            else if (level > 1 && pap.InnerCell)
            {
                EndCell(level);
            }
        }

        private void ApplyParagraph(Paragraph target, DocPap pap, int mark)
        {
            target.Format.CopyRaw(pap.Format);
            if (pap.Frame is { } frame)
            {
                target.Format.Frame = frame;
            }

            if (reader.styles[pap.Style]?.Style is ParagraphStyle style)
            {
                target.Style = style;
            }

            // A list the paragraph names; ilfo 0 takes away the style's list. The level, when the paragraph does not give it,
            // is the style's.
            if (pap.Ilfo is > 0 and int ilfo)
            {
                target.Format.List = reader.lists[ilfo] ?? List.None;
            }
            else if (pap.Ilfo is < 0 and int negated)
            {
                // [MS-DOC] 2.6.2: $F801 takes the paragraph out of any list; $F802 to $FFFF name a list by the negated
                // index, with the paragraph's own indents kept rather than the list level's.
                List? list = negated > -0x7FF ? reader.lists[-negated] : null;
                target.Format.List = list ?? List.None;
                if (list is not null)
                {
                    target.Format.LeftIndent ??= reader.StyleIndent(pap.Style, f => f.LeftIndent);
                    target.Format.FirstLineIndent ??= reader.StyleIndent(pap.Style, f => f.FirstLineIndent);
                }
            }
            else if (pap.Anld is { } anld && reader.lists.Number(anld, pap.NLvlAnm) is { } number)
            {
                target.Format.List = number;
                target.Format.ListLevel = 0;
            }
            else if (pap.Ilfo == 0)
            {
                target.Format.List = List.None;
            }

            if (pap.Ilvl is int ilvl && target.Format.ListLevel is null)
            {
                target.Format.ListLevel = Math.Clamp(ilvl, 0, 8);
            }

            DocChp chp = reader.CharacterProperties(mark, pap.Style);
            target.MarkFormat.CopyRaw(chp.Format);
            if (reader.RevisionOf(chp) is { } revision)
            {
                target.MarkRevision = revision;
            }
        }

        // A bookmark's or comment's mark at a row's end mark, which holds no content of its own: a range's end goes at the
        // end of the row's last cell, and a start in the paragraph after the row.
        private void RowEndMarks(TableLevel table, int start, int mark)
        {
            for (int i = reader.FirstMarker(start); i < reader.markers.Count && reader.markers[i].Cp <= mark; i++)
            {
                Inline inline = reader.markers[i].Make();
                if (reader.markers[i].Order == 0 && LastParagraph(table) is { } last)
                {
                    last.Inlines.AddTrusted(inline);
                }
                else
                {
                    carriedMarks.Add(inline);
                }
            }
        }

        private static Paragraph? LastParagraph(TableLevel table)
        {
            Cell? cell = table.Current ?? (table.Cells.Count > 0 ? table.Cells[^1] : null);
            return cell is { Blocks.Count: > 0 } && cell.Blocks[^1] is Paragraph last ? last : null;
        }

        // ---- Runs ----

        private void ReadRuns(int start, int end, int style)
        {
            char[] chars = reader.text.Chars;
            int markerIndex = reader.FirstMarker(start);
            int cp = start;
            while (cp < end || (markerIndex < reader.markers.Count && reader.markers[markerIndex].Cp <= end && cp == end))
            {
                while (markerIndex < reader.markers.Count && reader.markers[markerIndex].Cp <= cp)
                {
                    if (reader.markers[markerIndex].Cp == cp)
                    {
                        Flush();
                        Add(reader.markers[markerIndex].Make());
                    }

                    markerIndex++;
                }

                if (cp >= end)
                {
                    break;
                }

                int next = Math.Min(reader.NextChpBoundary(cp, end), markerIndex < reader.markers.Count ? Math.Max(cp + 1, reader.markers[markerIndex].Cp) : end);
                DocChp chp = reader.CharacterProperties(cp, style);
                if (pendingChp is not null && !ReferenceEquals(pendingChp, chp))
                {
                    Flush();
                }

                pendingChp = chp;
                if (reader.fib.IsWord6 && reader.mac is null && !reader.fib.IsMac)
                {
                    reader.DecodeRun(cp, next, chp, style);
                }

                for (int i = cp; i < next; i++)
                {
                    Character(chars[i], i, chp);
                }

                cp = next;
            }

            Flush();
        }

        private void Character(char c, int cp, DocChp chp)
        {
            switch (c)
            {
                case '\t':
                    Flush();
                    Add(new Tab(document), chp);
                    return;
                case '\v':
                    Flush();
                    Add(new Break(document, BreakKind.Line), chp);
                    return;
                case '\f':
                    Flush();
                    Add(new Break(document, BreakKind.Page), chp);
                    return;
                case '\u0002' or '\u0003' or '\u0004' or '\u001D' when kind == StoryKind.Header && reader.mac is not null:
                    // The page number, the date and the time in a header or footer of a Word 4 or 5 document: $02 is the page, $03
                    // the date as 12/22/26 (Word 4.0), $1D the date as December 22, 2026 (Word 5.1a) and $04 the time as 9:31 AM.
                    // The fields show the day and time when they are updated, which is when the document is laid out.
                    // [Verified: h-date in Word 4.0 and 5.1a.]
                    (string code, string result) = c switch
                    {
                        '\u0002' => ("PAGE", "1"),
                        '\u0003' => ("DATE \\@ \"M/d/yy\"", "1/1/00"),
                        '\u0004' => ("TIME \\@ \"h:mm AM/PM\"", "12:00 AM"),
                        _ => ("DATE \\@ \"MMMM d, yyyy\"", "January 1, 2000"),
                    };
                    Flush();
                    Add(new FieldStart(document), chp);
                    Add(new Run(document, code), chp);
                    Add(new FieldSeparator(document), chp);
                    Add(new Run(document, result), chp);
                    Add(new FieldEnd(document), chp);
                    return;
                case '\u000E':
                    Flush();
                    Add(new Break(document, BreakKind.Column), chp);
                    return;
                case '\u0013':
                    {
                        Flush();
                        FieldStart field = new(document);
                        fields.Push(field);
                        Add(field, chp);
                        return;
                    }

                case '\u0014':
                    Flush();
                    if (fields.Count > 0)
                    {
                        Add(new FieldSeparator(document), chp);
                    }

                    return;
                case '\u0015':
                    Flush();
                    if (fields.Count > 0)
                    {
                        FieldStart field = fields.Pop();
                        if (reader.fieldEnds.TryGetValue(cp, out (bool Locked, bool Dirty) flags))
                        {
                            field.IsLocked = flags.Locked;
                            field.IsDirty = flags.Dirty;
                        }

                        Add(new FieldEnd(document), chp);
                    }

                    return;
                case '\u001E':
                    pending.Append('\u2011');
                    return;
                case '\u001F':
                    pending.Append('\u00AD');
                    return;
            }

            // Each reference is read once: a damaged file's note may name itself, or another note may name it again.
            if (reader.notes.TryGetValue(cp, out (NoteKind Kind, int Start, int End) note) && reader.notesRead.Add(cp))
            {
                Flush();
                Footnote footnote = new(document, note.Kind);
                if (c != '\u0002')
                {
                    footnote.CustomMark = c.ToString();
                }

                reader.Enter();
                StoryBuilder story = new(reader, footnote.Story.Blocks, StoryKind.Note);
                story.Read(note.Start, note.End);
                story.Finish();
                reader.Leave();
                Add(footnote, chp);
                return;
            }

            // A comment's story holds no comments: a damaged file's comment could otherwise end up inside itself.
            if (c == '\u0005' && kind != StoryKind.Comment && reader.comments.TryGetValue(cp, out Comment? comment) && reader.commentsPlaced.Add(cp))
            {
                Flush();
                Add(comment);
                return;
            }

            if (c < ' ')
            {
                // A 0x01 with fData holds a field's data (a hyperlink's, a form field's), with fOle2 an OLE object's storage
                // name; neither is a picture. An OLE object shows the picture in its field result.
                if (chp.Special && c == '\u0001' && !chp.Data && !chp.Ole2 && !(kind == StoryKind.Main && cp >= reader.pictureBullets.Start && cp < reader.pictureBullets.End)
                    && reader.InlinePicture(chp.PicLocation) is { } picture)
                {
                    Flush();
                    Add(picture, chp);
                }
                else if (chp.Special && c == '\u0008')
                {
                    // Floating shapes are anchored in the main text and the headers; a text box holds none.
                    if (kind is StoryKind.Main or StoryKind.Header)
                    {
                        Flush();
                        foreach (Inline drawing in reader.FloatingDrawings(cp, kind == StoryKind.Header))
                        {
                            Add(drawing, chp);
                        }
                    }
                    else
                    {
                        reader.warnings.Add(ConversionWarningKind.DrawingDropped, "A drawing of the Word document is left out.");
                    }
                }

                return;
            }

            if (chp.Special && c == '(' && chp.Symbol is { } symbol)
            {
                Flush();
                Run run = new(document, symbol.Char.ToString());
                ApplyRun(run, chp);
                if (symbol.Font < reader.context.Fonts.Count && reader.context.Fonts[symbol.Font] is { Length: > 0 } font)
                {
                    run.Format.FontAscii = font;
                    run.Format.FontHighAnsi = font;
                }

                Add(run);
                return;
            }

            pending.Append(c);
        }

        private void Flush()
        {
            if (pending.Length == 0 || pendingChp is null)
            {
                pending.Clear();
                return;
            }

            Run run = new(document, pending.ToString());
            pending.Clear();
            ApplyRun(run, pendingChp);
            Add(run);
        }

        private void ApplyRun(Inline inline, DocChp chp)
        {
            if (inline is Tab tab)
            {
                tab.Formatting = new Run(document);
                ApplyRun(tab.Formatting, chp);
            }

            if (inline is Run run)
            {
                run.Format.CopyRaw(chp.Format);
                if (chp.Style >= 0 && reader.styles[chp.Style]?.Style is CharacterStyle style)
                {
                    run.Style = style;
                }
            }

            if (reader.RevisionOf(chp) is { } revision)
            {
                inline.Revision = revision;
            }
        }

        private void Add(Inline inline, DocChp chp)
        {
            ApplyRun(inline, chp);
            Add(inline);
        }

        private void Add(Inline inline)
        {
            paragraph!.Inlines.AddTrusted(inline);
        }

        // ---- Tables ----

        private int MaxLevel => Math.Max(1, reader.limits.MaxDepth / 4);

        private TableLevel LevelAt(int level)
        {
            while (tables.Count < level)
            {
                tables.Add(new TableLevel());
            }

            return tables[level - 1];
        }

        /// <summary>Where blocks at table level <paramref name="level"/> go: the story, or the current cell of that level's table.</summary>
        private NodeCollection<Block> Container(int level)
        {
            level = Math.Min(level, MaxLevel);
            CloseTablesAbove(level);
            if (level == 0)
            {
                return blocks;
            }

            TableLevel table = LevelAt(level);
            if (table.Table is null)
            {
                NodeCollection<Block> parent = Container(level - 1);
                table.Table = parent.AddTrusted(new Table(document));
            }

            table.Current ??= new Cell(document);
            return table.Current.Blocks;
        }

        private void EndCell(int level)
        {
            level = Math.Min(level, MaxLevel);
            TableLevel table = LevelAt(level);
            if (table.Current is not null)
            {
                table.Cells.Add(table.Current);
                table.Current = null;
            }
        }

        private void EndRow(int level)
        {
            level = Math.Min(level, MaxLevel);
            CloseTablesAbove(level);
            TableLevel table = LevelAt(level);
            if (table.Current is { } current)
            {
                // Content after the last cell mark: a cell of its own.
                table.Cells.Add(current);
                table.Current = null;
            }

            if (table.Cells.Count == 0)
            {
                return;
            }

            if (table.Table is null)
            {
                NodeCollection<Block> parent = Container(level - 1);
                table.Table = parent.AddTrusted(new Table(document));
            }

            AddRow(table);
        }

        /// <summary>Makes a row from the cells read and the row definition, merging cells across where the definition says so.</summary>
        private void AddRow(TableLevel level)
        {
            Table table = level.Table!;
            WordRowDefinition definition = level.Definition;
            if (table.Rows.Count == 0)
            {
                level.IndentLeft = definition.Table.Indent is null ? definition.Left : null;
                ApplyTableFormat(table, definition);
            }

            Row row = table.Rows.AddTrusted(new Row(document));
            row.Format.CopyRaw(definition.Row);
            List<PlacedCell> placed = [];
            int left = definition.Left;
            for (int i = 0; i < level.Cells.Count; i++)
            {
                Cell cell = level.Cells[i];
                WordCellDefinition? cellDefinition = i < definition.Cells.Count ? definition.Cells[i] : null;
                int right = cellDefinition?.Right ?? left;
                if (cellDefinition is { Merged: true } && placed.Count > 0)
                {
                    // A cell merged into the one before it: Word keeps its text in the first.
                    PlacedCell previous = placed[^1];
                    placed[^1] = previous with { Right = Math.Max(previous.Right, right) };
                    left = Math.Max(left, right);
                    continue;
                }

                if (cellDefinition is not null)
                {
                    cell.Format.CopyRaw(cellDefinition.Format);
                    if (cellDefinition.WidthUnit is 2 or 3 && cellDefinition.Width > 0)
                    {
                        cell.Format.Width = cellDefinition.WidthUnit == 2 ? TableWidth.Percent(cellDefinition.Width / 50.0) : TableWidth.Points(WordProperties.Twips(cellDefinition.Width));
                    }
                    else if (right > left)
                    {
                        cell.Format.Width = TableWidth.Points(((long)right - left) / 20.0);
                    }
                }

                row.Cells.AddTrusted(cell);
                placed.Add(new PlacedCell(cell, left, Math.Max(left, right)));
                left = Math.Max(left, right);
            }

            level.Rows.Add(placed);
            level.Cells.Clear();
        }

        private void ApplyTableFormat(Table table, WordRowDefinition definition)
        {
            table.Format.CopyRaw(definition.Table);
            table.Format.Layout = definition.AutoFit ? TableLayoutKind.Autofit : TableLayoutKind.Fixed;
            table.Format.Indent ??= WordProperties.Twips(definition.Left + (definition.Gap ?? 0));
            if (definition.Gap is int gap)
            {
                table.Format.CellMarginLeft ??= Math.Max(0, WordProperties.Twips(gap));
                table.Format.CellMarginRight ??= Math.Max(0, WordProperties.Twips(gap));
            }

            if (definition.WidthUnit is 2 or 3 && definition.Width > 0)
            {
                table.Format.Width = definition.WidthUnit == 2 ? TableWidth.Percent(definition.Width / 50.0) : TableWidth.Points(WordProperties.Twips(definition.Width));
            }

            if (definition.Position is { } position)
            {
                table.Format.Position = position;
            }

            if (reader.styles[definition.Style]?.Style is TableStyle style)
            {
                table.Style = style;
            }
        }

        /// <summary>Ends the tables nested deeper than <paramref name="level"/>.</summary>
        private void CloseTablesAbove(int level)
        {
            for (int i = tables.Count; i > level; i--)
            {
                TableLevel table = tables[i - 1];
                if (table.Table is null)
                {
                    continue;
                }

                if (table.Current is not null || table.Cells.Count > 0)
                {
                    // A row the file never ended.
                    if (table.Current is { } current)
                    {
                        table.Cells.Add(current);
                        table.Current = null;
                    }

                    AddRow(table);
                }

                FinishTable(table);
            }
        }

        /// <summary>Sets the table's grid from its cells' edges and the span of each cell over it.</summary>
        private void FinishTable(TableLevel level)
        {
            Table table = level.Table!;
            level.Table = null;
            if (table.Rows.Count == 0)
            {
                table.Remove();
                level.Rows.Clear();
                return;
            }

            SortedSet<int> edges = [];
            foreach (List<PlacedCell> row in level.Rows)
            {
                foreach (PlacedCell cell in row)
                {
                    edges.Add(cell.Left);
                    edges.Add(cell.Right);
                }
            }

            // A row holds at most 63 cells, but rows may have edges of their own: all of them make the grid.
            int[] grid = [.. edges];
            if (grid.Length > MaxGridColumns + 1)
            {
                reader.warnings.Add(ConversionWarningKind.FormattingDropped, $"A table of the Word document has more than {MaxGridColumns} column edges; its column spans are left out.");
            }
            else if (grid.Length >= 2)
            {
                double[] widths = new double[grid.Length - 1];
                for (int i = 0; i < widths.Length; i++)
                {
                    widths[i] = ((long)grid[i + 1] - grid[i]) / 20.0;
                }

                table.Grid = widths;
                foreach (List<PlacedCell> row in level.Rows)
                {
                    foreach (PlacedCell cell in row)
                    {
                        int span = Array.BinarySearch(grid, cell.Right) - Array.BinarySearch(grid, cell.Left);
                        if (span > 1)
                        {
                            cell.Cell.Format.GridSpan = span;
                        }
                    }

                    // A row that starts right of the table's leftmost edge, or ends left of its rightmost, leaves grid columns
                    // empty there, as DOCX's gridBefore and gridAfter say.
                    if (row.Count > 0 && row[0].Cell.Parent is Row placedRow)
                    {
                        int before = Array.BinarySearch(grid, row[0].Left);
                        int after = grid.Length - 1 - Array.BinarySearch(grid, row[^1].Right);
                        placedRow.Format.GridBefore = before > 0 ? before : null;
                        placedRow.Format.GridAfter = after > 0 ? after : null;
                    }
                }

                // The indent, taken from the first row, goes to the grid's left edge.
                if (level.IndentLeft is int indentLeft && grid[0] < indentLeft && table.Format.Indent is double indent)
                {
                    table.Format.Indent = indent - (((long)indentLeft - grid[0]) / 20.0);
                }
            }

            level.IndentLeft = null;
            level.Rows.Clear();
        }

        /// <summary>Ends the story: its open tables; a part other than the main text gets an empty paragraph when it has none.</summary>
        public void Finish()
        {
            CloseTablesAbove(0);
            if (carriedMarks.Count > 0 && blocks.Count > 0 && blocks[^1].Descendants<Paragraph>().LastOrDefault() is { } last)
            {
                foreach (Inline carried in carriedMarks)
                {
                    last.Inlines.AddTrusted(carried);
                }

                carriedMarks.Clear();
            }

            if (blocks.Count == 0 && kind != StoryKind.Main)
            {
                blocks.AddTrusted(new Paragraph(document));
            }
        }
    }

    // The indent a paragraph style gives, from itself or a style it is based on; 0 when none does.
    private double StyleIndent(int istd, Func<ParagraphFormat, double?> indent)
    {
        for (int depth = 0; depth < 16 && styles[istd] is { } style; depth++, istd = style.Base)
        {
            if (indent(style.Pap.Format) is double value)
            {
                return value;
            }
        }

        return 0;
    }

    /// <summary>The first marker at or after <paramref name="cp"/>.</summary>
    private int FirstMarker(int cp)
    {
        int index = Array.BinarySearch(markerCps, cp);
        if (index < 0)
        {
            return ~index;
        }

        while (index > 0 && markerCps[index - 1] == cp)
        {
            index--;
        }

        return index;
    }

    /// <summary>Where the run of characters with the same properties from <paramref name="cp"/> ends: its piece or CHPX run.</summary>
    private int NextChpBoundary(int cp, int limit)
    {
        int index = text.PieceAt(cp);
        if (index < 0)
        {
            return cp + 1;
        }

        DocPiece piece = text.Pieces[index];
        long fc = piece.Fc + ((long)(cp - piece.Cp) * piece.Width);
        int run = chpx.Find(fc);
        int end = piece.CpEnd;
        if (run < 0)
        {
            end = cp + 1;
        }
        else
        {
            long to = chpx[run].To;
            long cps = (to - piece.Fc + piece.Width - 1) / piece.Width;
            if (piece.Cp + cps > cp && piece.Cp + cps < end)
            {
                end = (int)(piece.Cp + cps);
            }
        }

        return Math.Clamp(end, cp + 1, Math.Max(cp + 1, limit));
    }

    private void SortMarkers()
    {
        markers.Sort((a, b) => a.Cp != b.Cp ? a.Cp.CompareTo(b.Cp) : a.Order.CompareTo(b.Order));
        markerCps = [.. markers.Select(m => m.Cp)];
    }
}
