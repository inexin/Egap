using System.Xml.Linq;

using Egami.Pixels;

using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

internal static partial class PdfToPresentation
{
    /// <summary>PowerPoint's built-in table style "No Style, No Grid": no borders and no fill but those the cells set.</summary>
    private const string PlainTableStyle = "{2D5ABB26-0587-4C30-8999-92F81FD0307C}";

    private const string TableUri = "http://schemas.openxmlformats.org/drawingml/2006/table";

    /// <summary>The most pairs of a table's fills and what else is drawn over it that are compared; past it, its fills stay shapes.</summary>
    private const long MaxFillComparisons = 4_000_000;

    /// <summary>A straight rule of a table, level (<see cref="Level"/>) or upright, at <see cref="At"/> from <see cref="From"/> to <see cref="To"/>.</summary>
    private sealed record TableRule(bool Level, double At, double From, double To, double Width, Rgba8 Colour, SceneShape Owner);

    private sealed partial class SlideWriter
    {
        /// <summary>Rules and cell fills the tables drew themselves, which are then not drawn as shapes.</summary>
        private readonly HashSet<SceneShape> absorbed = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// A table the analysis found as a PowerPoint table: a column and row for each of its grid's, cells merged as they
        /// span, each cell's lines as paragraphs set in from the cell's sides as on the page, the rules on the cells' edges as
        /// their borders and the filled rectangles that cover whole cells as their fills. Null when it cannot be one: a
        /// table in a cell, text not level, or a grid whose edges do not follow each other.
        /// </summary>
        private XElement? Table(TableDraft table)
        {
            DrawingStatistics? statistics = options.Statistics;
            if (statistics is not null)
            {
                statistics.Tables++;
            }

            if (table.Rows < 1 || table.Columns < 1 || table.Cells.Count == 0 || table.Cells.Any(c => c.Tables.Count > 0)
                || table.Cells.SelectMany(c => c.Lines).Any(l => l.Words.Count > 0 && !l.IsHorizontal)
                || Edges(table, true) is not double[] xs || Edges(table, false) is not double[] ys)
            {
                return null;
            }

            // The grid's edges where the page draws them: on the rules and fill sides between the cells' text.
            List<SceneShape> candidates = [.. scene.Shapes.Where(s => s.Role is SceneShapeRole.None or SceneShapeRole.TableRule or SceneShapeRole.CellFill
                && !usedDecorations.Contains(s) && s.Path.Paint is not { Blended: true } && !(s.Path.Paint?.Clips.Count > 1))];
            if (!Snap(table, candidates, xs, ys, true) || !Snap(table, candidates, xs, ys, false))
            {
                return null;
            }

            PageBox box = new(xs[0], ys[0], xs[^1], ys[^1]);
            if (!Placeable(box))
            {
                return null;
            }

            // The cell at each grid position; a cell starting inside another's span gives that one its lines.
            CellDraft?[,] at = new CellDraft?[table.Rows, table.Columns];
            Dictionary<CellDraft, List<PageLine>> lines = new(ReferenceEqualityComparer.Instance);
            foreach (CellDraft cell in table.Cells.OrderByDescending(c => c.RowSpan * c.ColumnSpan))
            {
                if (cell.Row < 0 || cell.Column < 0 || cell.Row >= table.Rows || cell.Column >= table.Columns)
                {
                    return null;
                }

                if (at[cell.Row, cell.Column] is CellDraft outer)
                {
                    lines[outer].AddRange(cell.Lines);
                    continue;
                }

                lines[cell] = [.. cell.Lines];
                for (int r = cell.Row; r < Math.Min(cell.Row + cell.RowSpan, table.Rows); r++)
                {
                    for (int c = cell.Column; c < Math.Min(cell.Column + cell.ColumnSpan, table.Columns); c++)
                    {
                        at[r, c] ??= cell;
                    }
                }
            }

            // The rules inside the table, and the fills that cover whole cells.
            List<TableRule> rules = [];
            HashSet<SceneShape> unruled = new(ReferenceEqualityComparer.Instance);
            (Rgba8 Colour, double Alpha)?[,] fills = new (Rgba8, double)?[table.Rows, table.Columns];
            HashSet<SceneShape> filled = new(ReferenceEqualityComparer.Instance);
            PageBox reach = new(box.Left - 3, box.Top - 3, box.Right + 3, box.Bottom + 3);
            List<(SceneShape Shape, (int R0, int C0, int R1, int C1) Cells, Rgba8 Colour, double Alpha)> covering = [];
            foreach (SceneShape shape in candidates.OrderBy(s => Order(s.Path)))
            {
                if (!Inside(shape.Path.Bounds, reach))
                {
                    continue;
                }

                double alpha = shape.Path.Paint?.FillAlpha ?? 1;
                if (shape.Fill is Rgba8 colour && shape.Kind == SceneShapeKind.Rectangle && alpha > 0.001
                    && Covering(shape.Path.Bounds, xs, ys) is (int r0, int c0, int r1, int c1))
                {
                    covering.Add((shape, (r0, c0, r1, c1), colour, alpha));
                    filled.Add(shape);
                    if (shape.Stroke is null)
                    {
                        continue;
                    }
                }

                if (!RulesOf(shape, rules))
                {
                    unruled.Add(shape);
                }
            }

            // Each grid position's borders: the widest rule along each side.
            HashSet<TableRule> used = new(ReferenceEqualityComparer.Instance);
            TableRule?[,] tops = new TableRule?[table.Rows + 1, table.Columns], sides = new TableRule?[table.Rows, table.Columns + 1];
            for (int r = 0; r <= table.Rows; r++)
            {
                for (int c = 0; c < table.Columns; c++)
                {
                    tops[r, c] = Along(rules, true, ys[r], xs[c], xs[c + 1], used);
                }
            }

            for (int r = 0; r < table.Rows; r++)
            {
                for (int c = 0; c <= table.Columns; c++)
                {
                    sides[r, c] = Along(rules, false, xs[c], ys[r], ys[r + 1], used);
                }
            }

            // A shape whose every rule went to a border, or that filled its cells, is the table's; the rest are drawn.
            HashSet<SceneShape> mine = new(filled.Where(s => s.Stroke is null || (!unruled.Contains(s) && rules.Where(u => ReferenceEquals(u.Owner, s)).All(used.Contains))), ReferenceEqualityComparer.Instance);
            foreach (IGrouping<SceneShape, TableRule> owned in rules.GroupBy(u => u.Owner, ReferenceEqualityComparer.Instance as IEqualityComparer<SceneShape>))
            {
                if (!unruled.Contains(owned.Key) && owned.All(used.Contains) && (owned.Key.Fill is null || filled.Contains(owned.Key) || owned.Key.Role == SceneShapeRole.TableRule))
                {
                    mine.Add(owned.Key);
                }
            }

            // Text laid out in a grid with no rules or fills of its own, such as boxes each drawn round with an outline,
            // stays text boxes: a table would only move its text.
            if (mine.Count == 0)
            {
                return null;
            }

            // A fill something else is painted over stays a shape under it: a cell's fill would hide it.
            LeaveOverpainted(mine, filled, box);
            foreach ((SceneShape shape, (int r0, int c0, int r1, int c1), Rgba8 colour, double alpha) in covering)
            {
                if (!mine.Contains(shape))
                {
                    continue;
                }

                for (int r = r0; r < r1; r++)
                {
                    for (int c = c0; c < c1; c++)
                    {
                        fills[r, c] = Over(colour, alpha, fills[r, c]);
                    }
                }
            }

            absorbed.UnionWith(mine);

            XElement grid = new(A + "tblGrid");
            for (int c = 0; c < table.Columns; c++)
            {
                grid.Add(new XElement(A + "gridCol", new XAttribute("w", PptxNames.Text(Length(xs[c + 1] - xs[c])))));
            }

            XElement tbl = new(A + "tbl", new XElement(A + "tblPr", new XElement(A + "tableStyleId", PlainTableStyle)), grid);
            for (int r = 0; r < table.Rows; r++)
            {
                XElement row = new(A + "tr", new XAttribute("h", PptxNames.Text(Length(ys[r + 1] - ys[r]))));
                for (int c = 0; c < table.Columns; c++)
                {
                    CellDraft? cell = at[r, c];
                    XElement tc = new(A + "tc");
                    bool first = cell is null || (cell.Row == r && cell.Column == c);
                    if (cell is not null && first)
                    {
                        int rowSpan = Math.Min(cell.RowSpan, table.Rows - r), columnSpan = Math.Min(cell.ColumnSpan, table.Columns - c);
                        tc.SetAttributeValue("rowSpan", rowSpan > 1 ? PptxNames.Text(rowSpan) : null);
                        tc.SetAttributeValue("gridSpan", columnSpan > 1 ? PptxNames.Text(columnSpan) : null);
                    }
                    else if (cell is not null)
                    {
                        tc.SetAttributeValue("hMerge", cell.Column != c ? "1" : null);
                        tc.SetAttributeValue("vMerge", cell.Row != r ? "1" : null);
                    }

                    // The merged cell's region: its own edges have borders, edges inside it none.
                    int top = cell?.Row ?? r, leftColumn = cell?.Column ?? c;
                    int bottom = cell is null ? r + 1 : Math.Min(cell.Row + cell.RowSpan, table.Rows), right = cell is null ? c + 1 : Math.Min(cell.Column + cell.ColumnSpan, table.Columns);
                    PageBox area = new(xs[leftColumn], ys[top], xs[right], ys[bottom]);
                    long height = Length(ys[r + 1] - ys[r]);
                    (XElement body, long l, long t, long rr) = cell is not null && first ? CellText(lines[cell], area, height) : (EmptyBody(height), 0, 0, 0);
                    tc.Add(body);
                    XElement properties = new(A + "tcPr",
                        new XAttribute("marL", PptxNames.Text(l)), new XAttribute("marR", PptxNames.Text(rr)),
                        new XAttribute("marT", PptxNames.Text(t)), new XAttribute("marB", "0"), new XAttribute("anchor", "t"),
                        Border("lnL", c == leftColumn ? sides[r, c] : null),
                        Border("lnR", c + 1 == right ? sides[r, c + 1] : null),
                        Border("lnT", r == top ? tops[r, c] : null),
                        Border("lnB", r + 1 == bottom ? tops[r + 1, c] : null),
                        fills[top, leftColumn] is (Rgba8 fill, double shade) ? Solid(fill, shade) : new XElement(A + "noFill"));
                    tc.Add(properties);
                    row.Add(tc);
                }

                tbl.Add(row);
            }

            if (statistics is not null)
            {
                statistics.KeptTables++;
            }

            uint id = NewId();
            return new XElement(P + "graphicFrame",
                new XElement(P + "nvGraphicFramePr",
                    new XElement(P + "cNvPr", new XAttribute("id", PptxNames.Text(id)), new XAttribute("name", "Table " + PptxNames.Text(id - 1))),
                    new XElement(P + "cNvGraphicFramePr", new XElement(A + "graphicFrameLocks", new XAttribute("noGrp", "1"))),
                    new XElement(P + "nvPr")),
                new XElement(P + "xfrm",
                    new XElement(A + "off", new XAttribute("x", PptxNames.Text(X(box.Left))), new XAttribute("y", PptxNames.Text(Y(box.Top)))),
                    new XElement(A + "ext", new XAttribute("cx", PptxNames.Text(Length(box.Width))), new XAttribute("cy", PptxNames.Text(Length(box.Height))))),
                new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", TableUri), tbl)));
        }

        /// <summary>
        /// Takes out of a table's shapes the <paramref name="fills"/> that an image, shading or shape of no table's painted later
        /// meets, those under one taken out too.
        /// </summary>
        private void LeaveOverpainted(HashSet<SceneShape> mine, HashSet<SceneShape> fills, PageBox table)
        {
            List<SceneShape> own = [.. fills.Where(mine.Contains).OrderByDescending(s => Order(s.Path))];
            if (own.Count == 0)
            {
                return;
            }

            List<(long Order, PageBox Box)> over =
            [
                .. Content.Images.Where(i => !i.Shown.IsEmpty && Meets(i.Shown, table)).Select(i => (Order(i), i.Shown)),
                .. Content.Shadings.Where(s => Meets(s.Bounds, table)).Select(s => (Order(s), s.Bounds)),
                .. scene.Shapes.Where(s => !mine.Contains(s) && s.Role != SceneShapeRole.TextDecoration && Meets(s.Bounds, table) && Shows(s)).Select(s => (Order(s.Path), s.Bounds)),
            ];
            foreach (SceneShape fill in own)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long order = Order(fill.Path);

                // What only runs along a fill's sides, such as a border's corner, is not painted over it.
                PageBox b = fill.Bounds;
                double x = Math.Min(1, b.Width / 4), y = Math.Min(1, b.Height / 4);
                PageBox inner = new(b.Left + x, b.Top + y, b.Right - x, b.Bottom - y);
                if ((long)own.Count * over.Count > MaxFillComparisons || over.Any(o => o.Order > order && Meets(o.Box, inner)))
                {
                    mine.Remove(fill);
                    over.Add((order, fill.Bounds));
                }
            }
        }

        /// <summary>
        /// A cell's text body: its lines made into text boxes as anywhere else, their paragraphs taken in order, and the
        /// cell's left, top and right margins (in EMUs) that put them where the boxes were.
        /// </summary>
        private (XElement Body, long Left, long Top, long Right) CellText(List<PageLine> lines, PageBox area, long rowHeight)
        {
            Own(lines);
            List<XElement> boxes = [];
            TextBoxes([.. lines.OrderBy(l => l.Box.Top).ThenBy(l => l.Box.Left)], null, boxes);
            List<(long X, long Y, long W, long H, XElement Box)> placed = [];
            foreach (XElement shape in boxes)
            {
                XElement? xfrm = shape.Element(P + "spPr")?.Element(A + "xfrm");
                if (xfrm?.Element(A + "off") is XElement off && xfrm.Element(A + "ext") is XElement ext)
                {
                    placed.Add(((long)off.Attribute("x")!, (long)off.Attribute("y")!, (long)ext.Attribute("cx")!, (long)ext.Attribute("cy")!, shape));
                }
            }

            if (placed.Count == 0)
            {
                return (EmptyBody(rowHeight), 0, 0, 0);
            }

            placed.Sort((a, b) => a.Y.CompareTo(b.Y));
            long cellLeft = X(area.Left), cellTop = Y(area.Top), cellRight = X(area.Right), cellBottom = Y(area.Bottom);
            long minLeft = placed.Min(p => p.X), maxRight = placed.Max(p => p.X + p.W);
            // As much width as the text's alignment allows, so PowerPoint's own measure of the lines does not break them
            // sooner and grow the row: left-aligned text to the cell's right side, centred text as wide on both sides.
            string align = placed.Select(p => (string?)p.Box.Element(P + "txBody")?.Element(A + "p")?.Element(A + "pPr")?.Attribute("algn") ?? "l")
                .GroupBy(a => a).OrderByDescending(g => g.Count()).First().Key;
            long marginLeft, marginRight;
            if (align == "ctr")
            {
                long centre = (minLeft + maxRight) / 2;
                long half = Math.Max(0, Math.Min(centre - cellLeft, cellRight - centre));
                marginLeft = Math.Max(0, centre - half - cellLeft);
                marginRight = Math.Max(0, cellRight - (centre + half));
            }
            else if (align == "r")
            {
                marginLeft = 0;
                marginRight = Math.Clamp(cellRight - maxRight, 0, Math.Max(0, cellRight - cellLeft));
            }
            else
            {
                marginLeft = Math.Clamp(minLeft - cellLeft, 0, Math.Max(0, cellRight - cellLeft));
                marginRight = 0;
            }
            // PowerPoint may set a line a little wider than the page did: keep an eighth more room than the widest box takes,
            // taking it from the margins, so a line breaks only where the page broke it.
            long widest = placed.Max(p => p.W), room = cellRight - cellLeft - marginLeft - marginRight, wanted = widest + (widest / 8);
            if (room < wanted)
            {
                long missing = Math.Min(wanted - room, marginLeft + marginRight);
                long fromLeft = marginLeft + marginRight == 0 ? 0 : missing * marginLeft / (marginLeft + marginRight);
                marginLeft -= fromLeft;
                marginRight -= missing - fromLeft;
            }

            long content = placed[^1].Y + placed[^1].H - placed[0].Y;
            long marginTop = Math.Clamp(placed[0].Y - cellTop, 0, Math.Max(0, cellBottom - cellTop - content));

            XElement body = new(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"));
            long below = placed[0].Y;
            foreach ((long x, long y, long _, long h, XElement shape) in placed)
            {
                bool firstOfBox = true;
                foreach (XElement paragraph in shape.Element(P + "txBody")!.Elements(A + "p"))
                {
                    XElement copy = new(paragraph);
                    XElement properties = copy.Element(A + "pPr") ?? new XElement(A + "pPr");
                    if (copy.Element(A + "pPr") is null)
                    {
                        copy.AddFirst(properties);
                    }

                    // A box set in further than the first starts its paragraphs as far in; one lower, after a gap.
                    long inset = x - (cellLeft + marginLeft);
                    if (inset > 0 && (string?)properties.Attribute("algn") is null or "l")
                    {
                        properties.SetAttributeValue("marL", PptxNames.Text(((long?)properties.Attribute("marL") ?? 0) + inset));
                    }

                    if (firstOfBox && y > below)
                    {
                        properties.Element(A + "spcBef")?.Remove();
                        XElement before = new(A + "spcBef", new XElement(A + "spcPts", new XAttribute("val",
                            PptxNames.Text(Math.Clamp((long)Math.Round((y - below) / (double)EmusPerPoint * 100), 0, 158400)))));
                        if (properties.Element(A + "lnSpc") is XElement spacing)
                        {
                            spacing.AddAfterSelf(before);
                        }
                        else
                        {
                            properties.AddFirst(before);
                        }
                    }

                    firstOfBox = false;
                    body.Add(copy);
                }

                below = Math.Max(below, y + h);
            }

            return (body, marginLeft, marginTop, marginRight);
        }

        /// <summary>A body with no text, in a size whose line fits a row of <paramref name="rowHeight"/> EMUs: an empty line makes a row no taller.</summary>
        private static XElement EmptyBody(long rowHeight) =>
            new(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), new XElement(A + "p",
                new XElement(A + "endParaRPr", new XAttribute("sz", PptxNames.Text(Math.Clamp((long)(rowHeight / EmusPerPoint * 75), 100, 1800))))));

        /// <summary>A cell border of a rule's width and colour, or none.</summary>
        private XElement Border(string side, TableRule? rule) => rule is null
            ? new XElement(A + side, new XAttribute("w", "0"), new XElement(A + "noFill"))
            : new XElement(A + side, new XAttribute("w", PptxNames.Text(Math.Max(1, Length(rule.Width)))), new XAttribute("cap", "flat"), new XAttribute("cmpd", "sng"),
                SolidFill(rule.Colour), new XElement(A + "prstDash", new XAttribute("val", "solid")));

        /// <summary>
        /// The straight rules a table's shape draws: a line, a thin bar, the sides of an outlined rectangle, or a path of level
        /// and upright lines or thin bars. False when it is none of these.
        /// </summary>
        private static bool RulesOf(SceneShape shape, List<TableRule> rules)
        {
            PagePath path = shape.Path;
            if (path.Paint is { Dash.Count: > 0 })
            {
                return false;
            }

            List<TableRule> found = [];
            if (path.Stroked && shape.Stroke is Rgba8 stroke)
            {
                double width = Math.Max(path.LineWidth, 0.25);
                List<PdfPoint> points = [];
                foreach (PdfPathSegment segment in path.Segments)
                {
                    switch (segment.Verb)
                    {
                        case PdfPathVerb.MoveTo:
                            points = [segment.Point];
                            break;
                        case PdfPathVerb.LineTo:
                            if (points.Count == 0 || !Straight(points[^1], segment.Point, width, stroke, shape, found))
                            {
                                return false;
                            }

                            points.Add(segment.Point);
                            break;
                        case PdfPathVerb.Close:
                            if (points.Count > 1 && !Straight(points[^1], points[0], width, stroke, shape, found))
                            {
                                return false;
                            }

                            break;
                        default:
                            return false;
                    }
                }
            }
            else if (path.Filled && shape.Fill is Rgba8 fill && (path.Paint?.FillAlpha ?? 1) > 0.999)
            {
                // Thin filled bars, one to a subpath.
                List<PdfPoint> points = [];
                foreach (PdfPathSegment segment in path.Segments.Append(new PdfPathSegment(PdfPathVerb.MoveTo, default)))
                {
                    if (segment.Verb == PdfPathVerb.MoveTo)
                    {
                        if (points.Count > 0 && !Bar(points, fill, shape, found))
                        {
                            return false;
                        }

                        points = [segment.Point];
                    }
                    else if (segment.Verb == PdfPathVerb.LineTo)
                    {
                        points.Add(segment.Point);
                    }
                    else if (segment.Verb != PdfPathVerb.Close)
                    {
                        return false;
                    }
                }
            }

            if (found.Count == 0)
            {
                return false;
            }

            rules.AddRange(found);
            return true;
        }

        /// <summary>A stroked line as a rule when it is level or upright.</summary>
        private static bool Straight(PdfPoint a, PdfPoint b, double width, Rgba8 colour, SceneShape owner, List<TableRule> found)
        {
            if (Math.Abs(a.Y - b.Y) < 0.1 && Math.Abs(a.X - b.X) >= 0.1)
            {
                found.Add(new TableRule(true, (a.Y + b.Y) / 2, Math.Min(a.X, b.X), Math.Max(a.X, b.X), width, colour, owner));
                return true;
            }

            if (Math.Abs(a.X - b.X) < 0.1 && Math.Abs(a.Y - b.Y) >= 0.1)
            {
                found.Add(new TableRule(false, (a.X + b.X) / 2, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y), width, colour, owner));
                return true;
            }

            return Math.Abs(a.X - b.X) < 0.1 && Math.Abs(a.Y - b.Y) < 0.1;
        }

        /// <summary>A filled subpath as a rule when it is a level or upright rectangle no more than 2.5 points thick.</summary>
        private static bool Bar(List<PdfPoint> points, Rgba8 colour, SceneShape owner, List<TableRule> found)
        {
            if (points.Count is < 4 or > 5
                || !IsBox([.. points.Select((p, i) => new PdfPathSegment(i == 0 ? PdfPathVerb.MoveTo : PdfPathVerb.LineTo, p))], out PageBox box))
            {
                return false;
            }

            if (box.Height <= 2.5 && box.Width > box.Height)
            {
                found.Add(new TableRule(true, box.CenterY, box.Left, box.Right, box.Height, colour, owner));
                return true;
            }

            if (box.Width <= 2.5 && box.Height > box.Width)
            {
                found.Add(new TableRule(false, box.CenterX, box.Top, box.Bottom, box.Width, colour, owner));
                return true;
            }

            return false;
        }

        /// <summary>The widest rule lying along an edge (level at <paramref name="at"/> from <paramref name="from"/> to <paramref name="to"/>, or upright), covering most of it.</summary>
        private static TableRule? Along(List<TableRule> rules, bool level, double at, double from, double to, HashSet<TableRule> used)
        {
            TableRule? best = null;
            double length = to - from;
            foreach (TableRule rule in rules)
            {
                if (rule.Level != level || Math.Abs(rule.At - at) > Math.Max(2, (rule.Width / 2) + 1))
                {
                    continue;
                }

                double overlap = Math.Min(rule.To, to) - Math.Max(rule.From, from);
                if (overlap >= 0.7 * length && (best is null || rule.Width > best.Width))
                {
                    best = rule;
                }
            }

            if (best is not null)
            {
                // Every rule along the edge is the border's, so none is drawn again over it.
                foreach (TableRule rule in rules)
                {
                    if (rule.Level == level && Math.Abs(rule.At - at) <= Math.Max(2, (rule.Width / 2) + 1)
                        && Math.Min(rule.To, to) - Math.Max(rule.From, from) >= Math.Min(0.7 * length, 0.9 * (rule.To - rule.From)))
                    {
                        used.Add(rule);
                    }
                }
            }

            return best;
        }

        /// <summary>The grid positions (rows and columns, end exclusive) a filled rectangle covers exactly, give or take two points; null when it does not.</summary>
        private static (int R0, int C0, int R1, int C1)? Covering(PageBox fill, double[] xs, double[] ys)
        {
            int c0 = Nearest(xs, fill.Left), c1 = Nearest(xs, fill.Right), r0 = Nearest(ys, fill.Top), r1 = Nearest(ys, fill.Bottom);
            return c0 >= 0 && c1 > c0 && r0 >= 0 && r1 > r0 ? (r0, c0, r1, c1) : null;

            static int Nearest(double[] edges, double value)
            {
                int best = -1;
                double distance = 2.01;
                for (int i = 0; i < edges.Length; i++)
                {
                    if (Math.Abs(edges[i] - value) < distance)
                    {
                        distance = Math.Abs(edges[i] - value);
                        best = i;
                    }
                }

                return best;
            }
        }

        /// <summary>
        /// Moves the grid's column (or row) edges from its text onto the lines the page draws between them: the upright (or
        /// level) rules and the sides of filled rectangles across the table. An edge between cells goes to the line between
        /// their text nearest the middle, or to the middle when there is none; an outer edge to the nearest line outside the
        /// text. False when the edges no longer follow each other.
        /// </summary>
        private static bool Snap(TableDraft table, List<SceneShape> shapes, double[] xs, double[] ys, bool columns)
        {
            double[] edges = columns ? xs : ys;
            int count = edges.Length - 1;
            double across0 = columns ? ys[0] : xs[0], across1 = columns ? ys[^1] : xs[^1];
            List<double> lines = [];
            foreach (SceneShape shape in shapes)
            {
                PageBox b = shape.Path.Bounds;
                double from = columns ? b.Top : b.Left, to = columns ? b.Bottom : b.Right;
                if (shape.Kind == SceneShapeKind.Line && shape.Stroke is not null && (columns ? b.Width : b.Height) < 0.5
                    && Math.Min(to, across1) - Math.Max(from, across0) >= 0.5 * (across1 - across0))
                {
                    lines.Add(columns ? b.Left : b.Top);
                }
                else if (shape.Kind == SceneShapeKind.Rectangle && shape.Fill is not null && from >= across0 - 60 && to <= across1 + 60)
                {
                    lines.Add(columns ? b.Left : b.Top);
                    lines.Add(columns ? b.Right : b.Bottom);
                }
            }

            if (lines.Count == 0)
            {
                return true;
            }

            // How far the text reaches on each side of each edge.
            double[] before = new double[count + 1], after = new double[count + 1];
            Array.Fill(before, double.NegativeInfinity);
            Array.Fill(after, double.PositiveInfinity);
            foreach (CellDraft cell in table.Cells)
            {
                if (cell.Box.IsEmpty)
                {
                    continue;
                }

                int start = columns ? cell.Column : cell.Row, end = start + (columns ? cell.ColumnSpan : cell.RowSpan);
                if (start >= 0 && start <= count)
                {
                    after[start] = Math.Min(after[start], columns ? cell.Box.Left : cell.Box.Top);
                }

                if (end >= 0 && end <= count)
                {
                    before[end] = Math.Max(before[end], columns ? cell.Box.Right : cell.Box.Bottom);
                }
            }

            double reach = 1.5 * (edges[^1] - edges[0]) / count;
            for (int i = 0; i <= count; i++)
            {
                double low = i == 0 ? after[0] - reach : before[i] - 1, high = i == count ? before[count] + reach : after[i] + 1;
                double aim = i == 0 ? after[0] : i == count ? before[count] : (before[i] + after[i]) / 2;
                if (!double.IsFinite(low) || !double.IsFinite(high) || low > high)
                {
                    continue;
                }

                double? best = null;
                foreach (double line in lines)
                {
                    if (line >= low && line <= high && (best is null || Math.Abs(line - aim) < Math.Abs(best.Value - aim)))
                    {
                        best = line;
                    }
                }

                if (best is double found)
                {
                    edges[i] = found;
                }
                else if (i > 0 && i < count)
                {
                    edges[i] = aim;
                }
            }

            for (int i = 1; i <= count; i++)
            {
                if (!double.IsFinite(edges[i]) || edges[i] < edges[i - 1] + 1)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>A fill of <paramref name="colour"/> at <paramref name="alpha"/> painted over what a cell has: one colour, as a cell has one fill.</summary>
        private static (Rgba8, double) Over(Rgba8 colour, double alpha, (Rgba8 Colour, double Alpha)? under)
        {
            if (under is not (Rgba8 below, double belowAlpha) || alpha > 0.999)
            {
                return (colour, alpha);
            }

            double total = alpha + (belowAlpha * (1 - alpha));
            byte Mix(byte top, byte bottom) => (byte)Math.Round(Math.Clamp(((top * alpha) + (bottom * belowAlpha * (1 - alpha))) / total, 0, 255));
            return (new Rgba8(Mix(colour.R, below.R), Mix(colour.G, below.G), Mix(colour.B, below.B), 255), total);
        }

        private static bool Inside(PageBox inner, PageBox outer) =>
            inner.Left >= outer.Left && inner.Top >= outer.Top && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;

        /// <summary>
        /// The grid's column (or row) edges from its cells' boxes: at each edge the middle of the sides of the cells that start
        /// or end there; null when an edge has no cell or edges do not follow each other by at least a point.
        /// </summary>
        private static double[]? Edges(TableDraft table, bool columns)
        {
            int count = columns ? table.Columns : table.Rows;
            List<double>[] sides = new List<double>[count + 1];
            for (int i = 0; i <= count; i++)
            {
                sides[i] = [];
            }

            foreach (CellDraft cell in table.Cells)
            {
                if (cell.Box.IsEmpty)
                {
                    continue;
                }

                int start = columns ? cell.Column : cell.Row, span = columns ? cell.ColumnSpan : cell.RowSpan;
                if (start >= 0 && start <= count)
                {
                    sides[start].Add(columns ? cell.Box.Left : cell.Box.Top);
                }

                if (start + span >= 0 && start + span <= count)
                {
                    sides[start + span].Add(columns ? cell.Box.Right : cell.Box.Bottom);
                }
            }

            double[] edges = new double[count + 1];
            for (int i = 0; i <= count; i++)
            {
                if (sides[i].Count == 0)
                {
                    return null;
                }

                sides[i].Sort();
                edges[i] = sides[i][sides[i].Count / 2];
                if (!double.IsFinite(edges[i]) || (i > 0 && edges[i] < edges[i - 1] + 1))
                {
                    return null;
                }
            }

            return edges;
        }
    }
}
