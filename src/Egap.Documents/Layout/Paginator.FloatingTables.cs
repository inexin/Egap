namespace Egap.Documents.Layout;

/// <summary>
/// Floating tables (Word's <c>w:tblpPr</c>): placed by their anchors like floating pictures, kept clear of text by square
/// wrap on both sides as Word wraps them (on the side with more room for HTML and report tables), and, when they do not fit, split between rows with the rest continuing as a float at the
/// top of the next page's body, header rows repeated, as Word lays them out in every compatibility mode. Word's
/// <c>doNotBreakWrappedTables</c> keeps a floating table whole. A floating table in a cell floats in the cell, whole (see
/// <see cref="PlaceCellTable"/>), and one in a header or footer on the page (see <see cref="PlaceStoryTable"/>); those in
/// notes and text boxes are laid out in the text, as Word lays them out (the table where it would be without a position), and
/// so is one inside a floating table.
/// </summary>
internal sealed partial class Paginator
{
    /// <summary>The floating tables that go on at the top of the next page: the row (and where in it) to go on from and the x they were planned at.</summary>
    private readonly List<(Table Table, TablePosition Position, int Row, (int Block, int Line)[]? Resume, double PlanX)> carriedTables = [];

    /// <summary>Whether <paramref name="table"/>, a block of the body, floats: it has a position.</summary>
    private bool Floats(Table table, out TablePosition position)
    {
        position = null!;
        if (measuring > 0 || page is null || table.GetEffectiveFormat().Position is not { } p || !MayFloat(table))
        {
            return false;
        }

        position = p;
        return true;
    }

    /// <summary>
    /// Whether a table with a position may float where it sits: in a section's body, header or footer, or in a cell there
    /// that is not inside a floating table.
    /// </summary>
    private static bool MayFloat(Table table)
    {
        for (Node? node = table.Parent; node is not null; node = node.Parent)
        {
            if (node is Table { } outer && outer.GetEffectiveFormat().Position is not null)
            {
                return false;
            }

            if (node is Story)
            {
                return node is Body or HeaderFooter;
            }
        }

        return false;
    }

    /// <summary>
    /// Keeps <paramref name="block"/>, a floating table or framed paragraph that is laid out in the text where it sits, for
    /// the layout's warnings.
    /// </summary>
    private void NoteInlineFloat(Block block)
    {
        if (inlineFloatsSeen.Add(block))
        {
            inlineFloats.Add(block);
        }
    }

    /// <summary>A warning for each floating table and framed paragraph laid out in the text, in page order.</summary>
    private List<LayoutWarning> Warnings(DocumentLayout layout)
    {
        List<LayoutWarning> warnings = [];
        foreach (Block block in inlineFloats)
        {
            // Only what the pages show: a header measured for a page it is not on is not laid out.
            if (layout.PageOf(block) is { } shown)
            {
                string message = block is Table table
                    ? $"A floating table in {(InFloatingTable(table) ? "a floating table" : PlaceOf(block))} is laid out in the text, not floating: only those in a section's body, headers and footers and their table cells float."
                    : $"A framed paragraph in {PlaceOf(block)} is laid out in the text, not floating: only those in a section's body float.";
                warnings.Add(new LayoutWarning(LayoutWarningKind.FloatLaidOutInline, message, block, shown.Index));
            }
        }

        bool changesSeen = view != RevisionView.Final;
        HashSet<string>? languages = null;
        foreach (PageLayout page in layout.Pages)
        {
            foreach (LayoutBox box in page.Boxes.SelectMany(b => b.Descendants()))
            {
                if (box is ParagraphBox { Lines: [{ Content.MissingDictionaries: { } missing }, ..] } hyphenated)
                {
                    foreach (string language in missing)
                    {
                        if ((languages ??= new(StringComparer.OrdinalIgnoreCase)).Add(language))
                        {
                            warnings.Add(new LayoutWarning(LayoutWarningKind.HyphenationDictionaryMissing, $"There is no hyphenation dictionary for the language {language}, so its text is not hyphenated.", hyphenated.Paragraph, page.Index));
                        }
                    }
                }

                if (box is ObjectBox { Node: Picture picture } && !PictureDrawers.Draws(picture.Image))
                {
                    warnings.Add(new LayoutWarning(LayoutWarningKind.PictureNotDrawn, "An EPS picture has no preview, which layout draws in place of its PostScript, so it is left as an empty box.", picture, page.Index));
                }
                else if (box is ObjectBox { Node: Island island } && Docx.DocxDrawings.DrawsAsList(island))
                {
                    warnings.Add(new LayoutWarning(LayoutWarningKind.SmartArtDrawnAsList, "A SmartArt diagram has no stored drawing and is drawn as a list of its text.", island, page.Index));
                }
                else if (!changesSeen && box is ParagraphBox paragraph && paragraph.Lines.Count > 0 && paragraph.Lines[0].Content.HasRevisions)
                {
                    changesSeen = true;
                    warnings.Add(new LayoutWarning(LayoutWarningKind.ChangesAccepted, "The document has tracked changes, laid out as if accepted.", paragraph.Paragraph, page.Index));
                }
            }
        }

        return [.. warnings.OrderBy(w => w.PageIndex)];
    }

    /// <summary>
    /// Whether <paramref name="table"/>, a floating table that does not float, is laid out in the text as Word lays it out: in
    /// a note or a text box, where Word puts it in the text as a table without a position, its offsets and wrapping not used.
    /// One inside a floating table still warns.
    /// </summary>
    private static bool InTextAsWord(Table table)
    {
        if (InFloatingTable(table))
        {
            return false;
        }

        for (Node? node = table.Parent; node is not null; node = node.Parent)
        {
            if (node is Story)
            {
                return node is NoteStory or TextBoxStory;
            }
        }

        return false;
    }

    /// <summary>Whether a table sits inside a floating table.</summary>
    private static bool InFloatingTable(Table table)
    {
        for (Node? node = table.Parent; node is not null; node = node.Parent)
        {
            if (node is Table { } outer && outer.GetEffectiveFormat().Position is not null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Where a block that cannot float sits, in words: the nearest cell or story around it.</summary>
    private static string PlaceOf(Block block)
    {
        for (Node? node = block.Parent; node is not null; node = node.Parent)
        {
            switch (node)
            {
                case Cell:
                    return "a table cell";
                case HeaderFooter story:
                    return story.IsHeader ? "a header" : "a footer";
                case NoteStory:
                    return "a note";
                case TextBoxStory:
                    return "a text box";
                case MarginBox:
                    return "a margin box";
                case FlexItem:
                    return "a flex item";
                case GridItem:
                    return "a grid item";
                case ContentControl:
                    return "a content control";
                case BlockIsland:
                    return "a kept island";
            }
        }

        return "the document";
    }

    /// <summary>
    /// Places a floating table of a header or footer (laid out at <paramref name="x"/>, <paramref name="width"/> wide) on the
    /// page, whole, its top by the paragraph that follows it at <paramref name="paragraphTop"/>, as Word lays them out: the
    /// body's text wraps around it as around one of its own, and from Word 2013 (mode 15) the header's or footer's text
    /// does too; it takes no room in the header, which does not grow to hold it. Its column and text anchors are the
    /// header's text area, the margins; Word 2010 and earlier put one at the top margin's edge with no offset at the
    /// paragraph instead.
    /// </summary>
    private void PlaceStoryTable(Table table, TablePosition position, double x, double paragraphTop, double width)
    {
        TablePlan probe = Plan(table, 0, width);
        FloatingPlacement placement = TablePlacement(position);
        if (placement.HorizontalAnchor is HorizontalAnchor.Column or HorizontalAnchor.Character)
        {
            placement = placement with { HorizontalAnchor = HorizontalAnchor.Margin };
        }

        bool before2013 = document.Settings.CompatibilityMode < 15;
        if (before2013 && placement is { VerticalAnchor: VerticalAnchor.Margin, VerticalAlignment: FloatingAlignment.None, VerticalOffset: 0 })
        {
            placement = placement with { VerticalAnchor = VerticalAnchor.Paragraph };
        }

        LayoutRect bounds = FloatBounds(placement, probe.Width, probe.Rows.Sum(r => r.Height), paragraphTop);
        LayoutBox box;
        if (measuring > 0)
        {
            box = new TableBox(table, bounds, []);
        }
        else
        {
            // The position puts the table's edge, or its cells' text below mode 15, as in the body.
            box = PlaceWholeTable(Plan(table, bounds.X - probe.Left + FloatShift(table, placement.HorizontalAlignment), width), bounds.Y);
            bounds = box.Bounds;
            page!.Floats.Add(new PlacedFloat(placement, bounds, box) { Table = position });
        }

        if (!before2013)
        {
            CellArea area = (cellFloats ??= new()).Story ??= new();
            if (!area.Active)
            {
                area.Reset();
            }

            area.Add(new PlacedFloat(placement, bounds, box) { Table = position });
        }
    }

    /// <summary>
    /// A floating table's placement on the current page: Word puts a table aligned inside or outside at the left or right
    /// edge of its anchor by the page, inside on the right of an even page, whether or not the margins are mirrored.
    /// </summary>
    private FloatingPlacement TablePlacement(TablePosition position)
    {
        FloatingPlacement placement = PlacementOf(position);
        if (page is { Number: var number } && number % 2 == 0 && placement.HorizontalAlignment is FloatingAlignment.Inside or FloatingAlignment.Outside)
        {
            placement = placement with
            {
                HorizontalAlignment = placement.HorizontalAlignment == FloatingAlignment.Inside ? FloatingAlignment.Outside : FloatingAlignment.Inside,
            };
        }

        return placement;
    }

    private void FlowFloatingTable(Table table, TablePosition position)
    {
        // Planned once at x 0 to find the width and where the table's edge falls; planned again so that edge lands where the
        // position puts it.
        TablePlan probe = Plan(table, 0, Column.Width);
        FloatingPlacement placement = TablePlacement(position);

        // A table that may break is placed by its first row: the rest goes on on the next page instead of pushing it up.
        double height = probe.Rows.Sum(r => r.Height);
        if (MaySplit(position) && probe.Rows.Count > 0 && placement.VerticalAlignment is FloatingAlignment.None or FloatingAlignment.Start or FloatingAlignment.Inside)
        {
            height = probe.Rows[0].Height;
        }

        LayoutRect bounds = FloatBounds(placement, probe.Width, height, y);
        bounds = ClearOtherTables(bounds, position);

        // The position puts the table's edge, or below mode 15 its cells' text (see FloatShift).
        bool split = PlaceFloatingRows(table, position, bounds.X - probe.Left + FloatShift(table, placement.HorizontalAlignment), bounds.Y, 0);

        // Word 2013 moves the text after a table that breaks to the page where the table ends, unless
        // allowTextAfterFloatingTableBreak lets it follow the first part.
        if (split && !document.Settings.WordCompatibility.AllowTextAfterFloatingTableBreak)
        {
            while (carriedTables.Exists(c => c.Table == table))
            {
                NewPage();
            }
        }
    }

    /// <summary>
    /// Places a floating table's rows from <paramref name="first"/> (and its part from <paramref name="resume"/>) at
    /// <paramref name="top"/>, as many as fit above the body's foot when it may split, a row that may split breaking between
    /// its lines; the rest is carried to the next page. A table placed on the page keeps its first row where it is put; one
    /// placed by the text moves whole to the next page when not even part of that fits. Returns whether some rows were carried.
    /// </summary>
    private bool PlaceFloatingRows(Table table, TablePosition position, double planX, double top, int first, (int Block, int Line)[]? resume = null)
    {
        TablePlan plan = Plan(table, planX, Column.Width);
        double bottom = page!.Geometry.BodyBottom;
        bool maySplit = MaySplit(position);
        bool mayMove = position.VerticalAnchor == VerticalAnchor.Paragraph && top > page.Geometry.BodyTop + 0.01;
        List<LayoutBox> rows = [];
        double at = top;
        if (first > 0)
        {
            for (int h = 0; h < plan.HeaderRows && h < first; h++)
            {
                rows.Add(PlaceRow(plan, plan.Rows[h], at, plan.Rows[h].Height, null, out _, repeated: true));
                at += plan.Rows[h].Height;
            }
        }

        int r = first;
        int placed = 0;
        while (r < plan.Rows.Count)
        {
            RowPlan row = plan.Rows[r];
            double needed = resume is null ? row.Height : PartHeight(plan, row, resume, double.PositiveInfinity);
            bool mayBreak = row.Format.CantSplit != true && !row.HasMerges && row.Format.HeightRule != RowHeightRule.Exactly;
            if (!maySplit || at + needed <= bottom + 0.01 || (placed == 0 && !mayMove && !mayBreak))
            {
                rows.Add(PlaceRow(plan, row, at, needed, resume, out _, repeated: false));
                at += needed;
                resume = null;
                r++;
                placed++;
                continue;
            }

            if (mayBreak && bottom - at > 0.01)
            {
                (int Block, int Line)[] start = resume ?? [.. row.Cells.Select(_ => (0, 0))];
                RowBox part = PlaceRow(plan, row, at, bottom - at, start, out (int, int)[]? next, repeated: false);
                if (next is not null && part.Bounds.Height > 0.01 && Progressed(start, next))
                {
                    rows.Add(part);
                    at += part.Bounds.Height;
                    resume = next;
                    placed++;
                }
            }

            if (placed == 0 && !mayMove)
            {
                // Nothing of it fits even at the top of a page: placed whole anyway, so layout moves on.
                rows.Add(PlaceRow(plan, row, at, needed, resume, out _, repeated: false));
                at += needed;
                resume = null;
                r++;
                placed++;
            }

            break;
        }

        if (placed > 0)
        {
            LayoutRect bounds = new(plan.Left, top, plan.Width, at - top);
            page.Floats.Add(new PlacedFloat(PlacementOf(position), bounds, new TableBox(table, bounds, rows)) { Table = position });
        }

        if (r < plan.Rows.Count)
        {
            carriedTables.Add((table, position, r, resume, planX));
            return true;
        }

        return false;
    }

    /// <summary>
    /// A floating table breaks across pages, in every compatibility mode, unless <c>doNotBreakWrappedTables</c>; one centred
    /// or aligned to the bottom of the page or margins stays where it is put, margins included.
    /// </summary>
    private bool MaySplit(TablePosition position)
    {
        return !document.Settings.WordCompatibility.DoNotBreakWrappedTables
            && (position.VerticalAnchor == VerticalAnchor.Paragraph || position.VerticalAlignment is FloatingAlignment.None or FloatingAlignment.Start or FloatingAlignment.Inside);
    }

    /// <summary>Places the rows carried from the page before at the top of this page's body.</summary>
    private void PlaceCarriedTables()
    {
        if (carriedTables.Count == 0)
        {
            return;
        }

        List<(Table Table, TablePosition Position, int Row, (int Block, int Line)[]? Resume, double PlanX)> carried = [.. carriedTables];
        carriedTables.Clear();
        foreach ((Table table, TablePosition position, int row, (int Block, int Line)[]? resume, double planX) in carried)
        {
            PlaceFloatingRows(table, position, planX, page!.Geometry.BodyTop, row, resume);
        }
    }

    /// <summary>A table that may not overlap moves down until it clears the floating tables already on the page (<c>w:tblOverlap never</c>).</summary>
    private LayoutRect ClearOtherTables(LayoutRect bounds, TablePosition position)
    {
        if (position.AllowOverlap)
        {
            return bounds;
        }

        for (int pass = 0; pass < 64; pass++)
        {
            PlacedFloat? hit = page!.Floats.FirstOrDefault(f => f.Table is not null && Overlaps(f.Exclusion, bounds));
            if (hit is null)
            {
                break;
            }

            bounds = bounds with { Y = hit.Exclusion.Bottom + position.DistanceTop };
        }

        return bounds;

        static bool Overlaps(LayoutRect a, LayoutRect b)
        {
            return a.X < b.Right - 0.01 && b.X < a.Right - 0.01 && a.Y < b.Bottom - 0.01 && b.Y < a.Bottom - 0.01;
        }
    }

    private static FloatingPlacement PlacementOf(TablePosition p)
    {
        return new FloatingPlacement
        {
            HorizontalAnchor = p.HorizontalAnchor,
            HorizontalAlignment = p.HorizontalAlignment,
            HorizontalOffset = p.HorizontalOffset,
            VerticalAnchor = p.VerticalAnchor,
            VerticalAlignment = p.VerticalAlignment,
            VerticalOffset = p.VerticalOffset,
            Wrap = WrapMode.Square,
            WrapSide = p.OneSided ? WrapSide.Largest : WrapSide.Both,
            DistanceLeft = p.DistanceLeft,
            DistanceRight = p.DistanceRight,
            DistanceTop = p.DistanceTop,
            DistanceBottom = p.DistanceBottom,
        };
    }
}
