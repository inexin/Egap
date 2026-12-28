using Egami.Fonts.Layout;

namespace Egap.Documents.Layout;

/// <summary>A floating object or table placed on a page, with the room it keeps clear of text.</summary>
internal sealed record PlacedFloat(FloatingPlacement Placement, LayoutRect Bounds, LayoutBox Box)
{
    public WrapMode Wrap => Placement.Wrap;

    /// <summary>A floating table's position, for tables that may not overlap one another; null for other floats.</summary>
    public TablePosition? Table { get; init; }

    /// <summary>The area text keeps clear of: the object with its wrap distances.</summary>
    public LayoutRect Exclusion
    {
        get
        {
            FloatingPlacement p = Placement;
            return new LayoutRect(Bounds.X - p.DistanceLeft, Bounds.Y - p.DistanceTop, Bounds.Width + p.DistanceLeft + p.DistanceRight, Bounds.Height + p.DistanceTop + p.DistanceBottom);
        }
    }

    public bool Wraps => Wrap is WrapMode.Square or WrapMode.Tight or WrapMode.Through or WrapMode.TopAndBottom;
}

/// <summary>
/// Floating pictures, shapes, text boxes and islands (Phase 6 Build Plan task 19): placed by their anchor (page, margin,
/// column, paragraph, line or character, aligned or offset) and kept clear of text by their wrap mode: square, tight and
/// through have text on both sides or the side the wrap asks for, top and bottom moves text below, behind and in front
/// leave text alone. Tight and through wrap by the shape's bounding box, as Word does for most pictures.
/// </summary>
internal sealed partial class Paginator
{
    /// <summary>Places a paragraph's floats on the page being filled (or in its cell), anchored at the paragraph's top.</summary>
    private void PlaceFloats(ParagraphContent content, double paragraphTop, in CellScope cell = default)
    {
        if (cell.InCell)
        {
            PlaceCellFloats(content, paragraphTop, cell);
            return;
        }

        if (measuring > 0)
        {
            // Measuring a cell or footer lays its text out twice; its floats are placed when it is laid out for real.
            return;
        }

        foreach (FloatingObject placed in content.Floats)
        {
            FloatingObject floating = FitToText(placed);
            LayoutRect bounds = FloatBounds(floating.Placement, floating.Width, floating.Height, paragraphTop);
            ObjectBox box = new(floating.Node, bounds, floating: true, ObjectContent(floating.Node, bounds));
            page!.Floats.Add(new PlacedFloat(floating.Placement, bounds, box));
        }
    }

    private LayoutRect FloatBounds(FloatingPlacement p, double width, double height, double paragraphTop)
    {
        Geometry geometry = page!.Geometry;
        (double left, double span) = p.HorizontalAnchor switch
        {
            HorizontalAnchor.Page => (0, geometry.PageWidth),
            HorizontalAnchor.Margin => (geometry.BodyLeft, geometry.BodyRight - geometry.BodyLeft),
            HorizontalAnchor.LeftMargin => (0, geometry.BodyLeft),
            HorizontalAnchor.RightMargin => (geometry.BodyRight, geometry.PageWidth - geometry.BodyRight),
            HorizontalAnchor.InsideMargin => page.Number % 2 == 0 ? (geometry.BodyRight, geometry.PageWidth - geometry.BodyRight) : (0, geometry.BodyLeft),
            HorizontalAnchor.OutsideMargin => page.Number % 2 == 0 ? (0, geometry.BodyLeft) : (geometry.BodyRight, geometry.PageWidth - geometry.BodyRight),
            _ => (Column.X, Column.Width),
        };
        bool even = page.Number % 2 == 0;
        double x = OnPageSide(p.HorizontalAlignment, even) switch
        {
            FloatingAlignment.Start => left,
            FloatingAlignment.Center => left + ((span - width) / 2),
            FloatingAlignment.End => left + span - width,
            _ => left + p.HorizontalOffset,
        };
        (double top, double extent) = p.VerticalAnchor switch
        {
            VerticalAnchor.Page => (0, geometry.PageHeight),
            VerticalAnchor.Margin => (geometry.BodyTop, geometry.BodyBottom - geometry.BodyTop),
            VerticalAnchor.TopMargin => (0, geometry.BodyTop),
            VerticalAnchor.BottomMargin => (geometry.BodyBottom, geometry.PageHeight - geometry.BodyBottom),
            VerticalAnchor.InsideMargin or VerticalAnchor.OutsideMargin => (0, geometry.BodyTop),
            _ => (paragraphTop, 0),
        };
        double y = p.VerticalAlignment switch
        {
            FloatingAlignment.Start or FloatingAlignment.Inside => top,
            FloatingAlignment.Center => top + ((extent - height) / 2),
            FloatingAlignment.End or FloatingAlignment.Outside => top + extent - height,
            _ => top + p.VerticalOffset,
        };

        // Word keeps an object anchored to text on its page.
        if (p.VerticalAnchor is VerticalAnchor.Paragraph or VerticalAnchor.Line)
        {
            y = Math.Clamp(y, 0, Math.Max(0, geometry.PageHeight - height));
        }

        return new LayoutRect(x, y, width, height);
    }

    /// <summary>Inside and outside as the start or end they are on a page: inside is at the start of an odd page and the end of an even one.</summary>
    private static FloatingAlignment OnPageSide(FloatingAlignment alignment, bool even) => alignment switch
    {
        FloatingAlignment.Inside => even ? FloatingAlignment.End : FloatingAlignment.Start,
        FloatingAlignment.Outside => even ? FloatingAlignment.Start : FloatingAlignment.End,
        _ => alignment,
    };

    /// <summary>
    /// A text box's laid-out text, inside the shape's insets, at the top, centred or at the bottom as the shape says
    /// (<see cref="Shape.TextVerticalAlignment"/>); none for other objects. Text taller than the room starts at the top.
    /// </summary>
    private List<LayoutBox>? ObjectContent(Inline node, LayoutRect bounds)
    {
        if (node is not Shape { TextBox: { } box } shape)
        {
            return null;
        }

        // Turned text is laid out in a frame of the turned size about the same centre, then drawn turned into place.
        int turn = shape.TextOrientation;
        LayoutRect frame = turn is 90 or 270
            ? new LayoutRect(bounds.X + ((bounds.Width - bounds.Height) / 2), bounds.Y + ((bounds.Height - bounds.Width) / 2), bounds.Height, bounds.Width)
            : bounds;
        (double left, double top, double right, double bottom) = Insets(shape);
        double width = Math.Max(1, frame.Width - left - right);
        double y = frame.Y + top;
        if (shape.TextVerticalAlignment != VerticalAlignment.Top && !document.Settings.WordCompatibility.DoNotVerticallyAlignInTextBox)
        {
            double room = frame.Height - top - bottom - MeasureBlocks(box.Blocks, width);
            if (room > 0)
            {
                y += shape.TextVerticalAlignment == VerticalAlignment.Center ? room / 2 : room;
            }
        }

        (List<LayoutBox> blocks, _) = LayStory(box, frame.X + left, y, width);
        return turn == 0 ? blocks : [new TurnedBox(bounds, -turn, 0, blocks)];
    }

    /// <summary>A text box's insets: its own, or Word's default of a tenth of an inch at the sides and a twentieth at top and bottom.</summary>
    private static (double Left, double Top, double Right, double Bottom) Insets(Shape shape)
    {
        return shape.TextInsets ?? (7.2, 3.6, 7.2, 3.6);
    }

    /// <summary>
    /// A text box that fits its text: as tall as its text needs, never less than its height, and, with no width of its own, as
    /// wide as its widest line, up to the width of the body (or <paramref name="room"/>, a cell's).
    /// </summary>
    private FloatingObject FitToText(FloatingObject floating, double? room = null)
    {
        if (floating.Node is not Shape { FitToText: true, TextBox: { } story } shape)
        {
            return floating;
        }

        (double left, double top, double right, double bottom) = Insets(shape);
        double width = floating.Width;
        if (width <= 0)
        {
            double space = (room ?? (page!.Geometry.BodyRight - page.Geometry.BodyLeft)) - Math.Max(0, floating.Placement.HorizontalOffset);
            width = Math.Min(ContentWidths(story).Max + left + right, Math.Max(left + right + 1, space));
        }

        double height = Math.Max(floating.Height, MeasureBlocks(story.Blocks, Math.Max(1, width - left - right)) + top + bottom);
        return floating with { Width = width, Height = height };
    }

    /// <summary>The floats on this page that push text of the current column aside.</summary>
    private List<PlacedFloat> WrappingFloats()
    {
        ColumnGeometry geometry = Column;
        IEnumerable<PlacedFloat> floats = page!.OverStories ? page.Floats.Skip(page.StoryFloats) : page.Floats;
        return [.. floats.Where(f => f.Wraps && f.Exclusion.Right > geometry.X && f.Exclusion.X < geometry.X + geometry.Width)];
    }

    // Pages of the section left empty because a header or footer left them no room.
    private int storyMoves;
    private bool overStories;

    /// <summary>
    /// Called at the top of a column with no room left in it. Where the header's, footer's and margin boxes' floats are what
    /// leave none, and moving on would only meet them again, the page's text goes over them: moving on would add pages for
    /// ever. True when it now does.
    /// </summary>
    private bool LayOverStories(double height, double left, double width)
    {
        if (page!.OverStories || page.StoryFloats == 0 || column + 1 < page.Columns.Count)
        {
            return false;
        }

        List<PlacedFloat> stories = [.. page.Floats.Take(page.StoryFloats).Where(f => f.Wraps)];
        if (!Covered(stories, y, ColumnBottom, height, left, width))
        {
            return false;
        }

        // The floats may cover this column alone: then the next page has room, in the columns that had it here.
        for (int before = 0; before < column; before++)
        {
            ColumnGeometry other = page.Columns[before];
            if (!Covered(stories, page.ColumnTop(before), page.ColumnBottom(before), height, other.X, other.Width))
            {
                return false;
            }
        }

        // A first, even or odd page's own header may leave the next page free: move on to see, but not more than twice.
        bool even = document.Settings.EvenAndOddHeaders && (page.Number + 1) % 2 == 0;
        bool same = ReferenceEquals(StoryFor(page.Section, header: true, first: false, even), page.Header?.Node)
            && ReferenceEquals(StoryFor(page.Section, header: false, first: false, even), page.Footer?.Node);
        if (!overStories && !same && ++storyMoves <= 2)
        {
            return false;
        }

        overStories = true;
        page.OverStories = true;
        return true;
    }

    /// <summary>
    /// Whether floats, one below another, leave no room for a line of <paramref name="height"/> from <paramref name="top"/>
    /// down to <paramref name="bottom"/>.
    /// </summary>
    private bool Covered(List<PlacedFloat> floats, double top, double bottom, double height, double left, double width)
    {
        while (Available(floats, top, height, left, width, Math.Min(width, 36), []) is double under && under > top)
        {
            if (under >= bottom)
            {
                return true;
            }

            top = under;
        }

        return false;
    }

    /// <summary>
    /// The narrowest gap beside a float that text wraps on both sides of goes into, as Word fills it: a quarter of an inch
    /// in every compatibility mode (measured on Word's PDF export: 18 points filled, 17 left empty).
    /// </summary>
    private const double MinimumSideGap = 18;

    /// <summary>The cuts that floats with text on both sides make across the line being placed: their left and right edges and bottom.</summary>
    private readonly List<(double Left, double Right, double Bottom)> sideCuts = [];

    /// <summary>
    /// Where a line of <paramref name="height"/> at <paramref name="top"/> can go between the floats: the gaps within the
    /// column, left to right, written to <paramref name="gaps"/>; or, when a top-and-bottom float or too narrow a gap is in
    /// the way, the y to move down to. A float that takes one side (<see cref="WrapSide.Left"/>, <see cref="WrapSide.Right"/>,
    /// <see cref="WrapSide.Largest"/>) leaves one gap; one with text on both sides (<see cref="WrapSide.Both"/>) leaves a gap
    /// on each side as Word does, a side narrower than <see cref="MinimumSideGap"/> left empty.
    /// </summary>
    private double? Available(List<PlacedFloat> floats, double top, double height, double left, double width, double minimum, List<(double X, double Width)> gaps)
    {
        gaps.Clear();
        sideCuts.Clear();
        double from = left;
        double to = left + width;
        double? moveTo = null;
        foreach (PlacedFloat f in floats)
        {
            LayoutRect r = f.Exclusion;
            if (r.Bottom <= top || r.Y >= top + height)
            {
                continue;
            }

            if (f.Wrap == WrapMode.TopAndBottom)
            {
                moveTo = Math.Max(moveTo ?? 0, r.Bottom);
                continue;
            }

            if (f.Placement.WrapSide == WrapSide.Both)
            {
                sideCuts.Add((r.X, r.Right, r.Bottom));
                continue;
            }

            // Square, tight and through on one side: the text takes the larger side (or the side the wrap asks for).
            double leftRoom = r.X - from;
            double rightRoom = to - r.Right;
            bool takeLeft = f.Placement.WrapSide switch
            {
                WrapSide.Left => true,
                WrapSide.Right => false,
                _ => leftRoom >= rightRoom,
            };
            if (takeLeft)
            {
                to = Math.Min(to, r.X);
            }
            else
            {
                from = Math.Max(from, r.Right);
            }

            if (to - from < minimum)
            {
                moveTo = Math.Max(moveTo ?? 0, r.Bottom);
            }
        }

        if (moveTo is not null)
        {
            return moveTo;
        }

        if (sideCuts.Count == 0)
        {
            gaps.Add((from, Math.Max(0, to - from)));
            return null;
        }

        // Floats with text on both sides cut the room left into gaps; each wide enough for Word to fill is one.
        sideCuts.Sort(static (a, b) => a.Left.CompareTo(b.Left));
        double least = Math.Min(to - from, MinimumSideGap);
        double cursor = from;
        double lowest = 0;
        foreach ((double cutLeft, double cutRight, double bottom) in sideCuts)
        {
            lowest = Math.Max(lowest, bottom);
            double end = Math.Min(cutLeft, to);
            if (end - cursor >= least - 0.01)
            {
                gaps.Add((cursor, end - cursor));
            }

            cursor = Math.Max(cursor, cutRight);
        }

        if (to - cursor >= least - 0.01)
        {
            gaps.Add((cursor, to - cursor));
        }

        // No gap at all: the line goes on below these floats, as it does beside floats on one side.
        return gaps.Count == 0 ? lowest : null;
    }

    /// <summary>
    /// Lays a paragraph's lines one at a time around the floats on the page, each line at the width left beside them, going
    /// on in the next column when the column is full, with widow and orphan control as in the text's own flow. A paragraph
    /// begun in a column without floats goes on after the first <paramref name="count"/> of its <paramref name="done"/> lines.
    /// </summary>
    private void FlowAroundFloats(ParagraphContent content, double before, double after, OwnFloats own = default, List<PlacedLine>? done = null, int count = 0)
    {
        ResolvedParagraphFormat format = content.Format;
        LineFlow flow = content.Text.CreateFlow();
        double top = y + before;
        bool continued = count > 0;
        for (int i = 0; i < count && !flow.IsComplete; i++)
        {
            // The lines already placed, broken again at the widths they were broken at, to go on after them.
            if (flow.NextLine((float)done![i].Width) is null)
            {
                break;
            }
        }

        // Whether the paragraph starts in this column below other text, so that its first line alone there is an orphan.
        bool mayOrphan = format.WidowControl && !NothingBetter;
        List<PlacedLine> part = [];
        double partTop = top;
        double guess = content.MaxFontSize * 1.2;
        List<(double X, double Width)> gaps = [];
        while (!flow.IsComplete)
        {
            List<PlacedFloat> floats = WrappingFloats();
            bool firstLine = flow.Position == 0;
            double indent = firstLine ? format.LeftIndent + format.FirstLineIndent : format.LeftIndent;
            double left = Column.X + indent;
            double width = Math.Max(1, Column.Width - indent - format.RightIndent);
            double? moveTo = Available(floats, top, guess, left, width, Math.Min(width, 36), gaps);
            if (moveTo is double below && below > top)
            {
                // The lines so far stay above the float; the paragraph goes on below it in a new part.
                bool wasContinued = continued;
                Flush();
                continued = wasContinued || part.Count > 0;
                top = below;
                partTop = top;
                if (top >= ColumnBottom)
                {
                    Flush();
                    if (NothingBetter && LayOverStories(guess, left, width))
                    {
                        top = y + (continued ? 0 : before);
                    }
                    else
                    {
                        if (flow.Position == 0)
                        {
                            NextColumnWith(content, before, ref own);
                        }
                        else
                        {
                            NextColumn();
                        }

                        top = y;
                    }

                    partTop = top;
                }

                continue;
            }

            if (gaps.Count == 0)
            {
                gaps.Add((left, width));
            }

            // One row: a line in each gap at the same top, in reading order (from the right in a right-to-left paragraph),
            // as Word fills the gaps on both sides of a float; the next row goes below the tallest of them.
            int rowStart = flow.Position;
            int rowLines = 0;
            double rowHeight = 0;
            bool moved = false;
            for (int g = 0; g < gaps.Count && !flow.IsComplete; g++)
            {
                (double x, double room) = gaps[format.Bidi ? gaps.Count - 1 - g : g];
                bool lastGap = g == gaps.Count - 1;
                if (content.Text.Style.LineFill == LineFill.Optimal)
                {
                    // Optimal filling plans the rest of the paragraph: the lines after this one in the next gap, or beside
                    // the same floats (the width of this line, which Egami takes the indents off). A width it did not expect
                    // plans again.
                    int next = (g + 1) % gaps.Count;
                    flow.FollowingWidth = gaps.Count > 1 ? (float)(Math.Max(1, gaps[format.Bidi ? gaps.Count - 1 - next : next].Width) + content.IndentOf(false))
                        : content.TextIndented ? null : (float)Math.Max(1, firstLine ? room + format.FirstLineIndent : room);
                }

                // The room is the gap's; Egami takes the line's indent off the width it is given and puts it into the line.
                int start = flow.Position;
                double lineIndent = content.IndentOf(start == 0);
                TextLine? line = flow.NextLine((float)(Math.Max(1, room) + lineIndent));
                if (line is null)
                {
                    break;
                }

                if ((!lastGap || rowLines > 0) && line.Width > room + 0.01)
                {
                    // Word leaves a gap empty when the next word does not fit in it, and goes on in the next gap (the next row after the
                    // last; only a row with nothing in it yet takes a line too wide for its last gap).
                    flow.Rewind(start);
                    continue;
                }

                (double height, double ascent) = LineHeight(line, format, content);
                // A line with footnote references fits only with its notes, and those of the lines not yet placed, at the foot.
                double notes = 0;
                bool splitsNote = false;
                if (content.HasFootnote)
                {
                    double added = NotesRoom(content, line.Start, line.End);
                    splitsNote = added > 0 && TooTall(added + SeparatorHeightOf(page!.Section, NoteWidth), height);
                    notes = (splitsNote ? Math.Min(added, LeastNotePart) : added) + part.Sum(l => NotesRoom(content, l.Line.Start, l.Line.End));
                    notes += notes > 0 && page!.NoNotes(column) ? SeparatorHeightOf(page.Section, NoteWidth) : 0;
                }

                if (top + height > ColumnBottom - notes + 0.01 && (part.Count > rowLines || !NothingBetter))
                {
                    // The row goes to the next column whole.
                    part.RemoveRange(part.Count - rowLines, rowLines);
                    flow.Rewind(rowStart);
                    if (format.WidowControl && !continued && part.Count > 0)
                    {
                        KeepWidowsAndOrphans();
                    }

                    mayOrphan = false;
                    bool restarted = flow.Position == 0;
                    Flush();
                    if (restarted)
                    {
                        NextColumnWith(content, before, ref own);
                    }
                    else
                    {
                        NextColumn();
                    }

                    top = y;
                    partTop = top;
                    continued = !restarted;
                    moved = true;
                    break;
                }

                part.Add(new PlacedLine(line, x - lineIndent - Column.X, height, ascent, Math.Max(1, room) + lineIndent, rowLines > 0));
                rowLines++;
                rowHeight = Math.Max(rowHeight, height);
                guess = rowHeight;
                bool broken = content.TryGetBreak(line.End, out BreakKind kind);
                if ((broken || splitsNote) && !flow.IsComplete)
                {
                    Flush();
                    if (!broken || kind == BreakKind.Column)
                    {
                        NextColumn();
                    }
                    else
                    {
                        NewPage();
                    }

                    top = y;
                    partTop = top;
                    continued = true;
                    moved = true;
                    break;
                }
            }

            if (!moved)
            {
                top += rowHeight;
            }
        }

        Flush();
        y = top + after;

        // A break that ends the paragraph's text breaks after it, as in the text's own flow.
        int end = content.Text.Text.Length;
        if (end > 0 && content.TryGetBreak(end, out BreakKind last))
        {
            if (last == BreakKind.Column)
            {
                NextColumn();
            }
            else
            {
                NewPage();
            }
        }

        // Before the paragraph goes on in the next column: its first row alone does not stay behind (an orphan), and its
        // last line does not go on alone (a widow), which takes the line before it along when that one is alone in its row;
        // only while none of the paragraph is placed above a float in this column.
        void KeepWidowsAndOrphans()
        {
            if (mayOrphan && part[0].Line.Start == 0 && part.TrueForAll(l => l.Beside || l.Line.Start == 0))
            {
                // The first row alone, even one with a line on each side of a float (as Word keeps it), goes along.
                flow.Rewind(0);
                part.Clear();
                return;
            }

            if (part.Count > 1 && !part[^1].Beside)
            {
                int at = flow.Position;
                TextLine? rest = flow.NextLine((float)content.LineWidth(Column.Width, false));
                bool last = rest is not null && flow.IsComplete;
                flow.Rewind(at);
                if (last)
                {
                    flow.Rewind(part[^1].Line.Start);
                    part.RemoveAt(part.Count - 1);
                }
            }
        }

        void Flush()
        {
            if (part.Count == 0)
            {
                return;
            }

            double height = PlaceParagraphPart(content, part, 0, part.Count, partTop, continued, !flow.IsComplete);
            top = partTop + height;
            part.Clear();
            continued = true;
        }
    }

    /// <summary>The boxes of the inline objects in the lines placed, from their placeholders' places in the line.</summary>
    private List<LayoutBox> InlineObjectBoxes(ParagraphContent content, List<LineBox> lines)
    {
        List<LayoutBox> boxes = [];
        foreach (LineBox line in lines)
        {
            foreach (LayoutRun run in line.Line.Runs)
            {
                if (run.Kind != LayoutRunKind.Placeholder || run.Placeholder < 0 || run.Placeholder >= content.InlineObjects.Count)
                {
                    continue;
                }

                Inline node = content.InlineObjects[run.Placeholder];
                Placeholder placeholder = content.Text.RichText.Placeholders[run.Placeholder];
                double height = placeholder.Height;
                double above = placeholder.Alignment == PlaceholderAlignment.Baseline ? placeholder.BaselineOffset : height;
                double x = line.Bounds.X + run.X;
                if (node is Island island && OfficeMath.MathRendering.IsDisplay(island))
                {
                    // A display equation sits on its own line, placed per its justification rather than the paragraph's.
                    x = line.Bounds.X + OfficeMath.MathRendering.Justification(island, island.Document) switch
                    {
                        "left" => 0,
                        "right" => line.Bounds.Width - run.Advance,
                        _ => (line.Bounds.Width - run.Advance) / 2,
                    };
                }

                LayoutRect bounds = new(x, line.Baseline - above, run.Advance, height);
                boxes.Add(new ObjectBox(node, bounds, floating: false, ObjectContent(node, bounds)));
            }
        }

        return boxes;
    }
}
