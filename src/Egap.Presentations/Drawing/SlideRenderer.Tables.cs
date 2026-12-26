using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.DrawingML;
using Egap.Presentations.Pptx;

using Path = Egami.Drawing.Path;

using Theme = Egap.Documents.Theme;

namespace Egap.Presentations.Drawing;

/// <summary>
/// Tables (<c>a:tbl</c>, ECMA-376 Part 1, 21.1.3): the grid from the column widths and row heights, rows grown to hold their
/// text; each cell's fill, borders and text from the table's style (20.1.4.2) for the parts its look flags switch on, with the
/// cell's own properties over them.
/// </summary>
internal sealed partial class SlideRenderer
{
    /// <summary>The parts of a table style, in the order they apply: a later part wins where it says something.</summary>
    internal static readonly string[] TableParts = ["wholeTbl", "band1V", "band2V", "band1H", "band2H", "lastCol", "firstCol", "lastRow", "firstRow", "seCell", "swCell", "neCell", "nwCell"];

    /// <summary>
    /// The most squares of the grid a table is drawn with, spans counted: far past any real table (PowerPoint's own stop at
    /// 75 by 75), and it bounds what a small file of long spans can ask for.
    /// </summary>
    private const long MaxTableSquares = 1_000_000;

    private void DrawTable(GraphicFrame frame, SlideTable table, RectF rect)
    {
        XElement tbl = table.Element;
        XElement? tblPr = tbl.Element(A + "tblPr");
        XElement? style = tblPr?.Element(A + "tableStyle")
            ?? TableStyles.Find(presentation, (string?)tblPr?.Element(A + "tableStyleId") ?? TableStyles.Unnamed);
        int rows = table.Rows.Count, columns = table.Columns.Count;
        if (rows == 0 || columns == 0)
        {
            return;
        }

        bool rtl = PptxNames.Bool(tblPr, "rtl");
        float[] widths = [.. table.Columns.Select(c => (float)(c.Width / (double)ShapeTransform.EmusPerPoint))];
        float[] heights = [.. table.Rows.Select(r => (float)((PptxNames.Long(r.Element, "h") ?? 0) / (double)ShapeTransform.EmusPerPoint))];
        TableLook look = new(tblPr, rows, columns);
        string owner = frame.Owner.PartName;
        ShapePaintContext context = Context(owner);

        // Each block of cells, its text frame, and the room its text needs. A square of the grid belongs to one cell: a span
        // stops before a square an earlier cell has, and a cell that starts in one is not drawn.
        List<TableCellDraw> cells = [];
        int[] takenToRow = new int[columns];
        long squares = 0;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < table.Rows[r].Cells.Count && c < columns; c++)
            {
                SlideTableCell cell = table.Rows[r].Cells[c];
                if (cell.IsCoveredHorizontally || cell.IsCoveredVertically || takenToRow[c] > r)
                {
                    continue;
                }

                int rowSpan = Math.Min(cell.RowSpan, rows - r), columnSpan = 1, wanted = Math.Min(cell.ColumnSpan, columns - c);
                while (columnSpan < wanted && takenToRow[c + columnSpan] <= r)
                {
                    columnSpan++;
                }

                squares += (long)rowSpan * columnSpan;
                if (squares > MaxTableSquares)
                {
                    break;
                }

                takenToRow.AsSpan(c, columnSpan).Fill(r + rowSpan);
                cells.Add(new TableCellDraw(cell.Element, r, c, rowSpan, columnSpan, Resolve(style, look, cell.Element, r, c, rowSpan, columnSpan, Theme)));
            }
        }

        // The columns' left edges, from which a cell's width comes at once however many it spans.
        float[] xs = new float[columns + 1], ys = new float[rows + 1];
        for (int c = 0; c < columns; c++)
        {
            xs[c + 1] = xs[c] + widths[c];
        }

        foreach (TableCellDraw cell in cells.OrderBy(c => c.RowSpan))
        {
            float width = cell.ColumnSpan == 1 ? widths[cell.Column] : xs[cell.Column + cell.ColumnSpan] - xs[cell.Column];

            cell.Frame = CellFrame(cell, owner);

            // Turned text runs down the cell and wraps within the row's height: PowerPoint does not grow the row for it past
            // the height of one line, as an empty cell has.
            float need = (cell.Frame.BodyAttribute("vert") ?? "horz") == "horz" ? TextEngine.Height(cell.Frame, width) : TextEngine.LineHeight(cell.Frame);
            float have = 0;
            for (int r = cell.Row; r < cell.Row + cell.RowSpan; r++)
            {
                have += heights[r];
            }

            if (need > have + 0.01f)
            {
                heights[cell.Row + cell.RowSpan - 1] += need - have;
            }
        }

        for (int r = 0; r < rows; r++)
        {
            ys[r + 1] = ys[r] + heights[r];
        }

        float Left(int c, int span) => rtl ? rect.X + xs[columns] - xs[c + span] : rect.X + xs[c];
        RectF Box(TableCellDraw cell) => RectF.FromEdges(Left(cell.Column, cell.ColumnSpan), rect.Y + ys[cell.Row], Left(cell.Column, cell.ColumnSpan) + xs[cell.Column + cell.ColumnSpan] - xs[cell.Column], rect.Y + ys[cell.Row + cell.RowSpan]);
        RectF whole = new(rect.X, rect.Y, xs[columns], ys[rows]);

        // The table's background, under its cells: its own fill, else the style's.
        XElement? background = tblPr?.Elements().FirstOrDefault(DrawingFills.IsFill);
        XElement? styleBackground = style?.Element(A + "tblBg");
        if (background is not null)
        {
            ShapePainter.FillArea(canvas, Path.Rect(whole), background, null, context);
        }
        else if (StyleFill(styleBackground, Theme) is ({ } fill, var placeholder))
        {
            ShapePainter.FillArea(canvas, Path.Rect(whole), fill, placeholder, context);
        }

        foreach (TableCellDraw cell in cells)
        {
            if (cell.Look.Fill is { } fill)
            {
                ShapePainter.FillArea(canvas, Path.Rect(Box(cell)), fill, cell.Look.FillPlaceholder, context);
            }
        }

        DrawTableBorders(cells, Box, column => rtl ? rect.X + xs[columns] - xs[column] : rect.X + xs[column], row => rect.Y + ys[row], rtl, context);

        foreach (TableCellDraw cell in cells)
        {
            DrawUnmirrored(Box(cell), 0, cell.Frame!);
        }
    }

    /// <summary>
    /// Draws each edge of the grid once: where two cells meet, the border of the one whose setting ranks higher (its own over
    /// its style's, a later style part over an earlier), and the diagonals of the cells that have them.
    /// </summary>
    private void DrawTableBorders(List<TableCellDraw> cells, Func<TableCellDraw, RectF> box, Func<int, float> x, Func<int, float> y, bool rtl, ShapePaintContext context)
    {
        // Each grid edge's border, kept by rank: vertical edges by (row, x index), horizontal by (y index, column).
        Dictionary<(int, int), (TableBorder Border, int Rank)> vertical = [];
        Dictionary<(int, int), (TableBorder Border, int Rank)> horizontal = [];
        foreach (TableCellDraw cell in cells)
        {
            for (int r = cell.Row; r < cell.Row + cell.RowSpan; r++)
            {
                Keep(vertical, (r, cell.Column), rtl ? cell.Look.Right : cell.Look.Left);
                Keep(vertical, (r, cell.Column + cell.ColumnSpan), rtl ? cell.Look.Left : cell.Look.Right);
            }

            for (int c = cell.Column; c < cell.Column + cell.ColumnSpan; c++)
            {
                Keep(horizontal, (cell.Row, c), cell.Look.Top);
                Keep(horizontal, (cell.Row + cell.RowSpan, c), cell.Look.Bottom);
            }
        }

        // Each edge runs between the grid's lines, so an edge is placed even in a column or row where every cell spans.
        foreach (KeyValuePair<(int, int), (TableBorder Border, int Rank)> pair in horizontal)
        {
            (int edge, int column) = pair.Key;
            StrokeBorder(pair.Value.Border, new Vector2(x(column), y(edge)), new Vector2(x(column + 1), y(edge)), context);
        }

        foreach (KeyValuePair<(int, int), (TableBorder Border, int Rank)> pair in vertical)
        {
            (int row, int edge) = pair.Key;
            StrokeBorder(pair.Value.Border, new Vector2(x(edge), y(row)), new Vector2(x(edge), y(row + 1)), context);
        }

        foreach (TableCellDraw cell in cells)
        {
            RectF b = box(cell);
            if (cell.Look.Down is { } down)
            {
                StrokeBorder(down, new Vector2(b.Left, b.Top), new Vector2(b.Right, b.Bottom), context);
            }

            if (cell.Look.Up is { } up)
            {
                StrokeBorder(up, new Vector2(b.Left, b.Bottom), new Vector2(b.Right, b.Top), context);
            }
        }

        static void Keep(Dictionary<(int, int), (TableBorder, int)> edges, (int, int) key, TableBorder? border)
        {
            if (border is not null && (!edges.TryGetValue(key, out (TableBorder Border, int Rank) kept) || border.Rank >= kept.Rank))
            {
                edges[key] = (border, border.Rank);
            }
        }
    }

    private void StrokeBorder(TableBorder border, Vector2 start, Vector2 end, ShapePaintContext context)
    {
        if (border.Line.Element(A + "noFill") is not null || (start - end).LengthSquared() < 1e-6f)
        {
            return;
        }

        PathBuilder builder = new();
        builder.MoveTo(start);
        builder.LineTo(end);
        ShapePainter.Stroke(canvas, builder.ToPath(), border.Line, Theme, border.Placeholder, context);
    }

    /// <summary>A cell's text frame: its text body, its margins and anchor from its properties, and its style's text look.</summary>
    private TextFrame CellFrame(TableCellDraw cell, string ownerPart)
    {
        XElement? tcPr = cell.Element.Element(A + "tcPr");
        XElement body = new(
            A + "bodyPr",
            new XAttribute("lIns", PptxNames.Long(tcPr, "marL") ?? 91440),
            new XAttribute("rIns", PptxNames.Long(tcPr, "marR") ?? 91440),
            new XAttribute("tIns", PptxNames.Long(tcPr, "marT") ?? 45720),
            new XAttribute("bIns", PptxNames.Long(tcPr, "marB") ?? 45720),
            new XAttribute("anchor", (string?)tcPr?.Attribute("anchor") ?? "t"),
            new XAttribute("vert", (string?)tcPr?.Attribute("vert") ?? "horz"),
            new XAttribute("anchorCtr", (string?)tcPr?.Attribute("anchorCtr") ?? "0"),
            new XAttribute("wrap", "square"));
        XElement textBody = cell.Element.Element(A + "txBody") ?? new XElement(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "p"));
        return new TextFrame(textBody, body, cell.Look.Text, null, presentation.Main.Root.Element(P + "defaultTextStyle"), Theme, Fonts, Fields)
        {
            Pictures = BulletPicture,
            Links = TextLinks(ownerPart),
        };
    }

    /// <summary>What the style's parts and the cell's own properties give a cell: its fill, borders and text look.</summary>
    internal static TableCellLook Resolve(XElement? style, TableLook look, XElement tc, int row, int column, int rowSpan, int columnSpan, Theme theme)
    {
        TableCellLook result = new();
        int lastRow = row + rowSpan - 1, lastColumn = column + columnSpan - 1;
        XElement? textDefaults = null;
        bool bold = false, italic = false;
        for (int rank = 0; rank < TableParts.Length && style is not null; rank++)
        {
            string name = TableParts[rank];
            if (style.Element(A + name) is not { } part || look.Region(name, row, column, lastRow, lastColumn) is not { } region)
            {
                continue;
            }

            XElement? tcStyle = part.Element(A + "tcStyle");
            if (StyleFill(tcStyle, theme) is ({ } fill, var placeholder))
            {
                result.Fill = fill;
                result.FillPlaceholder = placeholder;
            }
            else if (tcStyle?.Element(A + "fill")?.Element(A + "noFill") is not null)
            {
                // A part that says no fill clears an earlier part's.
                result.Fill = null;
                result.FillPlaceholder = null;
            }

            if (tcStyle?.Element(A + "tcBdr") is { } borders)
            {
                result.Left = Side(borders, column == region.Left ? "left" : "insideV", rank, theme) ?? result.Left;
                result.Right = Side(borders, lastColumn == region.Right ? "right" : "insideV", rank, theme) ?? result.Right;
                result.Top = Side(borders, row == region.Top ? "top" : "insideH", rank, theme) ?? result.Top;
                result.Bottom = Side(borders, lastRow == region.Bottom ? "bottom" : "insideH", rank, theme) ?? result.Bottom;
                result.Down = Side(borders, "tl2br", rank, theme) ?? result.Down;
                result.Up = Side(borders, "tr2bl", rank, theme) ?? result.Up;
            }

            if (part.Element(A + "tcTxStyle") is { } text)
            {
                bold = (string?)text.Attribute("b") switch { "on" => true, "off" => false, _ => bold };
                italic = (string?)text.Attribute("i") switch { "on" => true, "off" => false, _ => italic };
                textDefaults = TextDefaults(text, textDefaults);
            }
        }

        // The cell's own properties over its style's.
        XElement? tcPr = tc.Element(A + "tcPr");
        if (tcPr?.Elements().FirstOrDefault(DrawingFills.IsFill) is { } own)
        {
            result.Fill = own.Name == A + "noFill" ? null : own;
            result.FillPlaceholder = null;
        }

        result.Left = Own(tcPr, "lnL") ?? result.Left;
        result.Right = Own(tcPr, "lnR") ?? result.Right;
        result.Top = Own(tcPr, "lnT") ?? result.Top;
        result.Bottom = Own(tcPr, "lnB") ?? result.Bottom;
        result.Down = Own(tcPr, "lnTlToBr") ?? result.Down;
        result.Up = Own(tcPr, "lnBlToTr") ?? result.Up;

        textDefaults ??= new XElement(A + "pPr", new XElement(A + "defRPr"));
        XElement defaults = textDefaults.Element(A + "defRPr")!;
        if (bold)
        {
            defaults.SetAttributeValue("b", "1");
        }

        if (italic)
        {
            defaults.SetAttributeValue("i", "1");
        }

        result.Text = textDefaults;
        return result;

        static TableBorder? Own(XElement? tcPr, string name) =>
            tcPr?.Element(A + name) is { } line ? new TableBorder(line, null, 100) : null;
    }

    /// <summary>A border side of a style part: its own line, or the theme's line its <c>lnRef</c> names.</summary>
    internal static TableBorder? Side(XElement borders, string name, int rank, Theme theme)
    {
        if (borders.Element(A + name) is not { } side)
        {
            return null;
        }

        if (side.Element(A + "ln") is { } line)
        {
            return new TableBorder(line, null, rank);
        }

        if (side.Element(A + "lnRef") is { } reference)
        {
            (XElement? themed, Rgba8? placeholder) = ShapePainter.LineOf(null, new XElement(A + "style", new XElement(reference)), theme);
            return themed is null ? null : new TableBorder(themed, placeholder, rank);
        }

        return null;
    }

    /// <summary>A style part's fill: its own (<c>a:fill</c>), or the theme's its <c>a:fillRef</c> names.</summary>
    internal static (XElement? Fill, Rgba8? Placeholder) StyleFill(XElement? holder, Theme theme)
    {
        if (holder?.Element(A + "fill")?.Elements().FirstOrDefault(DrawingFills.IsFill) is { } fill)
        {
            return (fill.Name == A + "noFill" ? null : fill, null);
        }

        if (holder?.Element(A + "fillRef") is { } reference)
        {
            return ShapePainter.FillOf(null, new XElement(A + "style", new XElement(reference)), theme);
        }

        return (null, null);
    }

    /// <summary>A style part's text look (<c>a:tcTxStyle</c>) as run defaults: its font, or the theme font its reference names, and its colour.</summary>
    internal static XElement TextDefaults(XElement text, XElement? before)
    {
        XElement pPr = before is null ? new XElement(A + "pPr", new XElement(A + "defRPr")) : new XElement(before);
        XElement defaults = pPr.Element(A + "defRPr")!;
        if (text.Element(A + "fontRef") is { } reference && TextFrame.FontReference(new XElement(reference.Name, reference.Attributes()))?.Element(A + "defRPr") is { } fonts)
        {
            defaults.Elements().Where(e => e.Name.LocalName is "latin" or "ea" or "cs").Remove();
            defaults.Add(fonts.Elements());
        }
        else if (text.Element(A + "font") is { } font)
        {
            defaults.Elements().Where(e => e.Name.LocalName is "latin" or "ea" or "cs").Remove();
            defaults.Add(font.Elements().Where(e => e.Name.LocalName is "latin" or "ea" or "cs").Select(e => new XElement(e)));
        }

        // The colour: an element of its own after the font, or the font reference's.
        XElement? color = text.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith("Clr", StringComparison.Ordinal) || e.Name.LocalName == "prstClr")
            ?? (text.Element(A + "fontRef")?.Elements().FirstOrDefault());
        if (color is not null)
        {
            defaults.Elements(A + "solidFill").Remove();
            defaults.AddFirst(new XElement(A + "solidFill", new XElement(color)));
        }

        return pPr;
    }

    /// <summary>A table's look flags (<c>a:tblPr</c>): which style parts its cells take.</summary>
    internal sealed class TableLook(XElement? tblPr, int rows, int columns)
    {
        private readonly bool firstRow = PptxNames.Bool(tblPr, "firstRow");
        private readonly bool lastRow = PptxNames.Bool(tblPr, "lastRow");
        private readonly bool firstColumn = PptxNames.Bool(tblPr, "firstCol");
        private readonly bool lastColumn = PptxNames.Bool(tblPr, "lastCol");
        private readonly bool bandRows = PptxNames.Bool(tblPr, "bandRow");
        private readonly bool bandColumns = PptxNames.Bool(tblPr, "bandCol");

        /// <summary>
        /// The region (top row, left column, bottom row, right column) part <paramref name="name"/> covers for a cell spanning
        /// the given rows and columns, or null when the part does not apply to it. Each band is a row or column of its own.
        /// </summary>
        public (int Top, int Left, int Bottom, int Right)? Region(string name, int row, int column, int lastRowOfCell, int lastColumnOfCell)
        {
            int bottom = rows - 1, right = columns - 1;
            switch (name)
            {
                case "wholeTbl":
                    return (0, 0, bottom, right);
                case "band1H" or "band2H" when bandRows:
                    {
                        if ((firstRow && row == 0) || (lastRow && lastRowOfCell == bottom))
                        {
                            return null;
                        }

                        int index = row - (firstRow ? 1 : 0);
                        return (index % 2 == 0) == (name == "band1H") ? (row, 0, lastRowOfCell, right) : null;
                    }

                case "band1V" or "band2V" when bandColumns:
                    {
                        if ((firstColumn && column == 0) || (lastColumn && lastColumnOfCell == right))
                        {
                            return null;
                        }

                        int index = column - (firstColumn ? 1 : 0);
                        return (index % 2 == 0) == (name == "band1V") ? (0, column, bottom, lastColumnOfCell) : null;
                    }

                case "firstRow" when firstRow && row == 0:
                    return (0, 0, 0, right);
                case "lastRow" when lastRow && lastRowOfCell == bottom:
                    return (bottom, 0, bottom, right);
                case "firstCol" when firstColumn && column == 0:
                    return (0, 0, bottom, 0);
                case "lastCol" when lastColumn && lastColumnOfCell == right:
                    return (0, right, bottom, right);
                case "nwCell" when firstRow && firstColumn && row == 0 && column == 0:
                    return (0, 0, 0, 0);
                case "neCell" when firstRow && lastColumn && row == 0 && lastColumnOfCell == right:
                    return (0, right, 0, right);
                case "swCell" when lastRow && firstColumn && lastRowOfCell == bottom && column == 0:
                    return (bottom, 0, bottom, 0);
                case "seCell" when lastRow && lastColumn && lastRowOfCell == bottom && lastColumnOfCell == right:
                    return (bottom, right, bottom, right);
                default:
                    return null;
            }
        }
    }

    /// <summary>A border line and the placeholder colour its theme line takes; <see cref="Rank"/> orders the settings that may give a shared edge.</summary>
    internal sealed record TableBorder(XElement Line, Rgba8? Placeholder, int Rank);

    /// <summary>What a cell draws with once its style and own properties are worked out.</summary>
    internal sealed class TableCellLook
    {
        public XElement? Fill { get; set; }

        public Rgba8? FillPlaceholder { get; set; }

        public TableBorder? Left { get; set; }

        public TableBorder? Right { get; set; }

        public TableBorder? Top { get; set; }

        public TableBorder? Bottom { get; set; }

        public TableBorder? Down { get; set; }

        public TableBorder? Up { get; set; }

        public XElement? Text { get; set; }
    }

    /// <summary>A block of cells as drawn: its top left cell's element, where it starts, how far it spans, and its look.</summary>
    private sealed record TableCellDraw(XElement Element, int Row, int Column, int RowSpan, int ColumnSpan, TableCellLook Look)
    {
        public TextFrame? Frame { get; set; }
    }
}
