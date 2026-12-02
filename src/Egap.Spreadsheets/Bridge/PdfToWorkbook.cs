using System.Text;
using System.Text.RegularExpressions;

using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Spreadsheets;

/// <summary>
/// Lays a PDF's analysed pages out on sheets (Workbook.FromPdf): columns start where the page's table columns and its lines
/// of text start, each table row and each line of text outside tables is a row, a table cell is one sheet cell (its span
/// merged), and a line with wide gaps is split at them into cells. Rows and columns are as high and wide as on the page.
/// </summary>
internal static partial class PdfToWorkbook
{
    /// <summary>How close, in points, two left edges must be to start one column.</summary>
    private const double EdgeTolerance = 3;

    /// <summary>The widest a column is set, in characters of the default font.</summary>
    private const double MaxWidth = 255;

    /// <summary>Points to Excel's column width unit: a 7-pixel digit at 96 dpi, Calibri 11's.</summary>
    private const double PointsPerCharacter = 7 * 0.75;

    public static Workbook Convert(PdfDocument pdf, PdfToWorkbookOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        options ??= PdfToWorkbookOptions.Default;
        // A page named twice is read once, where it first comes: each sheet is one page and has its own name.
        IReadOnlyList<int> indices = options.Pages is { } pages ? [.. pages.Resolve(pdf.Pages.Count).Distinct()] : [.. Enumerable.Range(0, pdf.Pages.Count)];
        (List<PageDraft> drafts, _) = PdfLayoutAnalyzer.Drafts(pdf, indices, options.Analysis, cancellationToken);
        Workbook book = Workbook.CreateEmpty();
        WarningCollector warnings = new();
        List<PageScene> scenes = [.. drafts.Select(d => d.Scene)];
        PdfValues? values = options.DetectTypes
            ? PdfValues.For(scenes.SelectMany(Texts), options.Culture, options.DecimalSeparator, options.ThousandsSeparator, book)
            : null;

        if (options.Layout == PdfSheetLayout.SheetPerTable)
        {
            book = TableImporter.FromLayouts(drafts.Select(d => PdfLayoutAnalyzer.Publish(pdf.Pages[d.Content.Index], d)),
                new TableImportOptions { DetectTypes = options.DetectTypes, Culture = values?.Culture ?? options.Culture ?? System.Globalization.CultureInfo.InvariantCulture });
        }
        else if (options.Layout == PdfSheetLayout.OneSheet)
        {
            if (scenes.Count > 0)
            {
                new SheetBuilder(book.Worksheets.Add("Document"), scenes, values, warnings).Build();
            }
        }
        else
        {
            foreach (PageScene scene in scenes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                new SheetBuilder(book.Worksheets.Add($"Page {scene.Index + 1}"), [scene], values, warnings).Build();
            }
        }

        if (book.Worksheets.Count == 0)
        {
            book.Worksheets.Add();
        }

        if (options.OnWarning is { } report)
        {
            foreach (ConversionWarning warning in warnings.ToList())
            {
                report(warning);
            }
        }

        return book;
    }

    /// <summary>Every line's text on a page, split at wide gaps, and every table cell's: what the separators are guessed from.</summary>
    private static IEnumerable<string> Texts(PageScene scene)
    {
        foreach (BlockDraft block in scene.Blocks)
        {
            foreach (PageLine line in block.Lines)
            {
                foreach (List<PageWord> piece in Pieces(line))
                {
                    yield return Join(piece);
                }
            }
        }

        foreach (TableDraft table in scene.Tables)
        {
            foreach (CellDraft cell in table.Cells)
            {
                yield return Paragraphs.Text(cell.Lines);
            }
        }
    }

    /// <summary>A line's words split where the gap between two is wider than its size: columns set without a table.</summary>
    internal static List<List<PageWord>> Pieces(PageLine line)
    {
        List<List<PageWord>> pieces = [[]];
        double gap = Math.Max(line.Size * 1.2, 6);
        for (int i = 0; i < line.Words.Count; i++)
        {
            PageWord word = line.Words[i];
            if (i > 0 && line.IsHorizontal && word.Box.Left - line.Words[i - 1].Box.Right > gap)
            {
                pieces.Add([]);
            }

            pieces[^1].Add(word);
        }

        return pieces;
    }

    private static string Join(List<PageWord> words)
    {
        return words.Count == 1 ? words[0].Text : string.Join(' ', words.Select(w => w.Text));
    }

    /// <summary>Whether text reads as a number or an amount: digits, and no more than three letters (a currency code).</summary>
    private static bool Numeric(string text)
    {
        int digits = 0, letters = 0;
        foreach (char c in text)
        {
            digits += char.IsDigit(c) ? 1 : 0;
            letters += char.IsLetter(c) ? 1 : 0;
        }

        return digits > 0 && letters <= 3;
    }

    /// <summary>What goes in one sheet cell: text from a page with its lines, box, style and place.</summary>
    private sealed class Piece
    {
        public required PageScene Scene { get; init; }

        public required List<PageLine> Lines { get; init; }

        public required PageBox Box { get; init; }

        public required string Text { get; set; }

        public IReadOnlyList<PageGlyph> Glyphs { get; init; } = [];

        public CellDraft? Cell { get; init; }

        public SceneAlignment Alignment { get; set; }

        public bool RightAligned { get; set; }

        public int Row { get; set; }

        public int Column { get; set; }

        public int LastRow { get; set; }

        public int LastColumn { get; set; }
    }

    /// <summary>A row of the sheet: where it starts and ends on its page, in sheet order.</summary>
    private sealed record RowBand(int Page, double Top, double Bottom);

    /// <summary>Builds one sheet from one page or, stacked, several.</summary>
    private sealed class SheetBuilder(Worksheet sheet, List<PageScene> scenes, PdfValues? values, WarningCollector warnings)
    {
        private readonly List<Piece> pieces = [];
        private readonly List<RowBand> rows = [];
        private readonly Dictionary<TableDraft, (List<double> Lefts, double Right)> columnsOf = new(ReferenceEqualityComparer.Instance);
        private List<double> edges = [];

        public void Build()
        {
            Edges();
            for (int page = 0; page < scenes.Count; page++)
            {
                PlacePage(page, scenes[page]);
                Warn(scenes[page]);
            }

            Write();
            HeaderFooter();
        }

        /// <summary>
        /// The left edges of the columns: every table column's left, the left of each piece of text that starts where another
        /// does, and the left of each run of right-aligned numbers; a piece starting nowhere shared falls in the column left
        /// of it.
        /// </summary>
        private void Edges()
        {
            List<(double X, bool Keep)> candidates = [];
            foreach (PageScene scene in scenes)
            {
                foreach (TableDraft table in scene.Tables)
                {
                    (List<double> lefts, double right) = Columns(table);
                    columnsOf[table] = (lefts, right);
                    candidates.AddRange(lefts.Select(x => (x, true)));
                }

                List<(PageBox Box, bool Numeric)> loose = [.. Loose(scene).Select(p => (Box(p), Numeric(Join(p))))];

                // Right-aligned numbers: two or more pieces of figures ending at one x start a column at the leftmost of them.
                HashSet<int> aligned = [];
                List<int> numbers = [.. Enumerable.Range(0, loose.Count).Where(i => loose[i].Numeric).OrderBy(i => loose[i].Box.Right)];
                for (int start = 0; start < numbers.Count;)
                {
                    int end = start + 1;
                    while (end < numbers.Count && loose[numbers[end]].Box.Right - loose[numbers[start]].Box.Right <= 2)
                    {
                        end++;
                    }

                    if (end - start >= 2)
                    {
                        candidates.Add((numbers.Skip(start).Take(end - start).Min(i => loose[i].Box.Left) - 0.5, true));
                        aligned.UnionWith(numbers.Skip(start).Take(end - start));
                    }

                    start = end;
                }

                candidates.AddRange(Enumerable.Range(0, loose.Count).Where(i => !aligned.Contains(i)).Select(i => (loose[i].Box.Left, false)));
            }

            candidates.Sort((a, b) => a.X.CompareTo(b.X));
            List<double> kept = [];
            for (int i = 0; i < candidates.Count;)
            {
                int end = i + 1;
                while (end < candidates.Count && candidates[end].X - candidates[i].X <= EdgeTolerance)
                {
                    end++;
                }

                bool keep = kept.Count == 0 || end - i >= 2 || candidates.Skip(i).Take(end - i).Any(c => c.Keep);
                if (keep && kept.Count < CellAddress.MaxColumns)
                {
                    kept.Add(candidates[i].X);
                }

                i = end;
            }

            edges = kept.Count == 0 ? [0] : kept;
        }

        /// <summary>The pieces of the lines outside tables: body, notes and text in figures; headers and footers go to the page setup.</summary>
        private static IEnumerable<List<PageWord>> Loose(PageScene scene)
        {
            return LooseLines(scene).SelectMany(Pieces);
        }

        private static IEnumerable<PageLine> LooseLines(PageScene scene)
        {
            return scene.Blocks.Where(b => !Furniture(b)).SelectMany(b => b.Lines).Concat(scene.Figures.SelectMany(f => f.Lines));
        }

        private static bool Furniture(BlockDraft block)
        {
            return block.Role is LayoutRole.PageHeader or LayoutRole.PageFooter or LayoutRole.PageNumber;
        }

        private static PageBox Box(List<PageWord> words)
        {
            return PageBox.Around(words.Select(w => w.Box));
        }

        /// <summary>A table's column lefts, from the cells that start in each column (between their neighbours when none do), and its right.</summary>
        private static (List<double> Lefts, double Right) Columns(TableDraft table)
        {
            double right = table.Box.IsEmpty ? 0 : table.Box.Right;
            List<double?> lefts = [.. Enumerable.Range(0, table.Columns).Select(c =>
            {
                List<double> starts = [.. table.Cells.Where(cell => cell.Column == c && !cell.Box.IsEmpty).Select(cell => cell.Box.Left).Order()];
                return starts.Count == 0 ? (double?)null : starts[starts.Count / 2];
            })];

            double left = table.Box.IsEmpty ? 0 : table.Box.Left;
            List<double> filled = new(lefts.Count);
            for (int c = 0; c < lefts.Count; c++)
            {
                if (lefts[c] is double x)
                {
                    filled.Add(x);
                    continue;
                }

                double before = c == 0 ? left : filled[c - 1];
                int next = lefts.FindIndex(c, l => l is not null);
                double after = next < 0 ? right : lefts[next]!.Value;
                int gaps = (next < 0 ? lefts.Count : next) - c + 1;
                filled.Add(before + ((after - before) / gaps));
            }

            return (filled, right);
        }

        /// <summary>The sheet column a left edge falls in: the last column starting at or before it.</summary>
        private int ColumnAt(double x)
        {
            int found = 0;
            for (int i = 0; i < edges.Count && edges[i] <= x + EdgeTolerance; i++)
            {
                found = i;
            }

            return found;
        }

        /// <summary>A page's tables and lines of text as rows and cells, below the rows of the pages before it.</summary>
        private void PlacePage(int page, PageScene scene)
        {
            // Bands: each table row, and each group of pieces of text on one baseline.
            List<(double Top, double Bottom, TableDraft? Table, int TableRow, List<Piece> Pieces)> bands = [];
            HashSet<CellDraft> skipped = new(ReferenceEqualityComparer.Instance);
            foreach (TableDraft table in scene.Tables)
            {
                int skip = 0;
                if (page > 0 && table.Continues && table.RepeatsHeader)
                {
                    // On one sheet, a carried-on table goes on under the part above without its repeated header.
                    while (skip < table.Rows && table.Cells.Where(c => c.Row == skip).ToList() is { Count: > 0 } cells && cells.All(c => c.Header))
                    {
                        skip++;
                    }

                    skip = Math.Max(skip, 1);
                    skipped.UnionWith(table.Cells.Where(c => c.Row < skip));
                }

                List<double> tops = RowTops(table);
                for (int r = skip; r < table.Rows; r++)
                {
                    double bottom = r + 1 < table.Rows ? tops[r + 1] : table.Box.Bottom;
                    bands.Add((tops[r], Math.Max(bottom, tops[r]), table, r, []));
                }
            }

            List<Piece> loose = [];
            foreach (PageLine line in LooseLines(scene))
            {
                foreach (List<PageWord> words in Pieces(line))
                {
                    loose.Add(new Piece
                    {
                        Scene = scene,
                        Lines = [line],
                        Box = Box(words),
                        Text = Join(words),
                        Glyphs = [.. words.SelectMany(w => w.Glyphs)],
                    });
                }
            }

            // Right-aligned figures: ending with others at one x.
            foreach (Piece piece in loose.Where(p => Numeric(p.Text)))
            {
                piece.RightAligned = loose.Any(o => o != piece && Numeric(o.Text) && Math.Abs(o.Box.Right - piece.Box.Right) <= 2);
            }

            foreach (IGrouping<double, Piece> line in loose.GroupBy(p => Math.Round(p.Lines[0].Baseline, 1)).OrderBy(g => g.Key))
            {
                PageBox around = PageBox.Around(line.Select(p => p.Box));
                double middle = around.CenterY;

                // Text beside a table, level with one of its rows, goes in that row.
                int band = bands.FindIndex(b => b.Table is not null && middle >= b.Top && middle < b.Bottom
                    && !line.Any(p => p.Box.Intersect(b.Table.Box).Area > 0));
                if (band >= 0)
                {
                    bands[band].Pieces.AddRange(line);
                    continue;
                }

                // Lines on one baseline but from different blocks join one row.
                int same = bands.FindIndex(b => b.Table is null && Math.Abs(b.Top - around.Top) <= Math.Max(2, line.First().Lines[0].Size * 0.4));
                if (same >= 0)
                {
                    bands[same].Pieces.AddRange(line);
                    continue;
                }

                bands.Add((around.Top, around.Bottom, null, -1, [.. line]));
            }

            bands.Sort((a, b) => a.Top != b.Top ? a.Top.CompareTo(b.Top) : a.TableRow.CompareTo(b.TableRow));
            Dictionary<(TableDraft, int), int> rowOf = [];
            foreach ((double top, double bottom, TableDraft? table, int tableRow, List<Piece> bandPieces) in bands)
            {
                int row = rows.Count;
                rows.Add(new RowBand(page, top, bottom));
                if (table is not null)
                {
                    rowOf[(table, tableRow)] = row;
                }

                foreach (Piece piece in bandPieces)
                {
                    piece.Row = piece.LastRow = row;
                    piece.Column = piece.LastColumn = piece.RightAligned ? ColumnAt(piece.Box.Left - 0.5) : ColumnAt(piece.Box.Left);
                    piece.Alignment = piece.RightAligned ? SceneAlignment.Right : SceneAlignment.Left;
                    pieces.Add(piece);
                }
            }

            foreach (TableDraft table in scene.Tables)
            {
                (List<double> lefts, double right) = columnsOf[table];
                foreach (CellDraft cell in table.Cells.Where(c => !skipped.Contains(c)))
                {
                    if (!rowOf.TryGetValue((table, cell.Row), out int first))
                    {
                        continue;
                    }

                    int lastTableRow = Math.Min(cell.Row + Math.Max(cell.RowSpan, 1), table.Rows) - 1;
                    int last = rowOf.TryGetValue((table, lastTableRow), out int end) ? end : first;
                    int column = ColumnAt(lefts[Math.Min(cell.Column, lefts.Count - 1)]);
                    int after = cell.Column + Math.Max(cell.ColumnSpan, 1);
                    int lastColumn = after < lefts.Count ? ColumnAt(lefts[after]) - 1 : LastColumnBefore(right);
                    PageBox box = cell.Box.IsEmpty ? PageBox.Around(cell.Lines.Select(l => l.Box)) : cell.Box;
                    pieces.Add(new Piece
                    {
                        Scene = scene,
                        Lines = cell.Lines,
                        Box = box,
                        Text = Paragraphs.Text(cell.Lines),
                        Glyphs = [.. cell.Lines.SelectMany(l => l.Words).SelectMany(w => w.Glyphs)],
                        Cell = cell,
                        Alignment = cell.Lines.Count == 0 || cell.Box.IsEmpty ? SceneAlignment.Left : PageScene.AlignmentIn(cell.Lines, cell.Box),
                        Row = first,
                        LastRow = Math.Max(first, last),
                        Column = column,
                        LastColumn = Math.Max(column, lastColumn),
                    });
                }
            }
        }

        /// <summary>The last column that starts before <paramref name="right"/>.</summary>
        private int LastColumnBefore(double right)
        {
            int found = 0;
            for (int i = 0; i < edges.Count && edges[i] < right - EdgeTolerance; i++)
            {
                found = i;
            }

            return found;
        }

        /// <summary>The top of each row of a table: the highest top of the cells starting in it, or between its neighbours.</summary>
        private static List<double> RowTops(TableDraft table)
        {
            List<double?> tops = [.. Enumerable.Range(0, table.Rows).Select(r =>
            {
                List<CellDraft> cells = [.. table.Cells.Where(c => c.Row == r && !c.Box.IsEmpty)];
                return cells.Count == 0 ? (double?)null : cells.Min(c => c.Box.Top);
            })];

            double top = table.Box.IsEmpty ? 0 : table.Box.Top, bottom = table.Box.IsEmpty ? 0 : table.Box.Bottom;
            List<double> filled = new(tops.Count);
            for (int r = 0; r < tops.Count; r++)
            {
                if (tops[r] is double y)
                {
                    filled.Add(y);
                    continue;
                }

                double before = r == 0 ? top : filled[r - 1];
                int next = tops.FindIndex(r, t => t is not null);
                double after = next < 0 ? bottom : tops[next]!.Value;
                filled.Add(before + ((after - before) / ((next < 0 ? tops.Count : next) - r + 1)));
            }

            return filled;
        }

        /// <summary>Writes the cells, merges, styles, links, row heights and column widths.</summary>
        private void Write()
        {
            Dictionary<(int, int), Piece> placed = [];
            foreach (Piece piece in pieces.OrderBy(p => p.Row).ThenBy(p => p.Box.Left))
            {
                if (piece.Row >= CellAddress.MaxRows || piece.Column >= CellAddress.MaxColumns)
                {
                    continue;
                }

                if (placed.TryGetValue((piece.Row, piece.Column), out Piece? there))
                {
                    // Two pieces in one cell: on one line they join with a space, else on lines of their own.
                    bool sameLine = there.Lines.Count == 1 && piece.Lines.Count == 1 && Math.Abs(there.Lines[0].Baseline - piece.Lines[0].Baseline) < 1;
                    there.Text += (sameLine ? " " : "\n") + piece.Text;
                    continue;
                }

                placed[(piece.Row, piece.Column)] = piece;
            }

            HashSet<(int, int)> linked = [];
            foreach (Piece piece in placed.Values)
            {
                Cell(piece);
                Links(piece, linked);
            }

            Heights();
            Widths(placed.Values);
        }

        private void Cell(Piece piece)
        {
            string text = piece.Text.Replace("​", "", StringComparison.Ordinal).Trim();
            if (text.Length > CellValue.MaxTextLength)
            {
                text = text[..CellValue.MaxTextLength];
                warnings.Add(ConversionWarningKind.FormattingDropped, "Text longer than a cell holds was cut at 32,767 characters.");
            }

            string? format = null;
            CellValue value = CellValue.TextUnchecked(text);
            if (text.Length > 0 && values?.Read(text) is (CellValue read, var code))
            {
                value = read;
                format = code;
            }

            if (text.Length > 0)
            {
                sheet.SetValue(piece.Row, piece.Column, value);
            }

            bool number = value.Kind == CellValueKind.Number;
            CellStyle style = CellStyle.Default with
            {
                Font = Font(piece.Glyphs),
                NumberFormat = format ?? CellStyle.Default.NumberFormat,
                Alignment = CellAlignment.Default with
                {
                    Horizontal = piece.Alignment switch
                    {
                        SceneAlignment.Center => CellHorizontalAlignment.Center,
                        SceneAlignment.Right when !number => CellHorizontalAlignment.Right,
                        SceneAlignment.Left when number && piece.Cell is not null => CellHorizontalAlignment.Left,
                        _ => CellHorizontalAlignment.General,
                    },
                    Vertical = piece.Cell is not null ? CellVerticalAlignment.Top : CellAlignment.Default.Vertical,
                    WrapText = text.Contains('\n', StringComparison.Ordinal) || piece.Lines.Count > 1,
                    TextRotation = Rotation(piece.Lines),
                },
                Fill = piece.Cell is not null && piece.Scene.FillOf(piece.Cell)?.Fill is Rgba8 fill && !(fill.R == 255 && fill.G == 255 && fill.B == 255)
                    ? CellFill.Solid(CellColor.FromRgb(fill.R, fill.G, fill.B))
                    : CellFill.None,
            };

            if (style != CellStyle.Default)
            {
                sheet[piece.Row, piece.Column].Style = style;
            }

            int lastRow = Math.Min(piece.LastRow, CellAddress.MaxRows - 1), lastColumn = Math.Min(piece.LastColumn, CellAddress.MaxColumns - 1);
            RangeAddress range = new(piece.Row, piece.Column, lastRow, lastColumn);
            if (range.First != range.Last && !sheet.MergedCells.Any(merged => merged.Intersects(range)))
            {
                sheet.MergedCells.Add(range);
            }
        }

        /// <summary>The style most of the glyphs are set in, by characters, as a cell font.</summary>
        private static CellFont Font(IReadOnlyList<PageGlyph> glyphs)
        {
            if (glyphs.Count == 0)
            {
                return CellFont.Default;
            }

            Dictionary<SceneTextStyle, int> counts = [];
            foreach (PageGlyph glyph in glyphs)
            {
                SceneTextStyle style = SceneTextStyle.Of(glyph) with { Size = Math.Round(glyph.Size * 2) / 2 };
                counts[style] = counts.GetValueOrDefault(style) + glyph.Text.Length;
            }

            SceneTextStyle most = counts.MaxBy(c => c.Value).Key;
            CellFont font = CellFont.Default with
            {
                Bold = most.Bold,
                Italic = most.Italic,
                Color = most.ModelColor is Rgba8 color ? CellColor.FromRgb(color.R, color.G, color.B) : CellFont.Default.Color,
            };

            if (most.Family.Length > 0 && most.Family.Length <= 31)
            {
                font = font with { Name = most.Family };
            }

            if (most.Size is >= 1 and <= 409)
            {
                font = font with { Size = most.Size };
            }

            return font;
        }

        /// <summary>Excel's rotation for lines written up (90) or down (180, which Excel reads as 90 degrees clockwise); 0 for level text.</summary>
        private static int Rotation(List<PageLine> lines)
        {
            if (lines.Count == 0 || lines[0].IsHorizontal)
            {
                return 0;
            }

            (double dx, double dy) = lines[0].Direction;
            return Math.Abs(dx) >= Math.Abs(dy) ? 0 : dy < 0 ? 90 : 180;
        }

        /// <summary>A link of the page over the piece's text becomes the cell's hyperlink.</summary>
        private void Links(Piece piece, HashSet<(int, int)> linked)
        {
            foreach (SceneLink link in piece.Scene.Links)
            {
                if (link.Uri is string uri && link.Box.Overlap(piece.Box) > 0 && linked.Add((piece.Row, piece.Column)))
                {
                    try
                    {
                        sheet.Hyperlinks.Add(new RangeAddress(piece.Row, piece.Column, piece.Row, piece.Column), XmlText(uri));
                    }
                    catch (ArgumentException)
                    {
                        // An address a workbook cannot hold stays out.
                    }
                }
            }
        }

        /// <summary>Each row as high as from its top to the next row's on its page; the last row of a page as high as its own text.</summary>
        private void Heights()
        {
            for (int i = 0; i < rows.Count && i < CellAddress.MaxRows; i++)
            {
                RowBand row = rows[i];
                double height = i + 1 < rows.Count && rows[i + 1].Page == row.Page && rows[i + 1].Top > row.Top
                    ? rows[i + 1].Top - row.Top
                    : (row.Bottom - row.Top) * 1.2;
                sheet.Rows[i].Height = Math.Round(Math.Clamp(height, 1, 409) * 4) / 4;
            }
        }

        /// <summary>Each column as wide as from its left edge to the next; the last as wide as its text reaches.</summary>
        private void Widths(IEnumerable<Piece> placed)
        {
            Dictionary<int, double> reach = [];
            foreach (Piece piece in placed.Where(p => p.LastColumn == p.Column))
            {
                reach[piece.Column] = Math.Max(reach.GetValueOrDefault(piece.Column), piece.Box.Right);
            }

            for (int i = 0; i < edges.Count; i++)
            {
                double points = i + 1 < edges.Count ? edges[i + 1] - edges[i] : reach.GetValueOrDefault(i, edges[i] + 48) - edges[i] + 4;
                sheet.Columns[i].Width = Math.Round(Math.Clamp(points / PointsPerCharacter, 0.5, MaxWidth) * 100) / 100;
            }
        }

        /// <summary>Running headers and footers become the sheet's, left, centre or right as they stood, page numbers as <c>&amp;P</c>.</summary>
        private void HeaderFooter()
        {
            foreach (PageScene scene in scenes)
            {
                List<BlockDraft> furniture = [.. scene.Blocks.Where(Furniture)];
                if (furniture.Count == 0)
                {
                    continue;
                }

                string? header = Code(scene, furniture.Where(b => b.Box.CenterY < scene.Height / 2));
                string? footer = Code(scene, furniture.Where(b => b.Box.CenterY >= scene.Height / 2));
                sheet.PageSetup.Header ??= header;
                sheet.PageSetup.Footer ??= footer;
                if (sheet.PageSetup.Header is not null && sheet.PageSetup.Footer is not null)
                {
                    break;
                }
            }
        }

        private static string? Code(PageScene scene, IEnumerable<BlockDraft> blocks)
        {
            StringBuilder left = new(), center = new(), right = new();
            foreach (BlockDraft block in blocks.OrderBy(b => b.Box.Top).ThenBy(b => b.Box.Left))
            {
                string text = XmlText(block.Text).Replace("&", "&&", StringComparison.Ordinal);
                if (block.Role == LayoutRole.PageNumber || PageNumber().IsMatch(text))
                {
                    string number = (scene.Index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    text = Regex.Replace(text, $@"(?<!\d){number}(?!\d)", "&P", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                }

                StringBuilder part = block.Box.CenterX < scene.Width / 3 ? left : block.Box.CenterX > scene.Width * 2 / 3 ? right : center;
                part.Append(part.Length > 0 ? " " : "").Append(text);
            }

            string code = (left.Length > 0 ? "&L" + left : "") + (center.Length > 0 ? "&C" + center : "") + (right.Length > 0 ? "&R" + right : "");
            int end = code.Length <= 255 ? code.Length : char.IsHighSurrogate(code[254]) ? 254 : 255;
            return code.Length == 0 ? null : code[..end];
        }

        /// <summary>What the sheet leaves out of a page: pictures, drawings, a scan.</summary>
        private void Warn(PageScene scene)
        {
            int page = scene.Index + 1;
            if (scene.Scan is not null)
            {
                warnings.Add(ConversionWarningKind.PictureDropped, $"Page {page} is a scanned picture with no text; its sheet holds no text from it.");
                return;
            }

            if (scene.Images.Count > 0)
            {
                warnings.Add(ConversionWarningKind.PictureDropped, "Pictures on the pages are left out.");
            }

            if (scene.Shapes.Any(s => s.Role == SceneShapeRole.None && !s.IsArtifact))
            {
                warnings.Add(ConversionWarningKind.DrawingDropped, "Lines and shapes drawn on the pages, other than table rules and cell fills, are left out.");
            }
        }
    }

    /// <summary><paramref name="text"/> without the control characters and lone surrogates an XML part cannot hold.</summary>
    private static string XmlText(string text)
    {
        int bad = 0;
        while (bad < text.Length && (System.Xml.XmlConvert.IsXmlChar(text[bad]) || (char.IsHighSurrogate(text[bad]) && bad + 1 < text.Length && char.IsLowSurrogate(text[bad + 1]) && ++bad > 0)))
        {
            bad++;
        }

        if (bad == text.Length)
        {
            return text;
        }

        StringBuilder kept = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                kept.Append(text, i++, 2);
            }
            else if (System.Xml.XmlConvert.IsXmlChar(text[i]))
            {
                kept.Append(text[i]);
            }
        }

        return kept.ToString();
    }

    [GeneratedRegex(@"^\s*(page|side|seite|página|pagina|sida)?\s*\d+\s*((of|av|von|de|af)\s*\d+)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageNumber();
}
